using System.ClientModel;
using Xunit;
using Xunit.Abstractions;

namespace OpenAI.Responses.Tests;

public sealed class ResponsesClientTests(ITestOutputHelper output)
{
#pragma warning disable OPENAI001 // This integration test exercises the SDK's experimental Responses API.
    [Fact]
    public async Task WhenCreatingResponseThroughRelayThenLunaReturnsTextAsync()
    {
        const string model = "gpt-5.6-luna";
        var client = await CreateRelayClientAsync();
        var options = new CreateResponseOptions(model, [ResponseItem.CreateUserMessageItem("Reply with exactly one word: PONG")])
        {
            StoredOutputEnabled = false,
            MaxOutputTokenCount = 256
        };

        var result = await client.CreateResponseAsync(options);
        var response = result.Value;
        var text = response.GetOutputText();

        output.WriteLine($"HTTP {result.GetRawResponse().Status}; Model={response.Model}; Status={response.Status}");
        output.WriteLine($"OutputText={text}");
        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    [Fact]
    public async Task WhenContinuingStoredResponseByIdThenLunaRecallsPriorInputAsync()
    {
        const string model = "gpt-5.6-luna";
        var client = await CreateRelayClientAsync();
        var code = Guid.NewGuid().ToString("N")[..12];
        var firstTurn = new CreateResponseOptions(model,
            [ResponseItem.CreateUserMessageItem($"Remember this verification code for my next question: {code}. Reply only with OK.")])
        {
            StoredOutputEnabled = true,
            MaxOutputTokenCount = 256
        };
        var firstResult = await client.CreateResponseAsync(firstTurn);
        var previousResponseId = firstResult.Value.Id;
        output.WriteLine($"FirstTurn: HTTP {firstResult.GetRawResponse().Status}; ResponseId={previousResponseId}");

        var secondTurn = new CreateResponseOptions(model,
            [ResponseItem.CreateUserMessageItem("What verification code did I give you? Reply only with the code.")])
        {
            PreviousResponseId = previousResponseId,
            StoredOutputEnabled = false,
            MaxOutputTokenCount = 256
        };
        var secondResult = await client.CreateResponseAsync(secondTurn);
        var text = secondResult.Value.GetOutputText().Trim();
        output.WriteLine($"SecondTurn: HTTP {secondResult.GetRawResponse().Status}; PreviousResponseId={previousResponseId}; ResponseId={secondResult.Value.Id}");

        Assert.Equal(code, text);
    }

    private static async Task<ResponsesClient> CreateRelayClientAsync()
    {
        var apiKey = (await File.ReadAllTextAsync(@"C:\lindexi\Work\Key\OpenAI.txt")).Trim();
        return new ResponsesClient(new ApiKeyCredential(apiKey), new ResponsesClientOptions
        {
            Endpoint = new Uri("https://responseapi.server.lindexi.com/v1")
        });
    }
}
