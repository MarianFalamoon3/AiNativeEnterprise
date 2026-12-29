using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Application.Guardrails;
using AiNativeEnterprise.Infrastructure.Ai;
using AiNativeEnterprise.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AiNativeEnterprise.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var aiOptions = new AiOptions();
        configuration.GetSection("Llm").Bind(aiOptions);
        Validate(aiOptions);
        services.AddSingleton(aiOptions);

        var providerName = aiOptions.Provider;
        var embeddingProvider = aiOptions.EmbeddingProvider;
        var connectionString = configuration.GetConnectionString("Enterprise") ?? "Data Source=ainative-enterprise.db";
        services.AddDbContext<EnterpriseDbContext>(options =>
        {
            if (connectionString.Contains("Data Source=", StringComparison.OrdinalIgnoreCase) ||
                connectionString.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
                connectionString.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
            {
                options.UseSqlite(connectionString);
            }
            else
            {
                options.UseSqlServer(connectionString);
            }
        });

        services.AddScoped<EnterpriseStore>();
        services.AddScoped<IConversationStore>(provider => provider.GetRequiredService<EnterpriseStore>());
        services.AddScoped<IKnowledgeStore>(provider => provider.GetRequiredService<EnterpriseStore>());
        services.AddScoped<IPromptStore>(provider => provider.GetRequiredService<EnterpriseStore>());
        services.AddScoped<IUsageStore>(provider => provider.GetRequiredService<EnterpriseStore>());
        services.AddScoped<ITicketStore>(provider => provider.GetRequiredService<EnterpriseStore>());
        services.AddScoped<IEvaluationStore>(provider => provider.GetRequiredService<EnterpriseStore>());

        var vectorProvider = configuration["VectorStore:Provider"] ?? "InMemory";
        if (vectorProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IVectorIndex, InMemoryVectorIndex>();
        }
        else if (vectorProvider.Equals("Qdrant", StringComparison.OrdinalIgnoreCase))
        {
            var qdrantOptions = new QdrantOptions();
            configuration.GetSection("VectorStore:Qdrant").Bind(qdrantOptions);
            if (!Uri.TryCreate(qdrantOptions.Endpoint, UriKind.Absolute, out var qdrantEndpoint) ||
                qdrantEndpoint.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(qdrantOptions.Collection))
            {
                throw new InvalidOperationException("Configure a valid VectorStore:Qdrant:Endpoint and Collection.");
            }

            services.AddSingleton(qdrantOptions);
            services.AddHttpClient<QdrantVectorIndex>((provider, client) =>
            {
                var settings = provider.GetRequiredService<QdrantOptions>();
                client.BaseAddress = new Uri(settings.Endpoint.TrimEnd('/') + "/", UriKind.Absolute);
                client.Timeout = TimeSpan.FromSeconds(30);
                if (!string.IsNullOrWhiteSpace(settings.ApiKey)) client.DefaultRequestHeaders.Add("api-key", settings.ApiKey);
            });
            services.AddScoped<IVectorIndex>(provider => provider.GetRequiredService<QdrantVectorIndex>());
        }
        else
        {
            throw new InvalidOperationException($"Unsupported VectorStore:Provider '{vectorProvider}'.");
        }

        var redis = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddStackExchangeRedisCache(options => options.Configuration = redis);
            services.AddScoped<IConversationCache, DistributedConversationCache>();
        }
        else
        {
            services.AddSingleton<IConversationCache, InMemoryConversationCache>();
        }

        services.AddHttpClient<OpenAiCompatibleClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<AiOptions>();
            var endpoint = options.Endpoint.TrimEnd('/') + "/";
            client.BaseAddress = new Uri(endpoint, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(90);
        });
        if (providerName.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) ||
            providerName.Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase) ||
            providerName.Equals("OpenAICompatible", StringComparison.OrdinalIgnoreCase) ||
            providerName.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IChatClient>(provider => provider.GetRequiredService<OpenAiCompatibleClient>());
        }
        else if (!providerName.Equals("Extractive", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unsupported Llm:Provider '{providerName}'.");
        }

        if (providerName.Equals("Extractive", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IChatClient, ExtractiveChatClient>();
        }

        if (embeddingProvider.Equals("Hashing", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IEmbeddingClient, HashEmbeddingClient>();
        }
        else if (embeddingProvider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) ||
                 embeddingProvider.Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase) ||
                 embeddingProvider.Equals("OpenAICompatible", StringComparison.OrdinalIgnoreCase) ||
                 embeddingProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IEmbeddingClient>(provider => provider.GetRequiredService<OpenAiCompatibleClient>());
        }
        else
        {
            throw new InvalidOperationException($"Unsupported Llm:EmbeddingProvider '{embeddingProvider}'.");
        }

        return services;
    }

    private static void Validate(AiOptions options)
    {
        if (options.EmbeddingDimensions < 8) throw new InvalidOperationException("Llm:EmbeddingDimensions must be at least 8.");
        if (options.ContextCharacterBudget < GuardrailPipeline.MaxInputCharacters + 1000) throw new InvalidOperationException($"Llm:ContextCharacterBudget must be at least {GuardrailPipeline.MaxInputCharacters + 1000}.");
        if (options.MaxAgentIterations is < 1 or > 12) throw new InvalidOperationException("Llm:MaxAgentIterations must be between 1 and 12.");
        if (options.Temperature is < 0 or > 2) throw new InvalidOperationException("Llm:Temperature must be between 0 and 2.");

        var chatProviders = new[] { "Extractive", "OpenAI", "AzureOpenAI", "OpenAICompatible", "Ollama" };
        var embeddingProviders = new[] { "Hashing", "OpenAI", "AzureOpenAI", "OpenAICompatible", "Ollama" };
        if (!chatProviders.Contains(options.Provider, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported Llm:Provider '{options.Provider}'.");
        if (!embeddingProviders.Contains(options.EmbeddingProvider, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported Llm:EmbeddingProvider '{options.EmbeddingProvider}'.");

        var usesHttp = !options.Provider.Equals("Extractive", StringComparison.OrdinalIgnoreCase) ||
                       !options.EmbeddingProvider.Equals("Hashing", StringComparison.OrdinalIgnoreCase);
        if (usesHttp && (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https")))
            throw new InvalidOperationException("Llm:Endpoint must be an absolute HTTP or HTTPS URL for HTTP-based providers.");

        var requiresKey = RequiresApiKey(options.Provider) || RequiresApiKey(options.EmbeddingProvider);
        if (requiresKey && string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException("Llm:ApiKey is required for hosted providers. Store it in a secret manager or environment variable.");
    }

    private static bool RequiresApiKey(string provider) =>
        !provider.Equals("Extractive", StringComparison.OrdinalIgnoreCase) &&
        !provider.Equals("Hashing", StringComparison.OrdinalIgnoreCase) &&
        !provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase);
}
