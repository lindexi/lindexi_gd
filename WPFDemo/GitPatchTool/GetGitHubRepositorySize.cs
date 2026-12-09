using System.Net.Http.Headers;
using System.Text.Json;

const string repository = "lindexi/lindexi_gd";
var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");

using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}");
request.Headers.UserAgent.ParseAdd("GitHubRepositorySize/1.0");
request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
if (!string.IsNullOrWhiteSpace(token))
{
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
try
{
    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
    if (!response.IsSuccessStatusCode)
    {
        Console.Error.WriteLine($"GitHub API 查询失败（HTTP {(int)response.StatusCode} {response.StatusCode}）。");
        return 1;
    }

    await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
    using var result = await JsonDocument.ParseAsync(content, cancellationToken: timeout.Token);
    if (result.RootElement.ValueKind != JsonValueKind.Object ||
        !result.RootElement.TryGetProperty("size", out var size) ||
        size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var kilobytes) || kilobytes < 0)
    {
        Console.Error.WriteLine("GitHub API 未返回有效的仓库大小（size）。");
        return 1;
    }

    Console.WriteLine($"{repository}：{kilobytes} KB（GitHub 官方仓库大小）");
    return 0;
}
catch (OperationCanceledException) when (timeout.IsCancellationRequested)
{
    Console.Error.WriteLine("查询 GitHub API 超时。");
    return 1;
}
catch (HttpRequestException ex)
{
    Console.Error.WriteLine($"无法查询 GitHub API：{ex.HttpRequestError}。");
    return 1;
}
catch (IOException)
{
    Console.Error.WriteLine("读取 GitHub API 响应失败。");
    return 1;
}
catch (JsonException)
{
    Console.Error.WriteLine("GitHub API 返回了无效的 JSON。");
    return 1;
}
