using System.Diagnostics;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Chat;
using AiNativeEnterprise.Domain;

namespace AiNativeEnterprise.Application.Evaluation;

public sealed record EvaluationScore(double Overall, double KeywordScore, double CitationScore, bool Passed);

public static class AnswerScorer
{
    public static EvaluationScore Score(string? answer, string? expectedFragments, bool cited)
    {
        var fragments = (expectedFragments ?? "")
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var text = answer ?? "";
        var hits = fragments.Count(fragment => text.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        var keywordScore = fragments.Length == 0 ? 1d : (double)hits / fragments.Length;
        var citationScore = cited ? 1d : 0d;
        var overall = (0.7 * keywordScore) + (0.3 * citationScore);
        return new EvaluationScore(overall, keywordScore, citationScore, overall >= 0.7);
    }
}

public sealed class EvaluationService(ChatService chat, IEvaluationStore store)
{
    public async Task<IReadOnlyList<EvaluationResult>> RunAsync(UserContext user, CancellationToken cancellationToken)
    {
        var cases = await store.GetActiveCasesAsync(cancellationToken);
        var runId = Guid.NewGuid();
        var results = new List<EvaluationResult>();
        foreach (var testCase in cases)
        {
            var started = Stopwatch.GetTimestamp();
            var response = await chat.AskAsync(new ChatRequest(testCase.Question, null), user, cancellationToken);
            var cited = response.Citations.Count > 0 &&
                        (response.Answer.Contains("Sources:", StringComparison.OrdinalIgnoreCase) ||
                         response.Citations.Any(citation => response.Answer.Contains(citation.Title, StringComparison.OrdinalIgnoreCase)));
            var score = AnswerScorer.Score(response.Answer, testCase.ExpectedFragments, cited);
            results.Add(new EvaluationResult
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                CaseId = testCase.Id,
                Question = testCase.Question,
                Answer = response.Answer,
                Score = score.Overall,
                Passed = score.Passed,
                Cited = cited,
                LatencyMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                Details = $"keyword={score.KeywordScore:0.00}; citation={score.CitationScore:0.00}",
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await store.AddResultsAsync(results, cancellationToken);
        return results;
    }

    public Task<IReadOnlyList<EvaluationResult>> LatestAsync(CancellationToken cancellationToken) =>
        store.GetLatestRunAsync(cancellationToken);
}
