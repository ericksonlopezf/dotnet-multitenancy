// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Threading;

namespace EricksonLopez.MultiTenancy.Testing;

/// <summary>
/// Provides a deterministic, test-oriented implementation of <see cref="IMultiPlaneContext"/> and <see cref="IMultiPlaneContextAccessor"/>
/// for unit and adversarial security testing without requiring a full dependency injection container.
/// </summary>
public sealed class TestMultiPlaneContext : IMultiPlaneContext, IMultiPlaneContextAccessor
{
    private readonly AsyncLocal<TestMultiPlaneDisposable?> _scopeHead = new();
    private int _epoch;

    /// <inheritdoc />
    public ExecutionPlane Plane { get; set; }

    /// <inheritdoc />
    public TenantId TenantId { get; set; }

    /// <inheritdoc />
    public Guid? CompanyId { get; set; }

    /// <inheritdoc />
    public Guid? OrganizationUnitId => CompanyId;

    /// <inheritdoc />
    public Guid? BranchId { get; set; }

    /// <inheritdoc />
    public Guid? UserId { get; set; }

    /// <inheritdoc />
    public Guid? ServicePrincipalId { get; set; }

    /// <inheritdoc />
    public string? CorrelationId { get; set; }

    /// <inheritdoc />
    public bool IsAuthenticated { get; set; }

    /// <inheritdoc />
    public bool IsBackgroundExecution { get; set; }

    /// <inheritdoc />
    public bool HasTenantContext => !TenantId.IsEmpty;

    /// <inheritdoc />
    public bool HasCompanyContext => CompanyId.HasValue && CompanyId.Value != Guid.Empty;

    /// <inheritdoc />
    public bool HasOrganizationUnitContext => HasCompanyContext;

    /// <inheritdoc />
    public IMultiPlaneContext Current => GetActiveNode()?.Context ?? this;

    /// <inheritdoc />
    public IDisposable BeginScope(IMultiPlaneContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var currentEpoch = Volatile.Read(ref _epoch);
        var parent = GetActiveNode(currentEpoch);
        var node = new TestMultiPlaneDisposable(context, parent, currentEpoch);
        _scopeHead.Value = node;
        return node;
    }

    /// <summary>
    /// Resets all properties and active scopes to an empty unauthenticated state.
    /// </summary>
    public void Reset()
    {
        Interlocked.Increment(ref _epoch);
        _scopeHead.Value = null;
        Plane = ExecutionPlane.Unspecified;
        TenantId = TenantId.Empty;
        CompanyId = null;
        BranchId = null;
        UserId = null;
        ServicePrincipalId = null;
        CorrelationId = null;
        IsAuthenticated = false;
        IsBackgroundExecution = false;
    }

    private TestMultiPlaneDisposable? GetActiveNode() =>
        GetActiveNode(Volatile.Read(ref _epoch));

    private TestMultiPlaneDisposable? GetActiveNode(int currentEpoch)
    {
        var node = _scopeHead.Value;
        while (node is not null && (node.IsDisposed || node.Epoch != currentEpoch))
        {
            node = node.Parent;
        }

        return node;
    }
}
