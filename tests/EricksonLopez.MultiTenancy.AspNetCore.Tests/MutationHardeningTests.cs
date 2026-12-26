// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.AspNetCore.Routing;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MutationHardeningTests
{
    private static readonly Guid TidAGuid = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly TenantId TidA = new(TidAGuid);
    private static readonly Guid TidBGuid = Guid.Parse("22222222-2222-7222-8222-222222222222");
    private static readonly TenantId TidB = new(TidBGuid);
    private static readonly Guid CidGuid = Guid.Parse("33333333-3333-7333-8333-333333333333");
    private static readonly Guid Bid1Guid = Guid.Parse("44444444-4444-7444-8444-444444444444");
    private static readonly Guid Bid2Guid = Guid.Parse("55555555-5555-7555-8555-555555555555");
    private static readonly Guid UidGuid = Guid.Parse("66666666-6666-7666-8666-666666666666");
    private static readonly Guid SpGuid = Guid.Parse("77777777-7777-7777-8777-777777777777");

    private sealed class DeadlockingSyncContext : SynchronizationContext
    {
        private static readonly AsyncLocal<DeadlockingSyncContext?> Active = new();
        private readonly int _phase;
        private readonly int _modulus;
        private int _step;

        private DeadlockingSyncContext(int phase, int modulus)
        {
            _phase = phase;
            _modulus = modulus;
        }

        public System.Collections.Concurrent.ConcurrentBag<string> ProductionCaptures { get; } = [];

        public static Task YieldAsync()
        {
            var current = Active.Value;
            if (current is null)
            {
                var tcsDefault = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ThreadPool.QueueUserWorkItem(static s => ((TaskCompletionSource)s!).TrySetResult(), tcsDefault);
                return tcsDefault.Task;
            }

            var idx = Interlocked.Increment(ref current._step) - 1;
            if ((idx % current._modulus) != current._phase)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThreadPool.QueueUserWorkItem(static s => ((TaskCompletionSource)s!).TrySetResult(), tcs);
            return tcs.Task;
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            var targetTypeName = (state as Delegate)?.Target?.GetType().FullName
                ?? state?.GetType().FullName
                ?? d.Target?.GetType().FullName
                ?? string.Empty;

            if (targetTypeName.Contains("EricksonLopez.MultiTenancy.", StringComparison.Ordinal) &&
                !targetTypeName.Contains(nameof(MutationHardeningTests), StringComparison.Ordinal))
            {
                ProductionCaptures.Add(targetTypeName);
            }

            ThreadPool.QueueUserWorkItem(
                static s =>
                {
                    var (ctx, cb, arg) = ((DeadlockingSyncContext, SendOrPostCallback, object?))s!;
                    var prev = Current;
                    SetSynchronizationContext(ctx);
                    try
                    {
                        cb(arg);
                    }
                    finally
                    {
                        SetSynchronizationContext(prev);
                    }
                },
                (this, d, state));
        }

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException();

        public static async Task RunAsync(Func<Task> action)
        {
            const int phases = 6;
            for (var phase = 0; phase < phases; phase++)
            {
                var ctx = new DeadlockingSyncContext(phase, phases);
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Active.Value = ctx;
                    var prev = Current;
                    SetSynchronizationContext(ctx);
                    try
                    {
                        action().ContinueWith(
                            t =>
                            {
                                if (t.IsFaulted)
                                {
                                    tcs.TrySetException(t.Exception!.InnerExceptions);
                                }
                                else if (t.IsCanceled)
                                {
                                    tcs.TrySetCanceled();
                                }
                                else
                                {
                                    tcs.TrySetResult();
                                }
                            },
                            TaskScheduler.Default);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                    finally
                    {
                        SetSynchronizationContext(prev);
                    }
                });

                await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                ctx.ProductionCaptures.Should().BeEmpty($"production async state machines must use ConfigureAwait(false) (phase {phase})");
            }
        }
    }

    private sealed record LogRecord(LogLevel Level, EventId EventId, string Message);

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogRecord> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogRecord(logLevel, eventId, formatter(state, exception)));
        }
    }

    private sealed class YieldingMemoryStream : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            await base.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class YieldingBranchValidator : IBranchScopeValidator
    {
        public async ValueTask<bool> IsBranchAuthorizedAsync(TenantId tenantId, Guid? companyId, Guid branchId, CancellationToken cancellationToken = default)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return true;
        }
    }

    private sealed class YieldingStrategy(TenantId resultId, TenantResolutionSource source = TenantResolutionSource.Route, string name = "Yielding") : ITenantResolutionStrategy
    {
        public string StrategyName => name;
        public TenantResolutionSource Source => source;

        public async ValueTask<Result<TenantId>> ResolveTenantIdAsync(CancellationToken cancellationToken = default)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return resultId.IsEmpty
                ? Result<TenantId>.Failure(TenantErrors.Unresolved)
                : Result<TenantId>.Success(resultId);
        }
    }

    private sealed class YieldingIdOnlyStore(Func<TenantId, Result<ITenantInfo>> byId) : ITenantStore
    {
        public async Task<Result<ITenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return byId(tenantId);
        }
    }

    private sealed class YieldingStore(Func<TenantId, Result<ITenantInfo>> byId, Func<string, Result<ITenantInfo>>? bySlug = null)
        : ITenantStore, ITenantLookupStore
    {
        public async Task<Result<ITenantInfo>> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken = default)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return byId(tenantId);
        }

        public async Task<Result<ITenantInfo>> GetTenantByIdentifierAsync(string identifier, CancellationToken cancellationToken = default)
        {
            await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false);
            return bySlug is not null ? bySlug(identifier) : Result<ITenantInfo>.Failure(TenantErrors.NotFound(TenantId.Empty));
        }
    }

    private sealed class SampleOpts
    {
        public string Tag { get; set; } = "default";
    }

    private sealed class SimpleHub : Hub
    {
        public string Echo() => "echo";
    }

    [AllowAnonymousTenant]
    private class ClassLevelAnonHub : Hub
    {
        public string Ping() => "class-anon";
    }

    private sealed class DerivedClassAnonHub : ClassLevelAnonHub
    {
    }

    private class MethodInheritedBaseHub : Hub
    {
        [AllowAnonymousTenant]
        public virtual string VirtualAnon() => "base-anon";
    }

    private sealed class MethodInheritedDerivedHub : MethodInheritedBaseHub
    {
        public override string VirtualAnon() => "derived-anon";
    }

    private sealed class FakeHttpCtxFeature : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class TrackingHubCallerContext : HubCallerContext, IDisposable
    {
        private readonly FeatureCollection _features = new();
        private readonly Dictionary<object, object?> _items = new();
        private readonly CancellationTokenSource _cts = new();

        public TrackingHubCallerContext(string connectionId, ClaimsPrincipal? user, HttpContext? httpContext = null)
        {
            ConnectionId = connectionId;
            User = user;
            if (httpContext is not null)
            {
                _features.Set<IHttpContextFeature>(new FakeHttpCtxFeature { HttpContext = httpContext });
            }
        }

        public int AbortCount { get; private set; }
        public override string ConnectionId { get; }
        public override string? UserIdentifier => User?.FindFirst("sub")?.Value;
        public override ClaimsPrincipal? User { get; }
        public override IDictionary<object, object?> Items => _items;
        public override IFeatureCollection Features => _features;
        public override CancellationToken ConnectionAborted => _cts.Token;

        public override void Abort()
        {
            AbortCount++;
            _cts.Cancel();
        }

        public void Dispose() => _cts.Dispose();
    }

    private static (string Type, string Title, int Status, string Detail, string? Code) ParseProblem(HttpContext ctx)
    {
        ctx.Response.Body.Seek(0, SeekOrigin.Begin);
        using var doc = JsonDocument.Parse(ctx.Response.Body);
        var root = doc.RootElement;
        return (
            root.GetProperty("type").GetString()!,
            root.GetProperty("title").GetString()!,
            root.GetProperty("status").GetInt32(),
            root.GetProperty("detail").GetString()!,
            root.TryGetProperty("code", out var c) ? c.GetString() : null);
    }

    [Fact]
    public async Task ConfigureAwaitFalse_AcrossMiddlewaresStrategiesFiltersAndSignalR_KillsAllAsyncContinuationMutants()
    {
        var activeTenant = new TenantInfo(TidA, "acme", isActive: true);
        var inactiveTenant = new TenantInfo(TidB, "globex", isActive: false);

        await DeadlockingSyncContext.RunAsync(async () =>
        {
            // 1. TenantResolutionMiddleware async branches (success, conflict 409, conflicting claims, spoofing, untrusted header, required 401, anon pass, 503, 404, inactive 403)
            var logger = new RecordingLogger<TenantResolutionMiddleware>();
            var mw = new TenantResolutionMiddleware(
                async _ => await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false),
                logger,
                Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
                {
                    RequireTenant = true,
                    FailOnStoreMiss = true,
                    RejectInactiveTenants = true,
                    WriteProblemDetailsOnConflict = true
                }));

            var store = new YieldingStore(
                id => id == TidA
                    ? Result<ITenantInfo>.Success(activeTenant)
                    : (id == TidB ? Result<ITenantInfo>.Success(inactiveTenant) : Result<ITenantInfo>.Failure(TenantErrors.NotFound(id))),
                slug => string.Equals(slug, "acme", StringComparison.OrdinalIgnoreCase)
                    ? Result<ITenantInfo>.Success(activeTenant)
                    : Result<ITenantInfo>.Failure(TenantErrors.NotFound(TidA)));

            HttpContext NewHttp(ClaimsPrincipal? user = null, bool anon = false)
            {
                var c = new DefaultHttpContext { Response = { Body = new YieldingMemoryStream() } };
                if (user is not null)
                {
                    c.User = user;
                }

                if (anon)
                {
                    c.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()), "anon"));
                }

                return c;
            }

            // Success
            await mw.InvokeAsync(NewHttp(), [new YieldingStrategy(TidA)], store, new ScopedTenantContextAccessor());
            // Conflict 409
            await mw.InvokeAsync(NewHttp(), [new YieldingStrategy(TidA, name: "S1"), new YieldingStrategy(TidB, name: "S2")], store, new ScopedTenantContextAccessor());
            // Conflicting JWT claims 403
            var conflictUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("tenant", TidBGuid.ToString())], "Bearer"));
            await mw.InvokeAsync(NewHttp(conflictUser), [new YieldingStrategy(TidA)], store, new ScopedTenantContextAccessor());
            // Spoofing GUID claim vs strategy 403
            var userA = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString())], "Bearer"));
            await mw.InvokeAsync(NewHttp(userA), [new YieldingStrategy(TidB)], store, new ScopedTenantContextAccessor());
            // Untrusted header for authenticated user without claim 403
            var userNoClaim = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", UidGuid.ToString())], "Bearer"));
            await mw.InvokeAsync(NewHttp(userNoClaim), [new YieldingStrategy(TidA, TenantResolutionSource.Header)], store, new ScopedTenantContextAccessor());
            // Unresolved required 401 & Unresolved anonymous pass
            await mw.InvokeAsync(NewHttp(), [new YieldingStrategy(TenantId.Empty)], store, new ScopedTenantContextAccessor());
            await mw.InvokeAsync(NewHttp(anon: true), [new YieldingStrategy(TenantId.Empty)], store, new ScopedTenantContextAccessor());
            // Store miss 404, store miss anonymous pass, slug mismatch on store miss 403
            var missingId = TenantId.NewId();
            await mw.InvokeAsync(NewHttp(), [new YieldingStrategy(missingId)], store, new ScopedTenantContextAccessor());
            await mw.InvokeAsync(NewHttp(anon: true), [new YieldingStrategy(missingId)], store, new ScopedTenantContextAccessor());
            var slugUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "wrong-slug")], "Bearer"));
            await mw.InvokeAsync(NewHttp(slugUser), [new YieldingStrategy(missingId)], store, new ScopedTenantContextAccessor());
            // Slug mismatch on found tenant 403
            await mw.InvokeAsync(NewHttp(slugUser), [new YieldingStrategy(TidA)], store, new ScopedTenantContextAccessor());
            // Inactive 403 & Inactive anonymous pass
            await mw.InvokeAsync(NewHttp(), [new YieldingStrategy(TidB)], store, new ScopedTenantContextAccessor());
            await mw.InvokeAsync(NewHttp(anon: true), [new YieldingStrategy(TidB)], store, new ScopedTenantContextAccessor());
            // Store ErrorType.Failure 503 & anonymous pass
            var outageStore = new YieldingStore(_ => Result<ITenantInfo>.Failure(Error.Failure("Db.Down", "Down")));
            await mw.InvokeAsync(NewHttp(), [new YieldingStrategy(TidA)], outageStore, new ScopedTenantContextAccessor());
            await mw.InvokeAsync(NewHttp(anon: true), [new YieldingStrategy(TidA)], outageStore, new ScopedTenantContextAccessor());

            // 2. HostNameTenantResolutionStrategy & BasePathTenantResolutionStrategy async paths
            using var stratSp = new ServiceCollection()
                .AddSingleton<ITenantStore>(store)
                .AddSingleton<ITenantLookupStore>(store)
                .BuildServiceProvider();
            var hostOpts = Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "saas.io" });
            var httpAcc = new HttpContextAccessor { HttpContext = new DefaultHttpContext { RequestServices = stratSp } };
            httpAcc.HttpContext.Request.Host = new HostString("acme.saas.io");
            var hostStrat = new HostNameTenantResolutionStrategy(httpAcc, stratSp, hostOpts);
            (await hostStrat.ResolveTenantIdAsync()).Value.Should().Be(TidA);

            var idOnlyStore = new YieldingIdOnlyStore(id => id == TidA ? Result<ITenantInfo>.Success(activeTenant) : Result<ITenantInfo>.Failure(TenantErrors.NotFound(id)));
            using var idOnlySp = new ServiceCollection().AddSingleton<ITenantStore>(idOnlyStore).BuildServiceProvider();
            httpAcc.HttpContext = new DefaultHttpContext { RequestServices = idOnlySp };
            httpAcc.HttpContext.Request.Host = new HostString($"{TidAGuid:D}.saas.io");
            (await new HostNameTenantResolutionStrategy(httpAcc, idOnlySp, hostOpts).ResolveTenantIdAsync()).Value.Should().Be(TidA);

            var fallbackLookupStore = new YieldingStore(
                id => id == TidA ? Result<ITenantInfo>.Success(activeTenant) : Result<ITenantInfo>.Failure(TenantErrors.NotFound(id)),
                _ => Result<ITenantInfo>.Failure(TenantErrors.StrategyFailed("Lookup", "Unsupported")));
            using var fbSp = new ServiceCollection().AddSingleton<ITenantStore>(fallbackLookupStore).AddSingleton<ITenantLookupStore>(fallbackLookupStore).BuildServiceProvider();
            httpAcc.HttpContext = new DefaultHttpContext { RequestServices = fbSp };
            httpAcc.HttpContext.Request.Host = new HostString($"{TidAGuid:D}.saas.io");
            (await new HostNameTenantResolutionStrategy(httpAcc, fbSp, hostOpts).ResolveTenantIdAsync()).Value.Should().Be(TidA);

            httpAcc.HttpContext = new DefaultHttpContext { RequestServices = stratSp };
            httpAcc.HttpContext.Request.Path = new PathString("/acme/items");
            (await new BasePathTenantResolutionStrategy(httpAcc, stratSp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidA);

            httpAcc.HttpContext = new DefaultHttpContext { RequestServices = idOnlySp };
            httpAcc.HttpContext.Request.Path = new PathString($"/{TidAGuid:D}/items");
            (await new BasePathTenantResolutionStrategy(httpAcc, idOnlySp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidA);

            // 3. MultiPlaneContextMiddleware async branches
            var mpAcc = new AmbientMultiPlaneContextAccessor();
            IBranchScopeValidator branchValidator = new YieldingBranchValidator();

            using var mpSp = new ServiceCollection()
                .AddSingleton<ITenantStore>(store)
                .AddSingleton(branchValidator)
                .BuildServiceProvider();

            var mpLogger = new RecordingLogger<MultiPlaneContextMiddleware>();
            var mpMw = new MultiPlaneContextMiddleware(
                async _ => await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false),
                mpLogger,
                Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { RejectInvalidPlaneOnAuthenticatedRequests = true }));

            HttpContext NewMpHttp(ClaimsPrincipal? u = null, Endpoint? ep = null)
            {
                var c = new DefaultHttpContext { RequestServices = mpSp, Response = { Body = new YieldingMemoryStream() } };
                if (u is not null)
                {
                    c.User = u;
                }

                if (ep is not null)
                {
                    c.SetEndpoint(ep);
                }

                return c;
            }

            // Duplicate branch headers 400
            var dupBr = NewMpHttp(userA);
            dupBr.Request.Headers["X-Branch-Id"] = new StringValues([Bid1Guid.ToString(), Bid2Guid.ToString()]);
            await mpMw.InvokeAsync(dupBr, mpAcc);

            // Unauthenticated on RequireExecutionPlane endpoint 401 vs normal endpoint pass-through
            var reqPlaneEp = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Tenant)), "req-plane");
            await mpMw.InvokeAsync(NewMpHttp(ep: reqPlaneEp), mpAcc);
            await mpMw.InvokeAsync(NewMpHttp(), mpAcc);

            // Bootstrap 403, conflicting plane 403, unrecognized plane 403, conflicting tenant claims 403, contaminated control 403
            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "BOOTSTRAP")], "Bearer"))), mpAcc);
            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("plane", "M2M")], "Bearer"))), mpAcc);
            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "BOGUS")], "Bearer"))), mpAcc);
            await mpMw.InvokeAsync(NewMpHttp(conflictUser), mpAcc);
            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "CONTROL"), new Claim("tid", TidAGuid.ToString())], "Bearer"))), mpAcc);

            // Pinned branch mismatch 403 & authorized branch via IBranchScopeValidator 200
            var pinnedUser = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("plane", "TENANT"), new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer"));
            var mismatchBr = NewMpHttp(pinnedUser);
            mismatchBr.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString();
            await mpMw.InvokeAsync(mismatchBr, mpAcc);

            var unpinnedUser = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("plane", "TENANT"), new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString())], "Bearer"));
            var okBr = NewMpHttp(unpinnedUser);
            okBr.Request.Headers["X-Branch-Id"] = Bid1Guid.ToString();
            await mpMw.InvokeAsync(okBr, mpAcc);

            // Inactive tenant 403, missing tenant 403, store failure 503, validator failure 403, endpoint plane forbidden 403
            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("tid", TidBGuid.ToString())], "Bearer"))), mpAcc);
            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("tid", Guid.NewGuid().ToString())], "Bearer"))), mpAcc);
            using (var outMpSp = new ServiceCollection().AddSingleton<ITenantStore>(outageStore).BuildServiceProvider())
            {
                var outC = new DefaultHttpContext { RequestServices = outMpSp, User = userA, Response = { Body = new YieldingMemoryStream() } };
                await mpMw.InvokeAsync(outC, mpAcc);
            }

            await mpMw.InvokeAsync(NewMpHttp(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "M2M"), new Claim("tid", TidAGuid.ToString())], "Bearer"))), mpAcc);
            var ctrlOnlyEp = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Control)), "ctrl");
            await mpMw.InvokeAsync(NewMpHttp(userA, ctrlOnlyEp), mpAcc);

            // 4. RequireTenantFilter, RequireExecutionPlaneFilter, SignalRTenantIsolation & MultiTenantSignalRHubFilter async paths
            var reqTenFilter = new RequireTenantFilter();
            var anonFilterCtx = new DefaultHttpContext();
            anonFilterCtx.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()), "anon"));
            await reqTenFilter.InvokeAsync(new DefaultEndpointFilterInvocationContext(anonFilterCtx), async _ => { await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false); return "ok"; });

            using var resolvedScopeSp = new ServiceCollection()
                .AddSingleton<ITenantContext>(TenantContext.Create(activeTenant))
                .AddSingleton<IMultiPlaneContextAccessor>(mpAcc)
                .BuildServiceProvider();
            var resFilterCtx = new DefaultHttpContext { RequestServices = resolvedScopeSp };
            await reqTenFilter.InvokeAsync(new DefaultEndpointFilterInvocationContext(resFilterCtx), async _ => { await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false); return "ok"; });

            using (mpAcc.BeginScope(MultiPlaneExecutionContext.ForTenant(TidA)))
            {
                var planeFilter = new RequireExecutionPlaneFilter(ExecutionPlane.Tenant);
                await planeFilter.InvokeAsync(new DefaultEndpointFilterInvocationContext(resFilterCtx), async _ => { await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false); return "ok"; });
            }

            (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(
                MultiPlaneExecutionContext.ForHoldingCompany(TidA, CidGuid, userId: UidGuid),
                branchValidator,
                requestedBranchId: Bid1Guid)).IsSuccess.Should().BeTrue();

            var hubFilter = new MultiTenantSignalRHubFilter();
            using var hub = new SimpleHub();
            var echoMethod = typeof(SimpleHub).GetMethod(nameof(SimpleHub.Echo))!;
            var slugPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme")], "Bearer"));
            using var caller = new TrackingHubCallerContext("c-async", slugPrincipal);
            using var hubSp = new ServiceCollection()
                .AddSingleton<ITenantStore>(store)
                .AddSingleton<ITenantLookupStore>(store)
                .AddScoped<ITenantContextAccessor, ScopedTenantContextAccessor>()
                .BuildServiceProvider();

            await hubFilter.OnConnectedAsync(new HubLifetimeContext(caller, hubSp, hub), async _ => await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false));
            await hubFilter.InvokeMethodAsync(new HubInvocationContext(caller, hubSp.CreateScope().ServiceProvider, hub, echoMethod, []), async _ => { await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false); return "echo"; });
            await hubFilter.OnDisconnectedAsync(new HubLifetimeContext(caller, hubSp.CreateScope().ServiceProvider, hub), null, async (_, _) => await DeadlockingSyncContext.YieldAsync().ConfigureAwait(false));
        });
    }

    [Fact]
    public async Task ProblemDetails_Logging_Metrics_Guards_Strategies_OptionsCache_And_SignalR_KillRemainingMutants()
    {
        // 1. AspNetCoreExtensions & MultiTenancyOptionsExtensions null guards & registrations
        var nullServices = (IServiceCollection)null!;
        Assert.Throws<ArgumentNullException>(() => nullServices.AddMultiPlaneAspNetCore());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddAspNetCoreMultiTenancy());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddMultiTenantSignalR());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddTenantRouteConstraint());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddInternalHeaderTenantResolution());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddInternalHeaderTenantResolution("secret"));
        Func<CancellationToken, ValueTask<Result<TenantId>>> validDelegate = static _ => new ValueTask<Result<TenantId>>(Result<TenantId>.Success(TidA));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddDelegateTenantStrategy(validDelegate));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddDelegateTenantStrategy(null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddStaticTenantStrategy(TidA));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRouteTenantStrategy());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddHostNameTenantStrategy());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddHostNameTenantStrategy(_ => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddHostNameTenantStrategy(null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddBasePathStrategy());
        Assert.Throws<ArgumentNullException>(() => ((RouteHandlerBuilder)null!).RequireExecutionPlane(ExecutionPlane.Tenant));
        Assert.Throws<ArgumentNullException>(() => ((RouteGroupBuilder)null!).RequireExecutionPlane(ExecutionPlane.Tenant));
        Assert.Throws<ArgumentNullException>(() => ((RouteGroupBuilder)null!).RequireTenant());
        Assert.Throws<ArgumentNullException>(() => ((IApplicationBuilder)null!).UseMultiPlaneContext());

        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddTenantRouteConstraint("  "))
            .Message.Should().Contain("Constraint name cannot be null or whitespace.");
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddInternalHeaderTenantResolution("  "))
            .Message.Should().Contain("Expected shared secret cannot be null or whitespace.");
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddStaticTenantStrategy(TenantId.Empty))
            .Message.Should().Contain("Static tenant identifier cannot be empty.");

        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>());
        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>((_, _) => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>((Action<SampleOpts, TenantInfo>)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>((Action<TenantOptionsCacheOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>((Action<TenantOptionsCacheOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>(_ => { }, (_, _) => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>(null!, (_, _) => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>(_ => { }, null!));

        // Verify AddMultiPlaneAspNetCore & AddPerTenantOptions register IOptions, IHttpContextAccessor, and configureOptions
        var regServices = new ServiceCollection();
        regServices.AddMultiPlaneAspNetCore(o => o.BranchHeaderName = "X-Custom-Br");
        regServices.AddHostNameTenantStrategy(o => o.BaseDomain = "configured.saas.io");
        regServices.AddPerTenantOptions<SampleOpts, TenantInfo>();
        using (var regSp = regServices.BuildServiceProvider())
        {
            regSp.GetRequiredService<IOptions<MultiPlaneAspNetCoreOptions>>().Value.BranchHeaderName.Should().Be("X-Custom-Br");
            regSp.GetRequiredService<IOptions<HostNameTenantResolutionStrategyOptions>>().Value.BaseDomain.Should().Be("configured.saas.io");
            regSp.GetRequiredService<IOptionsMonitorCache<SampleOpts>>().Should().NotBeNull();
        }

        // Verify AddAspNetCoreMultiTenancy registers AddOptions & AddHttpContextAccessor on empty ServiceCollection
        using (var bareAspSp = new ServiceCollection().AddAspNetCoreMultiTenancy().BuildServiceProvider())
        {
            bareAspSp.GetService<IHttpContextAccessor>().Should().NotBeNull();
            bareAspSp.GetService<IOptions<TenantResolutionMiddlewareOptions>>().Should().NotBeNull();
        }

        // Verify RouteGroupBuilder & RouteHandlerBuilder RequireTenant / RequireExecutionPlane attach metadata and filters
        var webBuilder = WebApplication.CreateSlimBuilder();
        await using (var app = webBuilder.Build())
        {
            var grp = app.MapGroup("/grp").RequireTenant().RequireExecutionPlane(ExecutionPlane.Tenant);
            grp.MapGet("/child", () => "ok").RequireExecutionPlane(ExecutionPlane.Control);
            var dataSources = ((IEndpointRouteBuilder)app).DataSources;
            var endpoint = dataSources.SelectMany(ds => ds.Endpoints).Single();
            endpoint.Metadata.GetOrderedMetadata<IRequireExecutionPlaneMetadata>().Should().HaveCount(2);
            // Filter invocation pipeline created by AddEndpointFilter must contain RequireTenantFilter + RequireExecutionPlaneFilter
            endpoint.RequestDelegate.Should().NotBeNull();
        }

        // Verify AddMultiTenantSignalR registers IConfigureOptions<HubOptions> and MultiTenantSignalRHubOptionsSetup guards null
        var sigServices = new ServiceCollection().AddMultiTenantSignalR();
        using (var sigSp = sigServices.BuildServiceProvider())
        {
            _ = sigSp.GetRequiredService<IOptions<HubOptions>>().Value;
            var hubSetup = sigSp.GetServices<IConfigureOptions<HubOptions>>().Single(c => c.GetType().Name == "MultiTenantSignalRHubOptionsSetup");
            Assert.Throws<ArgumentNullException>(() => hubSetup.Configure(null!));
        }

        // 2. MultiPlaneAspNetCoreOptions default UntrustedHeadersToStrip exact 9 headers
        var defaultMpOpts = new MultiPlaneAspNetCoreOptions();
        defaultMpOpts.UntrustedHeadersToStrip.Should().BeEquivalentTo([
            "X-Tenant-ID",
            "X-Tenant-Id",
            "X-Company-ID",
            "X-Company-Id",
            "X-Organization-Unit-Id",
            "X-Plane",
            "X-Execution-Plane",
            "X-User-Id",
            "X-Service-Principal-Id"
        ]);

        // 3. RequireExecutionPlaneAttribute, RequireExecutionPlaneFilter, RequireTenantFilter, TenantRouteConstraint exact messages & guards
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneAttribute())
            .Message.Should().Contain("At least one allowed execution plane must be specified.");
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneAttribute(ExecutionPlane.Unspecified))
            .Message.Should().Contain("ExecutionPlane.Unspecified cannot be used as a required plane.");
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneFilter())
            .Message.Should().Contain("At least one allowed execution plane must be specified.");
        Assert.Throws<ArgumentException>(() => new RequireExecutionPlaneFilter(ExecutionPlane.Unspecified))
            .Message.Should().Contain("ExecutionPlane.Unspecified cannot be used as a required plane.");

        var planeFilter = new RequireExecutionPlaneFilter(ExecutionPlane.Control);
        var mpAcc = new AmbientMultiPlaneContextAccessor();
        using var filterSp = new ServiceCollection().AddSingleton<IMultiPlaneContextAccessor>(mpAcc).BuildServiceProvider();
        var filterHttp = new DefaultHttpContext { RequestServices = filterSp };

        // Authenticated principal with Unspecified plane -> 401 Unauthorized ProblemHttpResult with exact title & detail
        using (mpAcc.BeginScope(new StubAuthUnspecifiedPlane()))
        {
            var r401 = (ProblemHttpResult)(await planeFilter.InvokeAsync(new DefaultEndpointFilterInvocationContext(filterHttp), _ => ValueTask.FromResult<object?>("no")))!;
            r401.StatusCode.Should().Be(401);
            r401.ProblemDetails.Title.Should().Be("Unauthorized");
            r401.ProblemDetails.Detail.Should().Be("Authenticated execution plane context is required to access this resource.");
        }

        // Authenticated Tenant plane on Control filter -> 403 Forbidden ProblemHttpResult with exact title & detail
        using (mpAcc.BeginScope(MultiPlaneExecutionContext.ForTenant(TidA)))
        {
            var r403 = (ProblemHttpResult)(await planeFilter.InvokeAsync(new DefaultEndpointFilterInvocationContext(filterHttp), _ => ValueTask.FromResult<object?>("no")))!;
            r403.StatusCode.Should().Be(403);
            r403.ProblemDetails.Title.Should().Be("Forbidden");
            r403.ProblemDetails.Detail.Should().Be("Active execution plane 'Tenant' is not permitted for this endpoint.");
        }

        var reqTen = new RequireTenantFilter();
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await reqTen.InvokeAsync(null!, _ => ValueTask.FromResult<object?>(null)));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await reqTen.InvokeAsync(new DefaultEndpointFilterInvocationContext(new DefaultHttpContext()), null!));

        var routeConstraint = new TenantRouteConstraint();
        routeConstraint.Match(null, null, "tid", new RouteValueDictionary { ["tid"] = null }, RouteDirection.IncomingRequest).Should().BeFalse();
        routeConstraint.Match(null, null, "missing", new RouteValueDictionary(), RouteDirection.IncomingRequest).Should().BeFalse();

        // 4. TenantOptionsCache: <=0 capacity fallback, IOptions capacity, LRU order (Last vs First), Clear version & lists, null guards, TryRemove(null), Ambient fallback
        var optHttpAcc = new HttpContextAccessor();
        var lruCache = new TenantOptionsCache<SampleOpts, TenantInfo>(
            optHttpAcc,
            Microsoft.Extensions.Options.Options.Create(new TenantOptionsCacheOptions { MaxCapacity = 2, ThrowOnMissingTenant = false }));

        Assert.Throws<ArgumentNullException>(() => lruCache.GetOrAdd("a", null!));
        Assert.Throws<ArgumentNullException>(() => lruCache.TryAdd("a", null!));

        var s1 = new SampleOpts { Tag = "1" };
        var s2 = new SampleOpts { Tag = "2" };
        var s3 = new SampleOpts { Tag = "3" };
        lruCache.TryAdd("k1", s1).Should().BeTrue();
        lruCache.TryAdd("k1", new SampleOpts { Tag = "dup" }).Should().BeFalse();
        lruCache.TryAdd("k2", s2).Should().BeTrue();
        // Touch k1 so k1 moves to Most-Recently-Used (First) and k2 becomes Least-Recently-Used (Last)!
        lruCache.GetOrAdd("k1", () => new SampleOpts { Tag = "recreated-1" }).Tag.Should().Be("1");
        // Adding k3 at capacity 2 MUST evict k2 (Last), NOT k1 (First)!
        lruCache.TryAdd("k3", s3).Should().BeTrue();
        lruCache.GetOrAdd("k1", () => new SampleOpts { Tag = "evicted-1" }).Tag.Should().Be("1");
        lruCache.GetOrAdd("k2", () => new SampleOpts { Tag = "recreated-2" }).Tag.Should().Be("recreated-2");

        // Clear evicts all & resets LRU
        lruCache.Clear();
        lruCache.GetOrAdd("k1", () => new SampleOpts { Tag = "after-clear" }).Tag.Should().Be("after-clear");

        // AmbientTenantContextHolder fallback when HttpContext is null + TryRemove(tenantId, name: null)
        using (AmbientTenantContextHolder.SetCurrentScoped(TenantContext.Create(new TenantInfo(TidA, "acme"))))
        {
            lruCache.TryAdd(null, new SampleOpts { Tag = "ambient-default" }).Should().BeTrue();
            lruCache.GetOrAdd(string.Empty, () => new SampleOpts { Tag = "other" }).Tag.Should().Be("ambient-default");
        }

        lruCache.TryRemove(TidA, name: null).Should().BeTrue();
        lruCache.TryRemove(TidA, name: null).Should().BeFalse();

        // maxCapacity <= 0 defaults to 1024 (does not infinitely loop or evict on 2 items)
        var zeroCapCache = new TenantOptionsCache<SampleOpts, TenantInfo>(optHttpAcc, maxCapacity: 0);
        zeroCapCache.TryAdd("a", s1).Should().BeTrue();
        zeroCapCache.TryAdd("b", s2).Should().BeTrue();
        zeroCapCache.GetOrAdd("a", () => s3).Should().BeSameAs(s1);

        // MultiTenancyOptionsExtensions: index 0 singleton ITenantContextAccessor & Ambient fallback
        var singleAccServices = new ServiceCollection();
        var rootTenantAcc = new ScopedTenantContextAccessor { TenantContext = TenantContext.Create(new TenantInfo(TidA, "root-t")) };
        singleAccServices.AddSingleton<ITenantContextAccessor>(rootTenantAcc); // index 0!
        singleAccServices.AddPerTenantOptions<SampleOpts, TenantInfo>((o, t) => o.Tag = t.Name);
        using (var singleAccSp = singleAccServices.BuildServiceProvider())
        {
            singleAccSp.GetRequiredService<IOptionsMonitor<SampleOpts>>().CurrentValue.Tag.Should().Be("root-t");
        }

        // 5. Strategies: InternalGatewayHeader custom/blank names, 4096 boundary, >128 byte ArrayPool path, messages; Claim/Header/Route messages; HostName/BasePath RequestServices vs root SP & boundaries
        Assert.Throws<ArgumentException>(() => new InternalGatewayHeaderTenantResolutionStrategy(optHttpAcc, "  "))
            .Message.Should().Contain("Expected shared secret cannot be null or whitespace.");

        var customGwCtx = new DefaultHttpContext();
        optHttpAcc.HttpContext = customGwCtx;
        var customGw = new InternalGatewayHeaderTenantResolutionStrategy(optHttpAcc, "sec-1", headerName: "X-My-Ten", secretHeaderName: "X-My-Sec");
        (await customGw.ResolveTenantIdAsync()).Error.Description.Should().Contain("Gateway secret header 'X-My-Sec' is missing or invalid.");
        customGwCtx.Request.Headers["X-My-Sec"] = "sec-1";
        (await customGw.ResolveTenantIdAsync()).Error.Description.Should().Contain("Header 'X-My-Ten' is missing.");
        customGwCtx.Request.Headers["X-My-Ten"] = new StringValues([TidAGuid.ToString(), TidBGuid.ToString()]);
        (await customGw.ResolveTenantIdAsync()).Error.Description.Should().Contain("Multiple tenant header values are not permitted.");
        customGwCtx.Request.Headers["X-My-Ten"] = TidAGuid.ToString();
        (await customGw.ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // Whitespace headerName/secretHeaderName fallback to X-Tenant-ID and X-Gateway-Secret + 4096 exact length + 43-char (>128 UTF-8 max byte count ArrayPool rent/return)
        var secret43 = new string('K', 43); // GetMaxByteCount(43) > 128 -> rents from ArrayPool!
        var secret4096 = new string('M', 4096); // exact max boundary!
        var fallbackGw = new InternalGatewayHeaderTenantResolutionStrategy(optHttpAcc, secret43, headerName: "   ", secretHeaderName: "   ");
        customGwCtx.Request.Headers.Clear();
        customGwCtx.Request.Headers["X-Gateway-Secret"] = secret43;
        customGwCtx.Request.Headers["X-Tenant-ID"] = TidAGuid.ToString();
        (await fallbackGw.ResolveTenantIdAsync()).Value.Should().Be(TidA);

        var maxGw = new InternalGatewayHeaderTenantResolutionStrategy(optHttpAcc, secret4096);
        customGwCtx.Request.Headers["X-Gateway-Secret"] = secret4096;
        (await maxGw.ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // Header strategy empty StringValues & duplicate message; Claim strategy whitespace claimType & duplicate message; Route strategy empty GUID message
        var hdrCtx = new DefaultHttpContext();
        hdrCtx.Request.Headers["X-Tenant-ID"] = StringValues.Empty;
        optHttpAcc.HttpContext = hdrCtx;
        var hdrStrat = new HeaderTenantResolutionStrategy(optHttpAcc);
        (await hdrStrat.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
        hdrCtx.Request.Headers["X-Tenant-ID"] = new StringValues(["a", "b"]);
        (await hdrStrat.ResolveTenantIdAsync()).Error.Description.Should().Contain("Multiple tenant header values are not permitted.");

        var claimCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", TidAGuid.ToString()), new Claim("tenant_id", TidAGuid.ToString().ToUpperInvariant())], "Bearer"))
        };
        optHttpAcc.HttpContext = claimCtx;
        var wsClaimStrat = new ClaimTenantResolutionStrategy(optHttpAcc, "   ");
        (await wsClaimStrat.ResolveTenantIdAsync()).Value.Should().Be(TidA);

        claimCtx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "slug-a"), new Claim("tid", "slug-b")], "Bearer"));
        (await wsClaimStrat.ResolveTenantIdAsync()).Error.Description.Should().Contain("Multiple conflicting tenant claims detected.");

        var routeCtx = new DefaultHttpContext();
        routeCtx.Request.RouteValues["tenantId"] = TenantId.Empty;
        optHttpAcc.HttpContext = routeCtx;
        (await new RouteTenantResolutionStrategy(optHttpAcc).ResolveTenantIdAsync()).Error.Description.Should().Contain("00000000-0000-0000-0000-000000000000");
        routeCtx.Request.RouteValues["tenantId"] = Guid.Empty;
        (await new RouteTenantResolutionStrategy(optHttpAcc).ResolveTenantIdAsync()).Error.Description.Should().Contain("00000000-0000-0000-0000-000000000000");

        // HostName & BasePath RequestServices precedence over root ServiceProvider + edge host/path cases
        var reqStore = new InMemoryTenantStore([new TenantInfo(TidA, "acme")]);
        var rootWrongStore = new InMemoryTenantStore([new TenantInfo(TidB, "acme")]);
        using var reqSp = new ServiceCollection().AddSingleton<ITenantStore>(reqStore).AddSingleton<ITenantLookupStore>(reqStore).BuildServiceProvider();
        using var rootSp = new ServiceCollection().AddSingleton<ITenantStore>(rootWrongStore).AddSingleton<ITenantLookupStore>(rootWrongStore).BuildServiceProvider();

        var hostCtx = new DefaultHttpContext { RequestServices = reqSp };
        hostCtx.Request.Host = new HostString("acme.localhost");
        optHttpAcc.HttpContext = hostCtx;
        (await new HostNameTenantResolutionStrategy(optHttpAcc, rootSp).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // Null RequestServices falls back to rootSp
        var noReqSpCtx = new DefaultHttpContext { RequestServices = null! };
        noReqSpCtx.Request.Host = new HostString("acme.saas.io");
        optHttpAcc.HttpContext = noReqSpCtx;
        (await new HostNameTenantResolutionStrategy(optHttpAcc, rootSp).ResolveTenantIdAsync()).Value.Should().Be(TidB);

        // Leading dot, IPv4, BaseDomain exact match vs subdomain, SubdomainIndexFromRight = 1
        foreach (var badHost in new[] { ".acme.saas.io", "127.0.0.1", "saas.io" })
        {
            hostCtx.Request.Host = new HostString(badHost);
            optHttpAcc.HttpContext = hostCtx;
            (await new HostNameTenantResolutionStrategy(optHttpAcc, rootSp, Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "saas.io" })).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
        }

        hostCtx.Request.Host = new HostString("eu.acme.saas.io");
        optHttpAcc.HttpContext = hostCtx;
        var idxStrat = new HostNameTenantResolutionStrategy(
            optHttpAcc,
            rootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "saas.io", SubdomainIndexFromRight = 0 }));
        (await idxStrat.ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // Cached fallback when ITenantLookupStore returns Tenant.ResolutionFailed on GUID subdomain
        var failingLookup = Substitute.For<ITenantLookupStore>();
        failingLookup.GetTenantByIdentifierAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.Failure("Tenant.ResolutionFailed", "Lookup unavailable"))));
        using var fbSp = new ServiceCollection().AddSingleton(failingLookup).AddSingleton<ITenantStore>(reqStore).BuildServiceProvider();
        hostCtx.RequestServices = fbSp;
        hostCtx.Request.Host = new HostString($"{TidAGuid:D}.saas.io");
        (await new HostNameTenantResolutionStrategy(optHttpAcc, fbSp).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // BasePath single segment "/acme" (no trailing slash), RequestServices vs rootSp, and "." vs ".."
        var bpCtx = new DefaultHttpContext { RequestServices = reqSp };
        bpCtx.Request.Path = new PathString("/acme");
        optHttpAcc.HttpContext = bpCtx;
        (await new BasePathTenantResolutionStrategy(optHttpAcc, rootSp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        var bpNoReqSp = new DefaultHttpContext { RequestServices = null! };
        bpNoReqSp.Request.Path = new PathString("/acme");
        optHttpAcc.HttpContext = bpNoReqSp;
        (await new BasePathTenantResolutionStrategy(optHttpAcc, rootSp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidB);

        // 6. TenantResolutionMiddleware & MultiPlaneContextMiddleware: exact ProblemDetails JSON, RecordingLogger events, and spoofing Meter counter!
        long spoofingCount = 0;
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (inst, l) =>
        {
            if (inst.Meter.Name == "EricksonLopez.MultiTenancy" && inst.Meter.Version == "3.1.0" && inst.Name == "multitenancy.security.spoofing_attempts")
            {
                l.EnableMeasurementEvents(inst);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, val, _, _) => Interlocked.Add(ref spoofingCount, val));
        meterListener.Start();

        var trLogger = new RecordingLogger<TenantResolutionMiddleware>();
        var trMw = new TenantResolutionMiddleware(
            _ => Task.CompletedTask,
            trLogger,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
            {
                RequireTenant = true,
                FailOnStoreMiss = true,
                RejectInactiveTenants = true,
                WriteProblemDetailsOnConflict = true,
                AllowSuperAdminCrossTenantOverride = true,
                SuperAdminRole = "PlatformRoot"
            }));

        var fullStore = new InMemoryTenantStore([new TenantInfo(TidA, "acme", isActive: true), new TenantInfo(TidB, "globex", isActive: false)]);

        // SuperAdmin override allowed when opted-in and role matches
        var superCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim(ClaimTypes.Role, "PlatformRoot")], "Bearer"))
        };
        await trMw.InvokeAsync(superCtx, [new StaticTenantResolutionStrategy(TidA)], fullStore, new ScopedTenantContextAccessor());
        superCtx.Response.StatusCode.Should().Be(200);

        // Conflict 409 ProblemDetails exact fields + Log
        var c409 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await trMw.InvokeAsync(c409, [new StaticTenantResolutionStrategy(TidA), new StaticTenantResolutionStrategy(TidB)], fullStore, new ScopedTenantContextAccessor());
        var p409 = ParseProblem(c409);
        p409.Type.Should().Be("https://tools.ietf.org/html/rfc7807");
        p409.Title.Should().Be("Tenant Resolution Conflict");
        p409.Status.Should().Be(409);
        p409.Code.Should().Be("Tenant.ResolutionConflict");
        trLogger.Entries.Should().ContainSingle(e => e.EventId.Id == 1);

        // Conflicting claims with unresolved strategy ("unresolved") AND with resolved strategy (TidA) -> increments spoofing counter twice
        foreach (var strats in new ITenantResolutionStrategy[][] { [], [new StaticTenantResolutionStrategy(TidA)] })
        {
            var cc = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("tid", TidBGuid.ToString())], "Bearer")),
                Response = { Body = new MemoryStream() }
            };
            await trMw.InvokeAsync(cc, strats, fullStore, new ScopedTenantContextAccessor());
            var p = ParseProblem(cc);
            p.Title.Should().Be("Forbidden");
            p.Detail.Should().Be("Authenticated principal carries multiple conflicting tenant claims.");
            p.Code.Should().Be("Tenant.ConflictingClaims");
        }

        // Spoofing GUID mismatch -> increments spoofing counter
        var cSpoof = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString())], "Bearer")),
            Response = { Body = new MemoryStream() }
        };
        await trMw.InvokeAsync(cSpoof, [new StaticTenantResolutionStrategy(TidA)], fullStore, new ScopedTenantContextAccessor());
        var pSpoof = ParseProblem(cSpoof);
        pSpoof.Title.Should().Be("Forbidden");
        pSpoof.Detail.Should().Contain($"User identity is bound to tenant '{TidBGuid}' but request was resolved to tenant '{TidA}'.");
        pSpoof.Code.Should().Be("Tenant.SpoofingDetected");

        // Verified gateway + untrusted header BOTH succeeding -> hasUntrustedHeaderStrategy rejects authenticated user without claim!
        var cBothHdr = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u1")], "Bearer")),
            Response = { Body = new MemoryStream() }
        };
        cBothHdr.Request.Headers["X-Gateway-Secret"] = "gw-sec";
        cBothHdr.Request.Headers["X-Tenant-ID"] = TidAGuid.ToString();
        optHttpAcc.HttpContext = cBothHdr;
        await trMw.InvokeAsync(
            cBothHdr,
            [new InternalGatewayHeaderTenantResolutionStrategy(optHttpAcc, "gw-sec"), new HeaderTenantResolutionStrategy(optHttpAcc)],
            fullStore,
            new ScopedTenantContextAccessor());
        var pUntrusted = ParseProblem(cBothHdr);
        pUntrusted.Title.Should().Be("Forbidden");
        pUntrusted.Detail.Should().Be("Authenticated requests without a tenant claim cannot resolve tenant via untrusted headers.");
        pUntrusted.Code.Should().Be("Tenant.UntrustedHeader");

        // Slug mismatch on store miss & slug mismatch on store hit
        foreach (var targetId in new[] { TenantId.NewId(), TidA })
        {
            var cSlugSpoof = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "evil-slug")], "Bearer")),
                Response = { Body = new MemoryStream() }
            };
            await trMw.InvokeAsync(cSlugSpoof, [new StaticTenantResolutionStrategy(targetId)], fullStore, new ScopedTenantContextAccessor());
            var pSlug = ParseProblem(cSlugSpoof);
            pSlug.Title.Should().Be("Forbidden");
            pSlug.Detail.Should().Contain("evil-slug").And.Contain(targetId.ToString());
            pSlug.Code.Should().Be("Tenant.SpoofingDetected");
        }

        spoofingCount.Should().Be(6);

        // Required 401, Store 503, Store 404, Inactive 403 exact titles & logger entries
        var c401 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await trMw.InvokeAsync(c401, [], fullStore, new ScopedTenantContextAccessor());
        ParseProblem(c401).Title.Should().Be("Unauthorized");

        var failStore = Substitute.For<ITenantStore>();
        failStore.GetTenantAsync(TidA, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.Failure("Store.Err", "Backend unavailable"))));
        var c503 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await trMw.InvokeAsync(c503, [new StaticTenantResolutionStrategy(TidA)], failStore, new ScopedTenantContextAccessor());
        var p503 = ParseProblem(c503);
        p503.Title.Should().Be("Service Unavailable");
        p503.Detail.Should().Be("Backend unavailable");

        var c404 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await trMw.InvokeAsync(c404, [new StaticTenantResolutionStrategy(TenantId.NewId())], fullStore, new ScopedTenantContextAccessor());
        ParseProblem(c404).Title.Should().Be("Not Found");

        var cInact = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await trMw.InvokeAsync(cInact, [new StaticTenantResolutionStrategy(TidB)], fullStore, new ScopedTenantContextAccessor());
        ParseProblem(cInact).Title.Should().Be("Forbidden");
        trLogger.Entries.Count.Should().BeGreaterThanOrEqualTo(11);

        // MultiPlaneContextMiddleware exact ProblemDetails JSON, logs, context.Items cleanup, unauthenticated secondary identity, RequireCompanyInTenantPlane
        var mpLog = new RecordingLogger<MultiPlaneContextMiddleware>();
        var strictCompanyMw = new MultiPlaneContextMiddleware(
            _ => Task.CompletedTask,
            mpLog,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions
            {
                RequireCompanyInTenantPlane = true,
                RejectMismatchedPinnedBranchHeader = true,
                PlaneClaimType = "plane"
            }));

        // RequireCompanyInTenantPlane = true rejects tenant user without company_id -> 403
        using var mpStoreSp = new ServiceCollection().AddSingleton<ITenantStore>(fullStore).BuildServiceProvider();
        var noCompCtx = new DefaultHttpContext
        {
            RequestServices = mpStoreSp,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("tid", TidAGuid.ToString())], "Bearer")),
            Response = { Body = new MemoryStream() }
        };
        await strictCompanyMw.InvokeAsync(noCompCtx, mpAcc);
        var pNoComp = ParseProblem(noCompCtx);
        pNoComp.Type.Should().Be("https://tools.ietf.org/html/rfc7807");
        pNoComp.Title.Should().Be("Forbidden");
        pNoComp.Status.Should().Be(403);

        // Valid tenant + company + pinned branch populates and then cleans up context.Items in finally!
        var cleanItemsCtx = new DefaultHttpContext
        {
            RequestServices = mpStoreSp,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("plane", "TENANT"), new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer")),
            Response = { Body = new MemoryStream() }
        };
        cleanItemsCtx.Items["TenantId"] = "spoofed-before";
        cleanItemsCtx.Items["CompanyId"] = "spoofed-company";
        cleanItemsCtx.Items["ValidatedBranchId"] = "spoofed-branch";
        cleanItemsCtx.Request.Headers["X-Branch-Id"] = Bid1Guid.ToString();
        await strictCompanyMw.InvokeAsync(cleanItemsCtx, mpAcc);
        cleanItemsCtx.Items["TenantId"].Should().Be(TidAGuid);
        cleanItemsCtx.Items["CompanyId"].Should().Be(CidGuid);
        cleanItemsCtx.Items["ValidatedBranchId"].Should().Be(Bid1Guid);

        // Pinned branch mismatch exact ProblemDetails
        var pinMismatchCtx = new DefaultHttpContext
        {
            RequestServices = mpStoreSp,
            User = cleanItemsCtx.User,
            Response = { Body = new MemoryStream() }
        };
        pinMismatchCtx.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString();
        await strictCompanyMw.InvokeAsync(pinMismatchCtx, mpAcc);
        var pPin = ParseProblem(pinMismatchCtx);
        pPin.Title.Should().Be("Forbidden");
        pPin.Detail.Should().Be("Requested branch header conflicts with the token-pinned branch scope.");

        // When RejectMismatchedPinnedBranchHeader = false, mismatched header is ignored and token-pinned branch wins (200)
        var nonRejectPinMw = new MultiPlaneContextMiddleware(
            ctx =>
            {
                ctx.Items["ValidatedBranchId"].Should().Be(Bid1Guid);
                return Task.CompletedTask;
            },
            mpLog,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { RejectMismatchedPinnedBranchHeader = false }));
        var pinIgnoreCtx = new DefaultHttpContext { RequestServices = mpStoreSp, User = cleanItemsCtx.User };
        pinIgnoreCtx.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString();
        await nonRejectPinMw.InvokeAsync(pinIgnoreCtx, mpAcc);
        pinIgnoreCtx.Response.StatusCode.Should().Be(200);

        // Secondary unauthenticated identity carrying bogus plane/tenant claims MUST be ignored!
        var primaryClean = new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer");
        var secondarySpoof = new ClaimsIdentity([new Claim("plane", "BOOTSTRAP"), new Claim("tid", TidBGuid.ToString())]); // IsAuthenticated = false!
        var dualIdCtx = new DefaultHttpContext
        {
            RequestServices = mpStoreSp,
            User = new ClaimsPrincipal([primaryClean, secondarySpoof]),
            Response = { Body = new MemoryStream() }
        };
        await strictCompanyMw.InvokeAsync(dualIdCtx, mpAcc);
        dualIdCtx.Response.StatusCode.Should().Be(200);

        // Blank PlaneClaimType option & whitespace plane claim value fall back to TENANT inference without 403
        var blankPlaneTypeMw = new MultiPlaneContextMiddleware(
            _ => Task.CompletedTask,
            mpLog,
            Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { PlaneClaimType = "   " }));
        var blankPlaneCtx = new DefaultHttpContext
        {
            RequestServices = mpStoreSp,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "   "), new Claim("tid", TidAGuid.ToString())], "Bearer"))
        };
        await blankPlaneTypeMw.InvokeAsync(blankPlaneCtx, mpAcc);
        blankPlaneCtx.Response.StatusCode.Should().Be(200);

        // AllowAnonymousTenant endpoint with RejectInvalidPlaneOnAuthenticatedRequests=true STILL blocks invalid Control & M2M while allowing incomplete Tenant!
        var anonEp = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()), "anon");
        foreach (var badPlane in new[] { "CONTROL", "M2M" })
        {
            var badAnon = new DefaultHttpContext
            {
                RequestServices = mpStoreSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", badPlane), new Claim("tid", TidAGuid.ToString())], "Bearer")), // M2M lacks sp_id; Control has tid
                Response = { Body = new MemoryStream() }
            };
            badAnon.SetEndpoint(anonEp);
            await strictCompanyMw.InvokeAsync(badAnon, mpAcc);
            badAnon.Response.StatusCode.Should().Be(403);
        }

        var relaxedTenantAnon = new DefaultHttpContext
        {
            RequestServices = mpStoreSp,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT")], "Bearer")), // missing tid allowed on [AllowAnonymousTenant]
            Response = { Body = new MemoryStream() }
        };
        relaxedTenantAnon.SetEndpoint(anonEp);
        await strictCompanyMw.InvokeAsync(relaxedTenantAnon, mpAcc);
        relaxedTenantAnon.Response.StatusCode.Should().Be(200);

        // 7. SignalRTenantIsolation & MultiTenantSignalRHubFilter exact messages, Abort() calls, claims, and class-level inheritance
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantGroup(TenantId.Empty)).Message.Should().Contain("SignalR tenant group requires a non-empty TenantId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.CompanyGroup(Guid.Empty)).Message.Should().Contain("SignalR company group requires a non-empty CompanyId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.CompanyBranchGroup(Guid.Empty, Bid1Guid)).Message.Should().Contain("SignalR company-branch group requires a non-empty CompanyId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.CompanyBranchGroup(CidGuid, Guid.Empty)).Message.Should().Contain("SignalR company-branch group requires a non-empty BranchId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.UserGroup(Guid.Empty)).Message.Should().Contain("SignalR user group requires a non-empty UserId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantUserGroup(TenantId.Empty, UidGuid)).Message.Should().Contain("SignalR tenant-user group requires a non-empty TenantId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantUserGroup(TidA, Guid.Empty)).Message.Should().Contain("SignalR tenant-user group requires a non-empty UserId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyGroup(TenantId.Empty, CidGuid)).Message.Should().Contain("SignalR tenant-company group requires a non-empty TenantId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyGroup(TidA, Guid.Empty)).Message.Should().Contain("SignalR tenant-company group requires a non-empty CompanyId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyBranchGroup(TenantId.Empty, CidGuid, Bid1Guid)).Message.Should().Contain("SignalR tenant-company-branch group requires a non-empty TenantId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyBranchGroup(TidA, Guid.Empty, Bid1Guid)).Message.Should().Contain("SignalR tenant-company-branch group requires a non-empty CompanyId.");
        Assert.Throws<ArgumentException>(() => SignalRTenantIsolation.TenantCompanyBranchGroup(TidA, CidGuid, Guid.Empty)).Message.Should().Contain("SignalR tenant-company-branch group requires a non-empty BranchId.");

        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(new StubAuthUnspecifiedPlane(), branchValidator: null)).Error.Code.Should().Be("MultiPlane.PlaneForbidden");
        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(MultiPlaneExecutionContext.Unauthenticated(), branchValidator: null)).Error.Code.Should().Be("MultiPlane.PlaneForbidden");

        var hf = new MultiTenantSignalRHubFilter();
        await Assert.ThrowsAsync<ArgumentNullException>(() => hf.OnConnectedAsync(null!, _ => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() => hf.OnConnectedAsync(new HubLifetimeContext(new TrackingHubCallerContext("x", null), mpStoreSp, new SimpleHub()), null!));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await hf.InvokeMethodAsync(null!, _ => ValueTask.FromResult<object?>(null)));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await hf.InvokeMethodAsync(new HubInvocationContext(new TrackingHubCallerContext("x", null), mpStoreSp, new SimpleHub(), typeof(SimpleHub).GetMethod("Echo")!, []), null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => hf.OnDisconnectedAsync(null!, null, (_, _) => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() => hf.OnDisconnectedAsync(new HubLifetimeContext(new TrackingHubCallerContext("x", null), mpStoreSp, new SimpleHub()), null, null!));

        // Derived class-level [AllowAnonymousTenant] & inherited virtual method [AllowAnonymousTenant]
        using (var derivedAnonHub = new DerivedClassAnonHub())
        using (var anonCaller = new TrackingHubCallerContext("ca", null))
        {
            await hf.OnConnectedAsync(new HubLifetimeContext(anonCaller, mpStoreSp, derivedAnonHub), _ => Task.CompletedTask);
            anonCaller.AbortCount.Should().Be(0);
        }

        using (var methodDerivedHub = new MethodInheritedDerivedHub())
        using (var mCaller = new TrackingHubCallerContext("cm", null))
        {
            var mInfo = typeof(MethodInheritedDerivedHub).GetMethod(nameof(MethodInheritedDerivedHub.VirtualAnon))!;
            (await hf.InvokeMethodAsync(new HubInvocationContext(mCaller, mpStoreSp, methodDerivedHub, mInfo, []), _ => ValueTask.FromResult<object?>("ok"))).Should().Be("ok");
        }

        // Verify callerContext.Abort() is invoked on every HubException rejection branch + cid/org_id/bid/NameIdentifier claim binding
        using var simpleHub = new SimpleHub();
        var echoM = typeof(SimpleHub).GetMethod(nameof(SimpleHub.Echo))!;
        foreach (var badCaller in new[]
        {
            new TrackingHubCallerContext("b1", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("tid", TidBGuid.ToString())], "Bearer"))),
            new TrackingHubCallerContext("b2", null),
            new TrackingHubCallerContext("b3", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", Guid.NewGuid().ToString())], "Bearer"))),
            new TrackingHubCallerContext("b4", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString())], "Bearer")))
        })
        {
            using (badCaller)
            {
                await Assert.ThrowsAsync<HubException>(async () =>
                    await hf.InvokeMethodAsync(new HubInvocationContext(badCaller, mpStoreSp, simpleHub, echoM, []), _ => ValueTask.FromResult<object?>(null)));
                badCaller.AbortCount.Should().Be(1);
            }
        }

        // Alternate claim names ("org_id", "bid", ClaimTypes.NameIdentifier) + OnDisconnectedAsync scope disposal
        var altUser = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("tid", TidAGuid.ToString()),
                new Claim("org_id", CidGuid.ToString()),
                new Claim("bid", Bid1Guid.ToString()),
                new Claim(ClaimTypes.NameIdentifier, UidGuid.ToString())
            ],
            "Bearer"));
        using var altCaller = new TrackingHubCallerContext("alt", altUser);
        using var fullHubSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(fullStore)
            .AddSingleton<IMultiPlaneContextAccessor>(mpAcc)
            .AddScoped<ITenantContextAccessor, ScopedTenantContextAccessor>()
            .BuildServiceProvider();

        using (var sc1 = fullHubSp.CreateScope())
        {
            IMultiPlaneContext? observed = null;
            await hf.InvokeMethodAsync(new HubInvocationContext(altCaller, sc1.ServiceProvider, simpleHub, echoM, []), _ =>
            {
                observed = mpAcc.Current;
                return ValueTask.FromResult<object?>("ok");
            });
            observed!.CompanyId.Should().Be(CidGuid);
            observed.BranchId.Should().Be(Bid1Guid);
            observed.UserId.Should().Be(UidGuid);
            observed.IsBackgroundExecution.Should().BeFalse();
        }

        using (var scDisc = fullHubSp.CreateScope())
        {
            await hf.OnDisconnectedAsync(new HubLifetimeContext(altCaller, scDisc.ServiceProvider, simpleHub), null, (_, _) =>
            {
                mpAcc.Current.TenantId.Should().Be(TidA);
                return Task.CompletedTask;
            });
            mpAcc.Current.Plane.Should().Be(ExecutionPlane.Unspecified, "OnDisconnectedAsync finally block must dispose multi-plane scope");
        }
    }

    [Fact]
    public async Task Round2_AspNetCoreSniperKills_AcrossExtensionsOptionsMiddlewaresStrategiesAndSignalR()
    {
        // 1. Exact ParamName null guards on AspNetCoreExtensions & MultiTenancyOptionsExtensions + service registrations
        IServiceCollection nullServices = null!;
        Assert.Throws<ArgumentNullException>(() => nullServices.AddAspNetCoreMultiTenancy()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddMultiPlaneAspNetCore()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddMultiTenantSignalR()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddTenantRouteConstraint()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddInternalHeaderTenantResolution()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddInternalHeaderTenantResolution("secret")).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddDelegateTenantStrategy(_ => ValueTask.FromResult(Result<TenantId>.Success(TidA)))).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddDelegateTenantStrategy(null!)).ParamName.Should().Be("resolver");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddStaticTenantStrategy(TidA)).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddRouteTenantStrategy()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddHostNameTenantStrategy()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddHostNameTenantStrategy(_ => { })).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddHostNameTenantStrategy(null!)).ParamName.Should().Be("configureOptions");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddBasePathStrategy()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => ((RouteHandlerBuilder)null!).RequireExecutionPlane(ExecutionPlane.Tenant)).ParamName.Should().Be("builder");
        Assert.Throws<ArgumentNullException>(() => ((RouteGroupBuilder)null!).RequireExecutionPlane(ExecutionPlane.Tenant)).ParamName.Should().Be("builder");

        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>()).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>((_, _) => { })).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>((Action<TenantOptionsCacheOptions>)(_ => { }))).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>((Action<TenantOptionsCacheOptions>)null!)).ParamName.Should().Be("configureCache");
        Assert.Throws<ArgumentNullException>(() => nullServices.AddPerTenantOptions<SampleOpts, TenantInfo>(_ => { }, (_, _) => { })).ParamName.Should().Be("services");
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>(null!, (_, _) => { })).ParamName.Should().Be("configureCache");
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddPerTenantOptions<SampleOpts, TenantInfo>(_ => { }, (Action<SampleOpts, TenantInfo>)null!)).ParamName.Should().Be("configureOptions");

        // AddMultiPlaneAspNetCore alone registers IOptions & IHttpContextAccessor
        using (var mpOnlySp = new ServiceCollection().AddMultiPlaneAspNetCore().BuildServiceProvider())
        {
            mpOnlySp.GetService<IHttpContextAccessor>().Should().NotBeNull();
            mpOnlySp.GetService<IOptions<MultiPlaneAspNetCoreOptions>>().Should().NotBeNull();
        }

        // HubOptions setup null guard & filter wiring
        using (var sigSp = new ServiceCollection().AddMultiTenantSignalR().BuildServiceProvider())
        {
            var setups = sigSp.GetServices<IConfigureOptions<HubOptions>>().ToList();
            setups.Should().NotBeEmpty();
            Assert.Throws<ArgumentNullException>(() => setups[^1].Configure(null!)).ParamName.Should().Be("options");
            var hubOpts = new HubOptions();
            setups[^1].Configure(hubOpts);
        }

        // RouteGroupBuilder.RequireTenant() + RouteHandlerBuilder/RouteGroupBuilder.RequireExecutionPlane() actually attach filters!
        var webBuilder = WebApplication.CreateSlimBuilder();
        webBuilder.Services.AddAspNetCoreMultiTenancy();
        webBuilder.Services.AddMultiPlaneAspNetCore();
        await using (var webApp = webBuilder.Build())
        {
            var grpReq = webApp.MapGroup("/g-req").RequireTenant();
            grpReq.MapGet("/item", () => "ok");
            var grpPlane = webApp.MapGroup("/g-plane").RequireExecutionPlane(ExecutionPlane.Control);
            grpPlane.MapGet("/item", () => "ok");
            webApp.MapGet("/single", () => "ok").RequireExecutionPlane(ExecutionPlane.Control);

            var allEndpoints = ((IEndpointRouteBuilder)webApp).DataSources.SelectMany(static ds => ds.Endpoints).ToList();
            var grpReqEp = allEndpoints.First(e => e.DisplayName?.Contains("/g-req/item") == true);
            var grpPlaneEp = allEndpoints.First(e => e.DisplayName?.Contains("/g-plane/item") == true);
            var singleEp = allEndpoints.First(e => e.DisplayName?.Contains("/single") == true);

            using var epScope = webApp.Services.CreateScope();
            var grpCtx = new DefaultHttpContext { RequestServices = epScope.ServiceProvider, Response = { Body = new MemoryStream() } };
            grpCtx.SetEndpoint(grpReqEp);
            await grpReqEp.RequestDelegate!(grpCtx);
            grpCtx.Response.StatusCode.Should().Be(401, "RouteGroupBuilder.RequireTenant filter must reject unresolved tenant");

            using (webApp.Services.GetRequiredService<IMultiPlaneContextAccessor>().BeginScope(MultiPlaneExecutionContext.ForHoldingCompany(TidA, CidGuid, userId: UidGuid)))
            {
                var grpPlaneCtx = new DefaultHttpContext { RequestServices = epScope.ServiceProvider, Response = { Body = new MemoryStream() } };
                grpPlaneCtx.SetEndpoint(grpPlaneEp);
                await grpPlaneEp.RequestDelegate!(grpPlaneCtx);
                grpPlaneCtx.Response.StatusCode.Should().Be(403, "RouteGroupBuilder.RequireExecutionPlane filter must reject Tenant plane on Control endpoint");

                var singlePlaneCtx = new DefaultHttpContext { RequestServices = epScope.ServiceProvider, Response = { Body = new MemoryStream() } };
                singlePlaneCtx.SetEndpoint(singleEp);
                await singleEp.RequestDelegate!(singlePlaneCtx);
                singlePlaneCtx.Response.StatusCode.Should().Be(403, "RouteHandlerBuilder.RequireExecutionPlane filter must reject Tenant plane on Control endpoint");
            }
        }

        // 2. RequireTenantFilter, TenantRouteConstraint, SignalRTenantIsolation, TenantOptionsCache LRU & fallback order
        var reqFilter = new RequireTenantFilter();
        var dummyFilterCtx = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext());
        (await Assert.ThrowsAsync<ArgumentNullException>(async () => await reqFilter.InvokeAsync(dummyFilterCtx, null!))).ParamName.Should().Be("next");

        var routeConstraint = new TenantRouteConstraint();
        Assert.Throws<ArgumentNullException>(() => routeConstraint.Match(null, null, null!, new RouteValueDictionary(), RouteDirection.IncomingRequest)).ParamName.Should().Be("routeKey");
        routeConstraint.Match(null, null, "tenant", new RouteValueDictionary { ["tenant"] = null }, RouteDirection.IncomingRequest).Should().BeFalse();

        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(new StubTenantPlaneEmptyTid(), branchValidator: null)).Error.Code.Should().Be(MultiPlaneErrors.TenantContextMissing.Code);
        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(MultiPlaneExecutionContext.ForHoldingCompany(TidA, CidGuid, userId: UidGuid), branchValidator: null, requestedBranchId: Bid1Guid))
            .IsFailure.Should().BeTrue();

        // MultiTenancyOptionsExtensions: break on non-singleton ITenantContextAccessor after earlier Singleton, and Ambient precedence over Singleton fallback
        var singletonAcc = new MutableTenantAccessor { TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidB, "singleton-b"), TenantResolutionSource.Header) };
        var optServices = new ServiceCollection();
        optServices.AddSingleton<ITenantContextAccessor>(singletonAcc);
        optServices.AddPerTenantOptions<SampleOpts, TenantInfo>((o, t) => o.Tag = t.Name);
        using (var optSp = optServices.BuildServiceProvider())
        using (var ambientHostSp = new ServiceCollection().AddMultiTenancy().BuildServiceProvider())
        {
            var cfg = optSp.GetRequiredService<IConfigureOptions<SampleOpts>>() as ConfigureNamedOptions<SampleOpts>;
            using (ambientHostSp.GetRequiredService<ITenantScopeFactory>().CreateScope(new TenantInfo(TidA, "ambient-a")))
            {
                var s = new SampleOpts();
                cfg!.Configure(Microsoft.Extensions.Options.Options.DefaultName, s);
                s.Tag.Should().Be("ambient-a", "AmbientTenantContextHolder must take precedence over singleton fallback");
            }
        }

        var shadowServices = new ServiceCollection();
        shadowServices.AddSingleton<ITenantContextAccessor>(singletonAcc);
        shadowServices.AddScoped<ITenantContextAccessor, ScopedTenantContextAccessor>(); // latest registration is Scoped -> break must stop before earlier Singleton!
        shadowServices.AddPerTenantOptions<SampleOpts, TenantInfo>((o, t) => o.Tag = t.Name);
        using (var shadowSp = shadowServices.BuildServiceProvider())
        {
            var cfg = shadowSp.GetRequiredService<IConfigureOptions<SampleOpts>>() as ConfigureNamedOptions<SampleOpts>;
            var s = new SampleOpts();
            cfg!.Configure(Microsoft.Extensions.Options.Options.DefaultName, s);
            s.Tag.Should().Be("default", "latest Scoped registration must shadow earlier Singleton registration via break");
        }

        // TenantOptionsCache: null guards, LRU eviction order (Last vs First + Previous != null touch), TryRemove named vs default, Clear resetting LRU list/index/version
        var cacheHttpAcc = new HttpContextAccessor();
        var lruCache = new TenantOptionsCache<SampleOpts, TenantInfo>(
            cacheHttpAcc,
            Microsoft.Extensions.Options.Options.Create(new TenantOptionsCacheOptions { MaxCapacity = 2 }));
        Assert.Throws<ArgumentNullException>(() => lruCache.GetOrAdd("x", null!)).ParamName.Should().Be("createOptions");
        Assert.Throws<ArgumentNullException>(() => lruCache.TryAdd("x", null!)).ParamName.Should().Be("options");

        var opt1 = new SampleOpts { Tag = "1" };
        var opt2 = new SampleOpts { Tag = "2" };
        var opt3 = new SampleOpts { Tag = "3" };
        lruCache.TryAdd("k1", opt1).Should().BeTrue();
        lruCache.TryAdd("k2", opt2).Should().BeTrue();
        // Touch k1 (currently at tail, existingNode.Previous != null) -> moves k1 to head so k2 becomes LRU tail!
        lruCache.GetOrAdd("k1", () => new SampleOpts { Tag = "new1" }).Should().BeSameAs(opt1);
        // Touch k1 again while already at head (existingNode.Previous == null)
        lruCache.GetOrAdd("k1", () => new SampleOpts { Tag = "new1b" }).Should().BeSameAs(opt1);
        // Add k3 at capacity 2 -> MUST evict k2 (tail), NOT k1 (head)!
        lruCache.TryAdd("k3", opt3).Should().BeTrue();
        lruCache.GetOrAdd("k1", () => new SampleOpts { Tag = "recreated1" }).Should().BeSameAs(opt1);
        lruCache.GetOrAdd("k2", () => new SampleOpts { Tag = "recreated2" }).Tag.Should().Be("recreated2");

        // Clear() resets _lruList and _lruIndex and increments _clearVersion (concurrent Clear during factory prevents stale LRU insertion)
        lruCache.Clear();
        lruCache.TryAdd("a1", new SampleOpts { Tag = "a1" }).Should().BeTrue();
        lruCache.TryAdd("a2", new SampleOpts { Tag = "a2" }).Should().BeTrue();
        lruCache.GetOrAdd("a1", () => new SampleOpts { Tag = "miss" }).Tag.Should().Be("a1");

        // Concurrent Clear() inside GetOrAdd factory -> observedClearVersion != _clearVersion skips RecordAccess so subsequent capacity isn't polluted
        lruCache.GetOrAdd("during-clear", () =>
        {
            lruCache.Clear();
            return new SampleOpts { Tag = "transient" };
        });
        lruCache.TryAdd("post1", new SampleOpts { Tag = "post1" }).Should().BeTrue();
        lruCache.TryAdd("post2", new SampleOpts { Tag = "post2" }).Should().BeTrue();
        lruCache.GetOrAdd("post1", () => new SampleOpts { Tag = "evicted!" }).Tag.Should().Be("post1");

        // TryRemove(TenantId, "named") must NOT overwrite name with DefaultName!
        var tScopeSp = new ServiceCollection()
            .AddScoped<ITenantContextAccessor>(_ => new ScopedTenantContextAccessor { TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidA, "acme"), TenantResolutionSource.Route) })
            .BuildServiceProvider();
        cacheHttpAcc.HttpContext = new DefaultHttpContext { RequestServices = tScopeSp };
        lruCache.Clear();
        var defTenantOpt = new SampleOpts { Tag = "def" };
        var namedTenantOpt = new SampleOpts { Tag = "named" };
        lruCache.TryAdd(Microsoft.Extensions.Options.Options.DefaultName, defTenantOpt).Should().BeTrue();
        lruCache.TryAdd("custom", namedTenantOpt).Should().BeTrue();
        lruCache.TryRemove(TidA, "custom").Should().BeTrue();
        lruCache.GetOrAdd(Microsoft.Extensions.Options.Options.DefaultName, () => new SampleOpts { Tag = "lost-def" }).Should().BeSameAs(defTenantOpt);
        tScopeSp.Dispose();

        // 3. MultiPlaneContextMiddleware: nextCalled == false + exact Title/Detail/Logs on all rejections, unauth Items cleanup, PlaneClaimType="", Claim("plane",""), UserId conflict
        var activeStore = new InMemoryTenantStore([new TenantInfo(TidA, "acme", isActive: true), new TenantInfo(TidB, "globex", isActive: false)]);
        using var mpSp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).BuildServiceProvider();
        var mpAcc = new AmbientMultiPlaneContextAccessor();

        async Task<(DefaultHttpContext Ctx, bool NextCalled, List<LogRecord> Logs, IMultiPlaneContext? InnerCtx)> RunMpAsync(
            ClaimsPrincipal? user,
            Action<DefaultHttpContext>? setupCtx = null,
            MultiPlaneAspNetCoreOptions? opts = null,
            IServiceProvider? spOverride = null)
        {
            var nextCalled = false;
            IMultiPlaneContext? captured = null;
            var logger = new RecordingLogger<MultiPlaneContextMiddleware>();
            var mw = new MultiPlaneContextMiddleware(
                _ =>
                {
                    nextCalled = true;
                    captured = mpAcc.Current;
                    return Task.CompletedTask;
                },
                logger,
                Microsoft.Extensions.Options.Options.Create(opts ?? new MultiPlaneAspNetCoreOptions { RejectMismatchedPinnedBranchHeader = true }));
            var ctx = new DefaultHttpContext
            {
                RequestServices = spOverride ?? mpSp,
                Response = { Body = new MemoryStream() }
            };
            if (user is not null)
            {
                ctx.User = user;
            }

            setupCtx?.Invoke(ctx);
            await mw.InvokeAsync(ctx, mpAcc);
            return (ctx, nextCalled, logger.Entries, captured);
        }

        // Unauthenticated request cleans pre-populated verified context.Items keys!
        var unauthRes = await RunMpAsync(null, c =>
        {
            c.Items["TenantId"] = TidAGuid;
            c.Items["CompanyId"] = CidGuid;
            c.Items["ValidatedBranchId"] = Bid1Guid;
            c.Request.Headers["X-Branch-Id"] = Bid1Guid.ToString();
        });
        unauthRes.NextCalled.Should().BeTrue();
        unauthRes.Ctx.Items.ContainsKey("TenantId").Should().BeFalse();
        unauthRes.Ctx.Items.ContainsKey("CompanyId").Should().BeFalse();
        unauthRes.Ctx.Items.ContainsKey("ValidatedBranchId").Should().BeFalse();

        // Duplicate branch headers -> 400 Bad Request, nextCalled == false
        var dupBr = await RunMpAsync(null, c => c.Request.Headers["X-Branch-Id"] = new StringValues(["a", "b"]));
        dupBr.NextCalled.Should().BeFalse();
        ParseProblem(dupBr.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Bad Request" && p.Detail == "Multiple 'X-Branch-Id' headers are not permitted." && p.Status == 400);

        // Unauthenticated on [RequireExecutionPlane(Control)] -> 401 Unauthorized, nextCalled == false
        var reqCtrlEp = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new RequireExecutionPlaneAttribute(ExecutionPlane.Control)), "ctrl");
        var unauthCtrl = await RunMpAsync(null, c => c.SetEndpoint(reqCtrlEp));
        unauthCtrl.NextCalled.Should().BeFalse();
        ParseProblem(unauthCtrl.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Unauthorized" && p.Detail == "Authentication is required to access this execution plane." && p.Status == 401);

        // BOOTSTRAP claim -> 403 Forbidden + Log + nextCalled == false
        var bootRes = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "BOOTSTRAP")], "Bearer")));
        bootRes.NextCalled.Should().BeFalse();
        bootRes.Logs.Should().ContainSingle();
        ParseProblem(bootRes.Ctx).Title.Should().Be("Forbidden");

        // Conflicting plane claims -> 403 Forbidden + Log("conflicting-plane-claims") + nextCalled == false
        var confPlane = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT"), new Claim("plane", "CONTROL")], "Bearer")));
        confPlane.NextCalled.Should().BeFalse();
        confPlane.Logs.Single().Message.Should().Contain("conflicting-plane-claims");
        ParseProblem(confPlane.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Forbidden" && p.Detail == "Authenticated principal carries multiple conflicting execution plane claims.");

        // Unrecognized plane claim -> 403 Forbidden + Log + exact Detail + nextCalled == false
        var badPlaneRes = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "ALIEN")], "Bearer")));
        badPlaneRes.NextCalled.Should().BeFalse();
        badPlaneRes.Logs.Single().Message.Should().Contain("ALIEN");
        ParseProblem(badPlaneRes.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Forbidden" && p.Detail == "Unrecognized execution plane claim 'ALIEN'.");

        // Conflicting tenant/company/sp/branch claims -> 403 Forbidden + Log("MultiPlane.ConflictingClaims") + nextCalled == false
        var confEntity = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("tid", TidBGuid.ToString())], "Bearer")));
        confEntity.NextCalled.Should().BeFalse();
        confEntity.Logs.Single().Message.Should().Contain("MultiPlane.ConflictingClaims");
        ParseProblem(confEntity.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Forbidden" && p.Detail == "Authenticated principal carries multiple conflicting tenant, company, branch, or service principal claims.");

        // Contaminated CONTROL plane -> 403 Forbidden + Log + nextCalled == false
        var contamCtrl = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "CONTROL"), new Claim("cid", CidGuid.ToString())], "Bearer")));
        contamCtrl.NextCalled.Should().BeFalse();
        contamCtrl.Logs.Should().ContainSingle();
        ParseProblem(contamCtrl.Ctx).Title.Should().Be("Forbidden");

        // Pinned branch mismatch & Unauthorized branch header -> Logs + nextCalled == false
        var pinMis = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer")),
            c => c.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString());
        pinMis.NextCalled.Should().BeFalse();
        pinMis.Logs.Should().ContainSingle();

        using var denyBrSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<IBranchScopeValidator>(new DenyBranchValidator())
            .BuildServiceProvider();
        var unauthBr = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString())], "Bearer")),
            c => c.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString(),
            spOverride: denyBrSp);
        unauthBr.NextCalled.Should().BeTrue();
        unauthBr.InnerCtx!.BranchId.Should().BeNull();
        unauthBr.Logs.Should().ContainSingle();

        // Store 503 with custom message vs null description fallback, Store 403 NotFound, Inactive 403
        var customFailStore = Substitute.For<ITenantStore>();
        customFailStore.GetTenantAsync(TidA, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.Failure("Store.Down", "Catalog offline"))));
        customFailStore.GetTenantAsync(TidB, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.NotFound("Tenant.NotFound", "Custom missing detail"))));
        using var failMpSp = new ServiceCollection().AddSingleton(customFailStore).BuildServiceProvider();

        var s503 = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString())], "Bearer")), spOverride: failMpSp);
        s503.NextCalled.Should().BeFalse();
        ParseProblem(s503.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Service Unavailable" && p.Detail == "Catalog offline" && p.Status == 503);

        var sMissing = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString())], "Bearer")), spOverride: failMpSp);
        sMissing.NextCalled.Should().BeFalse();
        sMissing.Logs.Should().ContainSingle();
        ParseProblem(sMissing.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Forbidden" && p.Detail == "Custom missing detail");

        var sInact = await RunMpAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString())], "Bearer")));
        sInact.NextCalled.Should().BeFalse();
        sInact.Logs.Should().ContainSingle();
        ParseProblem(sInact.Ctx).Title.Should().Be("Forbidden");

        // Endpoint plane forbidden (Tenant calling Control endpoint) -> 403 + exact Detail + Log + nextCalled == false
        var epForb = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString())], "Bearer")),
            c => c.SetEndpoint(reqCtrlEp));
        epForb.NextCalled.Should().BeFalse();
        epForb.Logs.Should().ContainSingle();
        ParseProblem(epForb.Ctx).Should().Match<(string Type, string Title, int Status, string Detail, string? Code)>(
            p => p.Title == "Forbidden" && p.Detail == "Active execution plane 'Tenant' is not authorized to invoke this endpoint.");

        // Valid request with PlaneClaimType = "", empty claim value Claim("plane",""), and conflicting sub vs NameIdentifier (UserId becomes null; IsBackgroundExecution == false!)
        var emptyPlaneOpt = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("plane", ""),
                    new Claim("tid", TidAGuid.ToString()),
                    new Claim(ClaimTypes.NameIdentifier, UidGuid.ToString()),
                    new Claim("sub", Guid.NewGuid().ToString())
                ],
                "Bearer")),
            opts: new MultiPlaneAspNetCoreOptions { PlaneClaimType = "" });
        emptyPlaneOpt.NextCalled.Should().BeTrue();
        emptyPlaneOpt.InnerCtx!.IsBackgroundExecution.Should().BeFalse();
        emptyPlaneOpt.InnerCtx.UserId.Should().BeNull("conflicting NameIdentifier and sub claims must fail closed to null UserId");

        // Also empty Claim("plane", "") when PlaneClaimType = "plane" + non-GUID followed by two distinct non-GUID claims in TryReadSingleClaim
        var emptyPlaneVal = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("plane", ""),
                    new Claim("tid", TidAGuid.ToString()),
                    new Claim("sub", ""),
                    new Claim("sub", "raw-user-1"),
                    new Claim(ClaimTypes.NameIdentifier, "raw-user-2")
                ],
                "Bearer")));
        emptyPlaneVal.NextCalled.Should().BeTrue();
        emptyPlaneVal.InnerCtx!.Plane.Should().Be(ExecutionPlane.Tenant);
        emptyPlaneVal.InnerCtx.UserId.Should().BeNull();

        // Validation failures on explicit plane (line 333) AND Unspecified plane carrying orphan cid (line 349) -> 403 Forbidden + Log + nextCalled == false!
        var explicitPlaneInv = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "TENANT")], "Bearer")));
        explicitPlaneInv.NextCalled.Should().BeFalse();
        explicitPlaneInv.Logs.Should().ContainSingle();
        ParseProblem(explicitPlaneInv.Ctx).Title.Should().Be("Forbidden");

        var unspecOrphanCompanyInv = await RunMpAsync(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("cid", CidGuid.ToString())], "Bearer")));
        unspecOrphanCompanyInv.NextCalled.Should().BeFalse();
        unspecOrphanCompanyInv.Logs.Should().ContainSingle();
        ParseProblem(unspecOrphanCompanyInv.Ctx).Title.Should().Be("Forbidden");

        // 4. MultiTenantSignalRHubFilter: OnConnectedAsync scope & Abort(), handshake vs invocation accessor precedence, lookupStore vs tenantStore, store error message, company_id/branch_id/sub claims, invalid+2 valid tid conflict
        var hubFilter = new MultiTenantSignalRHubFilter();
        using var hub = new SimpleHub();
        var echoMethod = typeof(SimpleHub).GetMethod(nameof(SimpleHub.Echo))!;

        // OnConnectedAsync opens & disposes MultiPlaneContextScope, and populates empty invocation ScopedTenantContextAccessor from handshake HttpContext!
        using var hsScopeSp = new ServiceCollection()
            .AddScoped<ITenantContextAccessor>(_ => new ScopedTenantContextAccessor
            {
                TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidA, "acme"), TenantResolutionSource.Host)
            })
            .BuildServiceProvider();
        var hsHttpCtx = new DefaultHttpContext { RequestServices = hsScopeSp };

        var invScopedAcc = new ScopedTenantContextAccessor();
        using var invSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<IMultiPlaneContextAccessor>(mpAcc)
            .AddSingleton<ITenantContextAccessor>(invScopedAcc)
            .BuildServiceProvider();

        var fullClaimsUser = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("company_id", CidGuid.ToString()),
                new Claim("branch_id", Bid1Guid.ToString()),
                new Claim("sub", UidGuid.ToString())
            ],
            "Bearer"));
        using (var hsCaller = new TrackingHubCallerContext("hs1", fullClaimsUser, hsHttpCtx))
        {
            IMultiPlaneContext? onConnMp = null;
            await hubFilter.OnConnectedAsync(new HubLifetimeContext(hsCaller, invSp, hub), _ =>
            {
                onConnMp = mpAcc.Current;
                return Task.CompletedTask;
            });
            onConnMp!.TenantId.Should().Be(TidA);
            onConnMp.CompanyId.Should().Be(CidGuid);
            onConnMp.BranchId.Should().Be(Bid1Guid);
            onConnMp.UserId.Should().Be(UidGuid);
            mpAcc.Current.Plane.Should().Be(ExecutionPlane.Unspecified, "OnConnectedAsync must dispose MultiPlaneContextScope in finally");
            invScopedAcc.TenantContext!.Tenant!.Id.Should().Be(TidA);
            invScopedAcc.TenantContext.Source.Should().Be(TenantResolutionSource.Host);
        }

        // Handshake HttpContext takes precedence over invocation serviceProvider ITenantContextAccessor, and falls back to serviceProvider when HttpContext is null
        using var wrongInvSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<ITenantContextAccessor>(new ScopedTenantContextAccessor
            {
                TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidB, "globex", isActive: false), TenantResolutionSource.Header)
            })
            .BuildServiceProvider();
        using (var precCaller = new TrackingHubCallerContext("hs-prec", null, hsHttpCtx))
        {
            (await hubFilter.InvokeMethodAsync(new HubInvocationContext(precCaller, wrongInvSp, hub, echoMethod, []), _ => ValueTask.FromResult<object?>("hs-won")))
                .Should().Be("hs-won");
        }

        using var fallbackInvSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<ITenantContextAccessor>(new ScopedTenantContextAccessor
            {
                TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidA, "acme"), TenantResolutionSource.Route)
            })
            .BuildServiceProvider();
        using (var fbCaller = new TrackingHubCallerContext("sp-fb", null, httpContext: null))
        {
            (await hubFilter.InvokeMethodAsync(new HubInvocationContext(fbCaller, fallbackInvSp, hub, echoMethod, []), _ => ValueTask.FromResult<object?>("sp-won")))
                .Should().Be("sp-won");
        }

        // Handshake vs Principal mismatch in OnConnectedAsync calls callerContext.Abort()!
        var mismatchUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString())], "Bearer"));
        using (var misCaller = new TrackingHubCallerContext("hs-mis", mismatchUser, hsHttpCtx))
        {
            await Assert.ThrowsAsync<HubException>(() => hubFilter.OnConnectedAsync(new HubLifetimeContext(misCaller, invSp, hub), _ => Task.CompletedTask));
            misCaller.AbortCount.Should().Be(1);
        }

        // Slug claim resolution: dedicated ITenantLookupStore takes precedence over ITenantStore-as-lookup, AND fallback to ITenantStore-as-lookup works when ITenantLookupStore is not registered!
        var dedicatedLookup = Substitute.For<ITenantLookupStore>();
        dedicatedLookup.GetTenantByIdentifierAsync("acme-slug", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(new TenantInfo(TidA, "acme-slug"))));
        var idOnlyActiveStore = new YieldingIdOnlyStore(id => id == TidA
            ? Result<ITenantInfo>.Success(new TenantInfo(TidA, "acme-slug"))
            : Result<ITenantInfo>.Failure(TenantErrors.NotFound(id)));

        using var dedLookupSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(idOnlyActiveStore)
            .AddSingleton(dedicatedLookup)
            .BuildServiceProvider();
        var slugUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme-slug")], "Bearer"));
        using (var slugCaller1 = new TrackingHubCallerContext("slug1", slugUser))
        {
            (await hubFilter.InvokeMethodAsync(new HubInvocationContext(slugCaller1, dedLookupSp, hub, echoMethod, []), _ => ValueTask.FromResult<object?>("ded-ok")))
                .Should().Be("ded-ok");
        }

        // Store failure message vs Store NotFound message in HubException + invalid claim followed by 2 conflicting valid GUID claims
        using (var storeErrCaller = new TrackingHubCallerContext("se1", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString())], "Bearer"))))
        {
            var ex = await Assert.ThrowsAsync<HubException>(async () =>
                await hubFilter.InvokeMethodAsync(new HubInvocationContext(storeErrCaller, failMpSp, hub, echoMethod, []), _ => ValueTask.FromResult<object?>(null)));
            ex.Message.Should().Be("Catalog offline");
        }

        var nullTenantStore = Substitute.For<ITenantStore>();
        nullTenantStore.GetTenantAsync(TidA, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(null!)));
        using var nullTenantSp = new ServiceCollection().AddSingleton(nullTenantStore).BuildServiceProvider();
        using (var nullResCaller = new TrackingHubCallerContext("nr1", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString())], "Bearer"))))
        {
            var ex = await Assert.ThrowsAsync<HubException>(async () =>
                await hubFilter.InvokeMethodAsync(new HubInvocationContext(nullResCaller, nullTenantSp, hub, echoMethod, []), _ => ValueTask.FromResult<object?>(null)));
            ex.Message.Should().Be($"Tenant '{TidA}' was not found.");
        }

        var badThenTwoGuidsUser = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tid", "not-a-guid"), new Claim("tid", TidAGuid.ToString()), new Claim("tid", TidBGuid.ToString())],
            "Bearer"));
        using (var b2gCaller = new TrackingHubCallerContext("b2g", badThenTwoGuidsUser))
        {
            (await Assert.ThrowsAsync<HubException>(async () =>
                await hubFilter.InvokeMethodAsync(new HubInvocationContext(b2gCaller, mpSp, hub, echoMethod, []), _ => ValueTask.FromResult<object?>(null))))
                .Message.Should().Contain("conflicting");
        }

        // 5. Strategies & TenantResolutionMiddleware edge branches
        var sAcc = new HttpContextAccessor();
        // BasePath: "/", "/.", "/   /acme", "/p/acme" (segmentIndex=1)
        foreach (var badPath in new[] { "/", "/.", "/..", "/   " })
        {
            var c = new DefaultHttpContext { RequestServices = mpSp };
            c.Request.Path = new PathString(badPath);
            sAcc.HttpContext = c;
            (await new BasePathTenantResolutionStrategy(sAcc, mpSp, 0).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
        }

        var seg1Ctx = new DefaultHttpContext { RequestServices = mpSp };
        seg1Ctx.Request.Path = new PathString("/api/acme");
        sAcc.HttpContext = seg1Ctx;
        (await new BasePathTenantResolutionStrategy(sAcc, mpSp, 1).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // HostName: logger on non-GUID fallback, optional empty regex capture group, SubdomainIndexFromRight=1 & out-of-range
        var hostLog = new RecordingLogger<HostNameTenantResolutionStrategy>();
        using var idOnlyHostSp = new ServiceCollection().AddSingleton<ITenantStore>(idOnlyActiveStore).BuildServiceProvider();
        var hCtx = new DefaultHttpContext { RequestServices = idOnlyHostSp };
        hCtx.Request.Host = new HostString("not-a-guid.saas.io");
        sAcc.HttpContext = hCtx;
        (await new HostNameTenantResolutionStrategy(sAcc, idOnlyHostSp, logger: hostLog).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
        hostLog.Entries.Should().ContainSingle();

        hCtx.RequestServices = mpSp;
        hCtx.Request.Host = new HostString("saas.io");
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            mpSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { ExtractionPattern = "^(?<tenant>x)?saas\\.io$" }))
            .ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        hCtx.Request.Host = new HostString("x.acme.other.saas.io");
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            mpSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "saas.io", SubdomainIndexFromRight = 1 }))
            .ResolveTenantIdAsync()).Value.Should().Be(TidA);

        (await new HostNameTenantResolutionStrategy(
            sAcc,
            mpSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "saas.io", SubdomainIndexFromRight = 5 }))
            .ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        // InternalGatewayHeader: missing secret vs multi-secret exact message, >128 maxByteCount (60-char secret -> ArrayPool path), missing & empty X-Tenant-ID
        var longSecret = new string('S', 60); // GetMaxByteCount(60) = 183 > 128 -> rents from ArrayPool!
        var gwStrat = new InternalGatewayHeaderTenantResolutionStrategy(sAcc, longSecret);
        var gwCtx = new DefaultHttpContext();
        sAcc.HttpContext = gwCtx;
        (await gwStrat.ResolveTenantIdAsync()).Error.Description.Should().Contain("Gateway secret header 'X-Gateway-Secret' is missing or invalid.");
        gwCtx.Request.Headers["X-Gateway-Secret"] = new StringValues([longSecret, longSecret]);
        (await gwStrat.ResolveTenantIdAsync()).Error.Description.Should().Contain("Gateway secret header 'X-Gateway-Secret' is missing or invalid.");
        gwCtx.Request.Headers["X-Gateway-Secret"] = longSecret;
        (await gwStrat.ResolveTenantIdAsync()).IsFailure.Should().BeTrue(); // missing X-Tenant-ID
        gwCtx.Request.Headers["X-Tenant-ID"] = StringValues.Empty;
        (await gwStrat.ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
        gwCtx.Request.Headers["X-Tenant-ID"] = TidAGuid.ToString();
        (await gwStrat.ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // TenantResolutionMiddleware: strategy with Source==None followed by Source==Route, AllowSuperAdminCrossTenantOverride with blank SuperAdminRole, conflicting-claims log message ("unresolved" vs TidA), and nextCalled==false on 503/404/401
        var mwNextCount = 0;
        var mwLog = new RecordingLogger<TenantResolutionMiddleware>();
        var mw = new TenantResolutionMiddleware(
            _ =>
            {
                mwNextCount++;
                return Task.CompletedTask;
            },
            mwLog,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
            {
                RequireTenant = true,
                FailOnStoreMiss = true,
                AllowSuperAdminCrossTenantOverride = true,
                SuperAdminRole = "   "
            }));

        // Source == None followed by Source == Route -> resolvedSource must become Route, not stay None!
        var srcAcc = new ScopedTenantContextAccessor();
        var srcCtx = new DefaultHttpContext();
        await mw.InvokeAsync(
            srcCtx,
            [new YieldingStrategy(TidA, TenantResolutionSource.None, "S1"), new YieldingStrategy(TidA, TenantResolutionSource.Route, "S2")],
            activeStore,
            srcAcc);
        mwNextCount.Should().Be(1);
        srcAcc.TenantContext!.Source.Should().Be(TenantResolutionSource.Route);

        // AllowSuperAdminCrossTenantOverride = true with SuperAdminRole = "   " MUST NOT treat user as SuperAdmin!
        var blankRoleSpoof = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString())], "Bearer")),
            Response = { Body = new MemoryStream() }
        };
        await mw.InvokeAsync(blankRoleSpoof, [new StaticTenantResolutionStrategy(TidA)], activeStore, new ScopedTenantContextAccessor());
        blankRoleSpoof.Response.StatusCode.Should().Be(403);
        mwNextCount.Should().Be(1);

        // Conflicting claims with invalid first claim + 2 valid GUIDs, logging "unresolved" vs TidA.ToString()
        mwLog.Entries.Clear();
        var ccUnres = new DefaultHttpContext { User = badThenTwoGuidsUser, Response = { Body = new MemoryStream() } };
        await mw.InvokeAsync(ccUnres, [], activeStore, new ScopedTenantContextAccessor());
        mwLog.Entries.Single().Message.Should().Contain("conflicting-claims").And.Contain("unresolved");

        mwLog.Entries.Clear();
        var ccRes = new DefaultHttpContext { User = badThenTwoGuidsUser, Response = { Body = new MemoryStream() } };
        await mw.InvokeAsync(ccRes, [new StaticTenantResolutionStrategy(TidA)], activeStore, new ScopedTenantContextAccessor());
        mwLog.Entries.Single().Message.Should().Contain("conflicting-claims").And.Contain(TidA.ToString());

        // 503, 404, 401 MUST NOT invoke _next (mwNextCount stays 1) and MUST log exact store description!
        mwLog.Entries.Clear();
        var mw503 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await mw.InvokeAsync(mw503, [new StaticTenantResolutionStrategy(TidA)], customFailStore, new ScopedTenantContextAccessor());
        mwNextCount.Should().Be(1);
        mwLog.Entries.Single().Message.Should().Contain("Catalog offline");

        mwLog.Entries.Clear();
        var mw404 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await mw.InvokeAsync(mw404, [new StaticTenantResolutionStrategy(TidB)], customFailStore, new ScopedTenantContextAccessor());
        mwNextCount.Should().Be(1);
        mwLog.Entries.Single().Message.Should().Contain("Custom missing detail");

        var mw401 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await mw.InvokeAsync(mw401, [], activeStore, new ScopedTenantContextAccessor());
        mwNextCount.Should().Be(1);
    }

    [Fact]
    public async Task Round3_FinalAspNetCoreSniperKills_AcrossMiddlewareOptionsCacheSignalRAndStrategies()
    {
        var activeStore = new InMemoryTenantStore([new TenantInfo(TidA, "acme", isActive: true), new TenantInfo(TidB, "globex", isActive: false)]);
        using var mpSp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).BuildServiceProvider();
        var mpAcc = new AmbientMultiPlaneContextAccessor();

        // 1. DeadlockingSyncContext ConfigureAwait(false) on the 3 remaining MultiPlaneContextMiddleware rejection paths (170, 243, 355)
        await DeadlockingSyncContext.RunAsync(async () =>
        {
            var mw = new MultiPlaneContextMiddleware(
                _ => Task.CompletedTask,
                new RecordingLogger<MultiPlaneContextMiddleware>(),
                Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { RejectMismatchedPinnedBranchHeader = true }));

            // Line 170: conflicting entity claims
            var c170 = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("tid", TidBGuid.ToString())], "Bearer")),
                Response = { Body = new YieldingMemoryStream() }
            };
            await mw.InvokeAsync(c170, mpAcc).ConfigureAwait(false);

            // Line 243: pinned branch mismatch
            var c243 = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer")),
                Response = { Body = new YieldingMemoryStream() }
            };
            c243.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString();
            await mw.InvokeAsync(c243, mpAcc).ConfigureAwait(false);

            // Line 355: Unspecified plane carrying orphan cid
            var c355 = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("cid", CidGuid.ToString())], "Bearer")),
                Response = { Body = new YieldingMemoryStream() }
            };
            await mw.InvokeAsync(c355, mpAcc).ConfigureAwait(false);
        });

        // 2. MultiPlaneContextMiddleware: ContainsBootstrapPlaneClaim all 11 mutants, unauth exact single _next call, User==null, M2M/BranchHeaderName=""/invalid branch header, Response.HasStarted
        var unauthNextCalls = 0;
        var unauthMw = new MultiPlaneContextMiddleware(
            _ =>
            {
                unauthNextCalls++;
                return Task.CompletedTask;
            },
            new RecordingLogger<MultiPlaneContextMiddleware>());
        var nullUserCtx = new DefaultHttpContext { RequestServices = mpSp };
        nullUserCtx.User = null!;
        await unauthMw.InvokeAsync(nullUserCtx, mpAcc);
        unauthNextCalls.Should().Be(1, "unauthenticated branch must return after calling _next exactly once");

        foreach (var blankOpt in new string?[] { null, "", "   " })
        {
            var nextHit = false;
            var bMw = new MultiPlaneContextMiddleware(
                _ => { nextHit = true; return Task.CompletedTask; },
                new RecordingLogger<MultiPlaneContextMiddleware>(),
                Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { PlaneClaimType = blankOpt! }));
            var bCtx = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("", "BOOTSTRAP"), new Claim("   ", "BOOTSTRAP"), new Claim("tid", TidAGuid.ToString())], "Bearer")),
                Response = { Body = new MemoryStream() }
            };
            await bMw.InvokeAsync(bCtx, mpAcc);
            nextHit.Should().BeTrue($"blank PlaneClaimType '{blankOpt}' must short-circuit ContainsBootstrapPlaneClaim");
        }

        // PlaneClaimType="plane" with non-plane claim value "BOOTSTRAP" and empty/whitespace "plane" claims -> 200 OK
        {
            var nextHit = false;
            var pMw = new MultiPlaneContextMiddleware(
                _ => { nextHit = true; return Task.CompletedTask; },
                new RecordingLogger<MultiPlaneContextMiddleware>(),
                Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { PlaneClaimType = "plane", RejectInvalidPlaneOnAuthenticatedRequests = false }));
            var okCtx = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("other", "BOOTSTRAP"), new Claim("plane", ""), new Claim("plane", "   "), new Claim("tid", TidAGuid.ToString())], "Bearer")),
                Response = { Body = new MemoryStream() }
            };
            await pMw.InvokeAsync(okCtx, mpAcc);
            nextHit.Should().BeTrue();

            // Conflicting TENANT + BOOTSTRAP with RejectInvalidPlaneOnAuthenticatedRequests=false -> ContainsBootstrapPlaneClaim MUST block with 403!
            nextHit = false;
            var bootConflictCtx = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("plane", "TENANT"), new Claim("plane", "BOOTSTRAP"), new Claim("tid", TidAGuid.ToString())], "Bearer")),
                Response = { Body = new MemoryStream() }
            };
            await pMw.InvokeAsync(bootConflictCtx, mpAcc);
            nextHit.Should().BeFalse();
            bootConflictCtx.Response.StatusCode.Should().Be(403);
        }

        // Branch header gate: M2M plane ignores mismatched X-Branch-Id; empty BranchHeaderName ignores mismatched X-Branch-Id; non-GUID X-Branch-Id skips IBranchScopeValidator
        {
            var m2mOk = false;
            var strictPinMw = new MultiPlaneContextMiddleware(
                _ => { m2mOk = true; return Task.CompletedTask; },
                new RecordingLogger<MultiPlaneContextMiddleware>(),
                Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { RejectMismatchedPinnedBranchHeader = true }));
            var m2mBrCtx = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("plane", "M2M"), new Claim("tid", TidAGuid.ToString()), new Claim("service_principal_id", SpGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer")),
                Response = { Body = new MemoryStream() }
            };
            m2mBrCtx.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString();
            await strictPinMw.InvokeAsync(m2mBrCtx, mpAcc);
            m2mOk.Should().BeTrue("M2M plane must not process interactive Tenant X-Branch-Id header");

            var emptyHdrOk = false;
            var emptyHdrMw = new MultiPlaneContextMiddleware(
                _ => { emptyHdrOk = true; return Task.CompletedTask; },
                new RecordingLogger<MultiPlaneContextMiddleware>(),
                Microsoft.Extensions.Options.Options.Create(new MultiPlaneAspNetCoreOptions { BranchHeaderName = "   ", RejectMismatchedPinnedBranchHeader = true }));
            var emptyHdrCtx = new DefaultHttpContext
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString()), new Claim("bid", Bid1Guid.ToString())], "Bearer"))
            };
            emptyHdrCtx.Request.Headers["X-Branch-Id"] = Bid2Guid.ToString();
            await emptyHdrMw.InvokeAsync(emptyHdrCtx, mpAcc);
            emptyHdrOk.Should().BeTrue();

            var countValidator = new CountingBranchValidator();
            using var countSp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton<IBranchScopeValidator>(countValidator).BuildServiceProvider();
            var badGuidBrCtx = new DefaultHttpContext
            {
                RequestServices = countSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString())], "Bearer"))
            };
            badGuidBrCtx.Request.Headers["X-Branch-Id"] = "not-a-guid";
            await strictPinMw.InvokeAsync(badGuidBrCtx, mpAcc);
            countValidator.Calls.Should().Be(0);

            // Response.HasStarted == true in MultiPlaneContextMiddleware skips writing body/status
            var startedFeature = new StartedHttpResponseFeature();
            var startedFeatures = new FeatureCollection();
            startedFeatures.Set<IHttpResponseFeature>(startedFeature);
            startedFeatures.Set<IHttpRequestFeature>(new HttpRequestFeature());
            var startedMpCtx = new DefaultHttpContext(startedFeatures)
            {
                RequestServices = mpSp,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("plane", "BOOTSTRAP")], "Bearer"))
            };
            await strictPinMw.InvokeAsync(startedMpCtx, mpAcc);
            startedFeature.StatusCode.Should().Be(200);
        }

        // 3. TenantOptionsCache: Clear during GetOrAdd factory (cap 2), Clear resetting _lruList & _lruIndex, _lruIndex.Remove(oldest) on eviction, and _lruList.Remove(node) on TryRemove
        var cAcc = new HttpContextAccessor();
        var cap2 = new TenantOptionsCache<SampleOpts, TenantInfo>(cAcc, maxCapacity: 2);
        _ = cap2.GetOrAdd("ghost", () =>
        {
            cap2.Clear();
            cap2.TryAdd("p1", new SampleOpts { Tag = "p1" });
            cap2.TryAdd("p2", new SampleOpts { Tag = "p2" });
            return new SampleOpts { Tag = "ghost" };
        });
        cap2.TryAdd("p1", new SampleOpts { Tag = "p1-dup" }).Should().BeFalse("RecordAccess must return early on _clearVersion mismatch so ghost does not evict p1");
        cap2.Clear();
        cap2.TryAdd("a1", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("a2", new SampleOpts()).Should().BeTrue();
        cap2.Clear();
        // Re-adding a1 after Clear() must re-insert into _lruList/_lruIndex so subsequent a2 + a3 evicts a1, and must not keep stale a2 in _lruList!
        cap2.TryAdd("z1", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("a2", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("a2", new SampleOpts()).Should().BeFalse("stale pre-Clear LRU entry must not prematurely evict newly added a2");

        cap2.Clear();
        cap2.TryAdd("a1", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("a2", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("a3", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("a1", new SampleOpts()).Should().BeTrue("a1 re-added after Clear must be tracked in LRU and evicted by a2+a3");

        // Evicted key re-added later must be removed from _lruIndex upon eviction so it re-enters _lruList and gets evicted again
        cap2.Clear();
        cap2.TryAdd("r1", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("r2", new SampleOpts()).Should().BeTrue();
        _ = cap2.GetOrAdd("r1", () => new SampleOpts()); // r2 is now tail
        cap2.TryAdd("r3", new SampleOpts()).Should().BeTrue(); // evicts r2
        cap2.TryAdd("r2", new SampleOpts()).Should().BeTrue(); // re-adds r2
        cap2.TryAdd("r4", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("r5", new SampleOpts()).Should().BeTrue(); // must evict r2!
        cap2.TryAdd("r2", new SampleOpts()).Should().BeTrue("re-added key after eviction must be evicted again when capacity overflows");

        // TryRemove must remove node from _lruList so remaining item is not prematurely evicted on next single insert
        cap2.Clear();
        cap2.TryAdd("m1", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("m2", new SampleOpts()).Should().BeTrue();
        cap2.TryRemove("m1").Should().BeTrue();
        cap2.TryAdd("m3", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("m2", new SampleOpts()).Should().BeFalse("TryRemove(m1) must shrink _lruList so adding m3 does not evict m2");

        // 4. MultiTenantSignalRHubOptionsSetup filter list verification + SignalRTenantIsolation null requestedBranchId success
        using (var sigSp = new ServiceCollection().AddMultiTenantSignalR().BuildServiceProvider())
        {
            var resolvedHubOpts = sigSp.GetRequiredService<IOptions<HubOptions>>().Value;
            var filtersProp = typeof(HubOptions).GetProperty("HubFilters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var filterList = filtersProp?.GetValue(resolvedHubOpts) as System.Collections.ICollection;
            filterList.Should().NotBeNull();
            filterList!.Count.Should().BeGreaterThan(0);
        }

        (await SignalRTenantIsolation.ValidateHubCallerScopeAsync(
            MultiPlaneExecutionContext.ForHoldingCompany(TidA, CidGuid, userId: UidGuid),
            branchValidator: null,
            requestedBranchId: null)).IsSuccess.Should().BeTrue();

        // 5. MultiTenantSignalRHubFilter: pre-populated ScopedTenantContextAccessor, InvokeMethodAsync scope disposal, unauthenticated principal with claims,
        // 2nd invocation cached Items source, handshake Host + matching JWT claim keeps Host source, handshake+slug skips lookup, dedicatedLookup vs storeAsLookup, null lookup value, Abort() on inactive lookup & slug mismatch, D+N GUID claims
        var hf = new MultiTenantSignalRHubFilter();
        using var hub = new SimpleHub();
        var echoM = typeof(SimpleHub).GetMethod(nameof(SimpleHub.Echo))!;

        var prePopAcc = new ScopedTenantContextAccessor { TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidA, "acme"), TenantResolutionSource.Route) };
        using var prePopSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<IMultiPlaneContextAccessor>(mpAcc)
            .AddSingleton<ITenantContextAccessor>(prePopAcc)
            .BuildServiceProvider();

        var dnClaimsUser = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tid", TidAGuid.ToString("D")), new Claim("tid", TidAGuid.ToString("N")), new Claim("company_id", CidGuid.ToString())], "Bearer"));
        using (var c1 = new TrackingHubCallerContext("c-pre", dnClaimsUser))
        {
            IMultiPlaneContext? inside = null;
            await hf.InvokeMethodAsync(new HubInvocationContext(c1, prePopSp, hub, echoM, []), _ =>
            {
                inside = mpAcc.Current;
                return ValueTask.FromResult<object?>("ok");
            });
            inside!.CompanyId.Should().Be(CidGuid);
            mpAcc.Current.Plane.Should().Be(ExecutionPlane.Unspecified, "InvokeMethodAsync finally block must dispose multi-plane scope");
        }

        // Unauthenticated ClaimsPrincipal carrying conflicting tid & company_id claims on handshake-resolved connection -> unauthenticated claims ignored!
        using var hsHostSp = new ServiceCollection()
            .AddScoped<ITenantContextAccessor>(_ => new ScopedTenantContextAccessor { TenantContext = new TenantContext<TenantInfo>(new TenantInfo(TidA, "acme"), TenantResolutionSource.Host) })
            .BuildServiceProvider();
        var hsHttp = new DefaultHttpContext { RequestServices = hsHostSp };
        var unauthWithClaims = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "x"), new Claim("tid", "y"), new Claim("company_id", CidGuid.ToString())])); // IsAuthenticated == false!
        using (var unauthCaller = new TrackingHubCallerContext("c-unauth", unauthWithClaims, hsHttp))
        {
            var scAcc1 = new ScopedTenantContextAccessor();
            using var sp1 = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton<IMultiPlaneContextAccessor>(mpAcc).AddSingleton<ITenantContextAccessor>(scAcc1).BuildServiceProvider();
            IMultiPlaneContext? obsUnauth = null;
            await hf.InvokeMethodAsync(new HubInvocationContext(unauthCaller, sp1, hub, echoM, []), _ => { obsUnauth = mpAcc.Current; return ValueTask.FromResult<object?>("ok"); });
            obsUnauth!.CompanyId.Should().BeNull();
            scAcc1.TenantContext!.Source.Should().Be(TenantResolutionSource.Host);

            // Second invocation on same caller reads pinned _connectionTenantIdKey & _connectionTenantSourceKey from callerContext.Items!
            var scAcc2 = new ScopedTenantContextAccessor();
            using var sp2 = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton<ITenantContextAccessor>(scAcc2).BuildServiceProvider();
            await hf.InvokeMethodAsync(new HubInvocationContext(unauthCaller, sp2, hub, echoM, []), _ => ValueTask.FromResult<object?>("ok2"));
            scAcc2.TenantContext!.Source.Should().Be(TenantResolutionSource.Host);
        }

        // Handshake Host + matching authenticated JWT GUID claim -> connectionSource stays Host (not overwritten with JwtClaim!)
        using (var hsAndJwtCaller = new TrackingHubCallerContext("c-hs-jwt", dnClaimsUser, hsHttp))
        {
            var scAcc = new ScopedTenantContextAccessor();
            using var sp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton<ITenantContextAccessor>(scAcc).BuildServiceProvider();
            await hf.InvokeMethodAsync(new HubInvocationContext(hsAndJwtCaller, sp, hub, echoM, []), _ => ValueTask.FromResult<object?>("ok"));
            scAcc.TenantContext!.Source.Should().Be(TenantResolutionSource.Host);
        }

        // Handshake Host + slug claim -> resolvedId is already non-empty so lookupStore MUST NOT be queried; mismatching slug calls Abort()!
        var spyLookup = Substitute.For<ITenantLookupStore>();
        using var spySp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton(spyLookup).BuildServiceProvider();
        using (var hsSlugOk = new TrackingHubCallerContext("c-hs-slug", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme")], "Bearer")), hsHttp))
        {
            await hf.InvokeMethodAsync(new HubInvocationContext(hsSlugOk, spySp, hub, echoM, []), _ => ValueTask.FromResult<object?>("ok"));
            await spyLookup.DidNotReceive().GetTenantByIdentifierAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        using (var hsSlugBad = new TrackingHubCallerContext("c-hs-badslug", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "wrong-slug")], "Bearer")), hsHttp))
        {
            await Assert.ThrowsAsync<HubException>(async () =>
                await hf.InvokeMethodAsync(new HubInvocationContext(hsSlugBad, spySp, hub, echoM, []), _ => ValueTask.FromResult<object?>(null)));
            hsSlugBad.AbortCount.Should().Be(1);
        }

        // Dedicated ITenantLookupStore takes precedence over tenantStore-as-ITenantLookupStore; fallback to tenantStore-as-ITenantLookupStore; inactive lookup calls Abort(); null lookup value throws HubException
        var dedWinsLookup = Substitute.For<ITenantLookupStore>();
        dedWinsLookup.GetTenantByIdentifierAsync("shared-slug", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(new TenantInfo(TidA, "shared-slug", isActive: true))));
        var losingStoreAsLookup = new InMemoryTenantStore([new TenantInfo(TidB, "shared-slug", isActive: false)]);
        using var bothLookupSp = new ServiceCollection().AddSingleton<ITenantStore>(losingStoreAsLookup).AddSingleton(dedWinsLookup).BuildServiceProvider();
        using (var bothCaller = new TrackingHubCallerContext("c-both", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "shared-slug")], "Bearer"))))
        {
            (await hf.InvokeMethodAsync(new HubInvocationContext(bothCaller, bothLookupSp, hub, echoM, []), _ => ValueTask.FromResult<object?>("ded-won"))).Should().Be("ded-won");
        }

        // Fallback to tenantStore-as-ITenantLookupStore when dedicated ITenantLookupStore is NOT registered (and inactive tenant triggers Abort!)
        using var onlyStoreAsLookupSp = new ServiceCollection().AddSingleton<ITenantStore>(losingStoreAsLookup).BuildServiceProvider();
        using (var inactLookupCaller = new TrackingHubCallerContext("c-inact-lu", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "shared-slug")], "Bearer"))))
        {
            await Assert.ThrowsAsync<HubException>(async () =>
                await hf.InvokeMethodAsync(new HubInvocationContext(inactLookupCaller, onlyStoreAsLookupSp, hub, echoM, []), _ => ValueTask.FromResult<object?>(null)));
            inactLookupCaller.AbortCount.Should().Be(1);
        }

        var nullValLookup = Substitute.For<ITenantLookupStore>();
        nullValLookup.GetTenantByIdentifierAsync("null-slug", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(null!)));
        using var nullLuSp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton(nullValLookup).BuildServiceProvider();
        using (var nullLuCaller = new TrackingHubCallerContext("c-null-lu", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "null-slug")], "Bearer"))))
        {
            await Assert.ThrowsAsync<HubException>(async () =>
                await hf.InvokeMethodAsync(new HubInvocationContext(nullLuCaller, nullLuSp, hub, echoM, []), _ => ValueTask.FromResult<object?>(null)));
        }

        // 6. Strategies & TenantResolutionMiddleware final branches
        var sAcc = new HttpContextAccessor();
        using var emptyReqSp = new ServiceCollection().BuildServiceProvider();
        var idOnlyReqA = new YieldingIdOnlyStore(id => id == TidA ? Result<ITenantInfo>.Success(new TenantInfo(TidA, "a")) : Result<ITenantInfo>.Failure(TenantErrors.NotFound(id)));
        var idOnlyRootB = new YieldingIdOnlyStore(id => id == TidB ? Result<ITenantInfo>.Success(new TenantInfo(TidB, "b")) : Result<ITenantInfo>.Failure(TenantErrors.NotFound(id)));
        using var idReqSp = new ServiceCollection().AddSingleton<ITenantStore>(idOnlyReqA).BuildServiceProvider();
        using var idRootSp = new ServiceCollection().AddSingleton<ITenantStore>(idOnlyRootB).BuildServiceProvider();
        using var lookupRootSp = new ServiceCollection().AddSingleton<ITenantLookupStore>(activeStore).BuildServiceProvider();

        // BasePath & HostName fallback from empty non-null RequestServices to root _serviceProvider (both ITenantLookupStore and ITenantStore-only)
        var bpFallbackCtx = new DefaultHttpContext { RequestServices = emptyReqSp };
        bpFallbackCtx.Request.Path = new PathString("/acme///");
        sAcc.HttpContext = bpFallbackCtx;
        (await new BasePathTenantResolutionStrategy(sAcc, lookupRootSp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        bpFallbackCtx.RequestServices = idReqSp;
        bpFallbackCtx.Request.Path = new PathString($"/{TidAGuid:D}");
        (await new BasePathTenantResolutionStrategy(sAcc, idRootSp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        bpFallbackCtx.RequestServices = emptyReqSp;
        bpFallbackCtx.Request.Path = new PathString($"/{TidBGuid:D}");
        (await new BasePathTenantResolutionStrategy(sAcc, idRootSp, 0).ResolveTenantIdAsync()).Value.Should().Be(TidB);

        // BasePath segment 0 followed by "/.." MUST still fail closed!
        bpFallbackCtx.RequestServices = lookupRootSp;
        bpFallbackCtx.Request.Path = new PathString("/acme/..");
        (await new BasePathTenantResolutionStrategy(sAcc, lookupRootSp, 0).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
        bpFallbackCtx.Request.Path = new PathString("/acme");
        (await new BasePathTenantResolutionStrategy(sAcc, lookupRootSp, 1).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        var hnFallbackCtx = new DefaultHttpContext { RequestServices = emptyReqSp };
        hnFallbackCtx.Request.Host = new HostString("acme.saas.io");
        sAcc.HttpContext = hnFallbackCtx;
        (await new HostNameTenantResolutionStrategy(sAcc, lookupRootSp).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        hnFallbackCtx.RequestServices = idReqSp;
        hnFallbackCtx.Request.Host = new HostString($"{TidAGuid:D}.saas.io");
        (await new HostNameTenantResolutionStrategy(sAcc, idRootSp).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        hnFallbackCtx.RequestServices = emptyReqSp;
        hnFallbackCtx.Request.Host = new HostString($"{TidBGuid:D}.saas.io");
        (await new HostNameTenantResolutionStrategy(sAcc, idRootSp).ResolveTenantIdAsync()).Value.Should().Be(TidB);

        // HostName: NotFound error does NOT fall back to tenantStore; uppercase ExtractionPattern requires IgnoreCase; pattern without (?<tenant>) group falls through to BaseDomain
        var notFoundLookup = Substitute.For<ITenantLookupStore>();
        notFoundLookup.GetTenantByIdentifierAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(TenantErrors.NotFound(TidA))));
        using var nfSp = new ServiceCollection().AddSingleton(notFoundLookup).AddSingleton<ITenantStore>(activeStore).BuildServiceProvider();
        hnFallbackCtx.RequestServices = nfSp;
        hnFallbackCtx.Request.Host = new HostString($"{TidAGuid:D}.saas.io");
        (await new HostNameTenantResolutionStrategy(sAcc, nfSp).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        hnFallbackCtx.RequestServices = lookupRootSp;
        hnFallbackCtx.Request.Host = new HostString("acme.saas.io");
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            lookupRootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { ExtractionPattern = "^(?<tenant>[A-Z]+)\\.SAAS\\.IO$" }))
            .ResolveTenantIdAsync()).Value.Should().Be(TidA);

        (await new HostNameTenantResolutionStrategy(
            sAcc,
            lookupRootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { ExtractionPattern = "^acme\\.saas\\.io$", BaseDomain = "saas.io" }))
            .ResolveTenantIdAsync()).Value.Should().Be(TidA);

        // ClaimTenantResolutionStrategy: explicit claimType vs options.TenantClaimType vs default, and conflicting GUID claims exact message
        var claimHttpCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("explicit_c", TidAGuid.ToString())], "Bearer"))
        };
        sAcc.HttpContext = claimHttpCtx;
        (await new ClaimTenantResolutionStrategy(
            sAcc,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions { TenantClaimType = "opt_c" }),
            "explicit_c").ResolveTenantIdAsync()).Value.Should().Be(TidA);

        claimHttpCtx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", TidAGuid.ToString())], "Bearer"));
        (await new ClaimTenantResolutionStrategy(
            sAcc,
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions { TenantClaimType = "" }),
            null).ResolveTenantIdAsync()).Value.Should().Be(TidA);

        claimHttpCtx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("tid", TidBGuid.ToString())], "Bearer"));
        (await new ClaimTenantResolutionStrategy(sAcc).ResolveTenantIdAsync()).Error.Description.Should().Contain("Multiple conflicting tenant claims detected.");

        // InternalGatewayHeader: wrong secret exact message (line 85)
        var gwWrongCtx = new DefaultHttpContext();
        gwWrongCtx.Request.Headers["X-Gateway-Secret"] = "wrong-secret-value";
        gwWrongCtx.Request.Headers["X-Tenant-ID"] = TidAGuid.ToString();
        sAcc.HttpContext = gwWrongCtx;
        (await new InternalGatewayHeaderTenantResolutionStrategy(sAcc, "expected-secret-value").ResolveTenantIdAsync())
            .Error.Description.Should().Contain("Gateway secret header 'X-Gateway-Secret' is missing or invalid.");

        // TenantResolutionMiddleware: Meter instrument description, Route+Host keeps Route source, AllowSuperAdminCrossTenantOverride=false with SuperAdminRole set rejects role user, D+N GUID claims pass, AllowAnonymousTenant on 503/404/Inactive calls _next once, and HasStarted skips ProblemDetails
        string? spoofingDesc = null;
        using (var ml = new MeterListener())
        {
            ml.InstrumentPublished = (inst, _) =>
            {
                if (inst.Name == "multitenancy.security.spoofing_attempts")
                {
                    spoofingDesc = inst.Description;
                }
            };
            ml.Start();
        }

        spoofingDesc.Should().Be("Number of tenant spoofing attempts detected.");

        var r3NextCalls = 0;
        var r3Mw = new TenantResolutionMiddleware(
            _ => { r3NextCalls++; return Task.CompletedTask; },
            new RecordingLogger<TenantResolutionMiddleware>(),
            Microsoft.Extensions.Options.Options.Create(new TenantResolutionMiddlewareOptions
            {
                RequireTenant = true,
                FailOnStoreMiss = true,
                RejectInactiveTenants = true,
                AllowSuperAdminCrossTenantOverride = false,
                SuperAdminRole = "PlatformRoot"
            }));

        // Route followed by Host -> keeps Route
        var routeHostAcc = new ScopedTenantContextAccessor();
        var nullPrincipalCtx = new DefaultHttpContext();
        nullPrincipalCtx.User = null!;
        await r3Mw.InvokeAsync(
            nullPrincipalCtx,
            [new YieldingStrategy(TidA, TenantResolutionSource.Route, "R"), new YieldingStrategy(TidA, TenantResolutionSource.Host, "H")],
            activeStore,
            routeHostAcc);
        routeHostAcc.TenantContext!.Source.Should().Be(TenantResolutionSource.Route);
        r3NextCalls.Should().Be(1);

        // AllowSuperAdminCrossTenantOverride = false with SuperAdminRole = "PlatformRoot" MUST still reject spoofing with 403!
        var disabledSuperCtx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidBGuid.ToString()), new Claim(ClaimTypes.Role, "PlatformRoot")], "Bearer")),
            Response = { Body = new MemoryStream() }
        };
        await r3Mw.InvokeAsync(disabledSuperCtx, [new StaticTenantResolutionStrategy(TidA)], activeStore, new ScopedTenantContextAccessor());
        disabledSuperCtx.Response.StatusCode.Should().Be(403);
        r3NextCalls.Should().Be(1);

        // D + N GUID claims pass validation cleanly (200 OK)
        var dnHttpCtx = new DefaultHttpContext { User = dnClaimsUser };
        await r3Mw.InvokeAsync(dnHttpCtx, [new StaticTenantResolutionStrategy(TidA)], activeStore, new ScopedTenantContextAccessor());
        r3NextCalls.Should().Be(2);

        // [AllowAnonymousTenant] on 503 store failure, 404 store miss, and Inactive tenant calls _next ONCE and returns 200!
        var anonEp = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new AllowAnonymousTenantAttribute()), "anon");
        var err503Store = Substitute.For<ITenantStore>();
        err503Store.GetTenantAsync(TidA, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Failure(Error.Failure("Down", "Down"))));

        var anon503 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        anon503.SetEndpoint(anonEp);
        await r3Mw.InvokeAsync(anon503, [new StaticTenantResolutionStrategy(TidA)], err503Store, new ScopedTenantContextAccessor());
        anon503.Response.StatusCode.Should().Be(200);
        r3NextCalls.Should().Be(3);

        var anon404 = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        anon404.SetEndpoint(anonEp);
        await r3Mw.InvokeAsync(anon404, [new StaticTenantResolutionStrategy(TenantId.NewId())], activeStore, new ScopedTenantContextAccessor());
        anon404.Response.StatusCode.Should().Be(200);
        r3NextCalls.Should().Be(4);

        var anonInact = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        anonInact.SetEndpoint(anonEp);
        await r3Mw.InvokeAsync(anonInact, [new StaticTenantResolutionStrategy(TidB)], activeStore, new ScopedTenantContextAccessor());
        anonInact.Response.StatusCode.Should().Be(200);
        r3NextCalls.Should().Be(5);

        // Response.HasStarted == true in TenantResolutionMiddleware skips writing 401 ProblemDetails
        var trStartedFeat = new StartedHttpResponseFeature();
        var trFeatures = new FeatureCollection();
        trFeatures.Set<IHttpResponseFeature>(trStartedFeat);
        trFeatures.Set<IHttpRequestFeature>(new HttpRequestFeature());
        var trStartedCtx = new DefaultHttpContext(trFeatures);
        await r3Mw.InvokeAsync(trStartedCtx, [], activeStore, new ScopedTenantContextAccessor());
        trStartedFeat.StatusCode.Should().Be(200);

        // 7. Round-4 final sniper assertions (~28 additional pure test kills!)
        // (a) MultiTenancyOptionsExtensions break with validateScopes: true so earlier Singleton is not resolved from root when shadowed by Scoped
        var scopedShadowServices = new ServiceCollection();
        scopedShadowServices.AddSingleton<ITenantContextAccessor>(new MutableTenantAccessor());
        scopedShadowServices.AddScoped<ITenantContextAccessor, ScopedTenantContextAccessor>();
        scopedShadowServices.AddPerTenantOptions<SampleOpts, TenantInfo>((o, t) => o.Tag = t.Name);
        await using (var strictSp = scopedShadowServices.BuildServiceProvider(validateScopes: true))
        {
            var cfg = strictSp.GetRequiredService<IConfigureOptions<SampleOpts>>() as ConfigureNamedOptions<SampleOpts>;
            var so = new SampleOpts();
            cfg!.Configure(Microsoft.Extensions.Options.Options.DefaultName, so);
            so.Tag.Should().Be("default");
        }

        // (b) TenantOptionsCache TryRemove on HEAD item ("m2") so TAIL item ("m1") is NOT evicted on next single insert
        cap2.Clear();
        cap2.TryAdd("m1", new SampleOpts()).Should().BeTrue(); // tail
        cap2.TryAdd("m2", new SampleOpts()).Should().BeTrue(); // head
        cap2.TryRemove("m2").Should().BeTrue();
        cap2.TryAdd("m3", new SampleOpts()).Should().BeTrue();
        cap2.TryAdd("m1", new SampleOpts()).Should().BeFalse("TryRemove(m2) must shrink _lruList so adding m3 does not evict tail m1");

        // (c) NullUserHttpContext (User literally null!) on MultiPlaneContextMiddleware and TenantResolutionMiddleware
        var literalNullUserMp = new NullUserHttpContext(mpSp);
        await unauthMw.InvokeAsync(literalNullUserMp, mpAcc);
        unauthNextCalls.Should().Be(2);

        var literalNullUserTr = new NullUserHttpContext(mpSp);
        await r3Mw.InvokeAsync(literalNullUserTr, [new StaticTenantResolutionStrategy(TidA)], activeStore, new ScopedTenantContextAccessor());
        r3NextCalls.Should().Be(6);

        // (e) MultiTenantSignalRHubFilter: SpyMultiPlaneContextAccessor Dispose in OnDisconnectedAsync, prePopAcc & missing accessor in OnDisconnectedAsync,
        // User==null + handshake IsAuthenticated==false, unauthWithClaims IsAuthenticated==false, JwtClaim source when no handshake, slug via activeStore-only, slug without ITenantStore Abort(), and "cid" claim
        var spyMpAcc = new SpyMultiPlaneContextAccessor();
        using var discPrePopSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<IMultiPlaneContextAccessor>(spyMpAcc)
            .AddSingleton<ITenantContextAccessor>(prePopAcc)
            .BuildServiceProvider();
        using var discNoAccSp = new ServiceCollection()
            .AddSingleton<ITenantStore>(activeStore)
            .AddSingleton<IMultiPlaneContextAccessor>(spyMpAcc)
            .BuildServiceProvider();

        using (var discCaller = new TrackingHubCallerContext("c-disc-r4", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", TidAGuid.ToString()), new Claim("cid", CidGuid.ToString())], "Bearer"))))
        {
            var freshJwtAcc = new ScopedTenantContextAccessor();
            using var jwtSp = new ServiceCollection().AddSingleton<ITenantStore>(activeStore).AddSingleton<IMultiPlaneContextAccessor>(mpAcc).AddSingleton<ITenantContextAccessor>(freshJwtAcc).BuildServiceProvider();
            IMultiPlaneContext? cidObs = null;
            await hf.InvokeMethodAsync(new HubInvocationContext(discCaller, jwtSp, hub, echoM, []), _ => { cidObs = mpAcc.Current; return ValueTask.FromResult<object?>("ok"); });
            freshJwtAcc.TenantContext!.Source.Should().Be(TenantResolutionSource.JwtClaim);
            cidObs!.CompanyId.Should().Be(CidGuid);

            await hf.OnDisconnectedAsync(new HubLifetimeContext(discCaller, discPrePopSp, hub), null, (_, _) => Task.CompletedTask);
            spyMpAcc.DisposedCount.Should().Be(1, "OnDisconnectedAsync must call scope.Dispose() in finally");

            await hf.OnDisconnectedAsync(new HubLifetimeContext(discCaller, discNoAccSp, hub), null, (_, _) => Task.CompletedTask);
            spyMpAcc.DisposedCount.Should().Be(2);
        }

        // User == null with handshake TidA -> IsAuthenticated == false (kills line 32, 39) & unauthWithClaims IsAuthenticated == false (kills line 40)
        using (var nullUserHsCaller = new TrackingHubCallerContext("c-null-hs", user: null, hsHttp))
        {
            IMultiPlaneContext? obsNullHs = null;
            await hf.InvokeMethodAsync(new HubInvocationContext(nullUserHsCaller, prePopSp, hub, echoM, []), _ => { obsNullHs = mpAcc.Current; return ValueTask.FromResult<object?>("ok"); });
            obsNullHs!.IsAuthenticated.Should().BeFalse();
        }

        using (var unauthVerifyCaller = new TrackingHubCallerContext("c-unauth-v", unauthWithClaims, hsHttp))
        {
            IMultiPlaneContext? obsUnauthV = null;
            await hf.InvokeMethodAsync(new HubInvocationContext(unauthVerifyCaller, prePopSp, hub, echoM, []), _ => { obsUnauthV = mpAcc.Current; return ValueTask.FromResult<object?>("ok"); });
            obsUnauthV!.IsAuthenticated.Should().BeFalse();
        }

        // Active slug resolved via tenantStore-as-ITenantLookupStore when no dedicated ITenantLookupStore is registered
        using (var slugActiveStoreCaller = new TrackingHubCallerContext("c-slug-as", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme")], "Bearer"))))
        {
            (await hf.InvokeMethodAsync(new HubInvocationContext(slugActiveStoreCaller, mpSp, hub, echoM, []), _ => ValueTask.FromResult<object?>("store-as-lookup-ok")))
                .Should().Be("store-as-lookup-ok");
        }

        // Handshake TidA + slug claim when NO ITenantStore is registered -> calls Abort() and throws HubException!
        using (var noStoreSlugCaller = new TrackingHubCallerContext("c-nostore-slug", new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "acme")], "Bearer")), hsHttp))
        {
            await Assert.ThrowsAsync<HubException>(async () =>
                await hf.InvokeMethodAsync(new HubInvocationContext(noStoreSlugCaller, emptyReqSp, hub, echoM, []), _ => ValueTask.FromResult<object?>(null)));
            noStoreSlugCaller.AbortCount.Should().Be(1);
        }

        // (f) BasePath "/acme/." single-dot rejection, Header/InternalGateway empty header Error.Code == "Tenant.ResolutionFailed", and HostName 1-dot regex & BaseDomain boundary kills
        var permissiveLookup = Substitute.For<ITenantLookupStore>();
        permissiveLookup.GetTenantByIdentifierAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<ITenantInfo>.Success(new TenantInfo(TidA, "acme"))));
        using var permSp = new ServiceCollection().AddSingleton(permissiveLookup).BuildServiceProvider();

        bpFallbackCtx.RequestServices = permSp;
        bpFallbackCtx.Request.Path = new PathString("/acme/.");
        sAcc.HttpContext = bpFallbackCtx;
        (await new BasePathTenantResolutionStrategy(sAcc, permSp, 0).ResolveTenantIdAsync()).IsFailure.Should().BeTrue();

        // Empty StringValues (Count == 0) on Header & InternalGatewayHeader must return Tenant.ResolutionFailed (NOT Tenant.InvalidId or IndexOutOfRangeException)
        var emptyHdrValCtx = new DefaultHttpContext();
        emptyHdrValCtx.Request.Headers["X-Tenant-ID"] = StringValues.Empty;
        sAcc.HttpContext = emptyHdrValCtx;
        (await new HeaderTenantResolutionStrategy(sAcc).ResolveTenantIdAsync()).Error.Code.Should().Be("Tenant.ResolutionFailed");

        emptyHdrValCtx.Request.Headers["X-Gateway-Secret"] = new StringValues("");
        (await new InternalGatewayHeaderTenantResolutionStrategy(sAcc, "expected-secret-value").ResolveTenantIdAsync())
            .Error.Description.Should().Contain("Gateway secret header 'X-Gateway-Secret' is missing or invalid.");

        emptyHdrValCtx.Request.Headers["X-Gateway-Secret"] = "expected-secret-value";
        emptyHdrValCtx.Request.Headers.Remove("X-Tenant-ID");
        (await new InternalGatewayHeaderTenantResolutionStrategy(sAcc, "expected-secret-value").ResolveTenantIdAsync()).Error.Code.Should().Be("Tenant.ResolutionFailed");
        emptyHdrValCtx.Request.Headers["X-Tenant-ID"] = StringValues.Empty;
        (await new InternalGatewayHeaderTenantResolutionStrategy(sAcc, "expected-secret-value").ResolveTenantIdAsync()).Error.Code.Should().Be("Tenant.ResolutionFailed");

        // HostName 1-dot host (no generic fallback!) for IgnoreCase regex, empty capture group falling through to BaseDomain, BaseDomain targetIndex == 0, and SubdomainIndexFromRight == -1
        hnFallbackCtx.RequestServices = lookupRootSp;
        hnFallbackCtx.Request.Host = new HostString("tenant-acme.com");
        sAcc.HttpContext = hnFallbackCtx;
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            lookupRootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { ExtractionPattern = "^TENANT-(?<tenant>[A-Z]+)\\.COM$" }))
            .ResolveTenantIdAsync()).Value.Should().Be(TidA);

        hnFallbackCtx.Request.Host = new HostString("prefix.acme.saas.io");
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            lookupRootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { ExtractionPattern = "^prefix(?<tenant>)\\.acme\\.saas\\.io$", BaseDomain = "saas.io", SubdomainIndexFromRight = 0 }))
            .ResolveTenantIdAsync()).Value.Should().Be(TidA);

        hnFallbackCtx.Request.Host = new HostString("acme.corp");
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            lookupRootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "corp", SubdomainIndexFromRight = 0 }))
            .ResolveTenantIdAsync()).Value.Should().Be(TidA);

        hnFallbackCtx.Request.Host = new HostString("wrong.corp");
        (await new HostNameTenantResolutionStrategy(
            sAcc,
            lookupRootSp,
            Microsoft.Extensions.Options.Options.Create(new HostNameTenantResolutionStrategyOptions { BaseDomain = "corp", SubdomainIndexFromRight = -1 }))
            .ResolveTenantIdAsync()).IsFailure.Should().BeTrue();
    }

    private sealed class SpyMultiPlaneContextAccessor : IMultiPlaneContextAccessor
    {
        public int DisposedCount { get; private set; }
        public IMultiPlaneContext Current { get; private set; } = MultiPlaneExecutionContext.Unauthenticated();

        public IDisposable BeginScope(IMultiPlaneContext context)
        {
            var prev = Current;
            Current = context;
            return new TrackingScope(() =>
            {
                Current = prev;
                DisposedCount++;
            });
        }

        private sealed class TrackingScope(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    private sealed class NullUserHttpContext(IServiceProvider services) : HttpContext
    {
        private readonly DefaultHttpContext _inner = new() { RequestServices = services, Response = { Body = new MemoryStream() } };
        public override IFeatureCollection Features => _inner.Features;
        public override HttpRequest Request => _inner.Request;
        public override HttpResponse Response => _inner.Response;
        public override ConnectionInfo Connection => _inner.Connection;
        public override WebSocketManager WebSockets => _inner.WebSockets;
        public override ClaimsPrincipal User { get; set; } = null!;
        public override IDictionary<object, object?> Items { get => _inner.Items; set => _inner.Items = value; }
        public override IServiceProvider RequestServices { get => _inner.RequestServices; set => _inner.RequestServices = value; }
        public override CancellationToken RequestAborted { get => _inner.RequestAborted; set => _inner.RequestAborted = value; }
        public override string TraceIdentifier { get => _inner.TraceIdentifier; set => _inner.TraceIdentifier = value; }
        public override ISession Session { get => _inner.Session; set => _inner.Session = value; }
        public override void Abort() => _inner.Abort();
    }

    private sealed class CountingBranchValidator : IBranchScopeValidator
    {
        public int Calls { get; private set; }
        public ValueTask<bool> IsBranchAuthorizedAsync(TenantId tenantId, Guid? companyId, Guid branchId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(true);
        }
    }

    private sealed class StartedHttpResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = 200;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = new MemoryStream();
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private sealed class DenyBranchValidator : IBranchScopeValidator
    {
        public ValueTask<bool> IsBranchAuthorizedAsync(TenantId tenantId, Guid? companyId, Guid branchId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);
    }

    private sealed class MutableTenantAccessor : ITenantContextAccessor
    {
        public ITenantContext? TenantContext { get; set; }
    }

    private sealed class StubTenantPlaneEmptyTid : IMultiPlaneContext
    {
        public ExecutionPlane Plane => ExecutionPlane.Tenant;
        public TenantId TenantId => TenantId.Empty;
        public Guid? CompanyId => CidGuid;
        public Guid? BranchId => null;
        public Guid? UserId => UidGuid;
        public Guid? ServicePrincipalId => null;
        public string? CorrelationId => "c";
        public bool IsAuthenticated => true;
        public bool IsBackgroundExecution => false;
    }

    private sealed class StubAuthUnspecifiedPlane : IMultiPlaneContext
    {
        public ExecutionPlane Plane => ExecutionPlane.Unspecified;
        public TenantId TenantId => TenantId.Empty;
        public Guid? CompanyId => null;
        public Guid? BranchId => null;
        public Guid? UserId => UidGuid;
        public Guid? ServicePrincipalId => null;
        public string? CorrelationId => "c";
        public bool IsAuthenticated => true;
        public bool IsBackgroundExecution => false;
    }
}
