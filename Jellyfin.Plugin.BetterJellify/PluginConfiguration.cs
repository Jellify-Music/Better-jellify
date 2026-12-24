using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.BetterJellify;

/// <summary>Settings edited on the plugin's dashboard page.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>A ListenBrainz user token, from listenbrainz.org/settings. Needed for popular tracks.</summary>
    public string ListenBrainzToken { get; set; } = string.Empty;
}
