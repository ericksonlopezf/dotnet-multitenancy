// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.MultiTenancy.Stores;

/// <summary>
/// Provides configuration options for <see cref="HttpRemoteTenantStore{TTenant}"/>.
/// </summary>
public sealed class HttpRemoteTenantStoreOptions
{
    /// <summary>
    /// Gets or sets the base address of the remote tenant service.
    /// </summary>
    /// <value>An absolute HTTPS (or loopback HTTP) <see cref="Uri"/>, or <see langword="null"/> to rely on the injected <c>HttpClient.BaseAddress</c>. The default value is <see langword="null"/>.</value>
    public Uri? BaseAddress { get; set; }

    /// <summary>
    /// Gets or sets the endpoint template used to look up a tenant by <see cref="TenantId"/>.
    /// </summary>
    /// <value>A composite format string where <c>{0}</c> receives the tenant identifier. The default value is <c>"/api/tenants/{0}"</c>.</value>
    public string EndpointTemplate { get; set; } = "/api/tenants/{0}";

    /// <summary>
    /// Gets or sets the endpoint template used to look up a tenant by string identifier.
    /// </summary>
    /// <value>A composite format string where <c>{0}</c> receives the URL-escaped tenant identifier. The default value is <c>"/api/tenants/by-identifier/{0}"</c>.</value>
    public string IdentifierEndpointTemplate { get; set; } = "/api/tenants/by-identifier/{0}";

    /// <summary>
    /// Gets or sets the per-request timeout duration for remote store lookups.
    /// </summary>
    /// <value>A <see cref="TimeSpan"/> limiting each HTTP lookup; non-positive or infinite values disable the extra timeout token. The default value is <c>5 seconds</c>.</value>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets a value indicating whether non-loopback remote endpoints must use HTTPS.
    /// </summary>
    /// <value><see langword="true"/> to reject non-HTTPS non-loopback endpoints; otherwise, <see langword="false"/>. The default value is <c>true</c>.</value>
    public bool RequireHttps { get; set; } = true;
}
