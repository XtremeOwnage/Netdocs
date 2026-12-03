using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Netdocs.Abstractions;
using Netdocs.Core.Cms;
using Netdocs.Core.Plugins;
using Xunit;

namespace Netdocs.Core.Tests;

public class CmsExtensionsTests
{
    private sealed class EditorPlugin : IPlugin, ICmsExtension
    {
        public string Name => "editor-plugin";
        public void Configure(IPluginContext ctx) => throw new InvalidOperationException("not called");
        public CmsExtensionInfo GetCmsInfo() => new()
        {
            Label = "Editor plugin",
            Fences = ["thing"],
            Blocks = [new CmsBlockTemplate("thing", "Thing", "```thing\n```")],
            EditorScript = "export default function (cms) {}",
        };
    }

    private sealed class PlainPlugin : IPlugin
    {
        public string Name => "plain";
        public void Configure(IPluginContext ctx) { }
    }

    private sealed class BrokenPlugin : IPlugin, ICmsExtension
    {
        public string Name => "broken";
        public void Configure(IPluginContext ctx) { }
        public CmsExtensionInfo GetCmsInfo() => throw new InvalidOperationException("boom");
    }

    private static IReadOnlyList<CmsExtensionEntry> Collect(PluginRegistry registry) =>
        CmsExtensions.Collect(registry, new ServiceCollection().BuildServiceProvider(), NullLogger.Instance);

    [Fact]
    public void Lists_only_plugins_that_implement_the_interface()
    {
        var registry = new PluginRegistry()
            .Register<EditorPlugin>("editor-plugin", "editor-alias")
            .Register<PlainPlugin>("plain");

        var entry = Assert.Single(Collect(registry));
        Assert.Equal("editor-plugin", entry.Name);
        Assert.Equal(["editor-alias"], entry.Aliases);
        Assert.Equal("Editor plugin", entry.Info.Label);
        Assert.Equal(["thing"], entry.Info.Fences);
        Assert.Equal("Plugins", Assert.Single(entry.Info.Blocks).Group);
    }

    [Fact]
    public void Skips_a_plugin_whose_info_throws()
    {
        var registry = new PluginRegistry().Register<BrokenPlugin>("broken").Register<EditorPlugin>("editor-plugin");
        Assert.Equal(["editor-plugin"], Collect(registry).Select(e => e.Name));
    }
}
