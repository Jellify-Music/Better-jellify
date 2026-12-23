using Jellyfin.Data.Enums;
using Jellyfin.Plugin.BetterJellify.LetterIndex;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>Where each letter starts in a sorted music list, so an A to Z bar can jump with one request.</summary>
public class LetterIndexController : BetterJellifyControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly LetterIndexService _letterIndex;

    public LetterIndexController(
        ILibraryManager libraryManager,
        LetterIndexService letterIndex,
        IUserManager userManager,
        IAuthorizationContext authorizationContext)
        : base(userManager, authorizationContext)
    {
        _libraryManager = libraryManager;
        _letterIndex = letterIndex;
    }

    /// <summary>Gets the position and size of each letter in a list sorted ascending by Name or SortName.</summary>
    /// <param name="userId">The user; required with an API key.</param>
    /// <param name="parentId">A library. Without it, every library the user can see.</param>
    /// <param name="includeItemTypes">Audio, MusicAlbum, or MusicArtist (the album artists list).</param>
    /// <param name="sortBy">Name or SortName.</param>
    /// <param name="isFavorite">Only favourites, or only non-favourites.</param>
    [HttpGet("LetterIndex")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LetterIndexResult>> GetLetterIndex(
        [FromQuery] Guid? userId,
        [FromQuery] Guid? parentId,
        [FromQuery] BaseItemKind includeItemTypes = BaseItemKind.Audio,
        [FromQuery] ItemSortBy sortBy = ItemSortBy.SortName,
        [FromQuery] bool? isFavorite = null)
    {
        if (includeItemTypes is not (BaseItemKind.Audio or BaseItemKind.MusicAlbum or BaseItemKind.MusicArtist))
        {
            return BadRequest("includeItemTypes must be Audio, MusicAlbum or MusicArtist");
        }

        if (sortBy is not (ItemSortBy.Name or ItemSortBy.SortName))
        {
            return BadRequest("sortBy must be Name or SortName");
        }

        var (user, error) = await ResolveUser(userId).ConfigureAwait(false);
        if (user is null)
        {
            return error!;
        }

        BaseItem? parent = null;
        if (parentId is { } id && !id.Equals(Guid.Empty))
        {
            parent = _libraryManager.GetItemById<BaseItem>(id, user);
            if (parent is null)
            {
                return NotFound("Library not found");
            }

            if (parent is not Folder)
            {
                return BadRequest("parentId must be a library or folder");
            }
        }

        return _letterIndex.Get(user, parent, includeItemTypes, sortBy, isFavorite);
    }
}
