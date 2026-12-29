using System.Diagnostics;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Application.Guardrails;
using AiNativeEnterprise.Application.Observability;
using AiNativeEnterprise.Application.Prompts;
using AiNativeEnterprise.Application.Rag;
using AiNativeEnterprise.Domain;
using Microsoft.Extensions.Logging;

namespace AiNativeEnterprise.Application.Chat;

public sealed record ChatRequest(string Message, Guid? ConversationId);

public sealed record CitationDto(Guid DocumentId, Guid ChunkId, string Title, double Score, string Excerpt);

public sealed record UsageDto(string Provider, string Model, int PromptTokens, int CompletionTokens, decimal EstimatedCostUsd, long LatencyMs);

public sealed record ChatResponse(
    Guid ConversationId,
    string Answer,
    IReadOnlyList<CitationDto> Citations,
    UsageDto Usage,
    IReadOnlyList<string> Findings);

public sealed class ContextBuilder
{
    public IReadOnlyList<ChatMessage> Build(
        string systemTemplate,
        IReadOnlyDictionary<string, string> variables,
        IReadOnlyList<CachedTurn> history,
        string userMessage,
        int maxCharacters)
    {
        if (maxCharacters < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        }

        var system = PromptRenderer.Render(systemTemplate, variables);
        var used = system.Length + userMessage.Length;
        if (used > maxCharacters && variables.TryGetValue("context", out var context))
        {
            var adjustedVariables = variables.ToDictionary(pair => pair.Key, pair => pair.Value);
            var remainingContext = context.Length;
            while (used > maxCharacters && remainingContext > 0)
            {
                remainingContext -= Math.Min(remainingContext, used - maxCharacters);
                adjustedVariables["context"] = context[..remainingContext];
                system = PromptRenderer.Render(systemTemplate, adjustedVariables);
                used = system.Length + userMessage.Length;
            }
        }

        if (used > maxCharacters)
        {
            throw new ArgumentException("The system prompt and current message exceed the configured context budget.");
        }

        var messages = new List<ChatMessage> { new("system", system) };
        var kept = new List<ChatMessage>();
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var turn = history[i];
            if (turn.Role is not ("user" or "assistant"))
            {
                continue;
            }

            if (used + turn.Content.Length > maxCharacters)
            {
                break;
            }

            kept.Add(new ChatMessage(turn.Role, turn.Content));
            used += turn.Content.Length;
        }

        kept.Reverse();
        messages.AddRange(kept);
        messages.Add(new ChatMessage("user", userMessage));
        return messages;
    }
}

