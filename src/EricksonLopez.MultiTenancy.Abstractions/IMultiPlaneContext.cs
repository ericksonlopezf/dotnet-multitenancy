// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Represents a unified, immutable multi-plane execution context spanning HTTP/gRPC/SignalR transports,
/// background workers, message consumers, and Day-0 bootstrap runners.
/// Supports both single-level SaaS (<see cref="TenantId"/>) and 1:N Holding hierarchies (<see cref="TenantId"/> + <see cref="ICompanyContext.CompanyId"/>).
/// </summary>
public interface IMultiPlaneContext : ICompanyContext
{
    /// <summary>
    /// Gets the active security and execution plane for this scope.
    /// </summary>
    ExecutionPlane Plane { get; }

    /// <summary>
    /// Gets the resolved tenant identifier, or <see cref="TenantId.Empty"/> when operating in <see cref="ExecutionPlane.Control"/>,
    /// <see cref="ExecutionPlane.Bootstrap"/>, or unauthenticated scopes.
    /// </summary>
    TenantId TenantId { get; }

    /// <summary>
    /// Gets the optional holding organization unit / legal entity identifier (synonym for <see cref="ICompanyContext.CompanyId"/>).
    /// </summary>
    Guid? OrganizationUnitId => CompanyId;

    /// <summary>
    /// Gets the optional operational branch or location identifier within the active company.
    /// </summary>
    Guid? BranchId { get; }

    /// <summary>
    /// Gets the authenticated human user identifier, or <see langword="null"/> for unauthenticated or <see cref="ExecutionPlane.M2M"/> principals.
    /// </summary>
    Guid? UserId { get; }

    /// <summary>
    /// Gets the authenticated machine-to-machine service principal identifier when operating in <see cref="ExecutionPlane.M2M"/>, or <see langword="null"/> otherwise.
    /// </summary>
    Guid? ServicePrincipalId { get; }

    /// <summary>
    /// Gets the distributed correlation or trace identifier associated with this execution flow.
    /// </summary>
    string? CorrelationId { get; }

    /// <summary>
    /// Gets a value indicating whether the caller principal has been cryptographically authenticated.
    /// </summary>
    bool IsAuthenticated { get; }

    /// <summary>
    /// Gets a value indicating whether this context is executing inside a non-HTTP background job, scheduler, or message consumer.
    /// </summary>
    bool IsBackgroundExecution { get; }

    /// <summary>
    /// Gets a value indicating whether a non-empty <see cref="TenantId"/> is bound to this context.
    /// </summary>
    bool HasTenantContext => !TenantId.IsEmpty;

    /// <summary>
    /// Gets a value indicating whether a valid non-empty organization unit / company identifier is bound to this context.
    /// </summary>
    bool HasOrganizationUnitContext => HasCompanyContext;
}
