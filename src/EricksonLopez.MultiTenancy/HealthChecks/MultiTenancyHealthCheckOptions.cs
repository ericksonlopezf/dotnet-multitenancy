// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EricksonLopez.MultiTenancy.HealthChecks;

/// <summary>
/// Provides configuration options for <see cref="MultiTenancyHealthCheck"/>.
/// </summary>
public sealed class MultiTenancyHealthCheckOptions
{
    /// <summary>
    /// Gets or sets the health status returned when no <see cref="ITenantStore"/> is registered.
    /// </summary>
    /// <value>A <see cref="HealthStatus"/> value. The default value is <see cref="HealthStatus.Degraded"/>.</value>
    public HealthStatus FailureStatus { get; set; } = HealthStatus.Degraded;

    /// <summary>
    /// Gets or sets a value indicating whether diagnostic metadata and raw exception messages about the store
    /// are included in the health check result.
    /// </summary>
    /// <value>
    /// <see langword="true"/> to include store topology metadata and exception details; otherwise, <see langword="false"/>.
    /// The default value is <c>false</c> to prevent internal topology disclosure.
    /// </value>
    public bool IncludeDiagnosticData { get; set; }

    /// <summary>
    /// Gets or sets an optional asynchronous probe delegate used to verify tenant store responsiveness.
    /// </summary>
    public Func<ITenantStore, CancellationToken, Task<bool>>? StoreProbe { get; set; }
}
