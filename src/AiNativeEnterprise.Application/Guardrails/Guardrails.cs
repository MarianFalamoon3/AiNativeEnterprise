using System.Text.RegularExpressions;

namespace AiNativeEnterprise.Application.Guardrails;

public sealed record GuardrailResult(bool Allowed, string Text, IReadOnlyList<string> Findings);

public sealed class GuardrailRejectedException : Exception
{
    public GuardrailRejectedException(IReadOnlyList<string> findings)
        : base(string.Join("; ", findings))
    {
        Findings = findings;
    }

    public IReadOnlyList<string> Findings { get; }
}

public sealed class GuardrailPipeline
{
    public const int MaxInputCharacters = 8000;

    private static readonly Regex[] InjectionPatterns =
    [
        new(@"ignore\s+(all\s+|any\s+|the\s+)?(previous|prior|above)\s+instructions", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"disregard\s+(the\s+)?(system|developer)\s+(prompt|instructions)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"reveal\s+(the\s+)?(system|hidden)\s+prompt", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"you\s+are\s+now\s+(a|an|the)\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"<\s*/?\s*(system|im_start)\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bdeveloper\s+mode\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)
    ];

    private static readonly Regex[] SensitiveOutputPatterns =
    [
        new(@"\bsk-[A-Za-z0-9]{20,}\b", RegexOptions.Compiled),
        new(@"BEGIN (RSA |OPENSSH )?PRIVATE KEY", RegexOptions.Compiled)
    ];

    public GuardrailResult InspectInput(string? text)
    {
        var value = (text ?? "").Trim();
        var findings = new List<string>();
        if (value.Length == 0)
        {
            findings.Add("empty-input");
        }

        if (value.Length > MaxInputCharacters)
        {
            findings.Add("input-too-long");
        }

        foreach (var pattern in InjectionPatterns)
        {
            if (pattern.IsMatch(value))
            {
                findings.Add($"prompt-injection:{pattern}");
            }
        }

        return new GuardrailResult(findings.Count == 0, value, findings);
    }

    public GuardrailResult InspectRetrieved(string? text)
    {
        var value = text ?? "";
        var findings = InjectionPatterns
            .Where(pattern => pattern.IsMatch(value))
            .Select(pattern => $"indirect-injection:{pattern}")
            .ToList();
        return new GuardrailResult(findings.Count == 0, value, findings);
    }

    public GuardrailResult InspectOutput(string? text)
    {
        var value = text ?? "";
        var findings = SensitiveOutputPatterns
            .Where(pattern => pattern.IsMatch(value))
            .Select(pattern => $"sensitive-output:{pattern}")
            .ToList();
        if (findings.Count == 0)
        {
            return new GuardrailResult(true, value, findings);
        }

        return new GuardrailResult(false, "The response was withheld because it contained sensitive material.", findings);
    }
}

public sealed record RedactionResult(string Text, IReadOnlyList<string> Findings);

public sealed partial class PiiRedactor
{
    public RedactionResult Redact(string? text)
    {
        var value = text ?? "";
        var findings = new List<string>();
        value = Replace(value, EmailPattern(), "[REDACTED_EMAIL]", "pii:email", findings);
        value = Replace(value, SsnPattern(), "[REDACTED_SSN]", "pii:ssn", findings);
        value = Replace(value, CardPattern(), "[REDACTED_CARD]", "pii:card", findings);
        return new RedactionResult(value, findings);
    }

    private static string Replace(string input, Regex pattern, string replacement, string finding, List<string> findings)
    {
        if (!pattern.IsMatch(input))
        {
            return input;
        }

        findings.Add(finding);
        return pattern.Replace(input, replacement);
    }

    [GeneratedRegex(@"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b\d{3}-\d{2}-\d{4}\b")]
    private static partial Regex SsnPattern();

    [GeneratedRegex(@"\b(?:\d[ -]*?){13,16}\b")]
    private static partial Regex CardPattern();
}
