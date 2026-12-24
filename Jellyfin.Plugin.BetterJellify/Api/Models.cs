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

/// <summary>One letter of a letter index: where its items start in the sorted list, and how many there are.</summary>
public record LetterEntry(string Letter, int StartIndex, int Count);

/// <summary>Letter index response.</summary>
public record LetterIndexResult(int TotalRecordCount, string SortBy, IReadOnlyList<LetterEntry> Letters);

/// <summary>Plugin version and features.</summary>
public record PluginInfoResult(string Version, IReadOnlyList<string> Features);

/// <summary>A library track that is popular. Rank is its place on ListenBrainz's list, so there can be gaps.</summary>
public record PopularTrack(int Rank, Guid Id, string Name, string? Album, IReadOnlyList<string> Artists, long? ListenCount);

/// <summary>Popular tracks response. MatchedBy is "tag", "name", or null when the artist could not be identified.</summary>
public record PopularTracksResult(Guid ArtistId, string Name, Guid? ArtistMbid, string? MatchedBy, IReadOnlyList<PopularTrack> Tracks);
