// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides a production-grade implementation of <see cref="IPostgreSqlTenantSessionContext"/>
/// for establishing PostgreSQL session-level or transaction-level RLS context.
/// </summary>
public sealed class PostgreSqlTenantSessionContext : IPostgreSqlTenantSessionContext
{
    private readonly string _companySessionVariable;
    private readonly string _tenantSessionVariable;
    private readonly bool _failClosed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlTenantSessionContext"/> class.
    /// </summary>
    /// <param name="companySessionVariable">The session variable for company (default: <see cref="PostgreSqlRlsExtensions.DefaultCompanySessionVariable"/>).</param>
    /// <param name="tenantSessionVariable">The session variable for tenant (default: <see cref="PostgreSqlRlsExtensions.DefaultTenantSessionVariable"/>).</param>
    /// <param name="failClosed">Whether to fail closed when tenant or company is empty.</param>
    public PostgreSqlTenantSessionContext(
        string companySessionVariable = PostgreSqlRlsExtensions.DefaultCompanySessionVariable,
        string tenantSessionVariable = PostgreSqlRlsExtensions.DefaultTenantSessionVariable,
        bool failClosed = true)
    {
        _companySessionVariable = companySessionVariable;
        _tenantSessionVariable = tenantSessionVariable;
        _failClosed = failClosed;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Configured session variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="isLocal"/> is <see langword="true"/> and <paramref name="transaction"/> is <see langword="null"/>.</exception>
    /// <exception cref="TenantNotFoundException">Fail-closed mode is enabled and <paramref name="tenantId"/> or <paramref name="companyId"/> is <see cref="Guid.Empty"/>.</exception>
    public async ValueTask SetSessionContextAsync(
        DbConnection connection,
        Guid tenantId,
        Guid? companyId = null,
        bool isLocal = false,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (_failClosed && (tenantId == Guid.Empty || (companyId.HasValue && companyId.Value == Guid.Empty)))
        {
            throw new TenantNotFoundException("Tenant or Company identifier is empty. Cannot establish RLS context in fail-closed mode.");
        }

        var effectiveCompanyId = companyId ?? Guid.Empty;

        await connection.SetDualTenantContextAsync(
            effectiveCompanyId,
            tenantId,
            isLocal,
            transaction,
            _companySessionVariable,
            _tenantSessionVariable,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Configured session variable names are invalid.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="isLocal"/> is <see langword="true"/> and <paramref name="transaction"/> is <see langword="null"/>.</exception>
    public async ValueTask ResetSessionContextAsync(
        DbConnection connection,
        bool isLocal = false,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await connection.SetDualTenantContextAsync(
            Guid.Empty,
            Guid.Empty,
            isLocal,
            transaction,
            _companySessionVariable,
            _tenantSessionVariable,
            cancellationToken).ConfigureAwait(false);
    }
}
