// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;

namespace EricksonLopez.MultiTenancy.AspNetCore.Options;

/// <summary>
/// Specifies configuration options for <see cref="Strategies.HostNameTenantResolutionStrategy"/>.
/// </summary>
public sealed class HostNameTenantResolutionStrategyOptions
{
    /// <summary>
    /// Gets or sets the base domain to strip from incoming hostnames (for example, <c>platform.com</c>).
    /// When set, a request to <c>api.tenant1.platform.com</c> resolves to <c>tenant1</c> rather than <c>api</c>.
    /// </summary>
    /// <value>The base domain suffix, or <see langword="null"/> when hostnames are parsed without stripping a base domain. The default value is <see langword="null"/>.</value>
    public string? BaseDomain { get; set; }

    /// <summary>
    /// Gets or sets an optional regular expression pattern with a named capture group <c>(?&lt;tenant&gt;...)</c>
    /// to extract the tenant identifier from complex multi-tiered hostnames.
    /// </summary>
    /// <value>A regular expression pattern string, or <see langword="null"/> to use segment-based extraction. The default value is <see langword="null"/>.</value>
    public string? ExtractionPattern { get; set; }

    /// <summary>
    /// Gets or sets the zero-based subdomain segment index from the right of the base domain.
    /// </summary>
    /// <value>A non-negative zero-based segment index (where <c>0</c> is the immediate segment preceding the base domain). The default value is <c>0</c>.</value>
    public int SubdomainIndexFromRight { get; set; }

    /// <summary>
    /// Gets the case-insensitive set of reserved subdomains (for example, <c>"www"</c>, <c>"api"</c>, <c>"auth"</c>)
    /// that must be skipped during hostname tenant resolution.
    /// </summary>
    /// <value>A mutable case-insensitive set of excluded subdomain labels. The default value is an empty set.</value>
    public ISet<string> ExcludedSubdomains { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
