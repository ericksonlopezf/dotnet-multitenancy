// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.AspNetCore;

/// <summary>
/// Wires <see cref="MultiTenantSignalRHubFilter"/> into global ASP.NET Core SignalR <see cref="HubOptions"/>.
/// </summary>
internal sealed class MultiTenantSignalRHubOptionsSetup : IConfigureOptions<HubOptions>
{
    private readonly MultiTenantSignalRHubFilter _filter;

    public MultiTenantSignalRHubOptionsSetup(MultiTenantSignalRHubFilter filter)
    {
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
    }

    public void Configure(HubOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddFilter(_filter);
    }
}
