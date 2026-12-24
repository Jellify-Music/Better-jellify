using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>
/// Tells clients that the plugin is installed and which features this version has. Jellyfin's own
/// plugin list is for administrators only, so other users can't find that out from it.
/// </summary>
public class InfoController : BetterJellifyControllerBase
{
    // Each feature is named after its endpoint.
    private static readonly string[] AlwaysAvailable = ["SongPlaylists", "ArtistPlaylists", "NewMusic", "LetterIndex"];

    public InfoController(IUserManager userManager, IAuthorizationContext authorizationContext)
        : base(userManager, authorizationContext)
    {
    }

    /// <summary>Gets the plugin version and the features ready to use.</summary>
    [HttpGet("Info")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PluginInfoResult> GetInfo()
    {
        // Popular tracks needs a ListenBrainz token, so it is only offered once one is saved.
        string[] features = string.IsNullOrWhiteSpace(Plugin.Instance?.Configuration.ListenBrainzToken)
            ? AlwaysAvailable
            : [.. AlwaysAvailable, "PopularTracks"];
        return new PluginInfoResult(typeof(InfoController).Assembly.GetName().Version?.ToString() ?? "0.0.0.0", features);
    }
}
