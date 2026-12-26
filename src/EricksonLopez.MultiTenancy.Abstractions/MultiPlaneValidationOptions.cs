// Copyright © Erickson Lopez. MIT License.
#nullable enable

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Configures topological invariant rules evaluated by <see cref="MultiPlaneContextValidator"/>.
/// </summary>
public sealed class MultiPlaneValidationOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.Tenant"/> contexts must carry a non-empty
    /// <see cref="ICompanyContext.CompanyId"/> (1:N Holding company isolation mode).
    /// </summary>
    /// <value><see langword="true"/> to require a company identifier in the tenant plane; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireCompanyInTenantPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.M2M"/> contexts must carry a non-empty
    /// <see cref="ICompanyContext.CompanyId"/> (1:N Holding company isolation mode).
    /// </summary>
    /// <value><see langword="true"/> to require a company identifier in the M2M plane; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool RequireCompanyInM2MPlane { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="ExecutionPlane.Bootstrap"/> contexts must execute exclusively
    /// with <see cref="IMultiPlaneContext.IsBackgroundExecution"/> set to <see langword="true"/>.
    /// </summary>
    /// <value><see langword="true"/> to prohibit bootstrap execution on interactive/network transports; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RequireBackgroundForBootstrapPlane { get; set; } = true;
}
