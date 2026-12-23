using System.Linq.Expressions;
using System.Reflection;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.BetterJellify.Api;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Plugin.BetterJellify.LetterIndex;

/// <summary>Works out where each letter starts in a list sorted by a stored key.</summary>
/// <remarks>
/// The list is sorted by CleanName for Name and by SortName for SortName (OrderMapper in
/// Jellyfin.Server.Implementations). An item's position is the number of items whose key sorts
/// before it, so where a letter starts is the number of keys below that letter. The database
/// counts those itself, for every letter in one pass, with the same comparison its ORDER BY uses.
/// </remarks>
internal static class LetterIndexBuilder
{
    // The first keys of each letter's range: "a" to "z", then "{", the character after "z".
    private static readonly string[] Bounds = [.. Enumerable.Range(0, 27).Select(i => ((char)('a' + i)).ToString())];

    /// <summary>Counts letters over the filtered items of one list, in a single query.</summary>
    public static IReadOnlyList<LetterEntry> FromQuery(
        JellyfinDbContext db,
        IQueryable<BaseItemEntity> items,
        ItemSortBy sortBy,
        out int total)
    {
        var rows = sortBy == ItemSortBy.Name
            ? items.Select(e => new KeyRow { Id = e.Id, Key = e.CleanName })
            : items.Select(e => new KeyRow { Id = e.Id, Key = e.SortName });

        // Distinct, as GET /Items applies to music items (BaseItemRepository.ApplyGroupingFilter).
        var counts = rows.Distinct().GroupBy(_ => 1).Select(CountsSelector()).FirstOrDefault() ?? new LetterCounts();
        total = counts.Total;

        var below = Enumerable.Range(0, Bounds.Length).Select(counts.Below).ToArray();
        return Letters(counts.Total, counts.Nulls, NullsFirst(db), below);
    }

    /// <summary>Counts letters by reading the key of every item, for lists that come as ids in order.</summary>
    public static IReadOnlyList<LetterEntry> FromOrderedIds(JellyfinDbContext db, IReadOnlyList<Guid> orderedIds, ItemSortBy sortBy)
    {
        var keys = new Dictionary<Guid, string?>(orderedIds.Count);
        foreach (var chunk in orderedIds.Chunk(5000))
        {
            var items = db.BaseItems.AsNoTracking().Where(e => chunk.Contains(e.Id));
            var rows = sortBy == ItemSortBy.Name
                ? items.Select(e => new KeyRow { Id = e.Id, Key = e.CleanName })
                : items.Select(e => new KeyRow { Id = e.Id, Key = e.SortName });
            foreach (var row in rows)
            {
                keys[row.Id] = row.Key;
            }
        }

        var first = new Dictionary<string, int>();
        var count = new Dictionary<string, int>();
        for (var i = 0; i < orderedIds.Count; i++)
        {
            var letter = LetterOf(keys.GetValueOrDefault(orderedIds[i]));
            first.TryAdd(letter, i);
            count[letter] = count.GetValueOrDefault(letter) + 1;
        }

        return [.. first.OrderBy(kv => kv.Key == "#" ? "" : kv.Key, StringComparer.Ordinal)
            .Select(kv => new LetterEntry(kv.Key, kv.Value, count[kv.Key]))];
    }

    /// <summary>The letter of a key: A to Z from its first character, otherwise #.</summary>
    internal static string LetterOf(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return "#";
        }

