using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Agents;
using AiNativeEnterprise.Application.Chat;
using AiNativeEnterprise.Application.Configuration;
using AiNativeEnterprise.Application.Evaluation;
using AiNativeEnterprise.Application.Mcp;
using AiNativeEnterprise.Application.Rag;
using AiNativeEnterprise.Domain;
using AiNativeEnterprise.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace AiNativeEnterprise.Api.Api;

internal static class UserContextExtensions
{
    public static UserContext ToUserContext(this ClaimsPrincipal principal)
    {
        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (string.IsNullOrWhiteSpace(id)) throw new UnauthorizedAccessException("The authenticated token has no user identifier.");
        var name = principal.Identity?.Name ?? principal.FindFirstValue(JwtRegisteredClaimNames.UniqueName) ?? id;
        var roles = principal.FindAll(ClaimTypes.Role).Select(claim => claim.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new UserContext(id, name, roles);
    }
}

[ApiController]
[Route("api/chat")]
[Authorize]
public sealed class ChatController(ChatService chat, IAgentRunner agent) : ControllerBase
{
    [HttpPost]
    public Task<ChatResponse> Ask([FromBody] ChatBody request, CancellationToken cancellationToken) =>
        chat.AskAsync(new ChatRequest(request.Message, request.ConversationId), User.ToUserContext(), cancellationToken);

    [HttpPost("agent")]
    public Task<AgentResponse> RunAgent([FromBody] ChatBody request, CancellationToken cancellationToken) =>
        agent.RunAsync(new AgentRequest(request.Message, request.ConversationId), User.ToUserContext(), cancellationToken);

    [HttpGet("conversations")]
    public Task<IReadOnlyList<Conversation>> Conversations(CancellationToken cancellationToken) =>
        chat.ListAsync(User.ToUserContext(), cancellationToken);

    [HttpGet("conversations/{id:guid}/messages")]
    public Task<IReadOnlyList<ConversationMessage>> Messages(Guid id, CancellationToken cancellationToken) =>
        chat.MessagesAsync(id, User.ToUserContext(), cancellationToken);
}

public sealed record ChatBody([Required, StringLength(8000, MinimumLength = 1)] string Message, Guid? ConversationId);
public sealed record IngestBody([Required, StringLength(300, MinimumLength = 1)] string Title,
    [StringLength(1000)] string? Source, [Required, StringLength(1_000_000, MinimumLength = 1)] string Content);
public sealed record PromptBody([Required, StringLength(100)] string Name,
    [Required, StringLength(40_000, MinimumLength = 1)] string Body);

[ApiController]
[Route("api/knowledge")]
[Authorize]
public sealed class KnowledgeController(IngestionService ingestion) : ControllerBase
{
    [HttpPost]
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Analyst)]
    [RequestSizeLimit(1_100_000)]
    public Task<DocumentSummary> Ingest([FromBody] IngestBody request, CancellationToken cancellationToken) =>
        ingestion.IngestAsync(new IngestDocumentRequest(request.Title, request.Source ?? "upload", request.Content),
            User.ToUserContext(), cancellationToken);

    [HttpGet]
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Analyst)]
    public Task<IReadOnlyList<DocumentSummary>> List(CancellationToken cancellationToken) => ingestion.ListAsync(cancellationToken);

    [HttpGet("{id:guid}")]
    [Authorize(Roles = AppRoles.Admin + "," + AppRoles.Analyst)]
    public Task<KnowledgeDocument> Get(Guid id, CancellationToken cancellationToken) => ingestion.GetAsync(id, cancellationToken);

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = AppRoles.Admin)]
    public Task Delete(Guid id, CancellationToken cancellationToken) => ingestion.DeleteAsync(id, cancellationToken);
}

[ApiController]
[Route("api/admin")]
[Authorize(Roles = AppRoles.Admin)]
public sealed class AdminController(
    IUsageStore usage,
    IPromptStore prompts,
    EvaluationService evaluations,
    IngestionService ingestion,
    IVectorIndex vectors,
    EnterpriseDbContext db) : ControllerBase
{
    [HttpGet("usage")]
    public async Task<IActionResult> Usage([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken cancellationToken)
    {
        if (from > to) return BadRequest("The 'from' timestamp must not be later than 'to'.");
        return Ok(new { summary = await usage.SummarizeAsync(from, to, cancellationToken), records = await usage.ListAsync(from, to, cancellationToken) });
    }

    [HttpGet("prompts")]
    public Task<IReadOnlyList<PromptTemplate>> Prompts(CancellationToken cancellationToken) => prompts.ListActiveAsync(cancellationToken);

    [HttpPut("prompts")]
    public Task<PromptTemplate> SavePrompt([FromBody] PromptBody request, CancellationToken cancellationToken) =>
        prompts.SaveNewVersionAsync(request.Name, request.Body, User.ToUserContext().UserId, cancellationToken);

    [HttpPost("evaluations/run")]
    public Task<IReadOnlyList<EvaluationResult>> RunEvaluations(CancellationToken cancellationToken) =>
        evaluations.RunAsync(User.ToUserContext(), cancellationToken);

    [HttpGet("evaluations/latest")]
    public Task<IReadOnlyList<EvaluationResult>> LatestEvaluations(CancellationToken cancellationToken) => evaluations.LatestAsync(cancellationToken);

    [HttpPost("knowledge/reindex")]
    public Task<int> Reindex([FromQuery] bool reembed, CancellationToken cancellationToken) => ingestion.ReindexAsync(reembed, cancellationToken);

    [HttpGet("health/dependencies")]
    public async Task<IActionResult> Dependencies(CancellationToken cancellationToken)
    {
        await db.Database.CanConnectAsync(cancellationToken);
        await vectors.EnsureReadyAsync(cancellationToken);
        return Ok(new { database = "ready", vectorIndex = "ready" });
    }
}

[ApiController]
[Route("api/mcp")]
[Authorize]
public sealed class McpController(McpService mcp) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(128_000)]
    public Task<JsonObject> Handle([FromBody] JsonObject request, CancellationToken cancellationToken) =>
        mcp.HandleAsync(request, User.ToUserContext(), cancellationToken);
}

[ApiController]
[Route("api/dev")]
public sealed class DevelopmentAuthController(IHostEnvironment environment, IConfiguration configuration) : ControllerBase
{
    [HttpPost("token")]
    [AllowAnonymous]
    public IActionResult CreateToken([FromQuery] string userId = "local-user", [FromQuery] string role = AppRoles.Admin)
    {
        if (!environment.IsDevelopment()) return NotFound();
        if (string.IsNullOrWhiteSpace(userId) || userId.Length > 200) return BadRequest("A user id of 1-200 characters is required.");
        if (!AppRoles.All.Contains(role, StringComparer.OrdinalIgnoreCase)) return BadRequest("Unknown role.");
        var secret = configuration["Authentication:SigningKey"] ?? throw new InvalidOperationException("Development signing key is not configured.");
        var issuer = configuration["Authentication:Issuer"] ?? "AiNativeEnterprise";
        var audience = configuration["Authentication:Audience"] ?? "AiNativeEnterprise.Client";
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId),
            new Claim(JwtRegisteredClaimNames.UniqueName, userId),
            new Claim(ClaimTypes.Role, role)
        };
        var token = new JwtSecurityToken(issuer, audience, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: credentials);
        return Ok(new { accessToken = new JwtSecurityTokenHandler().WriteToken(token), tokenType = "Bearer", expiresIn = 3600 });
    }
}
