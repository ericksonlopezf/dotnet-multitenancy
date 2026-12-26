// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Testing;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace EricksonLopez.MultiTenancy.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class PostgreSqlMultiPlaneRlsIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private MultiPlanePostgresContainerFixture _fixture = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _fixture = new MultiPlanePostgresContainerFixture(_container.GetConnectionString());

        await using var adminConn = new NpgsqlConnection(_fixture.AdminConnectionString);
        await adminConn.OpenAsync();

        await using (var ddl = adminConn.CreateCommand())
        {
            ddl.CommandText = """
                CREATE TABLE public.tenants (
                    id uuid PRIMARY KEY,
                    name text NOT NULL UNIQUE,
                    connection_string text NULL,
                    is_active boolean NOT NULL DEFAULT true,
                    properties jsonb NOT NULL DEFAULT '{}'::jsonb
                );

                ALTER TABLE public.tenants ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public.tenants FORCE ROW LEVEL SECURITY;

                CREATE POLICY tenants_permissive_select ON public.tenants
                    AS PERMISSIVE FOR ALL
                    USING (true)
                    WITH CHECK (true);

                CREATE POLICY tenants_restrictive_all ON public.tenants
                    AS RESTRICTIVE FOR ALL
                    USING (
                        current_setting('app.current_plane', true) IN ('CONTROL', 'BOOTSTRAP', 'TENANT', '')
                        OR current_setting('app.current_plane', true) IS NULL
                    )
                    WITH CHECK (true);

                CREATE TABLE public.invoices (
                    id uuid PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    company_id uuid NULL,
                    code text NOT NULL
                );

                ALTER TABLE public.invoices ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public.invoices FORCE ROW LEVEL SECURITY;

                CREATE POLICY invoices_permissive_plane ON public.invoices
                    AS PERMISSIVE FOR ALL
                    USING (
                        current_setting('app.current_plane', true) = 'CONTROL'
                        OR (
                            current_setting('app.current_plane', true) IN ('TENANT', 'M2M')
                            AND tenant_id = NULLIF(current_setting('app.current_tenant_id', true), '')::uuid
                        )
                    )
                    WITH CHECK (
                        current_setting('app.current_plane', true) = 'CONTROL'
                        OR (
                            current_setting('app.current_plane', true) IN ('TENANT', 'M2M')
                            AND tenant_id = NULLIF(current_setting('app.current_tenant_id', true), '')::uuid
                        )
                    );

                CREATE POLICY invoices_restrictive_company ON public.invoices
                    AS RESTRICTIVE FOR ALL
                    USING (
                        current_setting('app.current_plane', true) = 'CONTROL'
                        OR NULLIF(current_setting('app.current_company_id', true), '') IS NULL
                        OR company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                    )
                    WITH CHECK (
                        current_setting('app.current_plane', true) = 'CONTROL'
                        OR NULLIF(current_setting('app.current_company_id', true), '') IS NULL
                        OR company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                    );
                """;
            await ddl.ExecuteNonQueryAsync();
        }

        await _fixture.ProvisionLeastPrivilegeRoleAsync(adminConn, ["public"]);
    }

    public async Task DisposeAsync()
    {
        if (_fixture is not null)
        {
            await _fixture.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    [Fact]
    public async Task RolePrivilegeVerifier_RuntimeAppUserVsSuperuser_EnforcesLeastPrivilege()
    {
        var offlineCheck = PostgreSqlRolePrivilegeVerifier.VerifyConnectionString(_fixture.RuntimeConnectionString);
        offlineCheck.IsSuccess.Should().BeTrue();
        offlineCheck.Value.Should().Be(_fixture.AppRoleName);

        await using var appConn = new NpgsqlConnection(_fixture.RuntimeConnectionString);
        var runtimeReport = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(appConn);
        runtimeReport.IsSuccess.Should().BeTrue();
        runtimeReport.Value.CurrentRole.Should().Be(_fixture.AppRoleName);
        runtimeReport.Value.IsSuperuser.Should().BeFalse();
        runtimeReport.Value.CanBypassRls.Should().BeFalse();
        runtimeReport.Value.IsCompliant.Should().BeTrue();

        await using var adminConn = new NpgsqlConnection(_fixture.AdminConnectionString);
        var superuserReport = await PostgreSqlRolePrivilegeVerifier.VerifyRuntimeRoleAsync(adminConn);
        superuserReport.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task RlsDiagnostics_ForcedStrictCatalog_ValidatesAllTablesSuccessfully()
    {
        await using var adminConn = new NpgsqlConnection(_fixture.AdminConnectionString);
        await PostgreSqlRlsDiagnostics.ValidateRlsPoliciesAsync(adminConn, "public");

        var strictResult = await PostgreSqlRlsDiagnostics.VerifyStrictRlsCatalogAsync(adminConn);
        strictResult.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task MultiPlaneWriteAndReadOnlyTransactions_ConcurrentAndPooledTenants_IsolateRowsAndPreventLeakage()
    {
        var tenantA = TenantId.NewId();
        var tenantB = TenantId.NewId();
        var companyA1 = Guid.NewGuid();
        var companyA2 = Guid.NewGuid();

        var ctxA1 = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(tenantA, companyA1)
            .Build();
        var ctxA2 = new MultiPlaneContextBuilder()
            .AsHoldingCompanyPlane(tenantA, companyA2)
            .Build();
        var ctxB = new MultiPlaneContextBuilder()
            .AsTenantPlane(tenantB)
            .Build();
        var controlCtx = new MultiPlaneContextBuilder()
            .AsControlPlane()
            .Build();

        // Insert under Tenant A / Company A1
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        await using (var tx = await conn.BeginMultiPlaneWriteTransactionAsync(ctxA1))
        {
            await InsertInvoiceAsync(conn, tx, Guid.NewGuid(), tenantA.Value, companyA1, "INV-A1-001");
            await tx.CommitAsync();
        }

        // Insert under Tenant A / Company A2
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        await using (var tx = await conn.BeginMultiPlaneWriteTransactionAsync(ctxA2))
        {
            await InsertInvoiceAsync(conn, tx, Guid.NewGuid(), tenantA.Value, companyA2, "INV-A2-001");
            await tx.CommitAsync();
        }

        // Insert under Tenant B
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        await using (var tx = await conn.BeginMultiPlaneWriteTransactionAsync(ctxB))
        {
            await InsertInvoiceAsync(conn, tx, Guid.NewGuid(), tenantB.Value, null, "INV-B-001");
            await tx.CommitAsync();
        }

        // Verify Tenant A / Company A1 sees only INV-A1-001 in read-only transaction
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        await using (var tx = await conn.BeginMultiPlaneReadOnlyTransactionAsync(ctxA1))
        {
            var codes = await ReadInvoiceCodesAsync(conn, tx);
            codes.Should().Equal("INV-A1-001");
            await tx.CommitAsync();
        }

        // Verify Tenant B sees only INV-B-001
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        await using (var tx = await conn.BeginMultiPlaneReadOnlyTransactionAsync(ctxB))
        {
            var codes = await ReadInvoiceCodesAsync(conn, tx);
            codes.Should().Equal("INV-B-001");
            await tx.CommitAsync();
        }

        // Verify pooled connection without set_config sees ZERO rows (zero pool contamination!)
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT code FROM public.invoices ORDER BY code;";
            var codes = new List<string>();
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                codes.Add(reader.GetString(0));
            }

            codes.Should().BeEmpty();
        }

        // Verify Control plane sees all 3 rows
        await using (var conn = new NpgsqlConnection(_fixture.RuntimeConnectionString))
        await using (var tx = await conn.BeginMultiPlaneReadOnlyTransactionAsync(controlCtx))
        {
            var codes = await ReadInvoiceCodesAsync(conn, tx);
            codes.Should().BeEquivalentTo(["INV-A1-001", "INV-A2-001", "INV-B-001"]);
            await tx.CommitAsync();
        }
    }

    [Fact]
    public async Task PostgreSqlTenantStore_SeededCatalog_ResolvesByIdAndName()
    {
        var tenantId = TenantId.NewId();
        var tenantName = $"acme-{tenantId.Value:N}";

        await using (var adminConn = new NpgsqlConnection(_fixture.AdminConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = adminConn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO public.tenants (id, name, connection_string, is_active, properties)
                VALUES (@id, @name, NULL, true, '{"tier":"enterprise"}'::jsonb);
                """;
            cmd.Parameters.AddWithValue("id", tenantId.Value);
            cmd.Parameters.AddWithValue("name", tenantName);
            await cmd.ExecuteNonQueryAsync();
        }

        var store = new PostgreSqlTenantStore(_fixture.RuntimeConnectionString);
        var byId = await store.GetTenantAsync(tenantId);
        byId.IsSuccess.Should().BeTrue();
        byId.Value.Id.Should().Be(tenantId);
        byId.Value.Name.Should().Be(tenantName);
        byId.Value.IsActive.Should().BeTrue();
        byId.Value.Properties.Should().ContainKey("tier").WhoseValue.Should().Be("enterprise");

        var byName = await store.GetTenantByIdentifierAsync(tenantName);
        byName.IsSuccess.Should().BeTrue();
        byName.Value.Id.Should().Be(tenantId);
    }

    private static async Task InsertInvoiceAsync(
        DbConnection conn,
        DbTransaction tx,
        Guid id,
        Guid tenantId,
        Guid? companyId,
        string code)
    {
        await using var cmd = (NpgsqlCommand)conn.CreateCommand();
        cmd.Transaction = (NpgsqlTransaction)tx;
        cmd.CommandText = """
            INSERT INTO public.invoices (id, tenant_id, company_id, code)
            VALUES (@id, @tenantId, @companyId, @code);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("tenantId", tenantId);
        cmd.Parameters.AddWithValue("companyId", (object?)companyId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("code", code);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ReadInvoiceCodesAsync(DbConnection conn, DbTransaction tx)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT code FROM public.invoices ORDER BY code;";
        var list = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }
}
