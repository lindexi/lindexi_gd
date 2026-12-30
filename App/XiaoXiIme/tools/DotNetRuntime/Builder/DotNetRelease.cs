using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace XiaoXiIme.RuntimeBuilder;

internal sealed record DotNetRelease(string Sdk, string Runtime, Uri Archive, string Sha512)
{
    private const string Index = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json";

    internal static async Task<DotNetRelease> LatestAsync(HttpClient client, CancellationToken token)
    {
        try
        {
            return await ReadReleaseAsync(client, token);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"无法解析 .NET 发行元数据：{Index}", error);
        }
    }

    private static async Task<DotNetRelease> ReadReleaseAsync(HttpClient client, CancellationToken token)
    {
        using var index = await ReadAsync(client, Index, token);
        var channel = index.RootElement.GetProperty("releases-index").EnumerateArray()
            .Where(c => Text(c, "support-phase") is "active" or "maintenance" or "security")
            .Where(c => Version.TryParse(Text(c, "latest-runtime"), out _) && Version.TryParse(Text(c, "latest-sdk"), out _))
            .OrderByDescending(c => Version.Parse(Text(c, "latest-runtime")))
            .FirstOrDefault();
        if (channel.ValueKind == JsonValueKind.Undefined)
            throw new InvalidDataException($"未找到受支持的 .NET 正式版：{Index}");

        var sdk = Text(channel, "latest-sdk");
        var runtime = Text(channel, "latest-runtime");
        using var releases = await ReadAsync(client, Text(channel, "releases.json"), token);
        var file = releases.RootElement.GetProperty("releases").EnumerateArray()
            .Where(r => r.TryGetProperty("sdks", out var sdks) && sdks.ValueKind == JsonValueKind.Array)
            .SelectMany(r => r.GetProperty("sdks").EnumerateArray())
            .Where(s => Text(s, "version") == sdk && Text(s, "runtime-version") == runtime)
            .SelectMany(s => s.GetProperty("files").EnumerateArray())
            .FirstOrDefault(f => Text(f, "rid") == "win-x64" && Text(f, "name").EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (file.ValueKind == JsonValueKind.Undefined)
            throw new InvalidDataException($"找不到与 Runtime {runtime} 配套的 Windows x64 SDK {sdk} 压缩包。");

        return new DotNetRelease(sdk, runtime, new Uri(Text(file, "url")), Text(file, "hash"));
    }

    internal async Task ExtractAsync(HttpClient client, string cache, string destination, CancellationToken token)
    {
        var path = Path.Combine(cache, $"dotnet-sdk-{Sdk}-win-x64.zip");
        if (!File.Exists(path)) await DownloadAsync(client, Archive, path, token);

        await using var zip = File.OpenRead(path);
        var actual = Convert.ToHexString(await SHA512.HashDataAsync(zip, token));
        if (!actual.Equals(Sha512, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SDK 校验失败，请移除缓存 {path} 后重试。预期 SHA512={Sha512}，实际 SHA512={actual}。");
        zip.Position = 0;
        ZipFile.ExtractToDirectory(zip, destination, overwriteFiles: true);
    }

    internal static async Task DownloadAsync(HttpClient client, Uri url, string path, CancellationToken token)
    {
        var download = path + ".download";
        await using (var output = File.Create(download))
        {
            await using var input = await client.GetStreamAsync(url, token);
            await input.CopyToAsync(output, token);
        }
        File.Move(download, path);
    }

    private static async Task<JsonDocument> ReadAsync(HttpClient client, string url, CancellationToken token)
    {
        await using var stream = await client.GetStreamAsync(url, token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token);
    }

    private static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ?? throw new InvalidDataException($".NET 发行元数据缺少字段：{name}。");
}
