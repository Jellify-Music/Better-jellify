using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Microsoft.EntityFrameworkCore;

using Jellyfin.Plugin.BetterJellify.Api;

namespace Jellyfin.Plugin.BetterJellify.LetterIndex;

/// <summary>
/// Finds where each letter starts in a list that is already in the server's order.
/// </summary>
/// <remarks>
/// The database sorts by a stored key (CleanName for Name, SortName for SortName), so the letters
/// of the keys come in alphabetical order along the list. That lets a binary search find each
/// letter's start while reading only the keys of the items it probes: about 27 x log2(n) of them,
/// fetched in at most log2(n) small batches, instead of one key per item.
/// </remarks>
internal static class LetterIndexBuilder
{
    // Ranks: 0 is '#' before 'a' (digits, punctuation, empty), 1 to 26 are A to Z, 27 is '#' after 'z'.
    private const int TailRank = 27;

    // Extra evenly spaced probes that confirm the letters really are in order before trusting the search.
    private const int Samples = 256;

    private const int FullScanBatch = 1000;

    /// <summary>The letter rank of a sort key, from its first character.</summary>
    internal static int Rank(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return 0;
        }

        var c = char.ToLowerInvariant(key[0]);
        return c < 'a' ? 0 : c <= 'z' ? c - 'a' + 1 : TailRank;
    }

    /// <summary>Builds the index of <paramref name="orderedIds"/>, which must be in the server's order for <paramref name="sortBy"/>.</summary>
    /// <returns>The letters, and whether every key had to be read because the keys were not in letter order.</returns>
    public static (IReadOnlyList<LetterEntry> Letters, bool FullScan) Build(
        IReadOnlyList<Guid> orderedIds,
        ItemSortBy sortBy,
        IDbContextFactory<JellyfinDbContext> dbProvider)
    {
        var n = orderedIds.Count;
        if (n == 0)
        {
            return ([], false);
        }

        using var db = dbProvider.CreateDbContext();
        var ranks = new Dictionary<int, int>();

        void Fetch(IEnumerable<int> positions)
        {
            var wanted = positions.Where(p => !ranks.ContainsKey(p)).Distinct().ToList();
            if (wanted.Count == 0)
            {
                return;
            }

            var keys = Keys(db, wanted.Select(p => orderedIds[p]).Distinct().ToList(), sortBy);
            foreach (var p in wanted)
            {
                ranks[p] = Rank(keys.GetValueOrDefault(orderedIds[p]));
            }
        }

        // starts[t] becomes the first position whose rank is at least t, for t = 1 to 27.
        var lo = new int[TailRank + 1];
        var hi = new int[TailRank + 1];
        Array.Fill(hi, n);
        while (true)
        {
            var pending = Enumerable.Range(1, TailRank).Where(t => lo[t] < hi[t]).ToList();
            if (pending.Count == 0)
            {
                break;
            }

            Fetch(pending.Select(t => (lo[t] + hi[t]) / 2));
            foreach (var t in pending)
            {
                var mid = (lo[t] + hi[t]) / 2;
                if (ranks[mid] >= t)
                {
                    hi[t] = mid;
                }
                else
                {
                    lo[t] = mid + 1;
                }
            }
        }

        Fetch(Enumerable.Range(0, Samples).Select(i => (int)((long)i * (n - 1) / Math.Max(Samples - 1, 1))));
        var probed = ranks.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
        if (probed.Zip(probed.Skip(1)).Any(pair => pair.First > pair.Second))
        {
            // A database that orders differently, or keys in mixed case: count every key instead.
            return (FullScan(db, orderedIds, sortBy), true);
        }

        var starts = lo;
        var letters = new List<LetterEntry>();
        var head = starts[1];
        var tail = n - starts[TailRank];
        if (head + tail > 0)
        {
            letters.Add(new LetterEntry("#", head > 0 ? 0 : starts[TailRank], head + tail));
        }

        for (var t = 1; t <= 26; t++)
        {
            var next = t == 26 ? starts[TailRank] : starts[t + 1];
            if (next > starts[t])
            {
                letters.Add(new LetterEntry(((char)('A' + t - 1)).ToString(), starts[t], next - starts[t]));
            }
        }

        return (letters, false);
    }

    private static IReadOnlyList<LetterEntry> FullScan(JellyfinDbContext db, IReadOnlyList<Guid> orderedIds, ItemSortBy sortBy)
    {
        var first = new int[TailRank + 1];
        var count = new int[TailRank + 1];
        Array.Fill(first, -1);
        for (var offset = 0; offset < orderedIds.Count; offset += FullScanBatch)
        {
            var batch = orderedIds.Skip(offset).Take(FullScanBatch).ToList();
            var keys = Keys(db, batch, sortBy);
            for (var i = 0; i < batch.Count; i++)
            {
                var rank = Rank(keys.GetValueOrDefault(batch[i]));
                rank = rank == TailRank ? 0 : rank;
                count[rank]++;
                if (first[rank] < 0)
                {
                    first[rank] = offset + i;
                }
            }
        }

        var letters = new List<LetterEntry>();
        for (var r = 0; r <= 26; r++)
        {
            if (count[r] > 0)
            {
                letters.Add(new LetterEntry(r == 0 ? "#" : ((char)('A' + r - 1)).ToString(), first[r], count[r]));
            }
        }

        return letters;
    }

    // The column the database sorts by for each order: see OrderMapper in Jellyfin.Server.Implementations.
    private static Dictionary<Guid, string?> Keys(JellyfinDbContext db, List<Guid> ids, ItemSortBy sortBy)
    {
        var items = db.BaseItems.AsNoTracking().Where(e => ids.Contains(e.Id));
        return sortBy == ItemSortBy.Name
            ? items.Select(e => new { e.Id, Key = e.CleanName }).ToDictionary(e => e.Id, e => e.Key)
            : items.Select(e => new { e.Id, Key = e.SortName }).ToDictionary(e => e.Id, e => e.Key);
    }
}
