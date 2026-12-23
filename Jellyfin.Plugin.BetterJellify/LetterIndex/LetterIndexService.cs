using System.Collections.Concurrent;
using System.Diagnostics;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Jellyfin.Plugin.BetterJellify.Api;

namespace Jellyfin.Plugin.BetterJellify.LetterIndex;

/// <summary>Builds letter indexes and keeps them until the library, the user or their favourites change.</summary>
public sealed class LetterIndexService : IDisposable
{
    private const int MaxCachedIndexes = 1024;

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly ILogger<LetterIndexService> _logger;
    private readonly ConcurrentDictionary<CacheKey, LetterIndexResult> _cache = new();
    private long _generation;

    public LetterIndexService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        IDbContextFactory<JellyfinDbContext> dbProvider,
        ILogger<LetterIndexService> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _dbProvider = dbProvider;
        _logger = logger;

        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;
        _userManager.OnUserUpdated += OnUserUpdated;
        _userDataManager.UserDataSaved += OnUserDataSaved;
    }

    /// <summary>The index of the list that GET /Items, or /Artists/AlbumArtists for artists, returns for the same parameters.</summary>
    public LetterIndexResult Get(User user, BaseItem? parent, BaseItemKind kind, ItemSortBy sortBy, bool? isFavorite)
    {
        var key = new CacheKey(user.Id, parent?.Id ?? Guid.Empty, kind, sortBy, isFavorite);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var generation = Interlocked.Read(ref _generation);
        var clock = Stopwatch.StartNew();
        var ids = OrderedIds(user, parent, kind, sortBy, isFavorite);
        var (letters, fullScan) = LetterIndexBuilder.Build(ids, sortBy, _dbProvider);
        var result = new LetterIndexResult(ids.Count, sortBy.ToString(), letters);
        _logger.LogDebug(
            "Letter index of {Count} {Kind} by {SortBy} built in {Elapsed} ms{FullScan}",
            ids.Count,
            kind,
            sortBy,
            clock.ElapsedMilliseconds,
            fullScan ? " (keys out of letter order, read them all)" : string.Empty);

        // Keep it only if nothing changed while it was built.
        if (Interlocked.Read(ref _generation) == generation)
        {
            if (_cache.Count >= MaxCachedIndexes)
            {
                _cache.Clear();
            }

            _cache[key] = result;
        }

        return result;
    }

    // The same query as GET /Items with recursive=true, or /Artists/AlbumArtists, asking only for ids.
    private IReadOnlyList<Guid> OrderedIds(User user, BaseItem? parent, BaseItemKind kind, ItemSortBy sortBy, bool? isFavorite)
    {
        var query = new InternalItemsQuery(user)
        {
            Recursive = true,
            OrderBy = [(sortBy, SortOrder.Ascending)],
            IsFavorite = isFavorite,
            DtoOptions = new DtoOptions(false) { EnableImages = false }
        };

        var blockedUnrated = user.GetPreferenceValues<UnratedItem>(PreferenceKind.BlockUnratedItems);
        if (blockedUnrated is not null)
        {
            query.BlockUnratedItems = blockedUnrated;
        }

        if (kind == BaseItemKind.MusicArtist)
        {
            if (parent is not null)
            {
                query.AncestorIds = [parent.Id];
            }

            return _libraryManager.GetAlbumArtists(query).Items.Select(i => i.Item.Id).ToList();
        }

        query.IncludeItemTypes = [kind];
        query.ParentId = parent?.Id ?? Guid.Empty;

        // GetItemIds does not scope the query to the library on its own. GetCount scopes it exactly as
        // GET /Items does (the library's top parents, or the user's libraries without a parent, and the
        // user's access rules), and leaves that scope on the query for GetItemIds to use.
        _libraryManager.GetCount(query);
        return _libraryManager.GetItemIds(query);
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e) => InvalidateAll();

    private void OnUserUpdated(object? sender, Jellyfin.Data.Events.GenericEventArgs<User> e) =>
        Invalidate(key => key.UserId.Equals(e.Argument.Id));

    // Playback progress also saves user data, so only indexes filtered by favourites are dropped.
    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e) =>
        Invalidate(key => key.IsFavorite.HasValue && key.UserId.Equals(e.UserId));

    private void InvalidateAll()
    {
        Interlocked.Increment(ref _generation);
        _cache.Clear();
    }

    private void Invalidate(Func<CacheKey, bool> match)
    {
        Interlocked.Increment(ref _generation);
        foreach (var key in _cache.Keys.Where(match).ToList())
        {
            _cache.TryRemove(key, out _);
        }
    }

    public void Dispose()
    {
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemUpdated -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
        _userManager.OnUserUpdated -= OnUserUpdated;
        _userDataManager.UserDataSaved -= OnUserDataSaved;
    }

    private readonly record struct CacheKey(Guid UserId, Guid ParentId, BaseItemKind Kind, ItemSortBy SortBy, bool? IsFavorite);
}
