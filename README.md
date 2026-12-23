# Better Jellify

A Jellyfin plugin that adds features the server doesn't offer on its own, to help [Jellify](https://github.com/Jellify-Music) perform better. Any client can use them.

The aim is to iterate faster. A plugin can ship and change much sooner than the Jellyfin server, so new features land here first, get tried in Jellify and other clients, and the ones that prove useful are then proposed upstream to Jellyfin.

So far:

- **Which playlists is this song on?**
- **Which playlists is this artist on**, and with which tracks?
- **What's new from the artists I favourite?**
- **Where does each letter start in my library?** An A to Z bar can jump straight to a letter with one request.

It uses only the data already in your Jellyfin server. It makes no calls to outside services, and it only reads your library.

Built for **Jellyfin 12.4**.

## Where you'll see it

- **The HTTP API** below, for apps, scripts and bots.
- **Dashboard > Better Jellify**, a basic search page for administrators.

A server plugin can't add screens to an app. Jellify or any other client shows these features only once it calls the API.

## API

All endpoints are under `/BetterJellify` and use normal Jellyfin authentication:

    Authorization: MediaBrowser Token="<access token or API key>"

Results include only what the user is allowed to see.

| Parameter | Applies to | Meaning |
|---|---|---|
| `userId` | all endpoints | Whose view to use. Defaults to the caller. Required with an API key. Only administrators and API keys can name another user. |

| Status | Meaning |
|---|---|
| 400 | Invalid parameter, or an API key used without `userId` |
| 401 | Missing or invalid token |
| 403 | A non-administrator asked for another user |
| 404 | Unknown song, artist or user, or one the user can't see |

### `GET /BetterJellify/Info`

Whether the plugin is installed, and what this version can do. Any signed-in user can call it, unlike Jellyfin's own plugin list, which is for administrators. A server without the plugin answers 404.

```json
{
  "Version": "0.2.0.0",
  "Features": ["SongPlaylists", "ArtistPlaylists", "NewMusic", "LetterIndex"]
}
```

Each feature is named after its endpoint. Check for the one you need, since older versions lack newer ones.

### `GET /BetterJellify/Songs/{songId}/Playlists`

The playlists that contain a track, sorted by name.

```json
{
  "ItemId": "0f8fad5bd9cb469fa16570867728950e",
  "Name": "Example Song",
  "Playlists": [
    {
      "Id": "7c9e6679742540de944be07fc1f90ae7",
      "Name": "Road Trip",
      "MatchCount": 1,
      "Tracks": [
        { "Id": "0f8fad5bd9cb469fa16570867728950e", "Name": "Example Song", "Album": "Example Album", "Artists": ["Example Artist"] }
      ]
    }
  ]
}
```

### `GET /BetterJellify/Artists/{artistId}/Playlists`

The playlists that contain any track by the artist, as track artist or album artist. The response has the same shape as above. `Tracks` lists the artist's tracks on each playlist and `MatchCount` counts them.

### `GET /BetterJellify/NewMusic`

Recent music in your library by your favourite artists, grouped by album, newest first.

| Parameter | Default | Meaning |
|---|---|---|
| `by` | `released` | `released` uses the release date. `added` uses the date added to the library. |
| `days` | `90` | How far back to look (1 to 36500) |
| `limit` | `50` | Maximum releases to return (1 to 500) |

```json
{
  "Days": 90,
  "By": "released",
  "FavouriteArtistCount": 12,
  "TotalReleases": 1,
  "Releases": [
    {
      "AlbumId": "3f2504e04f8941d39a0c0305e82c3301",
      "Name": "Example Album",
      "AlbumArtist": "Example Artist",
      "ReleaseDate": "2026-11-20T00:00:00.0000000Z",
      "Added": "2026-11-21T09:30:00.0000000Z",
      "FavouriteArtists": ["Example Artist"],
      "Tracks": [
        { "Id": "0f8fad5bd9cb469fa16570867728950e", "Name": "Example Song", "Album": "Example Album", "Artists": ["Example Artist"] }
      ]
    }
  ]
}
```

A **favourite artist** is any of:

- an artist you've favourited
- an artist on a song you've favourited
- the album artist of an album you've favourited (not the album's guests)

