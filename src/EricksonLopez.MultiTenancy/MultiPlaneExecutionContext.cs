// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides an immutable, zero-allocation-friendly execution context modeling <see cref="ExecutionPlane"/>
/// isolation across HTTP requests, background jobs, message consumers, and Day-0 bootstrap operations.
/// </summary>
public sealed class MultiPlaneExecutionContext : IMultiPlaneContext
{
    /// <inheritdoc />
    public ExecutionPlane Plane { get; }

    /// <inheritdoc />
    public TenantId TenantId { get; }

    /// <inheritdoc />
    public Guid? CompanyId { get; }

    /// <inheritdoc />
    public Guid? OrganizationUnitId => CompanyId;

    /// <inheritdoc />
    public Guid? BranchId { get; }

    /// <inheritdoc />
    public Guid? UserId { get; }

    /// <inheritdoc />
    public Guid? ServicePrincipalId { get; }

    /// <inheritdoc />
    public string? CorrelationId { get; }

    /// <inheritdoc />
    public bool IsAuthenticated { get; }

    /// <inheritdoc />
    public bool IsBackgroundExecution { get; }

    /// <inheritdoc />
    public bool HasTenantContext => !TenantId.IsEmpty;

    /// <inheritdoc />
    public bool HasCompanyContext => CompanyId.HasValue;

    /// <inheritdoc />
    public bool HasOrganizationUnitContext => HasCompanyContext;

    /// <summary>
    /// Represents a shared, unassigned, unauthenticated execution context.
    /// </summary>
    public static readonly MultiPlaneExecutionContext Empty = new(
        plane: ExecutionPlane.Unspecified,
        tenantId: TenantId.Empty,
        companyId: null,
        branchId: null,
        userId: null,
        servicePrincipalId: null,
        correlationId: null,
        isAuthenticated: false,
        isBackgroundExecution: false);

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiPlaneExecutionContext"/> class.
    /// </summary>
    /// <param name="plane">The active execution plane.</param>
    /// <param name="tenantId">The resolved tenant identifier.</param>
    /// <param name="companyId">The optional holding company / organization unit identifier.</param>
    /// <param name="branchId">The optional operational branch identifier.</param>
    /// <param name="userId">The optional authenticated human user identifier.</param>
    /// <param name="servicePrincipalId">The optional authenticated M2M service principal identifier.</param>
    /// <param name="correlationId">The optional correlation or trace identifier.</param>
    /// <param name="isAuthenticated">Whether the principal is authenticated.</param>
    /// <param name="isBackgroundExecution">Whether execution is occurring in a background worker or consumer.</param>
    public MultiPlaneExecutionContext(
        ExecutionPlane plane,
        TenantId tenantId,
        Guid? companyId = null,
        Guid? branchId = null,
        Guid? userId = null,
        Guid? servicePrincipalId = null,
        string? correlationId = null,
        bool isAuthenticated = false,
        bool isBackgroundExecution = false)
    {
        Plane = plane;
        TenantId = tenantId;
        CompanyId = companyId.HasValue && companyId.Value != Guid.Empty ? companyId : null;
        BranchId = branchId.HasValue && branchId.Value != Guid.Empty ? branchId : null;
        UserId = userId.HasValue && userId.Value != Guid.Empty ? userId : null;
        ServicePrincipalId = servicePrincipalId.HasValue && servicePrincipalId.Value != Guid.Empty ? servicePrincipalId : null;
        CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId;
        IsAuthenticated = isAuthenticated;
        IsBackgroundExecution = isBackgroundExecution;
    }

    /// <summary>
    /// Creates an unauthenticated execution context with an optional correlation identifier.
    /// </summary>
    /// <param name="correlationId">The optional trace or correlation identifier.</param>
    /// <returns>An unauthenticated <see cref="MultiPlaneExecutionContext"/> instance.</returns>
    public static MultiPlaneExecutionContext Unauthenticated(string? correlationId = null) =>
        string.IsNullOrWhiteSpace(correlationId)
            ? Empty
            : new MultiPlaneExecutionContext(
                plane: ExecutionPlane.Unspecified,
                tenantId: TenantId.Empty,
                correlationId: correlationId,
                isAuthenticated: false,
                isBackgroundExecution: false);

