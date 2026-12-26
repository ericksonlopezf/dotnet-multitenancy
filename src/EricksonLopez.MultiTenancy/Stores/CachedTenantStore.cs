// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Provides a caching decorator over an <see cref="ITenantStore{TTenant}"/> and <see cref="ITenantLookupStore{TTenant}"/> using <see cref="IMemoryCache"/>.
/// </summary>
/// <typeparam name="TTenant">The type of tenant metadata managed by this store.</typeparam>
public sealed class CachedTenantStore<TTenant> : ITenantLookupStore<TTenant>
    where TTenant : class, ITenantInfo
{
    private const int _stripeCount = 64;
    private const int _maxIdentifierLength = 256;

    private readonly ITenantStore<TTenant> _innerStore;
    private readonly IMemoryCache _cache;
    private readonly CachedTenantStoreOptions _options;
    private readonly SemaphoreSlim[] _stripedLocks;
    private readonly ConcurrentDictionary<TenantId, CancellationTokenSource> _tenantTokens;
    private readonly ConcurrentDictionary<string, TenantId> _identifierToTenantId;

    internal static SemaphoreSlim[] CreateStripedLocks()
    {
        var locks = new SemaphoreSlim[_stripeCount];
        for (var i = 0; i < _stripeCount; i++)
        {
            locks[i] = new SemaphoreSlim(1, 1);
        }

        return locks;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CachedTenantStore{TTenant}"/> class.
    /// </summary>
    /// <param name="innerStore">The underlying tenant store to decorate.</param>
    /// <param name="cache">The memory cache instance used to store tenant records.</param>
    /// <param name="options">The caching options configuration.</param>
    /// <exception cref="ArgumentNullException"><paramref name="innerStore"/> or <paramref name="cache"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Configured expiration or entry size options are non-positive.</exception>
    public CachedTenantStore(ITenantStore<TTenant> innerStore, IMemoryCache cache, IOptions<CachedTenantStoreOptions> options)
        : this(innerStore, cache, options, CreateStripedLocks(), new ConcurrentDictionary<TenantId, CancellationTokenSource>(), new ConcurrentDictionary<string, TenantId>(StringComparer.Ordinal))
    {
    }

    internal CachedTenantStore(
        ITenantStore<TTenant> innerStore,
        IMemoryCache cache,
        IOptions<CachedTenantStoreOptions>? options,
        SemaphoreSlim[] stripedLocks,
        ConcurrentDictionary<TenantId, CancellationTokenSource> tenantTokens,
        ConcurrentDictionary<string, TenantId> identifierToTenantId)
    {
        _innerStore = innerStore ?? throw new ArgumentNullException(nameof(innerStore));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _options = options?.Value ?? new CachedTenantStoreOptions();

        if (_options.AbsoluteExpirationRelativeToNow <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                _options.AbsoluteExpirationRelativeToNow,
                "AbsoluteExpirationRelativeToNow must be greater than TimeSpan.Zero.");
        }

        if (_options.EnableNegativeCaching && _options.NegativeCacheExpirationRelativeToNow <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                _options.NegativeCacheExpirationRelativeToNow,
                "NegativeCacheExpirationRelativeToNow must be greater than TimeSpan.Zero when negative caching is enabled.");
        }

        if (_options.EntrySize.HasValue && _options.EntrySize.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                _options.EntrySize.Value,
                "EntrySize must be greater than zero when specified.");
        }

        _stripedLocks = stripedLocks;
        _tenantTokens = tenantTokens;
        _identifierToTenantId = identifierToTenantId;
    }

    /// <inheritdoc />
    public async Task<Result<TTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var cacheKey = GetIdCacheKey(tenantId);

        if (TryGetFromCache(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var stripeIndex = (tenantId.Value.GetHashCode() & 0x7FFFFFFF) % _stripeCount;
        var keyLock = _stripedLocks[stripeIndex];
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetFromCache(cacheKey, out cachedResult))
            {
                return cachedResult;
            }

            var result = await _innerStore.GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                var cacheOptions = CreatePositiveEntryOptions(result.Value.Id);
                _cache.Set(cacheKey, result.Value, cacheOptions);
            }
            else if (_options.EnableNegativeCaching && result.Error.Type == ErrorType.NotFound)
            {
                var negativeOptions = CreateNegativeEntryOptions();
                _cache.Set(cacheKey, result.Error, negativeOptions);
            }

            return result;
        }
        finally
        {
            keyLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<TTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > _maxIdentifierLength)
        {
            return TenantErrors.InvalidId(identifier);
        }

        var normalizedIdentifier = identifier.Trim().ToLowerInvariant();
        var cacheKey = GetIdentifierCacheKey(normalizedIdentifier);

        if (TryGetFromCache(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var stripeIndex = (normalizedIdentifier.GetHashCode(StringComparison.Ordinal) & 0x7FFFFFFF) % _stripeCount;
        var keyLock = _stripedLocks[stripeIndex];
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetFromCache(cacheKey, out cachedResult))
            {
                return cachedResult;
            }

            if (_innerStore is ITenantLookupStore<TTenant> lookupStore)
            {
                var result = await lookupStore.GetTenantByIdentifierAsync(identifier, cancellationToken).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    var resolvedTenantId = result.Value.Id;
                    _identifierToTenantId[normalizedIdentifier] = resolvedTenantId;

                    var identOptions = CreatePositiveEntryOptions(resolvedTenantId);
                    _cache.Set(cacheKey, result.Value, identOptions);

                    var idOptions = CreatePositiveEntryOptions(resolvedTenantId);
                    _cache.Set(GetIdCacheKey(resolvedTenantId), result.Value, idOptions);
                }
                else if (_options.EnableNegativeCaching && result.Error.Type == ErrorType.NotFound)
                {
                    var negativeOptions = CreateNegativeEntryOptions();
                    _cache.Set(cacheKey, result.Error, negativeOptions);
                }

                return result;
            }

            return TenantErrors.StrategyFailed("CachedTenantStore", "Inner store does not implement ITenantLookupStore.");
        }
        finally
        {
            keyLock.Release();
        }
    }

    /// <summary>
    /// Atomically invalidates the cached record for <paramref name="tenantId"/> along with all linked identifier cache keys.
    /// </summary>
    /// <param name="tenantId">The tenant identifier whose cached entries should be evicted.</param>
    public void Invalidate(TenantId tenantId)
    {
        _cache.Remove(GetIdCacheKey(tenantId));
        _cache.Remove(GetIdentifierCacheKey(tenantId.Value.ToString("D")));
        _cache.Remove(GetIdentifierCacheKey(tenantId.Value.ToString("N")));

        if (_tenantTokens.TryRemove(tenantId, out var cts))
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }
    }

    /// <summary>
    /// Atomically invalidates the cached record for <paramref name="identifier"/> and its linked <see cref="TenantId"/> entry if known.
    /// </summary>
    /// <param name="identifier">The tenant slug, hostname, or identifier string to evict.</param>
    public void InvalidateByIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > _maxIdentifierLength)
        {
            return;
        }

        var normalized = identifier.Trim().ToLowerInvariant();
        _cache.Remove(GetIdentifierCacheKey(normalized));

        if (_identifierToTenantId.TryRemove(normalized, out var linkedTenantId))
        {
            Invalidate(linkedTenantId);
        }
        else if (TenantId.TryCreate(normalized, out var parsedId))
        {
            Invalidate(parsedId);
        }
    }

    /// <inheritdoc />
    public IAsyncEnumerable<TTenant> GetAllStreamAsync(CancellationToken cancellationToken = default) =>
        _innerStore.GetAllStreamAsync(cancellationToken);

    /// <inheritdoc />
    IAsyncEnumerable<ITenantInfo> ITenantStore.GetAllStreamAsync(CancellationToken cancellationToken) =>
        ((ITenantStore)_innerStore).GetAllStreamAsync(cancellationToken);

    async Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var result = await GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<ITenantInfo>.Success(result.Value)
            : Result<ITenantInfo>.Failure(result.Error);
    }

    async Task<Result<ITenantInfo>> ITenantLookupStore.GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken)
    {
        var result = await GetTenantByIdentifierAsync(identifier, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<ITenantInfo>.Success(result.Value)
            : Result<ITenantInfo>.Failure(result.Error);
    }

    private static string GetIdCacheKey(TenantId tenantId) => $"TenantStore_Id_{tenantId.Value:N}";

    private static string GetIdentifierCacheKey(string normalizedIdentifier) => $"TenantStore_Ident_{normalizedIdentifier}";

    private MemoryCacheEntryOptions CreatePositiveEntryOptions(TenantId tenantId)
    {
        var cacheOptions = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = _options.AbsoluteExpirationRelativeToNow,
            SlidingExpiration = _options.SlidingExpiration
        };

        if (_options.EntrySize.HasValue)
        {
            cacheOptions.Size = _options.EntrySize.Value;
        }

        if (!tenantId.IsEmpty)
        {
            cacheOptions.AddExpirationToken(GetOrCreateTenantChangeToken(tenantId));
        }

        return cacheOptions;
    }

    private MemoryCacheEntryOptions CreateNegativeEntryOptions()
    {
        var negativeOptions = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = _options.NegativeCacheExpirationRelativeToNow
        };

        if (_options.EntrySize.HasValue)
        {
            negativeOptions.Size = _options.EntrySize.Value;
        }

        return negativeOptions;
    }

    private CancellationChangeToken GetOrCreateTenantChangeToken(TenantId tenantId)
    {
        while (true)
        {
            var cts = _tenantTokens.GetOrAdd(tenantId, static _ => new CancellationTokenSource());
            try
            {
                if (!cts.IsCancellationRequested)
                {
                    return new CancellationChangeToken(cts.Token);
                }
            }
            catch (ObjectDisposedException)
            {
            }

            _tenantTokens.TryRemove(KeyValuePair.Create(tenantId, cts));
        }
    }

    private bool TryGetFromCache(string cacheKey, out Result<TTenant> result)
    {
        if (_cache.TryGetValue(cacheKey, out var cachedObj))
        {
            if (cachedObj is TTenant tenant)
            {
                result = Result<TTenant>.Success(tenant);
                return true;
            }

            if (cachedObj is Result<TTenant> cachedResult)
            {
                result = cachedResult;
                return true;
            }

            if (cachedObj is Error error)
            {
                result = Result<TTenant>.Failure(error);
                return true;
            }
        }

        result = default;
        return false;
    }
}
