// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.Jobs;

namespace EricksonLopez.MultiTenancy.Tests;

/// <summary>
/// Deterministic in-memory <see cref="ITenantCompanyDiscoveryService"/> double for unit tests.
/// </summary>
public sealed class StubCompanyDiscoveryService : ITenantCompanyDiscoveryService
{
    private static readonly AsyncLocal<IReadOnlyList<TenantCompanyScope>?> _configuredScopes = new();

    public static IReadOnlyList<TenantCompanyScope> ConfiguredScopes
    {
        get => _configuredScopes.Value ?? Array.Empty<TenantCompanyScope>();
        set => _configuredScopes.Value = value;
    }

    private readonly IMultiPlaneContextAccessor _accessor;

    public StubCompanyDiscoveryService(IMultiPlaneContextAccessor accessor)
    {
        _accessor = accessor;
    }

    public Task<IReadOnlyList<TenantCompanyScope>> GetActiveCompaniesAsync(CancellationToken cancellationToken = default)
    {
        if (_accessor.Current.Plane != ExecutionPlane.Control || !_accessor.Current.IsBackgroundExecution)
        {
            throw new InvalidOperationException("Discovery must run in ExecutionPlane.Control with IsBackgroundExecution = true.");
        }

        return Task.FromResult(ConfiguredScopes);
    }
}