        var c = char.ToLowerInvariant(key[0]);
        return c is >= 'a' and <= 'z' ? char.ToUpperInvariant(c).ToString() : "#";
    }

    /// <summary>Turns counts of keys below each bound into letter ranges.</summary>
    /// <param name="total">Items in the list.</param>
    /// <param name="nulls">Items without a key, which no comparison counts.</param>
    /// <param name="nullsFirst">Whether the database sorts items without a key first (SQLite) or last (PostgreSQL).</param>
    /// <param name="below">For each of "a" to "z" and "{", how many keys sort below it.</param>
    internal static IReadOnlyList<LetterEntry> Letters(int total, int nulls, bool nullsFirst, int[] below)
    {
        var offset = nullsFirst ? nulls : 0;
        var start = below.Select(b => b + offset).ToArray();
        var letters = new List<LetterEntry>();

        // '#' covers keys before "a" and from "{" on (digits, punctuation, other scripts) and items without a key.
        var head = start[0];
        var tail = total - start[26];
        if (head + tail > 0)
        {
            letters.Add(new LetterEntry("#", head > 0 ? 0 : start[26], head + tail));
        }

        for (var i = 0; i < 26; i++)
        {
            if (start[i + 1] > start[i])
            {
                letters.Add(new LetterEntry(((char)('A' + i)).ToString(), start[i], start[i + 1] - start[i]));
            }
        }

        return letters;
    }

    private static bool NullsFirst(JellyfinDbContext db) =>
        db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true;

    // g => new LetterCounts { Total = g.Count(), Nulls = g.Count(r => r.Key == null), B0 = g.Count(r => string.Compare(r.Key, "a") < 0), ... }
    private static Expression<Func<IGrouping<int, KeyRow>, LetterCounts>> CountsSelector()
    {
        var group = Expression.Parameter(typeof(IGrouping<int, KeyRow>), "g");
        var count = typeof(Enumerable).GetMethods()
            .Single(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 2)
            .MakeGenericMethod(typeof(KeyRow));
        var compare = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;

        Expression CountWhere(Func<Expression, Expression> predicate)
        {
            var row = Expression.Parameter(typeof(KeyRow), "r");
            var key = Expression.Property(row, nameof(KeyRow.Key));
            return Expression.Call(count, group, Expression.Lambda<Func<KeyRow, bool>>(predicate(key), row));
        }

        var bindings = new List<MemberBinding>
        {
            Expression.Bind(typeof(LetterCounts).GetProperty(nameof(LetterCounts.Total))!, Expression.Call(
                typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 1).MakeGenericMethod(typeof(KeyRow)),
                group)),
            Expression.Bind(typeof(LetterCounts).GetProperty(nameof(LetterCounts.Nulls))!, CountWhere(key => Expression.Equal(key, Expression.Constant(null, typeof(string))))),
        };
        for (var i = 0; i < Bounds.Length; i++)
        {
            var bound = Bounds[i];
            bindings.Add(Expression.Bind(
                typeof(LetterCounts).GetProperty("B" + i, BindingFlags.Public | BindingFlags.Instance)!,
                CountWhere(key => Expression.LessThan(
                    Expression.Call(compare, key, Expression.Constant(bound)),
                    Expression.Constant(0)))));
        }

        return Expression.Lambda<Func<IGrouping<int, KeyRow>, LetterCounts>>(
            Expression.MemberInit(Expression.New(typeof(LetterCounts)), bindings), group);
    }

    private sealed class KeyRow
    {
        public Guid Id { get; init; }

        public string? Key { get; init; }
    }

    private sealed class LetterCounts
    {
        public int Total { get; set; }

        public int Nulls { get; set; }

        public int B0 { get; set; }

        public int B1 { get; set; }

        public int B2 { get; set; }

        public int B3 { get; set; }

        public int B4 { get; set; }

        public int B5 { get; set; }

        public int B6 { get; set; }

        public int B7 { get; set; }

        public int B8 { get; set; }

        public int B9 { get; set; }

        public int B10 { get; set; }

        public int B11 { get; set; }

        public int B12 { get; set; }

        public int B13 { get; set; }

        public int B14 { get; set; }

        public int B15 { get; set; }

        public int B16 { get; set; }

        public int B17 { get; set; }

        public int B18 { get; set; }

        public int B19 { get; set; }

        public int B20 { get; set; }

        public int B21 { get; set; }

        public int B22 { get; set; }

        public int B23 { get; set; }

        public int B24 { get; set; }

        public int B25 { get; set; }

        public int B26 { get; set; }

        public int Below(int i) => (int)typeof(LetterCounts).GetProperty("B" + i)!.GetValue(this)!;
    }
}
