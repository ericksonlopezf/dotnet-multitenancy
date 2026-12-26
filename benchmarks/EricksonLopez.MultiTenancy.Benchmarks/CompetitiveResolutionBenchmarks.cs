// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using BenchmarkDotNet.Attributes;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class CompetitiveResolutionBenchmarks
{
    // EricksonLopez setup
    private Guid _guid;
    private string _guidString = null!;
    private TenantId _typedTenantId;
    private TenantId _otherTypedTenantId;
    private ITenantContext _resolvedContext = null!;
    private ScopedTenantContextAccessor _scopedAccessor = null!;

    // Legacy / Reflection / Ambient dictionary setup
    private static readonly AsyncLocal<Dictionary<string, object>> _ambientContext = new();
    private static readonly ConcurrentDictionary<string, object> _globalTenantCache = new();
    private static readonly Regex _subdomainRegex = new(@"^(?<tenant>[a-zA-Z0-9-]+)\.app\.domain\.com$", RegexOptions.Compiled);
    private string _hostHeader = null!;

    [GlobalSetup]
    public void Setup()
    {
        _guid = Guid.NewGuid();
        _guidString = _guid.ToString();
        _typedTenantId = TenantId.Create(_guid);
        _otherTypedTenantId = TenantId.Create(_guid);
        _hostHeader = "alpha-corp.app.domain.com";

        _resolvedContext = new TenantContextBuilder()
            .WithId(_guid)
            .WithName("alpha-corp")
            .WithProperty("Tier", "Enterprise")
            .BuildContext();

        _scopedAccessor = new ScopedTenantContextAccessor
        {
            TenantContext = _resolvedContext
        };

        // Ambient dictionary setup
        var dict = new Dictionary<string, object>
        {
            ["TenantId"] = _guidString,
            ["TenantName"] = "alpha-corp",
            ["Resolved"] = true
        };
        _ambientContext.Value = dict;
        _globalTenantCache.TryAdd("alpha-corp", dict);
    }

    // 1. EricksonLopez Zero-Allocation Resolution

    [Benchmark(Baseline = true)]
    public TenantId EricksonLopez_StronglyTypedId_Create()
    {
        return TenantId.Create(_guid);
    }

    /// <summary>
    /// Retrieves the active tenant context from the scoped accessor.
    /// </summary>
    /// <returns>The active <see cref="ITenantContext"/> instance, or <see langword="null"/> if unassigned.</returns>
    [Benchmark]
    public ITenantContext? EricksonLopez_ScopedAccessor_GetContext()
    {
        return _scopedAccessor.TenantContext;
    }

    /// <summary>
    /// Evaluates value equality between strongly-typed tenant identifiers.
    /// </summary>
    /// <returns><see langword="true"/> if both identifiers represent the same tenant; otherwise, <see langword="false"/>.</returns>
    [Benchmark]
    public bool EricksonLopez_TenantId_StructEquality()
    {
        return _typedTenantId == _otherTypedTenantId;
    }

    // 2. Conventional Dynamic / Ambient Patterns

    /// <summary>
    /// Performs tenant lookup from an ambient dictionary stored in asynchronous local storage.
    /// </summary>
    /// <returns>The resolved tenant identifier object, or <see langword="null"/> if not found.</returns>
    [Benchmark]
    public object? Conventional_AmbientAsyncLocal_DictionaryLookup()
    {
        var dict = _ambientContext.Value;
        return dict != null && dict.TryGetValue("TenantId", out var val) ? val : null;
    }

    /// <summary>
    /// Performs tenant lookup from a concurrent dictionary cache.
    /// </summary>
    /// <returns>The cached tenant dictionary object, or <see langword="null"/> if missing.</returns>
    [Benchmark]
    public object? Conventional_ConcurrentDictionary_CacheLookup()
    {
        return _globalTenantCache.TryGetValue("alpha-corp", out var val) ? val : null;
    }

    /// <summary>
    /// Extracts the tenant identifier substring from the host header using a compiled regular expression.
    /// </summary>
    /// <returns>The extracted tenant identifier string, or <see langword="null"/> if no match occurs.</returns>
    [Benchmark]
    public string? Conventional_Regex_SubdomainExtraction()
    {
        var match = _subdomainRegex.Match(_hostHeader);
        return match.Success ? match.Groups["tenant"].Value : null;
    }

    /// <summary>
    /// Formats a tenant cache key using conventional string formatting and object boxing.
    /// </summary>
    /// <returns>The formatted tenant key string.</returns>
    [Benchmark]
    public string Conventional_String_Boxing_And_Concatenation()
    {
        return string.Format("tenant_{0}_{1}", _guid.ToString(), "alpha-corp");
    }
}
