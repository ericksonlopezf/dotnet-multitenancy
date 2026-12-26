// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class RlsSessionContextBenchmarks : IDisposable
{
    private ITenantContext _tenantContext = null!;
    private FakeDbConnection _connection = null!;
    private FakeDbTransaction _transaction = null!;

    [GlobalSetup]
    public void Setup()
    {
        var tenantGuid = Guid.NewGuid();
        _tenantContext = new TenantContextBuilder()
            .WithId(tenantGuid)
            .WithName("Enterprise Benchmark Tenant")
            .WithProperty("Tier", "Enterprise")
            .BuildContext();

        _connection = new FakeDbConnection { RecordCommands = false };
        _connection.Open();
        _transaction = (FakeDbTransaction)_connection.BeginTransaction();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Dispose();
    }

    /// <summary>
    /// Releases the unmanaged database connection and transaction resources.
    /// </summary>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _transaction?.Dispose();
            _connection?.Dispose();
        }
    }

    /// <summary>
    /// Creates dynamic parameters from the active tenant context.
    /// </summary>
    /// <returns>A new <see cref="DynamicParameters"/> instance containing tenant properties.</returns>
    [Benchmark(Baseline = true)]
    public DynamicParameters Dapper_CreateTenantParameters()
    {
        return _tenantContext.CreateTenantParameters();
    }

    /// <summary>
    /// Enriches dynamic parameters with tenant information.
    /// </summary>
    /// <returns>The enriched <see cref="DynamicParameters"/> instance containing tenant properties.</returns>
    [Benchmark]
    public DynamicParameters Dapper_WithTenant_Extension()
    {
        var parameters = new DynamicParameters();
        parameters.Add("Status", "Active", DbType.String);
        parameters.Add("Amount", 100.50m, DbType.Decimal);
        return parameters.WithTenant(_tenantContext);
    }

    [Benchmark]
    public Task PostgreSql_SetLocal_RlsContext()
    {
        return _connection.SetTenantRlsContextAsync(_transaction, _tenantContext);
    }

    [Benchmark]
    public Task SqlServer_SetSessionContext()
    {
        return _connection.SetTenantSessionContextAsync(_transaction, _tenantContext, readOnly: true);
    }
}
