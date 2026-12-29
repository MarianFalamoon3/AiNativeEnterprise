using System.Text.Json;
using System.Text.Json.Nodes;
using AiNativeEnterprise.Application.Abstractions;
using AiNativeEnterprise.Application.Agents;

namespace AiNativeEnterprise.Application.Mcp;

public sealed class McpService(IEnumerable<IAgentTool> tools)
{
    private readonly IReadOnlyList<IAgentTool> _tools = tools.ToList();

    public async Task<JsonObject> HandleAsync(JsonObject request, UserContext user, CancellationToken cancellationToken)
    {
        var id = request["id"]?.DeepClone();
        var method = request["method"]?.GetValue<string>() ?? "";
        try
        {
            var result = method switch
            {
                "initialize" => Initialize(),
                "ping" => new JsonObject(),
                "tools/list" => ListTools(user),
                "tools/call" => await CallToolAsync(request["params"] as JsonObject, user, cancellationToken),
                "notifications/initialized" => new JsonObject(),
                _ => throw new McpException(-32601, $"Method '{method}' was not found.")
            };
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result
            };
        }
        catch (McpException exception)
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject { ["code"] = exception.Code, ["message"] = exception.Message }
            };
        }
    }

    private static JsonObject Initialize() => new()
    {
        ["protocolVersion"] = "2024-11-05",
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
        ["serverInfo"] = new JsonObject { ["name"] = "ainative-enterprise", ["version"] = "1.0.0" }
    };

    private JsonObject ListTools(UserContext user)
    {
        var listed = new JsonArray();
        foreach (var tool in _tools.Where(tool => tool.AllowedRoles.Any(user.IsInRole)))
        {
            listed.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = JsonNode.Parse(tool.JsonSchema)
            });
        }

        return new JsonObject { ["tools"] = listed };
    }

    private async Task<JsonObject> CallToolAsync(JsonObject? parameters, UserContext user, CancellationToken cancellationToken)
    {
        var name = parameters?["name"]?.GetValue<string>() ?? "";
        var tool = _tools.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException(-32602, $"Tool '{name}' was not found.");
        if (!tool.AllowedRoles.Any(user.IsInRole))
        {
            throw new McpException(-32001, "You are not allowed to call this tool.");
        }

        var arguments = parameters?["arguments"]?.ToJsonString() ?? "{}";
        var content = await tool.ExecuteAsync(arguments, user, cancellationToken);
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = content }),
            ["isError"] = content.Contains("\"error\"", StringComparison.Ordinal)
        };
    }

    private sealed class McpException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }
}
