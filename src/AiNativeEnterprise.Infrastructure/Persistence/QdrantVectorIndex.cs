using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Domain;

namespace AiNativeEnterprise.Infrastructure.Persistence;

public sealed class QdrantOptions
{
    public string Endpoint { get; set; } = "http://localhost:6333";
    public string ApiKey { get; set; } = "";
    public string Collection { get; set; } = "enterprise-knowledge";
}

public sealed class QdrantVectorIndex(HttpClient http, QdrantOptions options, AiOptions aiOptions) : IVectorIndex
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private string CollectionPath => $"collections/{Uri.EscapeDataString(options.Collection)}";

    public async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, CollectionPath, null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK) return;
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            throw new DependencyUnavailableException($"Qdrant collection check returned HTTP {(int)response.StatusCode}.");
        }

        using var create = await SendAsync(HttpMethod.Put, CollectionPath, new
        {
            vectors = new { size = aiOptions.EmbeddingDimensions, distance = "Cosine" }
        }, cancellationToken);
        if (!create.IsSuccessStatusCode && create.StatusCode != HttpStatusCode.Conflict)
        {
            throw new DependencyUnavailableException($"Qdrant collection creation returned HTTP {(int)create.StatusCode}.");
        }
    }

    public async Task UpsertAsync(IReadOnlyList<VectorPoint> points, CancellationToken cancellationToken)
    {
        if (points.Count == 0) return;
        if (points.Any(point => point.Vector.Length != aiOptions.EmbeddingDimensions || point.Vector.Any(value => !float.IsFinite(value))))
        {
            throw new ArgumentException("Every Qdrant vector must be finite and match the configured embedding dimensions.", nameof(points));
        }

        var body = new
        {
            points = points.Select(point => new
            {
                id = point.ChunkId,
                vector = point.Vector,
                payload = new
                {
                    documentId = point.DocumentId,
                    ownerId = point.OwnerId,
                    title = point.Title,
                    content = point.Content
                }
            })
        };
        using var response = await SendAsync(HttpMethod.Put, $"{CollectionPath}/points?wait=true", body, cancellationToken);
        await EnsureSuccessAsync(response, "upsert points");
    }

    public async Task DeleteDocumentAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var body = new
        {
            filter = new
            {
                must = new[]
                {
                    new { key = "documentId", match = new { value = documentId } }
                }
            }
        };
        using var response = await SendAsync(HttpMethod.Post, $"{CollectionPath}/points/delete?wait=true", body, cancellationToken);
        await EnsureSuccessAsync(response, "delete document points");
    }

    public async Task<IReadOnlyList<VectorMatch>> SearchAsync(float[] query, int topK, UserContext user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (query.Length != aiOptions.EmbeddingDimensions || query.Any(value => !float.IsFinite(value)))
        {
            throw new ArgumentException("Search vector must be finite and match the configured embedding dimensions.", nameof(query));
        }

        var canReadAll = user.IsInRole(AppRoles.Admin) || user.IsInRole(AppRoles.Analyst);
        var body = new
        {
            vector = query,
            limit = Math.Clamp(topK, 1, 100),
            with_payload = true,
            filter = canReadAll ? null : new
            {
                must = new[]
                {
                    new { key = "ownerId", match = new { value = user.UserId } }
                }
            }
        };

        using var response = await SendAsync(HttpMethod.Post, $"{CollectionPath}/points/search", body, cancellationToken);
        await EnsureSuccessAsync(response, "search points");
        try
        {
            using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var results = payload.RootElement.GetProperty("result");
            return results.EnumerateArray().Select(point =>
            {
                var metadata = point.GetProperty("payload");
                return new VectorMatch(
                    Guid.Parse(point.GetProperty("id").GetString() ?? ""),
                    Guid.Parse(metadata.GetProperty("documentId").GetString() ?? ""),
                    metadata.GetProperty("ownerId").GetString() ?? "",
                    metadata.GetProperty("title").GetString() ?? "",
                    metadata.GetProperty("content").GetString() ?? "",
                    point.GetProperty("score").GetDouble());
            }).ToList();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new DependencyUnavailableException("Qdrant returned an invalid search response.", exception);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body, options: JsonOptions);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new DependencyUnavailableException("Qdrant could not be reached.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DependencyUnavailableException("Qdrant request timed out.", exception);
        }
    }

    private static Task EnsureSuccessAsync(HttpResponseMessage response, string operation)
    {
        if (response.IsSuccessStatusCode) return Task.CompletedTask;
        throw new DependencyUnavailableException($"Qdrant failed to {operation} (HTTP {(int)response.StatusCode}).");
    }
}
