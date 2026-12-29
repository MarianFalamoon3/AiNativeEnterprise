using AiNativeEnterprise.Application.Agents;
using AiNativeEnterprise.Application.Chat;
using AiNativeEnterprise.Application.Evaluation;
using AiNativeEnterprise.Application.Guardrails;
using AiNativeEnterprise.Application.Mcp;
using AiNativeEnterprise.Application.Rag;
using Microsoft.Extensions.DependencyInjection;

namespace AiNativeEnterprise.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<GuardrailPipeline>();
        services.AddScoped<PiiRedactor>();
        services.AddScoped<RetrievalGuard>();
        services.AddScoped<ContextBuilder>();
        services.AddScoped<ChatService>();
        services.AddScoped<IngestionService>();
        services.AddScoped<EvaluationService>();
        services.AddScoped<AgentRuntime>();
        services.AddScoped<IAgentRunner>(provider => provider.GetRequiredService<AgentRuntime>());
        services.AddScoped<IAgentTool, SearchKnowledgeTool>();
        services.AddScoped<IAgentTool, GetTicketTool>();
        services.AddScoped<IAgentTool, ListOpenTicketsTool>();
        services.AddScoped<McpService>();
        return services;
    }
}
