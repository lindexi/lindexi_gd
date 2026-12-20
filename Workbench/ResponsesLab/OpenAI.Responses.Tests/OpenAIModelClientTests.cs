using System.ClientModel;
using OpenAI.Models;
using Xunit;
using Xunit.Abstractions;

namespace OpenAI.Responses.Tests;

public sealed class OpenAIModelClientTests(ITestOutputHelper output)
{
    [Fact]
    public async Task WhenListingModelsThroughRelayThenModelsAreReturnedAsync()
    {
        var apiKey = (await File.ReadAllTextAsync(@"C:\lindexi\Work\Key\OpenAI.txt")).Trim();
        var endpoint = new Uri("https://responseapi.server.lindexi.com/v1");
        var client = new OpenAIModelClient(new ApiKeyCredential(apiKey), new OpenAIClientOptions
        {
            Endpoint = endpoint
        });

        ClientResult<OpenAIModelCollection> result;
        try
        {
            result = await client.GetModelsAsync();
        }
        catch (ClientResultException exception)
        {
            using var response = exception.GetRawResponse();
            output.WriteLine($"GET {endpoint}/models: HTTP {exception.Status}");
            if (response is not null)
            {
                foreach (var name in new[] { "Server", "WWW-Authenticate", "Content-Type", "Content-Length", "x-request-id", "openai-version", "cf-ray" })
                {
                    if (response.Headers.TryGetValue(name, out var value) && value is not null)
                    {
                        output.WriteLine($"{name}: {value.Replace(apiKey, "[REDACTED]", StringComparison.Ordinal)}");
                    }
                }

                var content = await response.BufferContentAsync();
                output.WriteLine($"ResponseBodyBytes: {content.ToMemory().Length}");
                if (response.Headers.TryGetValue("Content-Type", out var contentType) &&
                    contentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true &&
                    !content.ToMemory().IsEmpty)
                {
                    try
                    {
                        using var document = System.Text.Json.JsonDocument.Parse(content.ToMemory());
                        if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                            document.RootElement.TryGetProperty("error", out var error) &&
                            error.ValueKind == System.Text.Json.JsonValueKind.Object)
                        {
                            foreach (var field in new[] { "type", "code" })
                            {
                                if (error.TryGetProperty(field, out var value))
                                {
                                    output.WriteLine($"Error.{field}: {value.ToString().Replace(apiKey, "[REDACTED]", StringComparison.Ordinal)}");
                                }
                            }
                        }
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        output.WriteLine("Response body is not valid JSON.");
                    }
                }
            }

            throw;
        }

        output.WriteLine($"HTTP {result.GetRawResponse().Status}; 模型数量：{result.Value.Count}");
        foreach (var model in result.Value.OrderBy(model => model.Id, StringComparer.Ordinal))
        {
            output.WriteLine($"{model.Id} — {model.OwnedBy}");
        }

        Assert.NotEmpty(result.Value);
    }
}
