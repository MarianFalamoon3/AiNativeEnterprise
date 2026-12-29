using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Application.Rag;

namespace AiNativeEnterprise.Infrastructure.Ai;

public sealed class OpenAiCompatibleClient(HttpClient http, AiOptions options) : IChatClient, IEmbeddingClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private bool IsAzure(bool embedding) => options.ApiStyle.Equals("Azure", StringComparison.OrdinalIgnoreCase) ||
        (embedding ? options.EmbeddingProvider : options.Provider).Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase);

    public string ProviderName => IsAzure(embedding: false) ? "AzureOpenAI" : options.Provider;

    public int Dimensions => options.EmbeddingDimensions;

    public async Task<ChatCompletion> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, ChatPath(request.Model));
        SetAuthentication(message, embedding: false);
        message.Content = JsonContent.Create(new
        {
            model = IsAzure(embedding: false) ? null : request.Model,
            messages = request.Messages.Select(ToProviderMessage).ToList(),
            temperature = request.Temperature,
            response_format = request.JsonObjectResponse ? new { type = "json_object" } : null,
            tools = request.Tools is { Count: > 0 } ? request.Tools.Select(tool => new
            {
                type = "function",
                function = new { name = tool.Name, description = tool.Description, parameters = JsonSerializer.Deserialize<JsonElement>(tool.JsonSchema) }
            }).ToList() : null,
            tool_choice = request.Tools is { Count: > 0 } ? "auto" : null
        }, options: JsonOptions);

        using var response = await SendAsync(message, cancellationToken);
        using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var choice = payload.RootElement.GetProperty("choices")[0];
        var messageElement = choice.GetProperty("message");
        var content = ReadContent(messageElement);
        var calls = new List<ToolCall>();
        if (messageElement.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in toolCalls.EnumerateArray())
            {
                var function = call.GetProperty("function");
                var arguments = function.GetProperty("arguments");
                calls.Add(new ToolCall(
                    call.TryGetProperty("id", out var id) ? id.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N"),
                    function.GetProperty("name").GetString() ?? "",
                    arguments.ValueKind == JsonValueKind.String ? arguments.GetString() ?? "{}" : arguments.GetRawText()));
            }
        }

        var usage = payload.RootElement.TryGetProperty("usage", out var usageElement) ? usageElement : default;
        var promptTokens = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("prompt_tokens", out var prompt) ? prompt.GetInt32() : 0;
        var completionTokens = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("completion_tokens", out var completion) ? completion.GetInt32() : 0;
        var model = payload.RootElement.TryGetProperty("model", out var modelElement) ? modelElement.GetString() ?? request.Model : request.Model;
        var finish = choice.TryGetProperty("finish_reason", out var finishReason) ? finishReason.GetString() ?? "stop" : "stop";
        return new ChatCompletion(content, model, finish, promptTokens, completionTokens, calls);
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, EmbeddingPath());
        SetAuthentication(message, embedding: true);
        message.Content = JsonContent.Create(new
        {
            model = IsAzure(embedding: true) ? null : options.EmbeddingModel,
            input = text,
            dimensions = options.SendEmbeddingDimensions ? options.EmbeddingDimensions : (int?)null
        }, options: JsonOptions);

        using var response = await SendAsync(message, cancellationToken);
        using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var vector = payload.RootElement.GetProperty("data")[0].GetProperty("embedding")
            .EnumerateArray().Select(value => value.GetSingle()).ToArray();
        if (vector.Length != options.EmbeddingDimensions)
        {
            throw new LlmProviderException($"Embedding provider returned {vector.Length} dimensions; expected {options.EmbeddingDimensions}.");
        }

        return vector;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode) return response;
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new LlmProviderException($"AI provider returned HTTP {status}.");
        }
        catch (HttpRequestException exception)
        {
            throw new LlmProviderException("AI provider could not be reached.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LlmProviderException("AI provider request timed out.", exception);
        }
    }

    private string ChatPath(string model) => IsAzure(embedding: false)
        ? $"openai/deployments/{Uri.EscapeDataString(model)}/chat/completions?api-version={Uri.EscapeDataString(options.AzureApiVersion)}"
        : "chat/completions";

    private string EmbeddingPath() => IsAzure(embedding: true)
        ? $"openai/deployments/{Uri.EscapeDataString(options.EmbeddingModel)}/embeddings?api-version={Uri.EscapeDataString(options.AzureApiVersion)}"
        : "embeddings";

    private void SetAuthentication(HttpRequestMessage message, bool embedding)
    {
        var provider = embedding ? options.EmbeddingProvider : options.Provider;
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            if (provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase)) return;
            throw new InvalidOperationException("Configure Llm:ApiKey when using a hosted AI provider.");
        }

        if (IsAzure(embedding))
        {
            message.Headers.Add("api-key", options.ApiKey);
        }
        else
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        }
    }

    private static object ToProviderMessage(ChatMessage message)
    {
        if (message.ToolCallId is not null)
        {
            return new { role = "tool", content = message.Content, tool_call_id = message.ToolCallId };
        }

        if (message.ToolCalls is { Count: > 0 })
        {
            return new
            {
                role = message.Role,
                content = string.IsNullOrEmpty(message.Content) ? null : message.Content,
                tool_calls = message.ToolCalls.Select(call => new
                {
                    id = call.Id,
                    type = "function",
                    function = new { name = call.Name, arguments = call.ArgumentsJson }
                }).ToList()
            };
        }

        return new { role = message.Role, content = message.Content };
    }

    private static string ReadContent(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind == JsonValueKind.Null) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind == JsonValueKind.Array)
        {
            return string.Join("", content.EnumerateArray().Where(item => item.TryGetProperty("text", out _))
                .Select(item => item.GetProperty("text").GetString()));
        }

        return content.GetRawText();
    }
}

public sealed class HashEmbeddingClient(AiOptions options) : IEmbeddingClient
{
    public string ProviderName => "Hashing";
    public int Dimensions => options.EmbeddingDimensions;
    public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(VectorMath.HashEmbed(text, Dimensions));
    }
}

public sealed class ExtractiveChatClient : IChatClient
{
    public string ProviderName => "Extractive";

    public Task<ChatCompletion> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var content = request.JsonObjectResponse
            ? JsonSerializer.Serialize(new { answer = "I don't know based on the available information.", citations = Array.Empty<string>() })
            : "I don't know based on the available information. Configure an LLM provider to enable generated responses.";
        return Task.FromResult(new ChatCompletion(content, "extractive", "stop", 0, 0, []));
    }
}
