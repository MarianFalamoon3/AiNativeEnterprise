using AiNativeEnterprise.Domain;

namespace AiNativeEnterprise.Application.Abstractions;

public sealed record UserContext(string UserId, string UserName, IReadOnlyList<string> Roles)
{
    public bool IsInRole(string role) => Roles.Contains(role, StringComparer.OrdinalIgnoreCase);
}

public sealed record ChatMessage(
    string Role,
    string Content,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyList<ToolCall>? ToolCalls = null);

public sealed record ToolDefinition(string Name, string Description, string JsonSchema);

public sealed record ToolCall(string Id, string Name, string ArgumentsJson);

public sealed record ChatCompletionRequest(
    string Model,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<ToolDefinition>? Tools,
    double Temperature,
    bool JsonObjectResponse);

public sealed record ChatCompletion(
    string Content,
    string Model,
    string FinishReason,
    int PromptTokens,
    int CompletionTokens,
    IReadOnlyList<ToolCall> ToolCalls);

public interface IChatClient
{
    string ProviderName { get; }
    Task<ChatCompletion> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken);
}

public interface IEmbeddingClient
{
    string ProviderName { get; }
    int Dimensions { get; }
    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken);
}

public sealed record VectorPoint(Guid ChunkId, Guid DocumentId, string OwnerId, string Title, string Content, float[] Vector);

public sealed record VectorMatch(Guid ChunkId, Guid DocumentId, string OwnerId, string Title, string Content, double Score);

public interface IVectorIndex
{
    Task EnsureReadyAsync(CancellationToken cancellationToken);
    Task UpsertAsync(IReadOnlyList<VectorPoint> points, CancellationToken cancellationToken);
    Task DeleteDocumentAsync(Guid documentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<VectorMatch>> SearchAsync(float[] query, int topK, UserContext user, CancellationToken cancellationToken);
}

public sealed record CachedTurn(string Role, string Content);

public interface IConversationCache
{
    Task<IReadOnlyList<CachedTurn>?> GetAsync(Guid conversationId, CancellationToken cancellationToken);
    Task SetAsync(Guid conversationId, IReadOnlyList<CachedTurn> turns, CancellationToken cancellationToken);
}

public interface IConversationStore
{
    Task<Conversation> CreateAsync(string userId, string title, CancellationToken cancellationToken);
    Task<Conversation?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<Conversation>> ListForUserAsync(string userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ConversationMessage>> GetRecentMessagesAsync(Guid conversationId, int take, CancellationToken cancellationToken);
    Task AddMessageAsync(ConversationMessage message, CancellationToken cancellationToken);
}

public sealed record DocumentSummary(Guid Id, string Title, string Source, string OwnerId, int ChunkCount, DateTimeOffset CreatedAt);

public sealed record StoredChunk(Guid ChunkId, Guid DocumentId, string OwnerId, string Title, string Content, float[]? Embedding);

public interface IKnowledgeStore
{
    Task AddAsync(KnowledgeDocument document, CancellationToken cancellationToken);
    Task<KnowledgeDocument?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<DocumentSummary>> ListAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<StoredChunk>> GetChunksAsync(CancellationToken cancellationToken);
    Task UpdateEmbeddingAsync(Guid chunkId, float[] embedding, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

public interface IPromptStore
{
    Task<PromptTemplate> GetActiveAsync(string name, CancellationToken cancellationToken);
    Task<IReadOnlyList<PromptTemplate>> ListActiveAsync(CancellationToken cancellationToken);
    Task<PromptTemplate> SaveNewVersionAsync(string name, string body, string updatedBy, CancellationToken cancellationToken);
}

public sealed record UsageSummary(int Requests, int PromptTokens, int CompletionTokens, decimal EstimatedCostUsd, double AverageLatencyMs);

public interface IUsageStore
{
    Task AddAsync(AiUsageRecord record, CancellationToken cancellationToken);
    Task<IReadOnlyList<AiUsageRecord>> ListAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken);
    Task<UsageSummary> SummarizeAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken);
}

public interface ITicketStore
{
    Task<SupportTicket?> GetByNumberAsync(string number, CancellationToken cancellationToken);
    Task<IReadOnlyList<SupportTicket>> ListOpenAsync(int limit, CancellationToken cancellationToken);
}

public interface IEvaluationStore
{
    Task<IReadOnlyList<EvaluationCase>> GetActiveCasesAsync(CancellationToken cancellationToken);
    Task AddResultsAsync(IReadOnlyList<EvaluationResult> results, CancellationToken cancellationToken);
    Task<IReadOnlyList<EvaluationResult>> GetLatestRunAsync(CancellationToken cancellationToken);
}

public sealed class LlmProviderException : Exception
{
    public LlmProviderException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

public sealed class DependencyUnavailableException : Exception
{
    public DependencyUnavailableException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

public sealed class AccessDeniedException : Exception
{
    public AccessDeniedException(string message) : base(message)
    {
    }
}
