using System.Diagnostics;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.BetterJellify.Api;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BetterJellify.LetterIndex;

/// <summary>Builds letter indexes and keeps them until the music library, the user or their favourites change.</summary>
/// <remarks>Created on the first letter index request, so it adds nothing to server startup.</remarks>
public sealed class LetterIndexService : IDisposable
{
    private const int MaxCachedIndexes = 1024;

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IItemQueryHelpers _queryHelpers;
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly ILogger<LetterIndexService> _logger;

    // Each entry is built once, by whichever request gets there first; others wait for it.
    private readonly Dictionary<CacheKey, Lazy<LetterIndexResult>> _cache = [];
    private readonly Lock _lock = new();

    public LetterIndexService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        IItemQueryHelpers queryHelpers,
        IDbContextFactory<JellyfinDbContext> dbProvider,
        ILogger<LetterIndexService> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _queryHelpers = queryHelpers;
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
        Lazy<LetterIndexResult> entry;
        lock (_lock)
        {
            if (!_cache.TryGetValue(key, out entry!))
            {
                if (_cache.Count >= MaxCachedIndexes)
                {
                    _cache.Clear();
                }

                entry = new Lazy<LetterIndexResult>(() => Build(user, parent, kind, sortBy, isFavorite), LazyThreadSafetyMode.ExecutionAndPublication);
                _cache[key] = entry;
            }
        }

        try
        {
            return entry.Value;
        }
        catch
        {
            // Don't keep a failure: the next request builds again.
            lock (_lock)
            {
                if (_cache.TryGetValue(key, out var current) && current == entry)
                {
                    _cache.Remove(key);
                }
            }

            throw;
        }
    }

    private LetterIndexResult Build(User user, BaseItem? parent, BaseItemKind kind, ItemSortBy sortBy, bool? isFavorite)
    {
        var clock = Stopwatch.StartNew();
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

        using var db = _dbProvider.CreateDbContext();
        IReadOnlyList<LetterEntry> letters;
        int total;
        if (kind == BaseItemKind.MusicArtist)
        {
            // Album artists come from their own query, which a plugin can only run whole. The list is
            // small next to tracks, so read its ids in order (without loading the artists) and their keys.
            if (parent is not null)
            {
                query.AncestorIds = [parent.Id];
            }

            query.SkipDeserialization = true;
            var ids = _libraryManager.GetAlbumArtists(query).Items.Select(i => i.Item.Id).ToList();
            letters = LetterIndexBuilder.FromOrderedIds(db, ids, sortBy);
            total = ids.Count;
        }
        else
        {
            query.IncludeItemTypes = [kind];
            query.ParentId = parent?.Id ?? Guid.Empty;

            // Scope the query to the library, or to the user's libraries, and apply the user's access
            // rules, exactly as GET /Items does. GetItemsResult does that to the query it is given; with
            // Limit = 0 and no total it reads no rows.
            query.Limit = 0;
            query.EnableTotalRecordCount = false;
            _libraryManager.GetItemsResult(query);
            query.Limit = null;

            _queryHelpers.PrepareFilterQuery(query);
            var items = _queryHelpers.TranslateQuery(_queryHelpers.PrepareItemQuery(db, query), db, query);
            letters = LetterIndexBuilder.FromQuery(db, items, sortBy, out total);
        }

        _logger.LogDebug(
            "Letter index of {Count} {Kind} by {SortBy} built in {Elapsed} ms",
            total,
            kind,
            sortBy,
            clock.ElapsedMilliseconds);
        return new LetterIndexResult(total, sortBy.ToString(), letters);
    }

    // A scan updates every item it touches, so only music items, and libraries themselves, count.
    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Audio or MusicAlbum or MusicArtist or ICollectionFolder or UserView)
        {
            Invalidate(_ => true);
        }
    }

    private void OnUserUpdated(object? sender, GenericEventArgs<User> e) =>
        Invalidate(key => key.UserId.Equals(e.Argument.Id));

    // Playback saves user data all the time, but only these reasons can change a favourite.
    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (e.SaveReason is UserDataSaveReason.UpdateUserRating or UserDataSaveReason.UpdateUserData or UserDataSaveReason.Import)
        {
            Invalidate(key => key.IsFavorite.HasValue && key.UserId.Equals(e.UserId));
        }
    }

    // A build already running for a removed entry still answers its own request, but isn't kept.
    private void Invalidate(Func<CacheKey, bool> match)
    {
        lock (_lock)
        {
            foreach (var key in _cache.Keys.Where(match).ToList())
            {
                _cache.Remove(key);
            }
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
