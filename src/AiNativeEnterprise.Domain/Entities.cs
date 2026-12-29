namespace AiNativeEnterprise.Domain;

public sealed class KnowledgeDocument
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public string Content { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public List<DocumentChunk> Chunks { get; set; } = [];
}

public sealed class DocumentChunk
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public KnowledgeDocument? Document { get; set; }
    public int Ordinal { get; set; }
    public string Content { get; set; } = "";
    public string? EmbeddingJson { get; set; }
}

public sealed class Conversation
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public List<ConversationMessage> Messages { get; set; } = [];
}

public sealed class ConversationMessage
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public Conversation? Conversation { get; set; }
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PromptTemplate
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public int Version { get; set; }
    public string Body { get; set; } = "";
    public bool IsActive { get; set; }
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AiUsageRecord
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public decimal EstimatedCostUsd { get; set; }
    public long LatencyMs { get; set; }
    public bool Success { get; set; }
    public string? TraceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class EvaluationCase
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Question { get; set; } = "";
    public string ExpectedFragments { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public sealed class EvaluationResult
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public Guid CaseId { get; set; }
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public double Score { get; set; }
    public bool Passed { get; set; }
    public bool Cited { get; set; }
    public long LatencyMs { get; set; }
    public string Details { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class SupportTicket
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string Status { get; set; } = "";
    public string Summary { get; set; } = "";
    public DateTimeOffset OpenedAt { get; set; }
}
