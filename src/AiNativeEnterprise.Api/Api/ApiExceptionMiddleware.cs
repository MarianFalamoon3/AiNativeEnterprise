using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Guardrails;

namespace AiNativeEnterprise.Api.Api;

public sealed class ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var (status, title) = exception switch
            {
                GuardrailRejectedException => (StatusCodes.Status400BadRequest, "Request rejected by safety checks"),
                AccessDeniedException or UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "Access denied"),
                KeyNotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
                ArgumentException => (StatusCodes.Status400BadRequest, "Invalid request"),
                LlmProviderException => (StatusCodes.Status503ServiceUnavailable, "AI provider unavailable"),
                DependencyUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Dependency unavailable"),
                _ => (StatusCodes.Status500InternalServerError, "An unexpected error occurred")
            };

            if (status >= 500)
            {
                logger.LogError(exception, "Request {Method} {Path} failed with status {StatusCode}", context.Request.Method, context.Request.Path, status);
            }

            if (context.Response.HasStarted) throw;
            context.Response.Clear();
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/problem+json";
            var detail = exception switch
            {
                GuardrailRejectedException rejected => string.Join(", ", rejected.Findings),
                AccessDeniedException or UnauthorizedAccessException or ArgumentException => exception.Message,
                _ => title
            };
            await context.Response.WriteAsJsonAsync(new
            {
                type = "about:blank",
                title,
                status,
                detail,
                traceId = context.TraceIdentifier
            }, context.RequestAborted);
        }
    }
}
