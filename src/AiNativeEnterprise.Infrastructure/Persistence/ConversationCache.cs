using System.Collections.Concurrent;
using System.Text.Json;
using AiNativeEnterprise.Application.Abstractions;
using Microsoft.Extensions.Caching.Distributed;

namespace AiNativeEnterprise.Infrastructure.Persistence;

public sealed class InMemoryConversationCache : IConversationCache
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<CachedTurn>> _turns = new();
    public Task<IReadOnlyList<CachedTurn>?> GetAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _turns.TryGetValue(conversationId, out var result);
        return Task.FromResult(result);
    }

    public Task SetAsync(Guid conversationId, IReadOnlyList<CachedTurn> turns, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _turns[conversationId] = turns.ToArray();
        return Task.CompletedTask;
    }
}

public sealed class DistributedConversationCache(IDistributedCache cache) : IConversationCache
{
    private static readonly DistributedCacheEntryOptions EntryOptions = new()
    {
        SlidingExpiration = TimeSpan.FromHours(12)
    };

    public async Task<IReadOnlyList<CachedTurn>?> GetAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var json = await cache.GetStringAsync(Key(conversationId), cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize<List<CachedTurn>>(json);
    }

    public Task SetAsync(Guid conversationId, IReadOnlyList<CachedTurn> turns, CancellationToken cancellationToken) =>
        cache.SetStringAsync(Key(conversationId), JsonSerializer.Serialize(turns), EntryOptions, cancellationToken);

    private static string Key(Guid conversationId) => $"conversation:{conversationId:N}";
}
