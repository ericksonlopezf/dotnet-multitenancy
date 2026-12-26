// Copyright © Erickson Lopez. MIT License.
using System;
using BenchmarkDotNet.Attributes;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.Benchmarks;

[MemoryDiagnoser]
public class TenantResolutionBenchmarks
{
    private Guid _guid;
    private string _guidString = null!;
    private TenantId _tenantId;
    private TenantId _otherSameTenantId;
    private ITenantContext _resolvedContext = null!;
    private ScopedTenantContextAccessor _accessor = null!;

    [GlobalSetup]
    public void Setup()
    {
        _guid = Guid.NewGuid();
        _guidString = _guid.ToString();
        _tenantId = TenantId.Create(_guid);
        _otherSameTenantId = TenantId.Create(_guid);

        _resolvedContext = new TenantContextBuilder()
            .WithId(_guid)
            .WithName("Benchmark Tenant")
            .WithProperty("Tier", "Enterprise")
            .BuildContext();

        _accessor = new ScopedTenantContextAccessor();
        _accessor.TenantContext = _resolvedContext;
    }

    [Benchmark(Baseline = true)]
    public TenantId TenantId_Create_FromGuid()
    {
        return TenantId.Create(_guid);
    }

    /// <summary>
    /// Attempts to parse a strongly-typed tenant identifier from a string.
    /// </summary>
    /// <returns><see langword="true"/> if the string was successfully parsed; otherwise, <see langword="false"/>.</returns>
    [Benchmark]
    public bool TenantId_TryCreate_FromString()
    {
        return TenantId.TryCreate(_guidString, out _);
    }

    /// <summary>
    /// Attempts to parse a strongly-typed tenant identifier from a zero-allocation character span.
    /// </summary>
    /// <returns><see langword="true"/> if the span was successfully parsed; otherwise, <see langword="false"/>.</returns>
    [Benchmark]
    public bool TenantId_TryCreate_FromSpan()
    {
        return TenantId.TryCreate(_guidString.AsSpan(), out _);
    }

    /// <summary>
    /// Evaluates value equality between two pre-constructed strongly-typed tenant identifiers.
    /// </summary>
    /// <returns><see langword="true"/> if both identifiers are equal; otherwise, <see langword="false"/>.</returns>
    [Benchmark]
    public bool TenantId_Equality()
    {
        return _tenantId == _otherSameTenantId;
    }

    /// <summary>
    /// Retrieves the active tenant context from the scoped accessor.
    /// </summary>
    /// <returns>The active <see cref="ITenantContext"/> instance, or <see langword="null"/> if unassigned.</returns>
    [Benchmark]
    public ITenantContext? ContextAccessor_GetContext()
    {
        return _accessor.TenantContext;
    }

    /// <summary>
    /// Determines whether the active tenant context has been resolved.
    /// </summary>
    /// <returns><see langword="true"/> if the tenant context is resolved; otherwise, <see langword="false"/>.</returns>
    [Benchmark]
    public bool ContextAccessor_IsResolved()
    {
        return _accessor.TenantContext?.IsResolved ?? false;
    }
}
