using System.Text;
using AiNativeEnterprise.Api.Api;
using AiNativeEnterprise.Application;
using AiNativeEnterprise.Application.Observability;
using AiNativeEnterprise.Infrastructure;
using AiNativeEnterprise.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
var signingKey = builder.Configuration["Authentication:SigningKey"];
if (string.IsNullOrWhiteSpace(signingKey) && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("Configure Authentication:SigningKey with a secret of at least 32 bytes before starting outside Development.");
}

signingKey ??= Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
if (Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException("Authentication:SigningKey must be at least 32 bytes.");
}

var issuer = builder.Configuration["Authentication:Issuer"] ?? "AiNativeEnterprise";
var audience = builder.Configuration["Authentication:Audience"] ?? "AiNativeEnterprise.Client";
builder.Services.AddControllers();
builder.Services.AddSwaggerGen();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHealthChecks().AddDbContextCheck<EnterpriseDbContext>("database");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = System.Security.Claims.ClaimTypes.Name,
        RoleClaimType = System.Security.Claims.ClaimTypes.Role
    };
});
builder.Services.AddAuthorization();

var otlpEndpoint = builder.Configuration["Telemetry:OtlpEndpoint"];
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        tracing.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddSource(AiTelemetry.SourceName);
        if (Uri.TryCreate(otlpEndpoint, UriKind.Absolute, out var endpoint)) tracing.AddOtlpExporter(exporter => exporter.Endpoint = endpoint);
        if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter")) tracing.AddConsoleExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddMeter(AiTelemetry.MeterName);
        if (Uri.TryCreate(otlpEndpoint, UriKind.Absolute, out var endpoint)) metrics.AddOtlpExporter(exporter => exporter.Endpoint = endpoint);
        if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter")) metrics.AddConsoleExporter();
    });

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<EnterpriseDbContext>();
    await DatabaseInitializer.InitializeAsync(db, app.Lifetime.ApplicationStopping);
    await scope.ServiceProvider.GetRequiredService<AiNativeEnterprise.Application.Rag.IngestionService>()
        .ReindexAsync(false, app.Lifetime.ApplicationStopping);
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseHttpsRedirection();
app.UseMiddleware<ApiExceptionMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/health");
app.Run();

public partial class Program { }
