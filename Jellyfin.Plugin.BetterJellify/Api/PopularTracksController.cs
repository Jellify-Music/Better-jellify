using System.ComponentModel.DataAnnotations;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.BetterJellify.Popular;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>An artist's popular tracks that are in the library. Nothing is saved to Jellyfin.</summary>
public class PopularTracksController : BetterJellifyControllerBase
{
    private const int TitlesToTry = 3;

    private readonly ILibraryManager _libraryManager;
    private readonly PopularTracksSource _source;

    public PopularTracksController(
        ILibraryManager libraryManager,
        PopularTracksSource source,
        IUserManager userManager,
        IAuthorizationContext authorizationContext)
        : base(userManager, authorizationContext)
    {
        _libraryManager = libraryManager;
        _source = source;
    }

    /// <summary>Gets an artist's most listened to tracks on ListenBrainz that the user has.</summary>
    /// <param name="artistId">The artist.</param>
    /// <param name="userId">The user; required with an API key.</param>
    /// <param name="limit">Maximum tracks to return.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    [HttpGet("Artists/{artistId}/PopularTracks")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PopularTracksResult>> GetPopularTracks(
        [FromRoute] Guid artistId,
        [FromQuery] Guid? userId,
        [FromQuery, Range(1, 100)] int limit = 20,
        CancellationToken cancellationToken = default)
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

        var tracks = TracksBy(user, artist);
        var empty = new PopularTracksResult(artist.Id, artist.Name, null, null, []);
        if (tracks.Count == 0 || artist.Name.Equals("Various Artists", StringComparison.OrdinalIgnoreCase))
        {
            return empty;
        }

        try
        {
            var mbid = TaggedMbid(artist);
            var matchedBy = "tag";
            if (mbid is null)
            {
                matchedBy = "name";
                mbid = await _source.FindArtist(artist.Name, SampleTitles(artist, tracks), cancellationToken).ConfigureAwait(false);
            }

            if (mbid is not { } id)
            {
                return empty;
            }

            var top = await _source.GetTopRecordings(id, cancellationToken).ConfigureAwait(false);
            return new PopularTracksResult(artist.Id, artist.Name, id, matchedBy, Match(artist, top, tracks, limit));
        }
        catch (PopularTracksException e)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, e.Message);
        }
    }

    // Some taggers put several ids in one field.
    private static Guid? TaggedMbid(MusicArtist artist)
        => artist.ProviderIds.TryGetValue("MusicBrainzArtist", out var value)
            && Guid.TryParse(value.Split('/', ';')[0].Trim(), out var mbid) ? mbid : null;

    // Titles to identify the artist by: songs they lead on, from their own releases first.
    private static List<string> SampleTitles(MusicArtist artist, List<Audio> tracks)
        => tracks
            .OrderBy(t => string.Equals(t.Artists.FirstOrDefault(), artist.Name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(t => t.AlbumArtists.Contains(artist.Name, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(t => t.PremiereDate ?? DateTime.MaxValue)
            .ThenBy(t => t.Id)
            .Select(t => t.Name)
            .DistinctBy(TitleKey.For)
            .Take(TitlesToTry)
            .ToList();

    private List<Audio> TracksBy(User user, MusicArtist artist)
        => _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = [BaseItemKind.Audio],
            ArtistIds = [artist.Id],
            Recursive = true,
            DtoOptions = new DtoOptions(true)
        }).OfType<Audio>().ToList();

    // One library track for each popular song, by recording id where tagged and by title otherwise.
    private static List<PopularTrack> Match(MusicArtist artist, IReadOnlyList<TopRecording> top, List<Audio> tracks, int limit)
    {
        // The preferred copy comes first: the artist's own release over a compilation, then the oldest.
        var preferred = tracks
            .OrderBy(t => t.AlbumArtists.Contains(artist.Name, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(t => t.PremiereDate ?? DateTime.MaxValue)
            .ThenBy(t => t.Id)
            .ToList();
        var byMbid = preferred
            .SelectMany(t => new[] { "MusicBrainzRecording", "MusicBrainzTrack" }
                .Select(key => (Id: t.ProviderIds.GetValueOrDefault(key), Track: t)))
            .Where(x => !string.IsNullOrEmpty(x.Id))
            .ToLookup(x => x.Id!, x => x.Track, StringComparer.OrdinalIgnoreCase);
        var byTitle = preferred.ToLookup(t => TitleKey.For(t.Name), StringComparer.Ordinal);

        var matched = new List<PopularTrack>();
        var songs = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<Guid>();
        for (var i = 0; i < top.Count && matched.Count < limit; i++)
        {
            // ListenBrainz can list one song several times, as separate recordings.
            var recording = top[i];
            if (string.IsNullOrEmpty(recording.Name) || songs.Contains(TitleKey.For(recording.Name)))
            {
                continue;
            }

            var key = TitleKey.For(recording.Name);
            var track = (recording.Mbid is null ? null : byMbid[recording.Mbid].FirstOrDefault()) ?? byTitle[key].FirstOrDefault();
            if (track is null || !used.Add(track.Id))
            {
                continue;
            }

            songs.Add(key);
            matched.Add(new PopularTrack(i + 1, track.Id, track.Name, track.Album, track.Artists, recording.ListenCount));
        }

        return matched;
    }
}