    /// <summary>
    /// Creates a <see cref="ExecutionPlane.Tenant"/> execution context for single-tenant or optional holding scopes.
    /// </summary>
    /// <param name="tenantId">The required non-empty tenant identifier.</param>
    /// <param name="companyId">The optional holding company / organization unit identifier.</param>
    /// <param name="userId">The optional authenticated human user identifier.</param>
    /// <param name="branchId">The optional branch identifier.</param>
    /// <param name="correlationId">The optional correlation identifier.</param>
    /// <param name="isAuthenticated">Whether the caller is authenticated.</param>
    /// <param name="isBackgroundExecution">Whether execution is occurring in a background job.</param>
    /// <returns>A validated <see cref="MultiPlaneExecutionContext"/> in <see cref="ExecutionPlane.Tenant"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is empty.</exception>
    public static MultiPlaneExecutionContext ForTenant(
        TenantId tenantId,
        Guid? companyId = null,
        Guid? userId = null,
        Guid? branchId = null,
        string? correlationId = null,
        bool isAuthenticated = true,
        bool isBackgroundExecution = false)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("Tenant plane execution context requires a non-empty TenantId.", nameof(tenantId));
        }

        return new MultiPlaneExecutionContext(
            plane: ExecutionPlane.Tenant,
            tenantId: tenantId,
            companyId: companyId,
            branchId: branchId,
            userId: userId,
            servicePrincipalId: null,
            correlationId: correlationId ?? GenerateCorrelationIdIfBackground(isBackgroundExecution),
            isAuthenticated: isAuthenticated,
            isBackgroundExecution: isBackgroundExecution);
    }

    /// <summary>
    /// Creates a 1:N Holding <see cref="ExecutionPlane.Tenant"/> execution context requiring both <paramref name="tenantId"/> and <paramref name="companyId"/>.
    /// </summary>
    /// <param name="tenantId">The required non-empty tenant identifier.</param>
    /// <param name="companyId">The required non-empty holding company / organization unit identifier.</param>
    /// <param name="userId">The optional authenticated human user identifier.</param>
    /// <param name="branchId">The optional branch identifier.</param>
    /// <param name="correlationId">The optional correlation identifier.</param>
    /// <param name="isAuthenticated">Whether the caller is authenticated.</param>
    /// <param name="isBackgroundExecution">Whether execution is occurring in a background job.</param>
    /// <returns>A validated <see cref="MultiPlaneExecutionContext"/> in <see cref="ExecutionPlane.Tenant"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="companyId"/> is empty.</exception>
    public static MultiPlaneExecutionContext ForHoldingCompany(
        TenantId tenantId,
        Guid companyId,
        Guid? userId = null,
        Guid? branchId = null,
        string? correlationId = null,
        bool isAuthenticated = true,
        bool isBackgroundExecution = false)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("Holding execution context requires a non-empty TenantId.", nameof(tenantId));
        }

        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("Holding execution context requires a non-empty CompanyId.", nameof(companyId));
        }

        return ForTenant(
            tenantId: tenantId,
            companyId: companyId,
            userId: userId,
            branchId: branchId,
            correlationId: correlationId,
            isAuthenticated: isAuthenticated,
            isBackgroundExecution: isBackgroundExecution);
    }

    /// <summary>
    /// Creates a non-human <see cref="ExecutionPlane.M2M"/> execution context bound to a verified service principal.
    /// </summary>
    /// <param name="tenantId">The required non-empty tenant identifier.</param>
    /// <param name="servicePrincipalId">The required non-empty machine-to-machine service principal identifier.</param>
    /// <param name="companyId">The optional holding company / organization unit identifier.</param>
    /// <param name="branchId">The optional branch identifier.</param>
    /// <param name="correlationId">The optional correlation identifier.</param>
    /// <param name="isAuthenticated">Whether the service principal is authenticated.</param>
    /// <param name="isBackgroundExecution">Whether execution is occurring in a background job.</param>
    /// <returns>A validated <see cref="MultiPlaneExecutionContext"/> in <see cref="ExecutionPlane.M2M"/> with <see cref="UserId"/> forced to <see langword="null"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="servicePrincipalId"/> is empty.</exception>
    public static MultiPlaneExecutionContext ForM2M(
        TenantId tenantId,
        Guid servicePrincipalId,
        Guid? companyId = null,
        Guid? branchId = null,
        string? correlationId = null,
        bool isAuthenticated = true,
        bool isBackgroundExecution = false)
    {
        if (tenantId.IsEmpty)
        {
            throw new ArgumentException("M2M plane execution context requires a non-empty TenantId.", nameof(tenantId));
        }

        if (servicePrincipalId == Guid.Empty)
        {
            throw new ArgumentException("M2M plane execution context requires a non-empty ServicePrincipalId.", nameof(servicePrincipalId));
        }

        return new MultiPlaneExecutionContext(
            plane: ExecutionPlane.M2M,
            tenantId: tenantId,
            companyId: companyId,
            branchId: branchId,
            userId: null,
            servicePrincipalId: servicePrincipalId,
            correlationId: correlationId ?? GenerateCorrelationIdIfBackground(isBackgroundExecution),
            isAuthenticated: isAuthenticated,
            isBackgroundExecution: isBackgroundExecution);
    }

    /// <summary>
    /// Creates a platform operator <see cref="ExecutionPlane.Control"/> execution context strictly isolated from any tenant or company scope.
    /// </summary>
    /// <param name="operatorUserId">The optional authenticated platform operator user identifier.</param>
    /// <param name="correlationId">The optional correlation identifier.</param>
    /// <param name="isAuthenticated">Whether the operator is authenticated.</param>
    /// <param name="isBackgroundExecution">Whether execution is occurring in a background job.</param>
    /// <returns>A clean <see cref="MultiPlaneExecutionContext"/> in <see cref="ExecutionPlane.Control"/>.</returns>
    public static MultiPlaneExecutionContext ForControlPlane(
        Guid? operatorUserId = null,
        string? correlationId = null,
        bool isAuthenticated = true,
        bool isBackgroundExecution = false) =>
        new(
            plane: ExecutionPlane.Control,
            tenantId: TenantId.Empty,
            companyId: null,
            branchId: null,
            userId: operatorUserId,
            servicePrincipalId: null,
            correlationId: correlationId ?? GenerateCorrelationIdIfBackground(isBackgroundExecution),
            isAuthenticated: isAuthenticated,
            isBackgroundExecution: isBackgroundExecution);

    /// <summary>
    /// Creates a Day-0 <see cref="ExecutionPlane.Bootstrap"/> execution context for offline catalog synchronization and provisioning.
    /// </summary>
    /// <param name="correlationId">The optional bootstrap correlation identifier.</param>
    /// <returns>A clean background <see cref="MultiPlaneExecutionContext"/> in <see cref="ExecutionPlane.Bootstrap"/>.</returns>
    public static MultiPlaneExecutionContext ForBootstrap(string? correlationId = null) =>
        new(
            plane: ExecutionPlane.Bootstrap,
            tenantId: TenantId.Empty,
            companyId: null,
            branchId: null,
            userId: null,
            servicePrincipalId: null,
            correlationId: correlationId ?? GenerateNewCorrelationId(),
            isAuthenticated: false,
            isBackgroundExecution: true);

    private static string? GenerateCorrelationIdIfBackground(bool isBackgroundExecution) =>
        isBackgroundExecution ? GenerateNewCorrelationId() : null;

    private static string GenerateNewCorrelationId() =>
        Guid.CreateVersion7().ToString("D");
}
