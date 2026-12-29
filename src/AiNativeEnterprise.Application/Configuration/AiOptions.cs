namespace AiNativeEnterprise.Application.Configuration;

public sealed class AiOptions
{
    public string Provider { get; set; } = "Extractive";
    public string Orchestrator { get; set; } = "BuiltIn";
    public string Model { get; set; } = "gpt-4o-mini";
    public string ApiKey { get; set; } = "";
    public string Endpoint { get; set; } = "https://api.openai.com/v1";
    public string ApiStyle { get; set; } = "OpenAI";
    public string AzureApiVersion { get; set; } = "2024-10-21";
    public double Temperature { get; set; } = 0.2;
    public string EmbeddingProvider { get; set; } = "Hashing";
    public string EmbeddingModel { get; set; } = "text-embedding-3-small";
    public int EmbeddingDimensions { get; set; } = 256;
    public bool SendEmbeddingDimensions { get; set; } = true;
    public int RagTopK { get; set; } = 4;
    public int MaxAgentIterations { get; set; } = 4;
    public int ContextCharacterBudget { get; set; } = 12000;

    public static AiOptions FromConfiguration(Func<string, string?> read)
    {
        return new AiOptions
        {
            Provider = read("Llm:Provider") ?? "Extractive",
            Orchestrator = read("Llm:Orchestrator") ?? "BuiltIn",
            Model = read("Llm:Model") ?? "gpt-4o-mini",
            ApiKey = read("Llm:ApiKey") ?? "",
            Endpoint = read("Llm:Endpoint") ?? "https://api.openai.com/v1",
            ApiStyle = read("Llm:ApiStyle") ?? "OpenAI",
            AzureApiVersion = read("Llm:AzureApiVersion") ?? "2024-10-21",
            Temperature = ParseDouble(read("Llm:Temperature"), 0.2),
            EmbeddingProvider = read("Llm:EmbeddingProvider") ?? "Hashing",
            EmbeddingModel = read("Llm:EmbeddingModel") ?? "text-embedding-3-small",
            EmbeddingDimensions = ParseInt(read("Llm:EmbeddingDimensions"), 256),
            SendEmbeddingDimensions = !string.Equals(read("Llm:SendEmbeddingDimensions"), "false", StringComparison.OrdinalIgnoreCase),
            RagTopK = ParseInt(read("Llm:RagTopK"), 4),
            MaxAgentIterations = ParseInt(read("Llm:MaxAgentIterations"), 4),
            ContextCharacterBudget = ParseInt(read("Llm:ContextCharacterBudget"), 12000)
        };
    }

    private static double ParseDouble(string? value, double fallback) =>
        double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, out var parsed) ? parsed : fallback;
}
