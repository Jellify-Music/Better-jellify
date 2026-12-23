using System.ComponentModel.DataAnnotations;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>New music in the library by the artists a user favourites.</summary>
public class NewMusicController : BetterJellifyControllerBase
{
    private const string VariousArtists = "Various Artists";

    private readonly ILibraryManager _libraryManager;

    public NewMusicController(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IAuthorizationContext authorizationContext)
        : base(userManager, authorizationContext)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>Gets recent releases, or recent additions, by favourite artists, newest first.</summary>
    /// <param name="userId">The user; required with an API key.</param>
    /// <param name="days">How far back to look.</param>
    /// <param name="by">"released" uses the release date, "added" the date added to the library.</param>
    /// <param name="limit">Maximum releases to return.</param>
    [HttpGet("NewMusic")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<NewMusicResult>> GetNewMusic(
        [FromQuery] Guid? userId,
        [FromQuery, Range(1, 36500)] int days = 90,
        [FromQuery, RegularExpression("^(released|added)$")] string by = "released",
        [FromQuery, Range(1, 500)] int limit = 50)
    {
        var (user, error) = await ResolveUser(userId).ConfigureAwait(false);
        if (user is null)
        {
            return error!;
        }

        var favourites = FavouriteArtists(user);
        if (favourites.Count == 0)
        {
            // An empty ArtistIds filter would match the whole library.
            return new NewMusicResult(days, by, 0, 0, []);
        }

        var since = DateTime.UtcNow.AddDays(-days);
        var query = new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Audio],
            ArtistIds = [.. favourites.Keys],
            Recursive = true,
            DtoOptions = new DtoOptions(true)
        };

        if (by == "added")
        {
            query.MinDateCreated = since;
        }
        else
        {
            query.MinPremiereDate = since;
        }

        var names = favourites.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var releases = _libraryManager.GetItemList(query)
            .OfType<Audio>()
            .GroupBy(t => t.AlbumEntity?.Id ?? t.Id)
            .Select(g => ToRelease(g.ToList(), names))
            .OrderByDescending(r => by == "added" ? r.Added : r.ReleaseDate)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new NewMusicResult(days, by, favourites.Count, releases.Count, releases.Take(limit).ToList());
    }

    private static NewRelease ToRelease(List<Audio> tracks, HashSet<string> favouriteNames)
    {
        var album = tracks[0].AlbumEntity;
        var ordered = tracks.OrderBy(t => t.ParentIndexNumber).ThenBy(t => t.IndexNumber).ToList();
        return new NewRelease(
            album?.Id,
            album?.Name ?? tracks[0].Name,
            tracks[0].AlbumArtists.FirstOrDefault(),
            tracks.Max(t => t.PremiereDate),
            tracks.Max(t => t.DateCreated),
            tracks.SelectMany(t => t.Artists.Concat(t.AlbumArtists))
                .Where(favouriteNames.Contains)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            ordered.Select(t => new TrackRef(t.Id, t.Name, t.Album, t.Artists)).ToList());
    }

    // Favourite artists, plus the artists of favourite songs and the album artists of favourite albums.
    private Dictionary<Guid, string> FavouriteArtists(User user)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.MusicArtist, BaseItemKind.MusicAlbum, BaseItemKind.Audio],
            IsFavorite = true,
            Recursive = true,
            DtoOptions = new DtoOptions(true)
        });

        var artists = items.OfType<MusicArtist>().ToDictionary(a => a.Id, a => a.Name);

        var names = items.OfType<Audio>().SelectMany(s => s.Artists.Concat(s.AlbumArtists))
            .Concat(items.OfType<MusicAlbum>().SelectMany(a => a.AlbumArtists))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var matches in _libraryManager.GetArtists(names).Values)
        {
            foreach (var artist in matches)
            {
                artists[artist.Id] = artist.Name;
            }
        }

        // Favouriting one compilation track must not pull in every compilation.
        foreach (var (id, name) in artists.ToList())
        {
            if (name.Equals(VariousArtists, StringComparison.OrdinalIgnoreCase))
            {
                artists.Remove(id);
            }
        }

        return artists;
    }
}
