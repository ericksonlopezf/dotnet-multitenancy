// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides a thread-safe in-memory store for retrieving and managing tenant metadata.
/// </summary>
/// <remarks>
/// Backed by an atomically swapped dual-indexed snapshot (<c>ById</c> and case-insensitive <c>ByName</c>)
/// for lock-free O(1) concurrent lookups. Suitable for development, testing, and single-instance deployments.
/// </remarks>
/// <typeparam name="TTenant">The concrete tenant metadata type managed by this store.</typeparam>
public class InMemoryTenantStore<TTenant> : ITenantLookupStore<TTenant>
    where TTenant : class, ITenantInfo
{
    private readonly Lock _syncRoot = new();
    private readonly int? _maxCapacity;
    private StoreSnapshot _snapshot = StoreSnapshot.Empty;

    /// <summary>
    /// Initializes a new empty instance of the <see cref="InMemoryTenantStore{TTenant}"/> class.
    /// </summary>
    public InMemoryTenantStore() { }

    /// <summary>
    /// Initializes a new empty instance of the <see cref="InMemoryTenantStore{TTenant}"/> class with a maximum capacity limit.
    /// </summary>
    /// <param name="maxCapacity">The maximum capacity limit for stored tenants.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCapacity"/> is less than or equal to zero.</exception>
    public InMemoryTenantStore(int maxCapacity)
    {
        if (maxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "Maximum capacity must be greater than zero.");
        }

        _maxCapacity = maxCapacity;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryTenantStore{TTenant}"/> class seeded with the specified tenants.
    /// </summary>
    /// <param name="tenants">The initial collection of tenants.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tenants"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A tenant has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="InvalidOperationException">Duplicate tenant names exist across distinct tenant identifiers.</exception>
    public InMemoryTenantStore(IEnumerable<TTenant> tenants)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        SeedTenants(tenants);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryTenantStore{TTenant}"/> class seeded with the specified tenants and a maximum capacity limit.
    /// </summary>
    /// <param name="tenants">The initial collection of tenants.</param>
    /// <param name="maxCapacity">The maximum capacity limit for stored tenants.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tenants"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCapacity"/> is less than or equal to zero.</exception>
    /// <exception cref="ArgumentException">A tenant has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="InvalidOperationException">The initial tenants exceed <paramref name="maxCapacity"/> or contain duplicate names.</exception>
    public InMemoryTenantStore(IEnumerable<TTenant> tenants, int maxCapacity) : this(maxCapacity)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        SeedTenants(tenants);
    }

    /// <summary>
    /// Adds or updates tenant metadata in the in-memory store.
    /// </summary>
    /// <remarks>This operation is atomic and thread-safe.</remarks>
    /// <param name="tenant">The tenant metadata to add or update.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tenant"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tenant"/> has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="InvalidOperationException">The configured maximum capacity has been exceeded or another tenant already owns the same name.</exception>
    public void AddOrUpdate(TTenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (tenant.Id.IsEmpty)
        {
            throw new ArgumentException("Tenant identifier cannot be empty.", nameof(tenant));
        }

        lock (_syncRoot)
        {
            var current = _snapshot;
            var exists = current.ById.TryGetValue(tenant.Id, out var existingTenant);

            if (!exists && _maxCapacity.HasValue && current.ById.Count >= _maxCapacity.Value)
            {
                throw new InvalidOperationException($"Maximum tenant store capacity of {_maxCapacity.Value} exceeded.");
            }

            var normalizedName = NormalizeIndexableName(tenant.Name);
            if (normalizedName is not null
                && current.ByName.TryGetValue(normalizedName, out var nameOwner)
                && nameOwner.Id != tenant.Id)
            {
                throw new InvalidOperationException(
                    $"A tenant with name '{tenant.Name}' is already registered under a different TenantId.");
            }

            var nextById = new Dictionary<TenantId, TTenant>(current.ById)
            {
                [tenant.Id] = tenant
            };

            var nextByName = new Dictionary<string, TTenant>(current.ByName, StringComparer.OrdinalIgnoreCase);
            if (existingTenant is not null)
            {
                var previousName = NormalizeIndexableName(existingTenant.Name);
                if (previousName is not null)
                {
                    nextByName.Remove(previousName);
                }
            }

            if (normalizedName is not null)
            {
                nextByName[normalizedName] = tenant;
            }

            Volatile.Write(ref _snapshot, new StoreSnapshot(nextById, nextByName));
        }
    }

    /// <summary>
    /// Attempts to add a tenant to the store if neither its <see cref="TenantId"/> nor its name already exists.
    /// </summary>
    /// <param name="tenant">The tenant to add.</param>
    /// <returns><see langword="true"/> if the tenant was added; <see langword="false"/> if its ID or name already exists or capacity is reached.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tenant"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tenant"/> has an empty <see cref="TenantId"/>.</exception>
    public bool TryAdd(TTenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (tenant.Id.IsEmpty)
        {
            throw new ArgumentException("Tenant identifier cannot be empty.", nameof(tenant));
        }

        lock (_syncRoot)
        {
            var current = _snapshot;
            if (_maxCapacity.HasValue && current.ById.Count >= _maxCapacity.Value)
            {
                return false;
            }

            if (current.ById.ContainsKey(tenant.Id))
            {
                return false;
            }

            var normalizedName = NormalizeIndexableName(tenant.Name);
            if (normalizedName is not null && current.ByName.ContainsKey(normalizedName))
            {
                return false;
            }

            var nextById = new Dictionary<TenantId, TTenant>(current.ById)
            {
                [tenant.Id] = tenant
            };

            var nextByName = new Dictionary<string, TTenant>(current.ByName, StringComparer.OrdinalIgnoreCase);
            if (normalizedName is not null)
            {
                nextByName[normalizedName] = tenant;
            }

            Volatile.Write(ref _snapshot, new StoreSnapshot(nextById, nextByName));
            return true;
        }
    }

    /// <summary>
    /// Attempts to remove a tenant from the store.
    /// </summary>
    /// <param name="tenantId">The ID of the tenant to remove.</param>
    /// <returns><see langword="true"/> if the tenant was removed; <see langword="false"/> otherwise.</returns>
    public bool TryRemove(TenantId tenantId)
    {
        if (tenantId.IsEmpty)
        {
            return false;
        }

        lock (_syncRoot)
        {
            var current = _snapshot;
            if (!current.ById.TryGetValue(tenantId, out var existing))
            {
                return false;
            }

            var nextById = new Dictionary<TenantId, TTenant>(current.ById);
            nextById.Remove(tenantId);

            var nextByName = new Dictionary<string, TTenant>(current.ByName, StringComparer.OrdinalIgnoreCase);
            var existingName = NormalizeIndexableName(existing.Name);
            if (existingName is not null)
            {
                nextByName.Remove(existingName);
            }

            Volatile.Write(ref _snapshot, new StoreSnapshot(nextById, nextByName));
            return true;
        }
    }

    /// <summary>
    /// Clears all tenants from the store.
    /// </summary>
    public void Clear()
    {
        lock (_syncRoot)
        {
            Volatile.Write(ref _snapshot, StoreSnapshot.Empty);
        }
    }

    /// <inheritdoc />
    public Task<Result<TTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!tenantId.IsEmpty && Volatile.Read(ref _snapshot).ById.TryGetValue(tenantId, out var tenant))
        {
            return Task.FromResult(Result<TTenant>.Success(tenant));
        }

        return Task.FromResult(Result<TTenant>.Failure(TenantErrors.NotFound(tenantId)));
    }

    /// <inheritdoc />
    public Task<Result<TTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(identifier))
        {
            return Task.FromResult(Result<TTenant>.Failure(TenantErrors.InvalidId(identifier)));
        }

        var snapshot = Volatile.Read(ref _snapshot);
        var trimmedSpan = identifier.AsSpan().Trim();

        // Check TenantId first so a tenant whose Name mimics another tenant's GUID cannot hijack GUID lookups.
        if (TenantId.TryCreate(trimmedSpan, out var parsedId) && snapshot.ById.TryGetValue(parsedId, out var tenantById))
        {
            return Task.FromResult(Result<TTenant>.Success(tenantById));
        }

        if (snapshot.ByName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(trimmedSpan, out var tenantByName))
        {
            return Task.FromResult(Result<TTenant>.Success(tenantByName));
        }

        var safeIdentifier = trimmedSpan.Length > 64 ? string.Concat(trimmedSpan[..61], "...") : trimmedSpan.ToString();
        return Task.FromResult(Result<TTenant>.Failure(
            Error.NotFound("Tenant.NotFound", $"Tenant with identifier '{safeIdentifier}' was not found.")));
    }

    /// <inheritdoc />
    async Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var res = await GetTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return res.IsSuccess
            ? Result<ITenantInfo>.Success(res.Value)
            : Result<ITenantInfo>.Failure(res.Error);
    }

    /// <inheritdoc />
    async Task<Result<ITenantInfo>> ITenantLookupStore.GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken)
    {
        var res = await GetTenantByIdentifierAsync(identifier, cancellationToken).ConfigureAwait(false);
        return res.IsSuccess
            ? Result<ITenantInfo>.Success(res.Value)
            : Result<ITenantInfo>.Failure(res.Error);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TTenant> GetAllStreamAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        foreach (var tenant in snapshot.ById.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return tenant;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    async IAsyncEnumerable<ITenantInfo> ITenantStore.GetAllStreamAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var tenant in GetAllStreamAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return tenant;
        }
    }

    private void SeedTenants(IEnumerable<TTenant> tenants)
    {
        foreach (var tenant in tenants)
        {
            AddOrUpdate(tenant);
        }
    }

    private static string? NormalizeIndexableName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return name.Trim();
    }

    private sealed class StoreSnapshot
    {
        public static readonly StoreSnapshot Empty = new(
            new Dictionary<TenantId, TTenant>(0),
            new Dictionary<string, TTenant>(0, StringComparer.OrdinalIgnoreCase));

        public StoreSnapshot(Dictionary<TenantId, TTenant> byId, Dictionary<string, TTenant> byName)
        {
            ById = byId;
            ByName = byName;
        }

        public Dictionary<TenantId, TTenant> ById { get; }

        public Dictionary<string, TTenant> ByName { get; }
    }
}
