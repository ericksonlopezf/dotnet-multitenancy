// Copyright © Erickson Lopez. MIT License.
#nullable enable

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Represents the empirical result of inspecting active PostgreSQL role privileges in <c>pg_catalog.pg_roles</c>.
/// </summary>
/// <param name="CurrentRole">The active PostgreSQL <c>current_user</c> role name.</param>
/// <param name="IsSuperuser">Indicates whether <c>rolsuper</c> is enabled on the active role.</param>
/// <param name="CanBypassRls">Indicates whether <c>rolbypassrls</c> is enabled on the active role.</param>
/// <param name="IsMemberOfRequiredRole">Indicates whether the active role satisfies <see cref="PostgreSqlRolePrivilegeOptions.RequiredRoleMembership"/>.</param>
/// <param name="IsCompliant">Indicates whether all least-privilege invariants (<c>NOSUPERUSER</c>, <c>NOBYPASSRLS</c>, non-prohibited identity, required membership) are satisfied.</param>
/// <param name="ViolationReason">Contains the diagnostic violation description if non-compliant; otherwise <see langword="null"/>.</param>
public sealed record PostgreSqlRolePrivilegeReport(
    string CurrentRole,
    bool IsSuperuser,
    bool CanBypassRls,
    bool IsMemberOfRequiredRole,
    bool IsCompliant,
    string? ViolationReason = null);
