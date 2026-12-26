// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.MultiTenancy.Authentication;

/// <summary>
/// Specifies options for configuring per-tenant authentication schemes and cookie isolation.
/// </summary>
public class TenantAuthenticationOptions
{
    /// <summary>
    /// Gets or sets a delegate that dynamically selects the default authentication scheme for the active tenant.
    /// </summary>
    public Func<ITenantInfo, string?>? DefaultSchemeSelector { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether per-tenant <see cref="Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions"/>
    /// instances automatically append the tenant identifier to <c>Cookie.Name</c> to prevent shared-domain or path-based cookie collisions.
    /// </summary>
    /// <value><see langword="true"/> to suffix cookie names with the tenant identifier; otherwise, <see langword="false"/>. The default value is <c>false</c>.</value>
    public bool IsolateCookieNamesPerTenant { get; set; }
}
