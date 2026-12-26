// Copyright © Erickson Lopez. MIT License.
using System;
using BenchmarkDotNet.Attributes;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.Benchmarks;

[MemoryDiagnoser]
public class DapperTenantParameterBenchmarks
{
    private ITenantContext _tenantContext = null!;
    private Guid _guid;

    [GlobalSetup]
    public void Setup()
    {
        _guid = Guid.NewGuid();
        _tenantContext = new TenantContextBuilder()
            .WithId(_guid)
            .WithName("Benchmark Tenant")
            .BuildContext();
    }

    /// <summary>
    /// Creates dynamic parameters manually via Dapper API.
    /// </summary>
    /// <returns>A new <see cref="DynamicParameters"/> instance containing the tenant identifier.</returns>
    [Benchmark(Baseline = true)]
    public DynamicParameters Create_DynamicParameters_Manual()
    {
        var parameters = new DynamicParameters();
        parameters.Add("TenantId", _guid, System.Data.DbType.Guid);
        return parameters;
    }

    /// <summary>
    /// Creates tenant parameters using the multi-tenancy extension method.
    /// </summary>
    /// <returns>A new <see cref="DynamicParameters"/> instance created from the active tenant context.</returns>
    [Benchmark]
    public DynamicParameters Create_TenantParameters_Extension()
    {
        return _tenantContext.CreateTenantParameters();
    }

    /// <summary>
    /// Enriches existing dynamic parameters with tenant information using extension method.
    /// </summary>
    /// <returns>The enriched <see cref="DynamicParameters"/> instance containing tenant properties.</returns>
    [Benchmark]
    public DynamicParameters WithTenant_Existing_Parameters()
    {
        var parameters = new DynamicParameters();
        parameters.Add("Status", "Active");
        return parameters.WithTenant(_tenantContext);
    }
}