public sealed class ChatService(
    IChatClient chat,
    IEmbeddingClient embeddings,
    IVectorIndex vectors,
    IConversationStore conversations,
    IPromptStore prompts,
    IConversationCache cache,
    GuardrailPipeline guardrails,
    PiiRedactor pii,
    RetrievalGuard retrievalGuard,
    ContextBuilder contextBuilder,
    IUsageStore usage,
    AiOptions options,
    ILogger<ChatService> logger)
{
    public async Task<ChatResponse> AskAsync(ChatRequest request, UserContext user, CancellationToken cancellationToken)
    {
        using var activity = AiTelemetry.Source.StartActivity("chat.ask");
        var input = guardrails.InspectInput(request.Message);
        if (!input.Allowed)
        {
            throw new GuardrailRejectedException(input.Findings);
        }

        var redacted = pii.Redact(input.Text);
        var conversation = await GetOrCreateConversationAsync(request.ConversationId, user, redacted.Text, cancellationToken);
        var history = await LoadHistoryAsync(conversation.Id, cancellationToken);
        var prompt = await prompts.GetActiveAsync("rag.system", cancellationToken);
        var queryVector = await embeddings.EmbedAsync(redacted.Text, cancellationToken);
        var matches = retrievalGuard.Filter(await vectors.SearchAsync(queryVector, Math.Clamp(options.RagTopK, 1, 10), user, cancellationToken));
        var safeMatches = matches
            .Select(match => match with { Content = pii.Redact(match.Content).Text })
            .ToList();
        var context = string.Join("\n\n", safeMatches.Select(match => $"[{match.Title}#{match.ChunkId}] {match.Content}"));
        if (context.Length > 6000)
        {
            context = context[..6000];
        }

        var messages = contextBuilder.Build(
            prompt.Body,
            new Dictionary<string, string>
            {
                ["role"] = string.Join(',', user.Roles),
                ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
                ["context"] = context
            },
            history,
            redacted.Text,
            options.ContextCharacterBudget);

        var started = Stopwatch.GetTimestamp();
        ChatCompletion completion;
        try
        {
            completion = await chat.CompleteAsync(
                new ChatCompletionRequest(options.Model, messages, null, options.Temperature, false),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await RecordUsageAsync(user, "chat", chat.ProviderName, options.Model, 0, 0, Elapsed(started), false, cancellationToken);
            throw;
        }

        var latency = Elapsed(started);
        var output = guardrails.InspectOutput(completion.Content);
        var answer = output.Text;
        var findings = redacted.Findings.Concat(output.Findings).Distinct().ToList();
        await conversations.AddMessageAsync(NewMessage(conversation.Id, "user", redacted.Text), cancellationToken);
        await conversations.AddMessageAsync(NewMessage(conversation.Id, "assistant", answer), cancellationToken);
        var turns = history.Append(new CachedTurn("user", redacted.Text)).Append(new CachedTurn("assistant", answer)).TakeLast(8).ToList();
        await cache.SetAsync(conversation.Id, turns, cancellationToken);
        var cost = TokenCostEstimator.EstimateUsd(completion.Model, completion.PromptTokens, completion.CompletionTokens);
        await RecordUsageAsync(user, "chat", chat.ProviderName, completion.Model, completion.PromptTokens, completion.CompletionTokens, latency, output.Allowed, cancellationToken);
        logger.LogInformation("Chat completed in {LatencyMs} ms using {Provider}", latency, chat.ProviderName);
        return new ChatResponse(
            conversation.Id,
            answer,
            safeMatches.Select(match => new CitationDto(match.DocumentId, match.ChunkId, match.Title, match.Score, Excerpt(match.Content))).ToList(),
            new UsageDto(chat.ProviderName, completion.Model, completion.PromptTokens, completion.CompletionTokens, cost, latency),
            findings);
    }

    public async Task<Conversation> GetOwnedConversationAsync(Guid id, UserContext user, CancellationToken cancellationToken)
    {
        var conversation = await conversations.GetAsync(id, cancellationToken) ?? throw new KeyNotFoundException("Conversation was not found.");
        if (!string.Equals(conversation.UserId, user.UserId, StringComparison.Ordinal) && !user.IsInRole(AppRoles.Admin))
        {
            throw new AccessDeniedException("You can only read your own conversations.");
        }

        return conversation;
    }

    public Task<IReadOnlyList<Conversation>> ListAsync(UserContext user, CancellationToken cancellationToken) =>
        conversations.ListForUserAsync(user.UserId, cancellationToken);

    public async Task<IReadOnlyList<ConversationMessage>> MessagesAsync(Guid id, UserContext user, CancellationToken cancellationToken)
    {
        await GetOwnedConversationAsync(id, user, cancellationToken);
        return await conversations.GetRecentMessagesAsync(id, 100, cancellationToken);
    }

    private async Task<IReadOnlyList<CachedTurn>> LoadHistoryAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var cached = await cache.GetAsync(conversationId, cancellationToken);
        if (cached is not null)
        {
            return cached;
        }

        var stored = await conversations.GetRecentMessagesAsync(conversationId, 8, cancellationToken);
        return stored
            .Where(message => message.Role is "user" or "assistant")
            .Select(message => new CachedTurn(message.Role, message.Content))
            .ToList();
    }

    private async Task<Conversation> GetOrCreateConversationAsync(Guid? id, UserContext user, string message, CancellationToken cancellationToken)
    {
        if (id is Guid existing)
        {
            return await GetOwnedConversationAsync(existing, user, cancellationToken);
        }

        var title = message.Length <= 80 ? message : message[..80];
        return await conversations.CreateAsync(user.UserId, title, cancellationToken);
    }

    private async Task RecordUsageAsync(UserContext user, string operation, string provider, string model, int promptTokens, int completionTokens, long latencyMs, bool success, CancellationToken cancellationToken)
    {
        var cost = TokenCostEstimator.EstimateUsd(model, promptTokens, completionTokens);
        AiTelemetry.Record(operation, model, promptTokens, completionTokens, cost, latencyMs, success);
        await usage.AddAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            UserId = user.UserId,
            Operation = operation,
            Provider = provider,
            Model = model,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            EstimatedCostUsd = cost,
            LatencyMs = latencyMs,
            Success = success,
            TraceId = Activity.Current?.Id,
            CreatedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
    }

    private static ConversationMessage NewMessage(Guid conversationId, string role, string content) => new()
    {
        Id = Guid.NewGuid(),
        ConversationId = conversationId,
        Role = role,
        Content = content,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static string Excerpt(string content) => content.Length <= 240 ? content : content[..240];

    private static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
