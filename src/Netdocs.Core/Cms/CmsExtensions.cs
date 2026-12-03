using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netdocs.Abstractions;
using Netdocs.Core.Plugins;

namespace Netdocs.Core.Cms;

/// <summary>A registered plugin's CMS description.</summary>
public sealed record CmsExtensionEntry(string Name, IReadOnlyList<string> Aliases, CmsExtensionInfo Info);

/// <summary>Collects <see cref="ICmsExtension"/> info from every registered plugin, built-in or external.</summary>
public static class CmsExtensions
{
    public static IReadOnlyList<CmsExtensionEntry> Collect(PluginRegistry registry, IServiceProvider services, ILogger log)
    {
        var result = new List<CmsExtensionEntry>();
        foreach (var group in registry.Entries.GroupBy(e => e.Value))
        {
            if (!typeof(ICmsExtension).IsAssignableFrom(group.Key)) continue;
            try
            {
                if (ActivatorUtilities.CreateInstance(services, group.Key) is not IPlugin plugin || plugin is not ICmsExtension ext) continue;
                var aliases = group.Select(e => e.Key).Where(n => !n.Equals(plugin.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                result.Add(new CmsExtensionEntry(plugin.Name, aliases, ext.GetCmsInfo()));
            }
            catch (Exception ex)
            {
                log.LogWarning("CMS info for plugin type {Type} could not be read: {Message}", group.Key.FullName, ex.Message);
            }
        }
        return result.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
