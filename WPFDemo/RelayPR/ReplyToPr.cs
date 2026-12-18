#:property TargetFramework=net10.0
#:property PublishAot=false
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args is not ([_] or [_, "--publish-to", _]) ||
    !int.TryParse(args[0], out int target) || target <= 0)
{
    Console.Error.WriteLine("用法：dotnet run --file ReplyToPr.cs -- <WpfRuntime PR 编号> [--publish-to <dotnet/wpf PR 编号>]");
    return 2;
}

bool publish = args.Length == 3;
var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
if (publish && string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("发布需要环境变量 GITHUB_TOKEN。");
    return 2;
}

using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    BaseAddress = new Uri("https://api.github.com/"),
    Timeout = TimeSpan.FromSeconds(30)
};
client.DefaultRequestHeaders.UserAgent.ParseAdd("WpfRuntime-RelayPR/1.0");
if (!string.IsNullOrWhiteSpace(token))
    client.DefaultRequestHeaders.Authorization = new("Bearer", token);

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct = timeout.Token;
const string relay = "WpfLab/WpfRuntime";
const string upstream = "dotnet/wpf";
var targetUrl = $"https://github.com/{relay}/pull/{target}";
try
{
    var pr = await GetAsync($"repos/{relay}/pulls/{target}");
    var head = pr.GetProperty("head");
    var sources = Regex.Matches(Text(pr, "body"), @"(?m)^Source-PR: https://github\.com/dotnet/wpf/pull/([1-9][0-9]*)$");
    if (sources.Count != 1 || !int.TryParse(sources[0].Groups[1].Value, out int source) ||
        Text(head.GetProperty("repo"), "full_name") != relay || Text(head, "ref") != $"t/bot/PR_{source}" ||
        (publish && args[2] != source.ToString()))
        throw new InvalidDataException("来源、挑拣分支或授权的上游 PR 编号不匹配。");

    var sourceUrl = $"https://github.com/{upstream}/pull/{source}";
    Console.Error.WriteLine($"{targetUrl} → {sourceUrl}");
    string? build = null;
    await foreach (var comment in CommentsAsync(relay, target))
    {
        var text = Text(comment, "body");
        if (Text(comment.GetProperty("user"), "login") == "github-actions[bot]" &&
            text.StartsWith($"<!-- wpf-nuget-artifacts workflow=build pr={target} -->\n", StringComparison.Ordinal) &&
            text.Split('\n').Contains("## WPF NuGet Build"))
            build = text;
    }

    var lines = build?.Split('\n') ?? [];
    if (!lines.Contains("- Result: Succeeded") || !lines.Contains($"- PR head: `{Text(head, "sha")}`"))
        throw new InvalidDataException("未找到当前提交的成功构建记录。");
    var packages = lines.Where(line => line.StartsWith("- Published NuGet:", StringComparison.Ordinal)).ToArray();
    var package = Regex.Match(packages.Length == 1 ? packages[0] : "",
        @"^- Published NuGet: \[WpfLab\.WpfRuntime ([0-9][0-9A-Za-z.-]*)\]\((https://www\.nuget\.org/packages/WpfLab\.WpfRuntime/\1)\)$");
    if (!package.Success)
        throw new InvalidDataException("尚未出包或 NuGet 版本与链接不匹配。");

    var version = package.Groups[1].Value;
    var body = $"""
        Thanks for your contribution!

        I’ve cherry-picked your changes into [WpfRuntime](https://github.com/WpfLab/WpfRuntime) and published a preview NuGet package via GitHub Actions.

        You can try out your changes directly in your own WPF application without building WPF from source. Simply add the following package reference to your application's `.csproj` file:

        ```xml
        <PackageReference Include="WpfLab.WpfRuntime" Version="{version}" />
        ```

        📦 [NuGet]({package.Groups[2].Value}) · [Related PR]({targetUrl})
        """;
    if (!publish)
    {
        Console.WriteLine(body);
        return 0;
    }

    var user = await GetAsync("user");
    if (user.GetProperty("id").GetInt64() != pr.GetProperty("user").GetProperty("id").GetInt64())
        throw new InvalidDataException("回帖账号必须与挑拣 PR 作者一致。");
    var original = await GetAsync($"repos/{upstream}/pulls/{source}");
    if (Text(original, "html_url") != sourceUrl || original.GetProperty("locked").GetBoolean())
        throw new InvalidDataException("上游 PR 地址不符或讨论已锁定。");

    await foreach (var comment in CommentsAsync(upstream, source))
    {
        var text = Text(comment, "body");
        if (comment.GetProperty("user").GetProperty("id").GetInt64() == user.GetProperty("id").GetInt64() &&
            text.Contains("WpfLab.WpfRuntime", StringComparison.OrdinalIgnoreCase) &&
            (Regex.IsMatch(text, Regex.Escape(targetUrl) + @"(?![0-9])") || text.Contains($"Version=\"{version}\"")))
        {
            Console.WriteLine($"已存在，跳过：{Text(comment, "html_url")}");
            return 0;
        }
    }

    using var response = await client.PostAsJsonAsync($"repos/{upstream}/issues/{source}/comments", new { body }, ct);
    response.EnsureSuccessStatusCode();
    var posted = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    var url = Text(posted, "html_url");
    if (url != $"{sourceUrl}#issuecomment-{posted.GetProperty("id").GetInt64()}")
        throw new InvalidDataException("评论链接异常，请手动核实发布状态。");
    Console.WriteLine($"已发布：{url}");
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("请求超时，请核对上游评论后再试。");
    return 1;
}
catch (HttpRequestException error)
{
    Console.Error.WriteLine($"GitHub 请求失败：{error.StatusCode}。请核对网络、权限和上游评论。");
    return 1;
}
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static string Text(JsonElement item, string key) => item.GetProperty(key).GetString()?.ReplaceLineEndings("\n").TrimEnd() ?? "";

async Task<JsonElement> GetAsync(string path) => await client.GetFromJsonAsync<JsonElement>(path, ct);

async IAsyncEnumerable<JsonElement> CommentsAsync(string repo, int number)
{
    for (int page = 1; ; page++)
    {
        var items = await GetAsync($"repos/{repo}/issues/{number}/comments?per_page=100&page={page}");
        foreach (var item in items.EnumerateArray())
            yield return item;
        if (items.GetArrayLength() < 100)
            yield break;
    }
}
