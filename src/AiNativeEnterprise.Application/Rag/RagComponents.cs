using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Guardrails;

namespace AiNativeEnterprise.Application.Rag;

public static class TextChunker
{
    public static IReadOnlyList<string> Chunk(string? text, int maxChars = 800, int overlap = 120)
    {
        if (maxChars < 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        }

        overlap = Math.Clamp(overlap, 0, maxChars / 2);
        var normalized = Regex.Replace(text ?? "", @"\r\n?", "\n").Trim();
        if (normalized.Length == 0)
        {
            return [];
        }

        var paragraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length > maxChars)
            {
                Flush(chunks, current);
                AppendWindow(chunks, paragraph, maxChars, overlap);
                continue;
            }

            if (current.Length > 0 && current.Length + paragraph.Length + 2 > maxChars)
            {
                var flushed = Flush(chunks, current);
                var tail = Tail(flushed, overlap);
                if (tail.Length > 0 && tail.Length + paragraph.Length + 2 <= maxChars)
                {
                    current.Append(tail).Append("\n\n");
                }
            }

            if (current.Length > 0)
            {
                current.Append("\n\n");
            }

            current.Append(paragraph);
        }

        Flush(chunks, current);
        return chunks;
    }

    private static void AppendWindow(List<string> chunks, string paragraph, int maxChars, int overlap)
    {
        var start = 0;
        while (start < paragraph.Length)
        {
            var length = Math.Min(maxChars, paragraph.Length - start);
            chunks.Add(paragraph.Substring(start, length).Trim());
            if (start + length >= paragraph.Length)
            {
                break;
            }

            start += Math.Max(1, maxChars - overlap);
        }
    }

    private static string Flush(List<string> chunks, StringBuilder current)
    {
        var text = current.ToString().Trim();
        current.Clear();
        if (text.Length > 0)
        {
            chunks.Add(text);
        }

        return text;
    }

    private static string Tail(string text, int overlap) =>
        overlap == 0 || text.Length == 0 ? "" : text[^Math.Min(overlap, text.Length)..];
}

public static class VectorMath
{
    public static double Cosine(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.Length == 0 || left.Length != right.Length)
        {
            return 0;
        }

        double dot = 0, leftNorm = 0, rightNorm = 0;
        for (var i = 0; i < left.Length; i++)
        {
            dot += left[i] * right[i];
            leftNorm += left[i] * left[i];
            rightNorm += right[i] * right[i];
        }

        if (leftNorm == 0 || rightNorm == 0)
        {
            return 0;
        }

        return dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }

    public static float[] HashEmbed(string? text, int dimensions)
    {
        if (dimensions < 8)
        {
            throw new ArgumentOutOfRangeException(nameof(dimensions));
        }

        var vector = new float[dimensions];
        foreach (var token in Tokenize(text))
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            var bucket = BitConverter.ToInt32(hash, 0) & int.MaxValue;
            var sign = (hash[4] & 1) == 0 ? 1 : -1;
            vector[bucket % dimensions] += sign;
        }

        double norm = 0;
        foreach (var value in vector)
        {
            norm += value * value;
        }

        norm = Math.Sqrt(norm);
        if (norm == 0)
        {
            return vector;
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }

        return vector;
    }

    public static IReadOnlyList<string> Tokenize(string? text)
    {
        var matches = Regex.Matches(text ?? "", @"[a-z0-9]{3,}", RegexOptions.IgnoreCase);
        var stop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "for", "with", "that", "this", "from", "are", "was", "you", "your", "how", "what", "when", "where"
        };
        return matches
            .Select(match => match.Value.ToLowerInvariant())
            .Where(token => !stop.Contains(token))
            .ToList();
    }
}

public sealed class RetrievalGuard(GuardrailPipeline guardrails)
{
    public IReadOnlyList<VectorMatch> Filter(IReadOnlyList<VectorMatch> matches)
    {
        return matches.Where(match => guardrails.InspectRetrieved(match.Content).Allowed).ToList();
    }
}
