// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;

namespace EricksonLopez.MultiTenancy.Testing;

/// <summary>
/// Provides a fluent builder for constructing <see cref="TestMultiPlaneContext"/> instances across
/// <c>CONTROL</c>, <c>TENANT</c>, 1:N Holding (<c>TenantId</c> + <c>CompanyId</c>), <c>M2M</c>, and <c>BOOTSTRAP</c> planes.
/// </summary>
public sealed class MultiPlaneContextBuilder
{
    private ExecutionPlane _plane = ExecutionPlane.Tenant;
    private TenantId _tenantId = TenantId.NewId();
    private Guid? _companyId;
    private Guid? _branchId;
    private Guid? _userId;
    private Guid? _servicePrincipalId;
    private string? _correlationId = "test-correlation-id";
    private bool _isAuthenticated = true;
    private bool _isBackgroundExecution;

    /// <summary>
    /// Configures the builder as an authenticated <see cref="ExecutionPlane.Control"/> operator context.
    /// </summary>
    /// <param name="operatorUserId">The optional platform operator user identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsControlPlane(Guid? operatorUserId = null)
    {
        _plane = ExecutionPlane.Control;
        _tenantId = TenantId.Empty;
        _companyId = null;
        _branchId = null;
        _userId = operatorUserId ?? Guid.NewGuid();
        _servicePrincipalId = null;
        _isAuthenticated = true;
        return this;
    }

    /// <summary>
    /// Configures the builder as an authenticated <see cref="ExecutionPlane.Tenant"/> context.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="userId">The optional human user identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsTenantPlane(TenantId tenantId, Guid? userId = null)
    {
        _plane = ExecutionPlane.Tenant;
        _tenantId = tenantId;
        _userId = userId ?? Guid.NewGuid();
        _servicePrincipalId = null;
        _isAuthenticated = true;
        return this;
    }

    /// <summary>
    /// Configures the builder as a 1:N Holding <see cref="ExecutionPlane.Tenant"/> context with both <paramref name="tenantId"/> and <paramref name="companyId"/>.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="companyId">The holding company / organization unit identifier.</param>
    /// <param name="branchId">The optional branch identifier.</param>
    /// <param name="userId">The optional human user identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsHoldingCompanyPlane(
        TenantId tenantId,
        Guid companyId,
        Guid? branchId = null,
        Guid? userId = null)
    {
        _plane = ExecutionPlane.Tenant;
        _tenantId = tenantId;
        _companyId = companyId;
        _branchId = branchId;
        _userId = userId ?? Guid.NewGuid();
        _servicePrincipalId = null;
        _isAuthenticated = true;
        return this;
    }

    /// <summary>
    /// Configures the builder as a non-human <see cref="ExecutionPlane.M2M"/> context.
    /// </summary>
    /// <param name="tenantId">The tenant identifier.</param>
    /// <param name="servicePrincipalId">The M2M service principal identifier.</param>
    /// <param name="companyId">The optional holding company identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsM2MPlane(
        TenantId tenantId,
        Guid servicePrincipalId,
        Guid? companyId = null)
    {
        _plane = ExecutionPlane.M2M;
        _tenantId = tenantId;
        _companyId = companyId;
        _userId = null;
        _servicePrincipalId = servicePrincipalId;
        _isAuthenticated = true;
        return this;
    }

    /// <summary>
    /// Configures the builder as a Day-0 offline <see cref="ExecutionPlane.Bootstrap"/> context.
    /// </summary>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsBootstrapPlane()
    {
        _plane = ExecutionPlane.Bootstrap;
        _tenantId = TenantId.Empty;
        _companyId = null;
        _branchId = null;
        _userId = null;
        _servicePrincipalId = null;
        _isAuthenticated = false;
        _isBackgroundExecution = true;
        return this;
    }

    /// <summary>
    /// Sets the company / organization unit identifier explicitly.
    /// </summary>
    /// <param name="companyId">The company identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder WithCompanyId(Guid? companyId)
    {
        _companyId = companyId;
        return this;
    }

    /// <summary>
    /// Sets the branch identifier explicitly.
    /// </summary>
    /// <param name="branchId">The branch identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder WithBranchId(Guid? branchId)
    {
        _branchId = branchId;
        return this;
    }

    /// <summary>
    /// Sets the correlation identifier explicitly.
    /// </summary>
    /// <param name="correlationId">The correlation identifier.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder WithCorrelationId(string? correlationId)
    {
        _correlationId = correlationId;
        return this;
    }

    /// <summary>
    /// Marks the context as executing in a background worker or consumer.
    /// </summary>
    /// <param name="isBackground">Whether background execution is active.</param>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsBackgroundExecution(bool isBackground = true)
    {
        _isBackgroundExecution = isBackground;
        return this;
    }

    /// <summary>
    /// Marks the context as unauthenticated.
    /// </summary>
    /// <returns>The builder instance for chaining.</returns>
    public MultiPlaneContextBuilder AsUnauthenticated()
    {
        _isAuthenticated = false;
        return this;
    }

    /// <summary>
    /// Builds the configured <see cref="TestMultiPlaneContext"/>.
    /// </summary>
    /// <returns>A configured <see cref="TestMultiPlaneContext"/> instance.</returns>
    public TestMultiPlaneContext Build() =>
        new()
        {
            Plane = _plane,
            TenantId = _tenantId,
            CompanyId = _companyId,
            BranchId = _branchId,
            UserId = _userId,
            ServicePrincipalId = _servicePrincipalId,
            CorrelationId = _correlationId,
            IsAuthenticated = _isAuthenticated,
            IsBackgroundExecution = _isBackgroundExecution
        };
}