"Various Artists" is ignored.

### `GET /BetterJellify/LetterIndex`

Where each letter starts in a sorted list of tracks, albums or album artists, and how many items it has. A client jumps to a letter with one request, `/Items?...&startIndex={StartIndex}`, instead of paging through everything before it. Jellyfin's own `nameStartsWith` and `nameLessThan` can't do this for tracks: they compare `SortName`, which for a track starts with its disc and track numbers, while the list is sorted by `CleanName`.

| Parameter | Default | Meaning |
|---|---|---|
| `includeItemTypes` | `Audio` | `Audio`, `MusicAlbum`, or `MusicArtist` (the `/Artists/AlbumArtists` list) |
| `sortBy` | `SortName` | `Name` or `SortName`, ascending. Jellify sorts tracks by `Name` |
| `parentId` | none | A music library. Without it, every library the user can see |
| `isFavorite` | none | Only favourites, or only the rest |

`StartIndex` is a position in the list that `/Items` (or `/Artists/AlbumArtists`) returns for the same user, library, type, sort and favourite filter. A letter is the first character of the sort key, so `À bientôt` sorted by `Name` counts as `A`. `#` covers everything before A and after Z: its `StartIndex` is the first of those items.

```json
{
  "TotalRecordCount": 50650,
  "SortBy": "Name",
  "Letters": [
    { "Letter": "#", "StartIndex": 0, "Count": 22200 },
    { "Letter": "A", "StartIndex": 22200, "Count": 665 },
    { "Letter": "S", "StartIndex": 39570, "Count": 5115 }
  ]
}
```

For tracks and albums it builds Jellyfin's own query for the list and asks the database, in one pass, how many sort keys fall below "a", "b" and so on up to "z". An item's position is the number of keys that sort before it, so those counts are where the letters start. The database compares the keys exactly as its `ORDER BY` does, so it sorts nothing and returns no items. The album artists list is much shorter, so the plugin reads its ids in order and their keys.

Each answer is kept until a music item, the user or (for `isFavorite`) their favourites change. Playback doesn't clear it. Two requests that miss the cache at the same time share one build. With 50,650 tracks the first request takes about 80 to 100 ms and later ones a few milliseconds.

### Finding IDs

Use Jellyfin's own search: `GET /Items?searchTerm=...&includeItemTypes=Audio&recursive=true&userId=...` for songs, and `GET /Artists?searchTerm=...&userId=...` for artists.

### Example

    curl -H 'Authorization: MediaBrowser Token="YOUR_TOKEN"' \
      'http://your-server:8096/BetterJellify/NewMusic?userId=USER_ID&by=added&days=30'

## Install

1. Build the zip with `./package.sh` (see below).
2. Create `<jellyfin config>/plugins/Better Jellify_0.2.0.0/` and unzip it there.
3. Make sure the Jellyfin user can read and write that folder.
4. Restart Jellyfin.

## Build from source

You need Docker. `./build.sh` puts the plugin in `dist/`, and `./package.sh` also makes the release zip.

## Things to know

- A song is matched by its library item, so another copy of the same recording (on a compilation, say) counts as a different song.
- Release dates are used as Jellyfin holds them. A file tagged with only a year counts as 1 January.
- The artist lookup relies on Jellyfin loading playlist contents along with playlists, so retest after upgrading Jellyfin.
- In the letter index, items without a sort key count as `#` and are placed first, as SQLite sorts them (last with PostgreSQL). Keys that start with an uppercase letter, which Jellyfin doesn't store for music, would also count as `#`.

## Testing

All three scripts run against a live server with an API key, and only read from it.

    JF_URL=http://your-server:8096 JF_KEY=... python3 tests/live_test.py
    JF_URL=http://your-server:8096 JF_KEY=... python3 tests/bench.py timings.json
    JF_URL=http://your-server:8096 JF_KEY=... python3 tests/letter_index_test.py

`live_test.py` checks the plugin's answers against Jellyfin's own endpoints. `bench.py` times the playlist lookups. `letter_index_test.py` pages through every list for every user and library and checks each letter's start and count.

## Licence

[GPL-3.0](LICENSE)
