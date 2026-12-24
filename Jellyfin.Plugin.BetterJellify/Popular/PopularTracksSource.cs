using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BetterJellify.Popular;

/// <summary>A recording on ListenBrainz's list of an artist's most listened to.</summary>
public record TopRecording(
    [property: JsonPropertyName("recording_mbid")] string? Mbid,
    [property: JsonPropertyName("recording_name")] string? Name,
    [property: JsonPropertyName("total_listen_count")] long? ListenCount);

/// <summary>ListenBrainz's answer to a lookup by artist name and title.</summary>
public record LookupMatch(
    [property: JsonPropertyName("artist_credit_name")] string? ArtistName,
    [property: JsonPropertyName("artist_mbids")] IReadOnlyList<Guid>? ArtistMbids);

/// <summary>Why popular tracks could not be fetched.</summary>
public class PopularTracksException : Exception
{
    public PopularTracksException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Fetches from ListenBrainz, keeping answers on disk. Only artist ids, names and a few song titles are sent.
/// </summary>
public sealed partial class PopularTracksSource : IDisposable
{
    private const int Attempts = 3;
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(7);
    private static readonly TimeSpan FreshEmpty = TimeSpan.FromDays(1);

    // ListenBrainz requires "name/version ( contact )" and may block requests without it.
    private static readonly string UserAgent =
        $"BetterJellify/{typeof(PopularTracksSource).Assembly.GetName().Version} ( https://github.com/Jellify-Music/Better-jellify )";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PopularTracksSource> _logger;
    private readonly string _cacheDirectory;

    // ListenBrainz asks for no more than one request a second.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastRequest;

    public PopularTracksSource(IHttpClientFactory httpClientFactory, IApplicationPaths applicationPaths, ILogger<PopularTracksSource> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _cacheDirectory = Path.Combine(applicationPaths.CachePath, "betterjellify", "popular");
    }

    /// <summary>Gets an artist's most listened to recordings, most popular first.</summary>
    public Task<IReadOnlyList<TopRecording>> GetTopRecordings(Guid artistMbid, CancellationToken cancellationToken)
        => Cached(
            "top-" + artistMbid.ToString("N"),
            async () =>
            {
                var json = await GetListenBrainz(
                    $"popularity/top-recordings-for-artist/{artistMbid:D}", cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Deserialize<List<TopRecording>>(json) ?? [];
            },
            cancellationToken);

    /// <summary>
    /// Identifies an artist by name. ListenBrainz looks a name up together with a song title, so a few
    /// titles the library holds are tried, which also tells artists who share a name apart.
    /// </summary>
    public async Task<Guid?> FindArtist(string name, IReadOnlyList<string> titles, CancellationToken cancellationToken)
    {
        var found = await Cached(
            "lookup-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant()))),
            async () =>
            {
                foreach (var title in titles)
                {
                    var json = await GetListenBrainz(
                        $"metadata/lookup/?artist_name={Uri.EscapeDataString(name)}&recording_name={Uri.EscapeDataString(title)}",
                        cancellationToken).ConfigureAwait(false);
                    var match = JsonSerializer.Deserialize<LookupMatch>(json);

                    if (match?.ArtistMbids is [var mbid, ..] && Credits(match, name))
                    {
                        return new List<Guid> { mbid };
                    }
                }

                return [];
            },
            cancellationToken).ConfigureAwait(false);
        return found.Count > 0 ? found[0] : null;
    }

    public void Dispose() => _gate.Dispose();

    // The lookup is fuzzy, so take only an artist actually called this: alone, or named first in a
    // credit shared by several artists, whose ids are in the same order.
    private static bool Credits(LookupMatch match, string name)
    {
        var key = TitleKey.For(name);
        var credit = match.ArtistName ?? string.Empty;
        return TitleKey.For(credit) == key
            || (match.ArtistMbids!.Count > 1 && TitleKey.For(Collaboration().Split(credit, 2)[0]) == key);
    }

    [GeneratedRegex(@"\s*(,|&|\+|\s(feat\.?|ft\.?|featuring|with|and|x|vs\.?)\s)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Collaboration();

    private async Task<IReadOnlyList<T>> Cached<T>(string key, Func<Task<List<T>>> fetch, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_cacheDirectory, key + ".json");
        var (kept, fresh) = await Read<T>(path, cancellationToken).ConfigureAwait(false);
        if (fresh)
        {
            return kept!;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Someone else may have fetched it while this request waited.
            (kept, fresh) = await Read<T>(path, cancellationToken).ConfigureAwait(false);
            if (fresh)
            {
                return kept!;
            }

            var found = await fetch().ConfigureAwait(false);
            Directory.CreateDirectory(_cacheDirectory);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(found), cancellationToken).ConfigureAwait(false);
            return found;
        }
        catch (Exception e) when (e is PopularTracksException or HttpRequestException or JsonException
            || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // An old answer is better than none. Failures are never cached.
            if (kept is not null)
            {
                _logger.LogWarning(e, "Using an old answer for {Key}", key);
                return kept;
            }

            throw e as PopularTracksException ?? new PopularTracksException("ListenBrainz could not be reached.", e);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<(List<T>? Value, bool Fresh)> Read<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (null, false);
        }

        try
        {
            var value = JsonSerializer.Deserialize<List<T>>(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
            return (value, value is not null && age < (value.Count == 0 ? FreshEmpty : Fresh));
        }
        catch (JsonException)
        {
            return (null, false);
        }
    }

    // Called with the gate held.
    private async Task<string> GetListenBrainz(string path, CancellationToken cancellationToken)
    {
        var token = Plugin.Instance?.Configuration.ListenBrainzToken?.Trim();
        if (string.IsNullOrEmpty(token))
        {
            throw new PopularTracksException("No ListenBrainz token is set on the Better Jellify dashboard page.");
        }

        var uri = new Uri("https://api.listenbrainz.org/1/" + path);
        for (var attempt = 1; ; attempt++)
        {
            var wait = _lastRequest + TimeSpan.FromSeconds(1.1) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);

            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            _lastRequest = DateTime.UtcNow;

            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new PopularTracksException("ListenBrainz rejected the token.");
            }

            // Rate limited or busy: worth another try.
            if (attempt >= Attempts || response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
            {
                throw new PopularTracksException(string.Format(
                    CultureInfo.InvariantCulture, "ListenBrainz answered {0}.", (int)response.StatusCode));
            }

            // ListenBrainz says how long its rate limit window has left.
            var pause = response.Headers.TryGetValues("X-RateLimit-Reset-In", out var values)
                && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                && response.StatusCode == HttpStatusCode.TooManyRequests
                    ? Math.Min(seconds, 30)
                    : 2 * attempt;
            await Task.Delay(TimeSpan.FromSeconds(pause), cancellationToken).ConfigureAwait(false);
        }
    }
}
