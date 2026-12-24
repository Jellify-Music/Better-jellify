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
    /// <summary>The features of this version, each named after its endpoint.</summary>
    public static readonly IReadOnlyList<string> Features = ["SongPlaylists", "ArtistPlaylists", "NewMusic", "LetterIndex", "PopularTracks"];

    public InfoController(IUserManager userManager, IAuthorizationContext authorizationContext)
        : base(userManager, authorizationContext)
    {
    }

    /// <summary>Gets the plugin version and its features.</summary>
    [HttpGet("Info")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PluginInfoResult> GetInfo() =>
        new PluginInfoResult(typeof(InfoController).Assembly.GetName().Version?.ToString() ?? "0.0.0.0", Features);
}
