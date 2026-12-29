using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core.Plugins;

namespace Netdocs.Core.Cms;

/// <summary>
/// The CMS services for one site (pages, nav, media, taxonomy, plugins, settings, stylesheets) plus the
/// preview renderer and the URL map from the latest build. Shared by the CMS HTTP API and the
/// MCP server.
/// </summary>
public sealed class CmsSite
{
    private readonly string _configPath;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _log;
    private readonly Lock _lock = new();
    private CmsRenderer? _renderer;

    public CmsSite(string configPath, SiteConfig config, BuildOptions options, PluginRegistry registry, ILoggerFactory loggerFactory)
    {
        _configPath = configPath;
        Options = options;
        Registry = registry;
        _loggerFactory = loggerFactory;
        _log = loggerFactory.CreateLogger("cms");
        Init(config);
    }

    public BuildOptions Options { get; }
    public PluginRegistry Registry { get; }
    public CmsWorkspace Workspace { get; private set; } = null!;
    public NavService Nav { get; private set; } = null!;
    public ContentStore Content { get; private set; } = null!;
    public TaxonomyService Taxonomy { get; private set; } = null!;
    public MediaService Media { get; private set; } = null!;
    public GitService Git { get; private set; } = null!;
    public TemplateService Templates { get; private set; } = null!;
    public PluginService Plugins { get; private set; } = null!;
    public StylesheetService Stylesheets { get; private set; } = null!;

    /// <summary>Docs-relative source path (and page relative path) → built URL.</summary>
    public IReadOnlyDictionary<string, string> PathToUrl { get; private set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Built URL (trimmed of slashes) → docs-relative source path.</summary>
    public IReadOnlyDictionary<string, string> UrlToPath { get; private set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True once a build has been seen.</summary>
    public bool HasBuilt { get; private set; }

    public CmsRenderer? RendererOrNull => _renderer;

    public CmsRenderer Renderer => _renderer ?? throw new CmsException("The site has not finished building yet.", 503);

    /// <summary>The docs-relative source of a built page URL (site-relative, e.g. <c>blog/post/</c>).</summary>
    public string? SourceForUrl(string url) => UrlToPath.GetValueOrDefault(url.Trim('/'));

    private void Init(SiteConfig config)
    {
        Workspace = new CmsWorkspace(_configPath, config);
        Nav = new NavService(Workspace);
        Content = new ContentStore(Workspace, Nav);
        Taxonomy = new TaxonomyService(Workspace, Content);
        Media = new MediaService(Workspace, Content);
        Git = new GitService(Workspace);
        Templates = new TemplateService(Workspace);
        Plugins = new PluginService(Workspace);
        Stylesheets = new StylesheetService(Workspace, Content);
    }

    /// <summary>Called after every build, with the config it used and the pages it produced.</summary>
    public void OnBuilt(SiteConfig config, SiteContext? site)
    {
        lock (_lock)
        {
            if (!string.Equals(Path.GetFullPath(config.AbsoluteDocsDir), Workspace.DocsDir, CmsWorkspace.PathComparison))
                Init(config);
            else
                Workspace.Reload();

            if (site is not null)
            {
                var pathToUrl = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var urlToPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var page in site.Pages.Where(p => !p.IsGenerated && p.SourcePath.Length > 0))
                {
                    var full = Path.GetFullPath(page.SourcePath);
                    if (!CmsWorkspace.IsUnder(full, Workspace.DocsDir)) continue;
                    var rel = Workspace.ToDocsRelative(full);
                    pathToUrl[page.RelativePath] = page.Url;
                    pathToUrl[rel] = page.Url;
                    urlToPath[page.Url.Trim('/')] = rel;
                }
                PathToUrl = pathToUrl;
                UrlToPath = urlToPath;
                Content.Urls = pathToUrl;
                HasBuilt = true;
            }

            try
            {
                _renderer = new CmsRenderer(config, Options, Registry, _loggerFactory) { LinkMap = PathToUrl };
            }
            catch (Exception ex)
            {
                _log.LogWarning("The CMS preview renderer could not start: {Message}", ex.Message);
            }
        }
    }
}
