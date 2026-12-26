// Copyright © Erickson Lopez. MIT License.
#nullable enable

namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Defines the canonical security and execution planes isolating platform operators,
/// customer interactive users, machine-to-machine principals, and Day-0 bootstrap tasks.
/// </summary>
public enum ExecutionPlane : byte
{
    /// <summary>
    /// No execution plane has been established (e.g., anonymous or pre-authentication context).
    /// </summary>
    Unspecified = 0,

    /// <summary>
    /// Platform operator control plane (<c>CONTROL</c>). Must never carry tenant or company identifiers.
    /// </summary>
    Control = 1,

    /// <summary>
    /// Customer interactive tenant plane (<c>TENANT</c>) supporting single-tenant or 1:N holding company scopes.
    /// </summary>
    Tenant = 2,

    /// <summary>
    /// Non-human machine-to-machine service principal plane (<c>M2M</c>). Requires verified tenant and service principal identity.
    /// </summary>
    M2M = 3,

    /// <summary>
    /// Day-0 offline provisioning and catalog synchronization plane (<c>BOOTSTRAP</c>). Prohibited over network transports.
    /// </summary>
    Bootstrap = 4
}
