# Better Jellify

A Jellyfin plugin that adds features the server doesn't offer on its own, to help [Jellify](https://github.com/Jellify-Music) perform better. Any client can use them.

So far:

- **Which playlists is this song on?**
- **Which playlists is this artist on**, and with which tracks?
- **What's new from the artists I favourite?**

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

### Finding IDs

Use Jellyfin's own search: `GET /Items?searchTerm=...&includeItemTypes=Audio&recursive=true&userId=...` for songs, and `GET /Artists?searchTerm=...&userId=...` for artists.

### Example

    curl -H 'Authorization: MediaBrowser Token="YOUR_TOKEN"' \
      'http://your-server:8096/BetterJellify/NewMusic?userId=USER_ID&by=added&days=30'

## Install

1. Build the zip with `./package.sh` (see below).
2. Create `<jellyfin config>/plugins/Better Jellify_0.1.0.0/` and unzip it there.
3. Make sure the Jellyfin user can read and write that folder.
4. Restart Jellyfin.

## Build from source

You need Docker. `./build.sh` puts the plugin in `dist/`, and `./package.sh` also makes the release zip.

## Things to know

- A song is matched by its library item, so another copy of the same recording (on a compilation, say) counts as a different song.
- Release dates are used as Jellyfin holds them. A file tagged with only a year counts as 1 January.
- The artist lookup relies on Jellyfin loading playlist contents along with playlists, so retest after upgrading Jellyfin.

## Testing

Both scripts run against a live server with an API key, and only read from it.

    JF_URL=http://your-server:8096 JF_KEY=... python3 tests/live_test.py
    JF_URL=http://your-server:8096 JF_KEY=... python3 tests/bench.py timings.json

`live_test.py` checks the plugin's answers against Jellyfin's own endpoints. `bench.py` times the playlist lookups.

## Licence

[GPL-3.0](LICENSE)
