using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>Reverse playlist lookups.</summary>
public class PlaylistsController : BetterJellifyControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly IPlaylistManager _playlistManager;
    private readonly ILinkedChildrenService _linkedChildren;

    public PlaylistsController(
        ILibraryManager libraryManager,
        IPlaylistManager playlistManager,
        ILinkedChildrenService linkedChildren,
        IUserManager userManager,
        IAuthorizationContext authorizationContext)
        : base(userManager, authorizationContext)
    {
        _libraryManager = libraryManager;
        _playlistManager = playlistManager;
        _linkedChildren = linkedChildren;
    }

    /// <summary>Gets the playlists a song is on.</summary>
    [HttpGet("Songs/{songId}/Playlists")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LookupResult>> GetForSong([FromRoute] Guid songId, [FromQuery] Guid? userId)
    {
        var (user, error) = await ResolveUser(userId).ConfigureAwait(false);
        if (user is null)
        {
            return error!;
        }

        if (_libraryManager.GetItemById(songId) is not Audio song || !song.IsVisibleStandalone(user))
        {
            return NotFound("Song not found");
        }

        // Ask which playlists hold the song, rather than reading every playlist to find it.
        var track = ToTrack(song);
        var matches = _linkedChildren.GetManualLinkedParentIds(song.Id, BaseItemKind.Playlist)
            .Select(id => _libraryManager.GetItemById(id))
            .OfType<Playlist>()
            .Where(p => p.IsVisible(user))
            .Select(p => new PlaylistMatch(p.Id, p.Name, 1, [track]));

        return new LookupResult(song.Id, song.Name, ByName(matches));
    }

    /// <summary>Gets the playlists with any track by an artist (as track artist or album artist).</summary>
    [HttpGet("Artists/{artistId}/Playlists")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LookupResult>> GetForArtist([FromRoute] Guid artistId, [FromQuery] Guid? userId)
    {
        var (user, error) = await ResolveUser(userId).ConfigureAwait(false);
        if (user is null)
        {
            return error!;
        }

        if (_libraryManager.GetItemById(artistId) is not MusicArtist artist || !artist.IsVisible(user))
        {
            return NotFound("Artist not found");
        }

        // Ids only: full tracks are loaded further down, and just for those found on a playlist.
        var byArtist = _libraryManager.GetItemIds(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Audio],
            ArtistIds = [artist.Id],
            Recursive = true
        }).ToHashSet();

        return new LookupResult(artist.Id, artist.Name, Match(user, byArtist));
    }

    private List<PlaylistMatch> Match(User user, HashSet<Guid> wanted)
    {
        if (wanted.Count == 0)
        {
            return [];
        }

        // GetPlaylists limits the result to what this user may see, and loads each playlist's links with it.
        var found = _playlistManager.GetPlaylists(user.Id)
            .Select(p => (Playlist: p, TrackIds: p.LinkedChildren
                .Select(c => c.ItemId.GetValueOrDefault())
                .Where(wanted.Contains)
                .Distinct()
                .ToList()))
            .Where(m => m.TrackIds.Count > 0)
            .ToList();

        // An empty ItemIds filter would match the whole library.
        if (found.Count == 0)
        {
            return [];
        }

        var tracks = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            ItemIds = found.SelectMany(m => m.TrackIds).Distinct().ToArray(),
            DtoOptions = new DtoOptions(false)
        }).OfType<Audio>().ToDictionary(t => t.Id, ToTrack);

        return ByName(found.Select(m =>
        {
            var onList = m.TrackIds.Where(tracks.ContainsKey).Select(id => tracks[id]).ToList();
            return new PlaylistMatch(m.Playlist.Id, m.Playlist.Name, onList.Count, onList);
        }));
    }

    private static List<PlaylistMatch> ByName(IEnumerable<PlaylistMatch> matches)
        => matches.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Id).ToList();

    private static TrackRef ToTrack(Audio track) => new(track.Id, track.Name, track.Album, track.Artists);
}
