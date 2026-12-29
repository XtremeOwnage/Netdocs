using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core.Cms;
using Netdocs.Core.Mcp;
using Netdocs.Core.Plugins;

namespace Netdocs.Cli;

/// <summary><c>netdocs mcp</c>: an MCP server on stdin/stdout for the site.</summary>
internal static class McpCommand
{
    public static async Task<int> RunAsync(string configPath, SiteConfig config, BuildOptions options, Func<PluginRegistry> registry,
        bool readOnly, ILoggerFactory loggerFactory)
    {
        var site = new CmsSite(configPath, config, options, registry(), loggerFactory);
        var builder = new ScratchBuilder(configPath, options, registry, loggerFactory, useRenderCache: true);
        var tools = new NetdocsMcpTools(site, builder, readOnly, ownsBuilds: true);
        var server = new McpServer(tools, loggerFactory);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = false };
        var stdin = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false));
        loggerFactory.CreateLogger("mcp").LogInformation("MCP server for {Site} on stdio ({Mode})", config.SiteName, readOnly ? "read-only" : "read-write");
        try
        {
            await McpStdio.RunAsync(server, stdin, stdout, cts.Token);
        }
        catch (OperationCanceledException) { }
        return 0;
    }
}
