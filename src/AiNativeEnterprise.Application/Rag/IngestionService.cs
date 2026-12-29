using System.Text.Json;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Domain;

namespace AiNativeEnterprise.Application.Rag;

public sealed record IngestDocumentRequest(string Title, string Source, string Content);

public sealed class IngestionService(IKnowledgeStore knowledge, IEmbeddingClient embeddings, IVectorIndex vectors)
{
    public async Task<DocumentSummary> IngestAsync(IngestDocumentRequest request, UserContext user, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Content))
        {
            throw new ArgumentException("Title and content are required.");
        }

        var document = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            Title = request.Title.Trim(),
            Source = string.IsNullOrWhiteSpace(request.Source) ? "upload" : request.Source.Trim(),
            Content = request.Content.Trim(),
            OwnerId = user.UserId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var chunks = TextChunker.Chunk(document.Content);
        var points = new List<VectorPoint>();
        for (var index = 0; index < chunks.Count; index++)
        {
            var embedding = await embeddings.EmbedAsync(chunks[index], cancellationToken);
            var chunk = new DocumentChunk
            {
                Id = Guid.NewGuid(),
                DocumentId = document.Id,
                Ordinal = index,
                Content = chunks[index],
                EmbeddingJson = JsonSerializer.Serialize(embedding)
            };
            document.Chunks.Add(chunk);
            points.Add(new VectorPoint(chunk.Id, document.Id, document.OwnerId, document.Title, chunk.Content, embedding));
        }

        await knowledge.AddAsync(document, cancellationToken);
        await vectors.UpsertAsync(points, cancellationToken);
        return new DocumentSummary(document.Id, document.Title, document.Source, document.OwnerId, document.Chunks.Count, document.CreatedAt);
    }

    public Task<IReadOnlyList<DocumentSummary>> ListAsync(CancellationToken cancellationToken) => knowledge.ListAsync(cancellationToken);

    public async Task<KnowledgeDocument> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await knowledge.GetAsync(id, cancellationToken) ?? throw new KeyNotFoundException("Document was not found.");

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await vectors.DeleteDocumentAsync(id, cancellationToken);
        if (!await knowledge.DeleteAsync(id, cancellationToken))
        {
            throw new KeyNotFoundException("Document was not found.");
        }
    }

    public async Task<int> ReindexAsync(bool reembed, CancellationToken cancellationToken)
    {
        await vectors.EnsureReadyAsync(cancellationToken);
        var stored = await knowledge.GetChunksAsync(cancellationToken);
        var points = new List<VectorPoint>(stored.Count);
        foreach (var chunk in stored)
        {
            var embedding = !reembed && chunk.Embedding is { Length: > 0 }
                ? chunk.Embedding
                : await embeddings.EmbedAsync(chunk.Content, cancellationToken);
            if (reembed || chunk.Embedding is null)
            {
                await knowledge.UpdateEmbeddingAsync(chunk.ChunkId, embedding, cancellationToken);
            }

            points.Add(new VectorPoint(chunk.ChunkId, chunk.DocumentId, chunk.OwnerId, chunk.Title, chunk.Content, embedding));
        }

        await vectors.UpsertAsync(points, cancellationToken);
        return points.Count;
    }
}
