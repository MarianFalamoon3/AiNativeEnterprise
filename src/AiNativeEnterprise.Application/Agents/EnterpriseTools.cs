using System.Text.Json;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Guardrails;
using AiNativeEnterprise.Application.Rag;
using AiNativeEnterprise.Domain;

namespace AiNativeEnterprise.Application.Agents;

public sealed class SearchKnowledgeTool(
    IEmbeddingClient embeddings,
    IVectorIndex vectors,
    RetrievalGuard retrievalGuard,
    PiiRedactor pii,
    GuardrailPipeline guardrails) : IAgentTool
{
    public string Name => "search_knowledge";
    public string Description => "Search enterprise runbooks and policies by meaning.";
    public string JsonSchema => """
        {"type":"object","properties":{"query":{"type":"string"},"topK":{"type":"integer"}},"required":["query"],"additionalProperties":false}
        """;
    public IReadOnlySet<string> AllowedRoles { get; } = new HashSet<string>([AppRoles.Admin, AppRoles.Analyst, AppRoles.User]);

    public async Task<string> ExecuteAsync(string argumentsJson, UserContext user, CancellationToken cancellationToken)
    {
        var query = pii.Redact(ReadString(argumentsJson, "query")).Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            return "{\"error\":\"query is required\"}";
        }

        var topK = Math.Clamp(ReadInt(argumentsJson, "topK") ?? 3, 1, 8);
        var vector = await embeddings.EmbedAsync(query, cancellationToken);
        var matches = retrievalGuard.Filter(await vectors.SearchAsync(vector, topK, user, cancellationToken));
        var payload = matches.Select(match => new
        {
            title = match.Title,
            documentId = match.DocumentId,
            score = Math.Round(match.Score, 4),
            excerpt = pii.Redact(match.Content.Length <= 500 ? match.Content : match.Content[..500]).Text
        });
        return ToolOutputSanitizer.Sanitize(JsonSerializer.Serialize(new { results = payload }), pii, guardrails);
    }

    internal static string? ReadString(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty(name, out var value) ? value.ToString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static int? ReadInt(string json, string name)
    {
        var text = ReadString(json, name);
        return int.TryParse(text, out var value) ? value : null;
    }
}

public sealed class GetTicketTool(ITicketStore tickets, PiiRedactor pii, GuardrailPipeline guardrails) : IAgentTool
{
    public string Name => "get_ticket";
    public string Description => "Read one support ticket by its number, for example INC-1001.";
    public string JsonSchema => """
        {"type":"object","properties":{"number":{"type":"string"}},"required":["number"],"additionalProperties":false}
        """;
    public IReadOnlySet<string> AllowedRoles { get; } = new HashSet<string>([AppRoles.Admin, AppRoles.Analyst]);

    public async Task<string> ExecuteAsync(string argumentsJson, UserContext user, CancellationToken cancellationToken)
    {
        var number = SearchKnowledgeTool.ReadString(argumentsJson, "number")?.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(number))
        {
            return "{\"error\":\"number is required\"}";
        }

        var ticket = await tickets.GetByNumberAsync(number, cancellationToken);
        return ticket is null
            ? "{\"error\":\"not_found\"}"
            : ToolOutputSanitizer.Sanitize(JsonSerializer.Serialize(new { ticket.Number, ticket.Status, ticket.CustomerName, ticket.Summary }), pii, guardrails);
    }
}

public sealed class ListOpenTicketsTool(ITicketStore tickets, PiiRedactor pii, GuardrailPipeline guardrails) : IAgentTool
{
    public string Name => "list_open_tickets";
    public string Description => "List open support tickets.";
    public string JsonSchema => """
        {"type":"object","properties":{"limit":{"type":"integer"}},"additionalProperties":false}
        """;
    public IReadOnlySet<string> AllowedRoles { get; } = new HashSet<string>([AppRoles.Admin, AppRoles.Analyst]);

    public async Task<string> ExecuteAsync(string argumentsJson, UserContext user, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(SearchKnowledgeTool.ReadInt(argumentsJson, "limit") ?? 10, 1, 25);
        var open = await tickets.ListOpenAsync(limit, cancellationToken);
        var result = JsonSerializer.Serialize(new
        {
            tickets = open.Select(ticket => new { ticket.Number, ticket.Status, ticket.CustomerName, ticket.Summary })
        });
        return ToolOutputSanitizer.Sanitize(result, pii, guardrails);
    }
}

internal static class ToolOutputSanitizer
{
    public static string Sanitize(string content, PiiRedactor pii, GuardrailPipeline guardrails)
    {
        var redacted = pii.Redact(content).Text;
        return guardrails.InspectOutput(redacted).Text;
    }
}
