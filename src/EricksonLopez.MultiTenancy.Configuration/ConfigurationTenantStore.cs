// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Configuration;

/// <summary>
/// Provides a tenant store that resolves tenant metadata from application configuration with atomic hot-reload indexing.
/// </summary>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
public sealed class ConfigurationTenantStore<TTenant> : ITenantLookupStore<TTenant>, IDisposable
    where TTenant : class, ITenantInfo, new()
{
    private readonly IOptionsMonitor<MultiTenancyOptions<TTenant>> _optionsMonitor;
    private IDisposable? _changeTokenRegistration;
    private StoreSnapshot _snapshot;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationTenantStore{TTenant}"/> class.
    /// </summary>
    /// <param name="optionsMonitor">The options monitor containing the tenant configuration.</param>
    /// <exception cref="ArgumentNullException"><paramref name="optionsMonitor"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Configured tenants contain empty or duplicate identifiers or names.</exception>
    public ConfigurationTenantStore(IOptionsMonitor<MultiTenancyOptions<TTenant>> optionsMonitor)
    {
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        _optionsMonitor = optionsMonitor;
        _snapshot = BuildSnapshot(_optionsMonitor.CurrentValue);
        _changeTokenRegistration = _optionsMonitor.OnChange(options =>
        {
            var next = BuildSnapshot(options);
            Volatile.Write(ref _snapshot, next);
        });
    }

    /// <inheritdoc />
    public Task<Result<TTenant>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ResolveTenant(tenantId, cancellationToken));

    /// <inheritdoc />
    Task<Result<ITenantInfo>> ITenantStore.GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var res = ResolveTenant(tenantId, cancellationToken);
        return Task.FromResult(res.IsSuccess
            ? Result<ITenantInfo>.Success(res.Value)
            : Result<ITenantInfo>.Failure(res.Error));
    }

    /// <inheritdoc />
    public Task<Result<TTenant>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default) =>
        Task.FromResult(ResolveTenantByIdentifier(identifier, cancellationToken));

    /// <inheritdoc />
    Task<Result<ITenantInfo>> ITenantLookupStore.GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken)
    {
        var res = ResolveTenantByIdentifier(identifier, cancellationToken);
        return Task.FromResult(res.IsSuccess
            ? Result<ITenantInfo>.Success(res.Value)
            : Result<ITenantInfo>.Failure(res.Error));
    }

    /// <inheritdoc />
    public IAsyncEnumerable<TTenant> GetAllStreamAsync(CancellationToken cancellationToken = default) =>
        new SnapshotAsyncEnumerable<TTenant>(Volatile.Read(ref _snapshot).Ordered, static t => t, cancellationToken);

    /// <inheritdoc />
    IAsyncEnumerable<ITenantInfo> ITenantStore.GetAllStreamAsync(CancellationToken cancellationToken) =>
        new SnapshotAsyncEnumerable<ITenantInfo>(Volatile.Read(ref _snapshot).Ordered, static t => t, cancellationToken);

    /// <summary>
    /// Releases the options change-token subscription held by this store.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent.
    /// </remarks>
    public void Dispose()
    {
        Interlocked.Exchange(ref _changeTokenRegistration, null)?.Dispose();
    }

    private Result<TTenant> ResolveTenant(TenantId tenantId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!tenantId.IsEmpty && Volatile.Read(ref _snapshot).ById.TryGetValue(tenantId, out var match))
        {
            return Result<TTenant>.Success(match);
        }

        return Result<TTenant>.Failure(TenantErrors.NotFound(tenantId));
    }

    private Result<TTenant> ResolveTenantByIdentifier(string identifier, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(identifier))
        {
            return Result<TTenant>.Failure(TenantErrors.InvalidId(identifier));
        }

        var trimmedSpan = identifier.AsSpan().Trim();

        // Check TenantId first so a tenant name mimicking another tenant's GUID cannot hijack GUID lookups.
        if (TenantId.TryCreate(trimmedSpan, out var parsedId))
        {
            return ResolveTenant(parsedId, cancellationToken);
        }

        if (Volatile.Read(ref _snapshot).ByName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(trimmedSpan, out var match))
        {
            return Result<TTenant>.Success(match);
        }

        return Result<TTenant>.Failure(
            Error.NotFound("Tenant.NotFound", $"Tenant with identifier '{trimmedSpan}' was not found in configuration."));
    }

    private static StoreSnapshot BuildSnapshot(MultiTenancyOptions<TTenant>? options)
    {
        var tenants = options?.Tenants;
        if (tenants is null || tenants.Count == 0)
        {
            return StoreSnapshot.Empty;
        }

        var byId = new Dictionary<TenantId, TTenant>(tenants.Count);
        var byName = new Dictionary<string, TTenant>(tenants.Count, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < tenants.Count; i++)
        {
            var tenant = tenants[i];
            if (tenant is null)
            {
                throw new InvalidOperationException("Configured tenant entry cannot be null.");
            }

            if (tenant.Id.IsEmpty)
            {
                throw new InvalidOperationException("Configured tenant entry cannot have an empty TenantId.");
            }

            if (string.IsNullOrWhiteSpace(tenant.Name))
            {
                throw new InvalidOperationException($"Configured tenant '{tenant.Id}' cannot have a null or whitespace Name.");
            }

            if (!byId.TryAdd(tenant.Id, tenant))
            {
                throw new InvalidOperationException($"Duplicate TenantId '{tenant.Id}' detected in configuration.");
            }

            var trimmedName = tenant.Name.Trim();
            if (!byName.TryAdd(trimmedName, tenant))
            {
                throw new InvalidOperationException($"Duplicate tenant Name '{trimmedName}' detected in configuration.");
            }
        }

        return new StoreSnapshot(byId, byName, [.. byId.Values]);
    }

    private sealed class SnapshotAsyncEnumerable<TOut>(
        TTenant[] items,
        Func<TTenant, TOut> projector,
        CancellationToken methodToken) : IAsyncEnumerable<TOut>
    {
        public IAsyncEnumerator<TOut> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new Enumerator(items, projector, methodToken, cancellationToken);

        private sealed class Enumerator(
            TTenant[] items,
            Func<TTenant, TOut> projector,
            CancellationToken methodToken,
            CancellationToken enumeratorToken) : IAsyncEnumerator<TOut>
        {
            private int _index = -1;

            public TOut Current => projector(items[_index]);

            public ValueTask<bool> MoveNextAsync()
            {
                methodToken.ThrowIfCancellationRequested();
                enumeratorToken.ThrowIfCancellationRequested();
                var next = _index + 1;
                if (next < items.Length)
                {
                    _index = next;
                    return new ValueTask<bool>(true);
                }

                return new ValueTask<bool>(false);
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class StoreSnapshot
    {
        public static readonly StoreSnapshot Empty = new(
            new Dictionary<TenantId, TTenant>(0),
            new Dictionary<string, TTenant>(0, StringComparer.OrdinalIgnoreCase),
            []);

        public StoreSnapshot(Dictionary<TenantId, TTenant> byId, Dictionary<string, TTenant> byName, TTenant[] ordered)
        {
            ById = byId;
            ByName = byName;
            Ordered = ordered;
        }

        public Dictionary<TenantId, TTenant> ById { get; }

        public Dictionary<string, TTenant> ByName { get; }

        public TTenant[] Ordered { get; }
    }
}
