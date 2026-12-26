// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EricksonLopez.MultiTenancy.Benchmarks;

[MemoryDiagnoser]
[ShortRunJob]
public class MultiStrategyResolutionBenchmarks
{
    private DefaultHttpContext _httpContext = null!;
    private IHttpContextAccessor _accessor = null!;
    private HeaderTenantResolutionStrategy _headerStrategy = null!;
    private ClaimTenantResolutionStrategy _claimStrategy = null!;
    private BasePathTenantResolutionStrategy _basePathStrategy = null!;
    private DelegateTenantResolutionStrategy _delegateStrategy = null!;
    private List<ITenantResolutionStrategy> _multiStrategyList = null!;
    private InMemoryTenantStore _tenantStore = null!;
    private TenantResolutionMiddleware _sequentialMiddleware = null!;
    private TenantResolutionMiddleware _conflictDetectionMiddleware = null!;
    private Guid _tenantGuid;
    private string _tenantGuidString = null!;

    /// <summary>
    /// Initializes HTTP contexts, security claims, resolution strategies, tenant store, and real middleware instances.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        _tenantGuid = Guid.NewGuid();
        _tenantGuidString = _tenantGuid.ToString();
        var tenantId = TenantId.Create(_tenantGuid);

        _httpContext = new DefaultHttpContext();
        _httpContext.Request.Headers["X-Tenant-ID"] = _tenantGuidString;
        _httpContext.Request.Path = new PathString($"/{_tenantGuidString}/api/v1/orders");

        var claims = new[] { new Claim("tenant_id", _tenantGuidString) };
        var identity = new ClaimsIdentity(claims, "TestAuth");
        _httpContext.User = new ClaimsPrincipal(identity);

        _accessor = new HttpContextAccessor { HttpContext = _httpContext };

        _headerStrategy = new HeaderTenantResolutionStrategy(_accessor, "X-Tenant-ID");
        _claimStrategy = new ClaimTenantResolutionStrategy(_accessor, "tenant_id");
        _basePathStrategy = new BasePathTenantResolutionStrategy(_accessor);
        _delegateStrategy = new DelegateTenantResolutionStrategy(_ => ValueTask.FromResult(Result<TenantId>.Success(tenantId)));

        _multiStrategyList = new List<ITenantResolutionStrategy>
        {
            _headerStrategy,
            _claimStrategy,
            _basePathStrategy,
            _delegateStrategy
        };

        _tenantStore = new InMemoryTenantStore(new[]
        {
            new TenantInfo(tenantId, "benchmark-tenant")
        });

        _sequentialMiddleware = new TenantResolutionMiddleware(
            static _ => Task.CompletedTask,
            NullLogger<TenantResolutionMiddleware>.Instance,
            Options.Create(new TenantResolutionMiddlewareOptions
            {
                WriteProblemDetailsOnConflict = false
            }));

        _conflictDetectionMiddleware = new TenantResolutionMiddleware(
            static _ => Task.CompletedTask,
            NullLogger<TenantResolutionMiddleware>.Instance,
            Options.Create(new TenantResolutionMiddlewareOptions
            {
                WriteProblemDetailsOnConflict = true
            }));
    }

    /// <summary>
    /// Executes tenant resolution from HTTP request headers.
    /// </summary>
    /// <returns>A value task containing the resolved tenant identifier result.</returns>
    [Benchmark(Baseline = true)]
    public ValueTask<Result<TenantId>> SingleStrategy_Header_Resolve()
    {
        return _headerStrategy.ResolveTenantIdAsync();
    }

    /// <summary>
    /// Executes tenant resolution from user claims identity.
    /// </summary>
    /// <returns>A value task containing the resolved tenant identifier result.</returns>
    [Benchmark]
    public ValueTask<Result<TenantId>> SingleStrategy_Claim_Resolve()
    {
        return _claimStrategy.ResolveTenantIdAsync();
    }

    /// <summary>
    /// Executes tenant resolution from request URL base path.
    /// </summary>
    /// <returns>A value task containing the resolved tenant identifier result.</returns>
    [Benchmark]
    public ValueTask<Result<TenantId>> SingleStrategy_BasePath_Resolve()
    {
        return _basePathStrategy.ResolveTenantIdAsync();
    }

    [Benchmark]
    public Task MultiStrategy_Sequential_Fallback()
    {
        var scopedAccessor = new ScopedTenantContextAccessor();
        return _sequentialMiddleware.InvokeAsync(_httpContext, _multiStrategyList, _tenantStore, scopedAccessor);
    }

    [Benchmark]
    public Task MultiStrategy_FailClosed_ConflictDetection()
    {
        var scopedAccessor = new ScopedTenantContextAccessor();
        return _conflictDetectionMiddleware.InvokeAsync(_httpContext, _multiStrategyList, _tenantStore, scopedAccessor);
    }
}
