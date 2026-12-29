using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core.Configuration;
using Netdocs.Core.Plugins;

namespace Netdocs.Core.Mcp;

/// <summary>A warning or error logged during a scratch build.</summary>
public sealed record BuildMessage(string Level, string Category, string Message);

/// <summary>The outcome of a scratch build.</summary>
public sealed record ScratchBuildResult(SiteConfig Config, SiteContext? Site, IReadOnlyList<BuildMessage> Messages, TimeSpan Elapsed, string OutputDir);

/// <summary>
/// Builds the site into a folder under the temp directory instead of the site's output folder, and
/// records the warnings and errors it logs. Used by the MCP server for link checks and to learn
/// page URLs without touching the real output.
/// </summary>
public sealed class ScratchBuilder(string configPath, BuildOptions options, Func<PluginRegistry> registry, ILoggerFactory loggerFactory, bool useRenderCache)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string OutputDir { get; } = Path.Combine(Path.GetTempPath(), "netdocs-mcp",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(configPath))))[..12].ToLowerInvariant());

    /// <summary>Runs a build. <paramref name="validation"/> replaces the site's validation settings when set.</summary>
    public async Task<ScratchBuildResult> BuildAsync(ValidationConfig? validation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var config = JsonConfigLoader.Load(configPath);
            config.SiteDir = OutputDir;
            if (validation is not null) config.Validation = validation;
            var buildOptions = new BuildOptions
            {
                IsProduction = options.IsProduction,
                IsServe = options.IsServe,
                Clean = true,
                NoCache = !useRenderCache || options.NoCache,
                IncludeDrafts = options.IncludeDrafts,
                Environment = options.Environment,
            };
            var messages = new List<BuildMessage>();
            using var capture = new CapturingLoggerFactory(loggerFactory, messages);
            var sw = Stopwatch.StartNew();
            SiteContext? site = null;
            try
            {
                site = await new BuildEngine(config, buildOptions, registry(), capture).BuildAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (messages) messages.Add(new BuildMessage("error", "Build", ex.Message));
            }
            List<BuildMessage> snapshot;
            lock (messages) snapshot = [.. messages];
            return new ScratchBuildResult(config, site, snapshot, sw.Elapsed, OutputDir);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Passes log calls through and keeps a copy of warnings and errors.</summary>
    private sealed class CapturingLoggerFactory(ILoggerFactory inner, List<BuildMessage> messages) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(inner.CreateLogger(categoryName), categoryName, messages);
        public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);
        public void Dispose() { }
    }

    private sealed class CapturingLogger(ILogger inner, string category, List<BuildMessage> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning || inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                var text = formatter(state, exception);
                if (exception is not null && !text.Contains(exception.Message, StringComparison.Ordinal)) text += ": " + exception.Message;
                lock (messages) messages.Add(new BuildMessage(logLevel >= LogLevel.Error ? "error" : "warning", category, text));
            }
            if (inner.IsEnabled(logLevel)) inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }
}
