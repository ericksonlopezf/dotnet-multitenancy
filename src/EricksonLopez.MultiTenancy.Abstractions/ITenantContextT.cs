// Copyright © Erickson Lopez. MIT License.
namespace EricksonLopez.MultiTenancy;

/// <summary>
/// Provides access to strongly-typed tenant metadata in a customized multi-tenant model.
/// </summary>
/// <typeparam name="TTenant">The concrete tenant metadata type.</typeparam>
public interface ITenantContext<out TTenant> : ITenantContext
    where TTenant : class, ITenantInfo
{
    /// <summary>
    /// Gets the strongly-typed resolved tenant metadata.
    /// </summary>
    new TTenant? Tenant { get; }
}
