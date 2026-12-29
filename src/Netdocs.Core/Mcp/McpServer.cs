using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Netdocs.Core.Cms;

namespace Netdocs.Core.Mcp;

/// <summary>A tool the MCP server exposes.</summary>
public sealed record McpTool(
    string Name,
    string Title,
    string Description,
    JsonObject InputSchema,
    bool ReadOnly,
    bool Destructive,
    Func<JsonObject, CancellationToken, Task<object?>> Handler);

/// <summary>An argument of an <see cref="McpPrompt"/>.</summary>
public sealed record McpPromptArgument(string Name, string Description, bool Required);

/// <summary>A prompt template the client can offer the user (e.g. as a slash command).</summary>
public sealed record McpPrompt(string Name, string Title, string Description, IReadOnlyList<McpPromptArgument> Arguments,
    Func<IReadOnlyDictionary<string, string>, string> Render);

/// <summary>Supplies the tools, prompts and the instructions sent on <c>initialize</c>.</summary>
public interface IMcpToolProvider
{
    string Instructions { get; }
    IReadOnlyList<McpTool> Tools { get; }
    IReadOnlyList<McpPrompt> Prompts => [];
}

/// <summary>Bad tool arguments. Returned to the client as a tool error.</summary>
public sealed class McpArgumentException(string message) : Exception(message);

/// <summary>
/// Model Context Protocol server over JSON-RPC 2.0. Transport independent: the stdio command
/// and the <c>netdocs serve</c> HTTP endpoint both pass each message to <see cref="HandleAsync"/>.
/// Supports <c>initialize</c>, <c>ping</c>, <c>tools/list</c> and <c>tools/call</c>.
/// </summary>
public sealed class McpServer(IMcpToolProvider provider, ILoggerFactory loggerFactory)
{
    public static readonly string[] SupportedVersions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        // Output is read by a model, not embedded in HTML; skip the \u003C-style escapes.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ILogger _log = loggerFactory.CreateLogger("mcp");
    private readonly Dictionary<string, McpTool> _tools = provider.Tools.ToDictionary(t => t.Name, StringComparer.Ordinal);

    public static string Version { get; set; } = "0.0.0";

