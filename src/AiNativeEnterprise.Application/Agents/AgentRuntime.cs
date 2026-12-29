using System.Diagnostics;
using System.Text.Json;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Chat;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Application.Guardrails;
using AiNativeEnterprise.Application.Observability;
using AiNativeEnterprise.Domain;
using Microsoft.Extensions.Logging;

namespace AiNativeEnterprise.Application.Agents;

public sealed record AgentRequest(string Message, Guid? ConversationId);

public sealed record ToolTrace(string Name, bool Allowed, string Arguments);

public sealed record AgentResponse(
    Guid ConversationId,
    string Answer,
    IReadOnlyList<string> Citations,
    IReadOnlyList<ToolTrace> Tools,
    UsageDto Usage,
    IReadOnlyList<string> Findings);

public sealed class StructuredAnswer
{
    public string Answer { get; set; } = "";
    public List<string> Citations { get; set; } = [];
}

public static class StructuredAnswerParser
{
    public static bool TryParse(string? content, out StructuredAnswer answer)
    {
        answer = new StructuredAnswer();
        var json = (content ?? "").Trim();
        if (json.StartsWith("```", StringComparison.Ordinal))
        {
            var start = json.IndexOf('\n');
            var end = json.LastIndexOf("```", StringComparison.Ordinal);
            if (start >= 0 && end > start)
            {
                json = json[(start + 1)..end].Trim();
            }
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("answer", out var answerProperty) ||
                answerProperty.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            answer.Answer = answerProperty.GetString() ?? "";
            if (document.RootElement.TryGetProperty("citations", out var citations) && citations.ValueKind == JsonValueKind.Array)
            {
                answer.Citations = citations.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString() ?? "")
                    .Where(item => item.Length > 0)
                    .ToList();
            }

            return answer.Answer.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public interface IAgentTool
{
    string Name { get; }
    string Description { get; }
    string JsonSchema { get; }
    IReadOnlySet<string> AllowedRoles { get; }
    Task<string> ExecuteAsync(string argumentsJson, UserContext user, CancellationToken cancellationToken);
}

public interface IAgentRunner
{
    Task<AgentResponse> RunAsync(AgentRequest request, UserContext user, CancellationToken cancellationToken);
}

public sealed class AgentRuntime(
    IChatClient chat,
    IEnumerable<IAgentTool> tools,
    IConversationStore conversations,
    IPromptStore prompts,
    ContextBuilder contextBuilder,
    GuardrailPipeline guardrails,
    PiiRedactor pii,
    IUsageStore usage,
    AiOptions options,
    ILogger<AgentRuntime> logger) : IAgentRunner
{
    private readonly IReadOnlyList<IAgentTool> _tools = tools.ToList();

    public async Task<AgentResponse> RunAsync(AgentRequest request, UserContext user, CancellationToken cancellationToken)
    {
        using var activity = AiTelemetry.Source.StartActivity("agent.run");
        var input = guardrails.InspectInput(request.Message);
        if (!input.Allowed)
        {
            throw new GuardrailRejectedException(input.Findings);
        }

        var redacted = pii.Redact(input.Text);
        Conversation conversation;
        if (request.ConversationId is Guid existing)
        {
            conversation = await conversations.GetAsync(existing, cancellationToken)
                ?? throw new KeyNotFoundException("Conversation was not found.");
            if (!string.Equals(conversation.UserId, user.UserId, StringComparison.Ordinal) && !user.IsInRole(AppRoles.Admin))
            {
                throw new AccessDeniedException("You can only continue your own conversations.");
            }
        }
        else
        {
            var title = redacted.Text.Length <= 80 ? redacted.Text : redacted.Text[..80];
            conversation = await conversations.CreateAsync(user.UserId, title, cancellationToken);
        }

        var history = (await conversations.GetRecentMessagesAsync(conversation.Id, 8, cancellationToken))
            .Where(message => message.Role is "user" or "assistant")
            .Select(message => new CachedTurn(message.Role, message.Content))
            .ToList();
        var prompt = await prompts.GetActiveAsync("agent.system", cancellationToken);
        var messages = contextBuilder.Build(prompt.Body, new Dictionary<string, string>
        {
            ["role"] = string.Join(',', user.Roles),
            ["utc"] = DateTimeOffset.UtcNow.ToString("O")
        }, history, redacted.Text, options.ContextCharacterBudget).ToList();
        var definitions = _tools.Where(tool => tool.AllowedRoles.Any(user.IsInRole))
            .Select(tool => new ToolDefinition(tool.Name, tool.Description, tool.JsonSchema)).ToList();
        var traces = new List<ToolTrace>();
        var promptTokens = 0;
        var completionTokens = 0;
        var latency = 0L;
        var model = options.Model;
        ChatCompletion? final = null;

        for (var iteration = 0; iteration < Math.Max(1, options.MaxAgentIterations); iteration++)
        {
            var completion = await CompleteAsync(user, messages, definitions.Count == 0 ? null : definitions, cancellationToken);
            promptTokens += completion.Completion.PromptTokens;
            completionTokens += completion.Completion.CompletionTokens;
            latency += completion.LatencyMs;
            model = completion.Completion.Model;
            if (completion.Completion.ToolCalls.Count == 0)
            {
                final = completion.Completion;
                break;
            }

            messages.Add(new ChatMessage("assistant", completion.Completion.Content, ToolCalls: completion.Completion.ToolCalls));
            foreach (var call in completion.Completion.ToolCalls)
            {
                var tool = _tools.FirstOrDefault(candidate => string.Equals(candidate.Name, call.Name, StringComparison.OrdinalIgnoreCase));
                var allowed = tool is not null && tool.AllowedRoles.Any(user.IsInRole);
                traces.Add(new ToolTrace(call.Name, allowed, call.ArgumentsJson));
                var result = tool is null
                    ? "{\"error\":\"unknown_tool\"}"
                    : allowed
                        ? await tool.ExecuteAsync(call.ArgumentsJson, user, cancellationToken)
                        : "{\"error\":\"forbidden\"}";
                messages.Add(new ChatMessage("tool", result, call.Id, call.Name));
            }
        }

        if (final is null)
        {
            messages.Add(new ChatMessage("system", "Stop calling tools. Respond now with the JSON answer."));
            var completion = await CompleteAsync(user, messages, null, cancellationToken);
            promptTokens += completion.Completion.PromptTokens;
            completionTokens += completion.Completion.CompletionTokens;
            latency += completion.LatencyMs;
            model = completion.Completion.Model;
            final = completion.Completion;
        }

        var findings = new List<string>(redacted.Findings);
        var answerText = final.Content;
        IReadOnlyList<string> citations = [];
        if (StructuredAnswerParser.TryParse(final.Content, out var structured))
        {
            answerText = structured.Answer;
            citations = structured.Citations;
        }
        else
        {
            findings.Add("unstructured-output");
        }

        var output = guardrails.InspectOutput(answerText);
        if (!output.Allowed)
        {
            answerText = output.Text;
            findings.AddRange(output.Findings);
        }

        await conversations.AddMessageAsync(Message(conversation.Id, "user", redacted.Text), cancellationToken);
        await conversations.AddMessageAsync(Message(conversation.Id, "assistant", answerText), cancellationToken);
        var cost = TokenCostEstimator.EstimateUsd(model, promptTokens, completionTokens);
        logger.LogInformation("Agent completed {ToolCount} tool calls", traces.Count);
        return new AgentResponse(
            conversation.Id,
            answerText,
            citations,
            traces,
            new UsageDto(chat.ProviderName, model, promptTokens, completionTokens, cost, latency),
            findings);
    }

    private async Task<(ChatCompletion Completion, long LatencyMs)> CompleteAsync(
        UserContext user,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        ChatCompletion completion;
        try
        {
            completion = await chat.CompleteAsync(
                new ChatCompletionRequest(options.Model, messages, tools, options.Temperature, tools is null),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var failedLatency = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            logger.LogWarning(exception, "Agent model request failed");
            await usage.AddAsync(new AiUsageRecord
            {
                Id = Guid.NewGuid(), UserId = user.UserId, Operation = "agent", Provider = chat.ProviderName,
                Model = options.Model, LatencyMs = failedLatency, Success = false,
                TraceId = Activity.Current?.Id, CreatedAt = DateTimeOffset.UtcNow
            }, cancellationToken);
            AiTelemetry.Record("agent", options.Model, 0, 0, 0, failedLatency, false);
            throw;
        }

        var latency = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var cost = TokenCostEstimator.EstimateUsd(completion.Model, completion.PromptTokens, completion.CompletionTokens);
        await usage.AddAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            UserId = user.UserId,
            Operation = "agent",
            Provider = chat.ProviderName,
            Model = completion.Model,
            PromptTokens = completion.PromptTokens,
            CompletionTokens = completion.CompletionTokens,
            EstimatedCostUsd = cost,
            LatencyMs = latency,
            Success = true,
            TraceId = Activity.Current?.Id,
            CreatedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        AiTelemetry.Record("agent", completion.Model, completion.PromptTokens, completion.CompletionTokens, cost, latency, true);
        return (completion, latency);
    }

    private static ConversationMessage Message(Guid conversationId, string role, string content) => new()
    {
        Id = Guid.NewGuid(),
        ConversationId = conversationId,
        Role = role,
        Content = content,
        CreatedAt = DateTimeOffset.UtcNow
    };
}
