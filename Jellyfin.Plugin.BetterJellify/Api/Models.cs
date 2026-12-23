namespace Jellyfin.Plugin.BetterJellify.Api;

/// <summary>A track that caused a playlist to match.</summary>
public record TrackRef(Guid Id, string Name, string? Album, IReadOnlyList<string> Artists);

/// <summary>A playlist containing the requested song or artist.</summary>
public record PlaylistMatch(Guid Id, string Name, int MatchCount, IReadOnlyList<TrackRef> Tracks);

/// <summary>Lookup response.</summary>
public record LookupResult(Guid ItemId, string Name, IReadOnlyList<PlaylistMatch> Playlists);

/// <summary>A release by one or more favourite artists. Tracks without an album form their own entry.</summary>
public record NewRelease(
    Guid? AlbumId,
    string Name,
    string? AlbumArtist,
    DateTime? ReleaseDate,
    DateTime Added,
    IReadOnlyList<string> FavouriteArtists,
    IReadOnlyList<TrackRef> Tracks);

/// <summary>New music response.</summary>
public record NewMusicResult(int Days, string By, int FavouriteArtistCount, int TotalReleases, IReadOnlyList<NewRelease> Releases);