    /// <summary>Handles one message (or a batch). Returns the response, or null for notifications.</summary>
    public async Task<JsonNode?> HandleAsync(string text, CancellationToken ct = default)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            return Error(null, -32700, "Parse error: " + ex.Message);
        }

        if (message is JsonArray batch)
        {
            if (batch.Count == 0) return Error(null, -32600, "Empty batch.");
            var responses = new JsonArray();
            foreach (var item in batch)
                if (await HandleMessageAsync(item, ct) is { } r) responses.Add(r);
            return responses.Count == 0 ? null : responses;
        }
        return await HandleMessageAsync(message, ct);
    }

    private async Task<JsonNode?> HandleMessageAsync(JsonNode? message, CancellationToken ct)
    {
        if (message is not JsonObject obj || obj["jsonrpc"]?.ToString() != "2.0")
            return Error(null, -32600, "Invalid request.");

        var id = obj["id"]?.DeepClone();
        var method = obj["method"]?.GetValueKind() == JsonValueKind.String ? obj["method"]!.GetValue<string>() : null;
        // A response from the client (we send no requests), or a notification.
        if (method is null) return id is null ? null : Error(id, -32600, "Invalid request.");
        var isNotification = !obj.ContainsKey("id");
        var parameters = obj["params"] as JsonObject ?? [];

        try
        {
            JsonNode? result = method switch
            {
                "initialize" => Initialize(parameters),
                "ping" => new JsonObject(),
                "tools/list" => ListTools(),
                "tools/call" => await CallToolAsync(parameters, ct),
                "prompts/list" => ListPrompts(),
                "prompts/get" => GetPrompt(parameters),
                _ when method.StartsWith("notifications/", StringComparison.Ordinal) => null,
                _ => throw new McpProtocolException(-32601, $"Method not found: {method}"),
            };
            if (isNotification) return null;
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result ?? new JsonObject() };
        }
        catch (McpProtocolException ex)
        {
            return isNotification ? null : Error(id, ex.Code, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "MCP {Method} failed", method);
            return isNotification ? null : Error(id, -32603, ex.Message);
        }
    }

    private JsonObject Initialize(JsonObject parameters)
    {
        var requested = parameters["protocolVersion"]?.ToString();
        var version = requested is not null && SupportedVersions.Contains(requested) ? requested : SupportedVersions[0];
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
                ["prompts"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject { ["name"] = "netdocs", ["title"] = "Netdocs", ["version"] = Version },
            ["instructions"] = provider.Instructions,
        };
    }

    private JsonObject ListTools()
    {
        var tools = new JsonArray();
        foreach (var tool in provider.Tools)
        {
            tools.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["title"] = tool.Title,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone(),
                ["annotations"] = new JsonObject
                {
                    ["title"] = tool.Title,
                    ["readOnlyHint"] = tool.ReadOnly,
                    ["destructiveHint"] = tool.Destructive,
                    ["idempotentHint"] = tool.ReadOnly,
                    ["openWorldHint"] = false,
                },
            });
        }
        return new JsonObject { ["tools"] = tools };
    }

    private JsonObject ListPrompts()
    {
        var prompts = new JsonArray();
        foreach (var p in provider.Prompts)
        {
            prompts.Add(new JsonObject
            {
                ["name"] = p.Name,
                ["title"] = p.Title,
                ["description"] = p.Description,
                ["arguments"] = new JsonArray([.. p.Arguments.Select(a => (JsonNode)new JsonObject
                {
                    ["name"] = a.Name,
                    ["description"] = a.Description,
                    ["required"] = a.Required,
                })]),
            });
        }
        return new JsonObject { ["prompts"] = prompts };
    }

    private JsonObject GetPrompt(JsonObject parameters)
    {
        var name = parameters["name"]?.ToString() ?? throw new McpProtocolException(-32602, "Missing prompt name.");
        var prompt = provider.Prompts.FirstOrDefault(p => p.Name == name) ?? throw new McpProtocolException(-32602, $"Unknown prompt: {name}");
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        if (parameters["arguments"] is JsonObject given)
            foreach (var (key, value) in given)
                if (value is not null) args[key] = value.ToString();
        foreach (var a in prompt.Arguments.Where(a => a.Required && !args.ContainsKey(a.Name)))
            throw new McpProtocolException(-32602, $"Missing argument: {a.Name}");
        return new JsonObject
        {
            ["description"] = prompt.Description,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonObject { ["type"] = "text", ["text"] = prompt.Render(args) },
            }),
        };
    }

    private async Task<JsonObject> CallToolAsync(JsonObject parameters, CancellationToken ct)
    {
        var name = parameters["name"]?.ToString() ?? throw new McpProtocolException(-32602, "Missing tool name.");
        if (!_tools.TryGetValue(name, out var tool)) throw new McpProtocolException(-32602, $"Unknown tool: {name}");
        var args = parameters["arguments"] as JsonObject ?? [];
        try
        {
            var value = await tool.Handler(args, ct);
            var text = value as string ?? JsonSerializer.Serialize(value, Json);
            return ToolResult(text, isError: false);
        }
        catch (Exception ex) when (ex is CmsException or McpArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            return ToolResult(ex.Message, isError: true);
        }
    }

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private sealed class McpProtocolException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }
}

/// <summary>Runs an <see cref="McpServer"/> over newline-delimited JSON-RPC on stdin/stdout.</summary>
public static class McpStdio
{
    public static async Task RunAsync(McpServer server, TextReader input, TextWriter output, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(ct);
            if (line is null) break;
            if (line.Trim().Length == 0) continue;
            var response = await server.HandleAsync(line, ct);
            if (response is null) continue;
            await output.WriteAsync(response.ToJsonString(McpServer.Json) + "\n");
            await output.FlushAsync(ct);
        }
    }
}
