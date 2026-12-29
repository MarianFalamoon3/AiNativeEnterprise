using System.Collections.Concurrent;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Rag;
using AiNativeEnterprise.Domain;

namespace AiNativeEnterprise.Infrastructure.Persistence;

public sealed class InMemoryVectorIndex : IVectorIndex
{
    private readonly ConcurrentDictionary<Guid, VectorPoint> _points = new();

    public Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task UpsertAsync(IReadOnlyList<VectorPoint> points, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var point in points)
        {
            if (point.Vector.Length == 0 || point.Vector.Any(value => !float.IsFinite(value)))
            {
                throw new ArgumentException("Vector points must contain a finite, non-empty embedding.", nameof(points));
            }

            _points[point.ChunkId] = point;
        }

        return Task.CompletedTask;
    }

    public Task DeleteDocumentAsync(Guid documentId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var point in _points.Values.Where(point => point.DocumentId == documentId))
        {
            _points.TryRemove(point.ChunkId, out _);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VectorMatch>> SearchAsync(float[] query, int topK, UserContext user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(user);
        if (query.Length == 0 || query.Any(value => !float.IsFinite(value)))
        {
            throw new ArgumentException("Search embedding must be finite and non-empty.", nameof(query));
        }

        var canReadAll = user.IsInRole(AppRoles.Admin) || user.IsInRole(AppRoles.Analyst);
        var matches = _points.Values
            .Where(point => canReadAll || string.Equals(point.OwnerId, user.UserId, StringComparison.Ordinal))
            .Where(point => point.Vector.Length == query.Length)
            .Select(point => new VectorMatch(point.ChunkId, point.DocumentId, point.OwnerId, point.Title, point.Content,
                VectorMath.Cosine(query, point.Vector)))
            .OrderByDescending(match => match.Score)
            .ThenBy(match => match.ChunkId)
            .Take(Math.Clamp(topK, 1, 100))
            .ToList();
        return Task.FromResult<IReadOnlyList<VectorMatch>>(matches);
    }
}
