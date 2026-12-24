using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.BetterJellify;

/// <summary>Plugin entry point.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Better Jellify";

    public override Guid Id => Guid.Parse("7a0f3c52-9d1e-4b7a-a3f6-2c5e8b14d9a0");

    public override string Description => "New server features for Jellify and other Jellyfin clients.";

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = "BetterJellify",
            DisplayName = "Better Jellify",
            EmbeddedResourcePath = GetType().Namespace + ".Web.betterjellify.html",
            EnableInMainMenu = true
        }
    ];
}
