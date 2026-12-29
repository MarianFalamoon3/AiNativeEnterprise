using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AiNativeEnterprise.Application.Observability;

public static class AiTelemetry
{
    public const string SourceName = "AiNativeEnterprise.Ai";
    public const string MeterName = "AiNativeEnterprise.Ai";

    public static readonly ActivitySource Source = new(SourceName);
    public static readonly Meter Meter = new(MeterName);

    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>("ai.tokens", "tokens", "Tokens consumed by model calls");
    public static readonly Histogram<double> LatencyMs = Meter.CreateHistogram<double>("ai.latency", "ms", "Model call latency");
    public static readonly Counter<double> CostUsd = Meter.CreateCounter<double>("ai.cost", "usd", "Estimated model cost");
    public static readonly Counter<long> Requests = Meter.CreateCounter<long>("ai.requests", description: "AI operations");

    public static void Record(string operation, string model, int promptTokens, int completionTokens, decimal costUsd, long latencyMs, bool success)
    {
        var tags = new TagList
        {
            { "operation", operation },
            { "model", model },
            { "success", success ? "true" : "false" }
        };
        Tokens.Add(promptTokens, new TagList { { "model", model }, { "direction", "prompt" } });
        Tokens.Add(completionTokens, new TagList { { "model", model }, { "direction", "completion" } });
        LatencyMs.Record(latencyMs, tags);
        CostUsd.Add((double)costUsd, new TagList { { "model", model } });
        Requests.Add(1, tags);
    }
}

public static class TokenCostEstimator
{
    public static decimal EstimateUsd(string model, int promptTokens, int completionTokens)
    {
        var (inputPerMillion, outputPerMillion) = (model ?? "").ToLowerInvariant() switch
        {
            "gpt-4o" => (2.50m, 10.00m),
            "gpt-4o-mini" => (0.15m, 0.60m),
            "gpt-4.1" => (2.00m, 8.00m),
            "gpt-4.1-mini" => (0.40m, 1.60m),
            _ => (0.50m, 1.50m)
        };

        return ((promptTokens * inputPerMillion) + (completionTokens * outputPerMillion)) / 1_000_000m;
    }
}
