using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Infrastructure.Ai;

namespace AiNativeEnterprise.UnitTests;

public sealed class ModelClientTests
{
    [Fact]
    public async Task OpenAiCompatibleClientParsesFunctionCallsAndUsage()
    {
        const string responseJson = """
            {"model":"gpt-test","choices":[{"finish_reason":"tool_calls","message":{"content":null,"tool_calls":[{"id":"call-1","function":{"name":"search_knowledge","arguments":"{\"query\":\"policy\"}"}}]}}],"usage":{"prompt_tokens":12,"completion_tokens":4}}
            """;
        var handler = new RecordingHandler(responseJson);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://models.example/v1/") };
        var client = new OpenAiCompatibleClient(http, new AiOptions
        {
            Provider = "OpenAICompatible", Endpoint = "https://models.example/v1", ApiKey = "test-key"
        });
        var request = new ChatCompletionRequest("gpt-test", [new ChatMessage("user", "find policy")],
            [new ToolDefinition("search_knowledge", "Search", "{\"type\":\"object\"}")], 0.2, false);

        var result = await client.CompleteAsync(request, CancellationToken.None);

        Assert.Equal("gpt-test", result.Model);
        Assert.Equal(12, result.PromptTokens);
        Assert.Equal(4, result.CompletionTokens);
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("search_knowledge", call.Name);
        Assert.Equal("{\"query\":\"policy\"}", call.ArgumentsJson);
        Assert.Equal("Bearer", handler.Authorization?.Scheme);
        Assert.Equal("Bearer test-key", handler.Authorization?.ToString());
        Assert.EndsWith("/chat/completions", handler.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        using var sent = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal("search_knowledge", sent.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
    }

    [Fact]
    public async Task AzureOpenAiClientUsesDeploymentPathAndApiKeyHeader()
    {
        const string responseJson = """
            {"model":"azure-deployment","choices":[{"finish_reason":"stop","message":{"content":"ready"}}],"usage":{"prompt_tokens":3,"completion_tokens":2}}
            """;
        var handler = new RecordingHandler(responseJson);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://resource.example/") };
        var client = new OpenAiCompatibleClient(http, new AiOptions
        {
            Provider = "AzureOpenAI", Endpoint = "https://resource.example", ApiKey = "azure-key",
            Model = "azure-deployment", AzureApiVersion = "2024-10-21"
        });

        var result = await client.CompleteAsync(
            new ChatCompletionRequest("azure-deployment", [new ChatMessage("user", "hello")], null, 0, false),
            CancellationToken.None);

        Assert.Equal("ready", result.Content);
        Assert.Equal("azure-key", handler.ApiKey);
        Assert.Equal("/openai/deployments/azure-deployment/chat/completions", handler.RequestUri!.AbsolutePath);
        Assert.Equal("api-version=2024-10-21", handler.RequestUri.Query.TrimStart('?'));
        using var sent = JsonDocument.Parse(handler.RequestBody!);
        Assert.False(sent.RootElement.TryGetProperty("model", out _));
    }

    private sealed class RecordingHandler(string responseJson) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public string? ApiKey { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            ApiKey = request.Headers.TryGetValues("api-key", out var values) ? values.Single() : null;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
