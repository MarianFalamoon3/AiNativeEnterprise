using System.Net;
using System.Text;
using System.Text.Json;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Infrastructure.Persistence;

namespace AiNativeEnterprise.UnitTests;

public sealed class QdrantVectorIndexTests
{
    [Fact]
    public async Task SearchAddsOwnerFilterForRegularUsers()
    {
        var chunkId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        const string response = """
            {"result":[{"id":"CHUNK_ID","score":0.91,"payload":{"documentId":"DOCUMENT_ID","ownerId":"reader","title":"Private policy","content":"Approved."}}]}
            """;
        var handler = new RecordingHandler(response.Replace("CHUNK_ID", chunkId.ToString()).Replace("DOCUMENT_ID", documentId.ToString()));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://qdrant.example/") };
        var index = new QdrantVectorIndex(http, new QdrantOptions(), new AiOptions { EmbeddingDimensions = 8 });

        var results = await index.SearchAsync(new float[8], 3,
            new UserContext("reader", "reader", ["User"]), CancellationToken.None);

        var result = Assert.Single(results);
        Assert.Equal(chunkId, result.ChunkId);
        Assert.Equal(documentId, result.DocumentId);
        using var query = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal("reader", query.RootElement.GetProperty("filter").GetProperty("must")[0]
            .GetProperty("match").GetProperty("value").GetString());
    }

    private sealed class RecordingHandler(string responseJson) : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.EndsWith("/collections/enterprise-knowledge/points/search", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
