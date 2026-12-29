namespace AiNativeEnterprise.Application.Prompts;

public static class PromptRenderer
{
    public static string Render(string template, IReadOnlyDictionary<string, string> values)
    {
        var rendered = template ?? "";
        foreach (var (key, value) in values)
        {
            rendered = rendered.Replace("{{" + key + "}}", value ?? "", StringComparison.Ordinal);
        }

        return rendered;
    }
}
