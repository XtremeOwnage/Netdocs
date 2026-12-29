using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Netdocs.Core.Mcp;

namespace Netdocs.Cli;

/// <summary>
/// The MCP Streamable HTTP endpoint <c>netdocs serve --mcp</c> hosts at <c>/__mcp</c>. Each POST
/// carries one JSON-RPC message (or batch) and gets a JSON reply; no server-to-client stream is
/// offered. Only localhost <c>Host</c> and <c>Origin</c> values are accepted, and the body must be
/// <c>application/json</c>, so web pages open in a browser cannot call it.
/// </summary>
public sealed class McpHttpEndpoint(McpServer server, ILoggerFactory loggerFactory)
{
    public const string Path = "/__mcp";

    private readonly ILogger _log = loggerFactory.CreateLogger("mcp");

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(Path, HandlePostAsync);
        app.MapMethods(Path, ["GET", "DELETE"], (HttpResponse response) =>
        {
            response.Headers.Allow = "POST";
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        });
    }

    private async Task<IResult> HandlePostAsync(HttpRequest request, CancellationToken ct)
    {
        if (!IsLocalHost(request.Host.Host))
            return Results.Problem("The MCP endpoint only answers on localhost.", statusCode: 403);
        if (request.Headers.Origin.ToString() is { Length: > 0 } origin
            && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && IsLocalHost(o.Host)))
            return Results.Problem("Cross-origin requests are refused.", statusCode: 403);
        if (request.ContentType is null || !request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            return Results.Problem("Send JSON-RPC as application/json.", statusCode: 415);

        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(ct);
        var response = await server.HandleAsync(body, ct);
        if (response is null) return Results.StatusCode(StatusCodes.Status202Accepted);
        return Results.Text(response.ToJsonString(McpServer.Json), "application/json; charset=utf-8");
    }

    private static bool IsLocalHost(string host) =>
        host is "localhost" or "127.0.0.1" or "[::1]" or "::1" || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
