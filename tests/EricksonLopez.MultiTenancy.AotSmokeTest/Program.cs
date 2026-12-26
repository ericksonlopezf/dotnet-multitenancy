// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AotSmokeTest;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Caching;
using EricksonLopez.MultiTenancy.Configuration;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.MariaDb;
using EricksonLopez.MultiTenancy.MySql;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.Stores;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

Console.WriteLine("============================================================");
Console.WriteLine(" EricksonLopez.MultiTenancy 13-Package NativeAOT Test Suite ");
Console.WriteLine("============================================================");

int passedTests = 0;

void Assert([DoesNotReturnIf(false)] bool condition, string testName)
{
    if (!condition)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"[FAIL] {testName}");
        Console.ResetColor();
        Environment.Exit(1);
    }

    passedTests++;
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine($"[PASS] {testName}");
    Console.ResetColor();
}

// 1. Abstractions & TenantIdJsonConverter (UTF-8 + Dictionary Keys)
Console.WriteLine("\n--- 1. Abstractions & TenantIdJsonConverter ---");
var guid = Guid.NewGuid();
var tenantId1 = TenantId.Create(guid);
var tenantId2 = TenantId.Create(guid);
var tenantId3 = TenantId.Create(Guid.NewGuid());

Assert(tenantId1 == tenantId2, "TenantId equality for same GUID");
Assert(tenantId1 != tenantId3, "TenantId inequality for different GUID");
Assert(!tenantId1.IsEmpty, "TenantId.IsEmpty is false for valid GUID");
Assert(TenantId.Empty.IsEmpty, "TenantId.Empty.IsEmpty is true");

var jsonId = JsonSerializer.Serialize(tenantId1, AotSmokeJsonContext.Default.TenantId);
var roundtripId = JsonSerializer.Deserialize(jsonId, AotSmokeJsonContext.Default.TenantId);
Assert(roundtripId == tenantId1, "TenantIdJsonConverter round-trips scalar TenantId under AOT");

var dict = new Dictionary<TenantId, string> { [tenantId1] = "acme-tier" };
var jsonDict = JsonSerializer.Serialize(dict, AotSmokeJsonContext.Default.DictionaryTenantIdString);
var roundtripDict = JsonSerializer.Deserialize(jsonDict, AotSmokeJsonContext.Default.DictionaryTenantIdString);
Assert(roundtripDict is not null && roundtripDict[tenantId1] == "acme-tier", "TenantIdJsonConverter round-trips Dictionary<TenantId, string> property names under AOT");

// 2. Testing, Core Accessors, Scopes & Multi-Plane
Console.WriteLine("\n--- 2. Core Accessors, Scopes, Multi-Plane & Stores ---");
var builder = new TenantContextBuilder()
    .WithId(guid)
    .WithName("acme")
    .WithProperty("Plan", "Enterprise");

var context = builder.BuildContext();
Assert(context.IsResolved && context.RequiredTenant.Id == tenantId1, "TenantContextBuilder builds resolved context");

var adminCtx = new PlatformAdminContext(isPlatformAdmin: true, auditReason: "AOT-Validation");
Assert(adminCtx.IsPlatformAdmin && !PlatformAdminContext.None.IsPlatformAdmin, "PlatformAdminContext invariants hold");

var accessor = new ScopedTenantContextAccessor { TenantContext = context };
Assert(accessor.TenantContext?.RequiredTenant.Id == tenantId1, "ScopedTenantContextAccessor atomic assignment");

var companyGuid = Guid.NewGuid();
var holdingCtx = MultiPlaneExecutionContext.ForHoldingCompany(tenantId1, companyGuid);
Assert(MultiPlaneContextValidator.Validate(holdingCtx, new MultiPlaneValidationOptions { RequireCompanyInTenantPlane = true }).IsSuccess, "MultiPlaneContextValidator validates Holding 1:N context");

// 3. Full DI Container, CachedTenantStore, Configuration & Caching
Console.WriteLine("\n--- 3. DI Graph (ValidateScopes), CachedStore, Configuration & DistributedCache ---");
var services = new ServiceCollection();
services.AddMemoryCache();
services.AddDistributedMemoryCache();
services.AddMultiTenancy<TenantInfo>();
services.AddMultiPlaneExecutionContext();
services.AddAspNetCoreMultiTenancy();
services.AddMultiPlaneAspNetCore();
services.AddPerTenantAuthentication<TenantInfo>(o => o.IsolateCookieNamesPerTenant = true);
services.AddInMemoryTenantStore(new[] { new TenantInfo(tenantId1, "acme", isActive: true) });
services.AddCachedTenantStore<TenantInfo>();
services.AddTenantDistributedCache();
services.AddMultiTenancyOpenTelemetry();

await using (var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }))
{
    var scopeFactory = sp.GetRequiredService<ITenantScopeFactory>();
    var tenantInfo = new TenantInfo(tenantId1, "acme", isActive: true);
    await using (var scope = scopeFactory.CreateScope(tenantInfo))
    {
        var distributedCache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
        await distributedCache.SetAsync("k1", Encoding.UTF8.GetBytes("v1"), new DistributedCacheEntryOptions());
        var cachedBytes = await distributedCache.GetAsync("k1");
        Assert(cachedBytes is not null && Encoding.UTF8.GetString(cachedBytes) == "v1", "TenantDistributedCacheDecorator partitions keys under AOT");

        var store = scope.ServiceProvider.GetRequiredService<ITenantLookupStore>();
        var lookupResult = await store.GetTenantByIdentifierAsync("acme");
        Assert(lookupResult.IsSuccess && lookupResult.Value.Id == tenantId1, "CachedTenantStore + InMemoryTenantStore resolve by slug under AOT");

        using var activity = TenantActivitySource.Source.StartActivity("aot-span");
        sp.GetRequiredService<ITenantTraceEnricher>().Enrich(scope.TenantContext);
        TenantMetrics.RecordResolutionSuccess("Claim", TenantResolutionSource.JwtClaim, 0.25);
        Assert(true, "OpenTelemetry TenantTraceEnricher & TenantMetrics execute cleanly under AOT");
    }
}

// ConfigurationTenantStore under AOT
var cfgServices = new ServiceCollection();
cfgServices.AddMultiTenancy<TenantInfo>();
cfgServices.AddConfigurationTenantStore<TenantInfo>(opts =>
{
    opts.Tenants.Add(new TenantInfo(tenantId1, "cfg-acme", isActive: true));
});
using (var cfgSp = cfgServices.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }))
{
    var cfgStore = cfgSp.GetRequiredService<ITenantStore>();
    var cfgRes = await cfgStore.GetTenantAsync(tenantId1);
    Assert(cfgRes.IsSuccess && cfgRes.Value.Name == "cfg-acme", "ConfigurationTenantStore resolves under AOT");
}

// HttpRemoteTenantStore under AOT (exercising InternalTenantInfoJsonContext without user JsonTypeInfo)
var remotePayload = $"{{\"id\":\"{tenantId1}\",\"name\":\"remote-acme\",\"isActive\":true,\"properties\":{{\"tier\":\"gold\"}}}}";
using var httpClient = new HttpClient(new AotStubHttpHandler(remotePayload))
{
    BaseAddress = new Uri("https://catalog.internal.test")
};
var remoteStore = new HttpRemoteTenantStore<TenantInfo>(
    httpClient,
    Options.Create(new HttpRemoteTenantStoreOptions { BaseAddress = new Uri("https://catalog.internal.test") }));
var remoteRes = await remoteStore.GetTenantAsync(tenantId1);
Assert(remoteRes.IsSuccess && remoteRes.Value.Id == tenantId1 && remoteRes.Value.Properties["tier"] == "gold",
    "HttpRemoteTenantStore deserializes TenantInfo via InternalTenantInfoJsonContext with zero reflection under AOT");

// 4. AspNetCore Middleware, Strategies & Authentication
Console.WriteLine("\n--- 4. AspNetCore Middleware, Gateway Strategy & Cookie Auth ---");
var httpCtx = new DefaultHttpContext();
const string gatewaySecret = "aot-gateway-shared-secret-32bytes!";
httpCtx.Request.Headers["X-Gateway-Secret"] = gatewaySecret;
httpCtx.Request.Headers["X-Tenant-ID"] = tenantId1.ToString();
httpCtx.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tenant_id", tenantId1.ToString()) }, "Bearer"));

var httpAccessor = new HttpContextAccessor { HttpContext = httpCtx };
var strategies = new ITenantResolutionStrategy[]
{
    new ClaimTenantResolutionStrategy(httpAccessor),
    new InternalGatewayHeaderTenantResolutionStrategy(httpAccessor, gatewaySecret)
};
var middlewareAccessor = new ScopedTenantContextAccessor();
var inMemStore = new InMemoryTenantStore(new[] { new TenantInfo(tenantId1, "acme", isActive: true) });
var middleware = new TenantResolutionMiddleware(
    static _ => Task.CompletedTask,
    NullLogger<TenantResolutionMiddleware>.Instance,
    Options.Create(new TenantResolutionMiddlewareOptions { WriteProblemDetailsOnConflict = true }));
await middleware.InvokeAsync(httpCtx, strategies, inMemStore, middlewareAccessor);
Assert(middlewareAccessor.TenantContext?.IsResolved == true, "TenantResolutionMiddleware + Claim + Gateway strategies converge under AOT");

var signalrGroup = SignalRTenantIsolation.TenantUserGroup(tenantId1, Guid.NewGuid());
Assert(signalrGroup.StartsWith($"tenant:{tenantId1}:user:", StringComparison.Ordinal), "SignalRTenantIsolation formats tenant-scoped group under AOT");

var cookieEvents = new TenantCookieAuthenticationEvents<TenantInfo>();
Assert(cookieEvents is not null, "TenantCookieAuthenticationEvents instantiates cleanly under AOT");

// 5. Dapper, PostgreSql, MySql, MariaDb & Real Sqlite Execution
Console.WriteLine("\n--- 5. Dapper, PostgreSql, MySql, MariaDb & Real Sqlite ---");
var dapperParams = context.CreateTenantParameters();
var mpDapperParams = holdingCtx.CreateMultiPlaneParameters(requireCompany: true);
Assert(dapperParams.Get<Guid>("TenantId") == guid && mpDapperParams.Get<Guid>("CompanyId") == companyGuid,
    "EricksonLopez.MultiTenancy.Dapper parameter builders execute cleanly under AOT");

// PostgreSql RLS + Unified Multi-Plane + PostgreSqlTenantStore (source-gen JSON) over FakeDbConnection
var pgConn = new FakeDbConnection();
pgConn.Open();
await using (var pgTx = await PostgreSqlRlsExtensions.BeginTenantTransactionAsync(pgConn, context))
{
    await pgConn.ApplyUnifiedMultiPlaneAndOrgWriteRlsAsync(pgTx, holdingCtx);
    await pgTx.CommitAsync();
}
Assert(pgConn.Commands.Count >= 2, "PostgreSqlRlsExtensions & UnifiedMultiPlaneRlsExtensions execute pure ADO.NET commands under AOT");

var storeDbConn = new FakeDbConnection
{
    DataReaderFactory = _ => new FakeDbDataReader(
        ["id", "name", "connection_string", "is_active", "properties"],
        [[guid, "pg-acme", DBNull.Value, true, "{\"region\":\"us-east\"}"]])
};
storeDbConn.Open();
var pgStore = new PostgreSqlTenantStore<TenantInfo>(
    () => storeDbConn,
    new PostgreSqlTenantStoreOptions());
var pgStoreRes = await pgStore.GetTenantAsync(tenantId1);
Assert(pgStoreRes.IsSuccess && pgStoreRes.Value.Properties["region"] == "us-east",
    "PostgreSqlTenantStore + PostgreSqlTenantStoreJsonContext deserialize JSONB properties under AOT");

// MySql & MariaDb session wrappers over FakeDbConnection
var mySqlConn = new FakeDbConnection();
mySqlConn.Open();
await using (var myTx = await MySqlTenantExtensions.BeginTenantTransactionAsync(mySqlConn, context))
{
    await myTx.CommitAsync();
}

var mariaConn = new FakeDbConnection();
mariaConn.Open();
await using (var mariaTx = await MariaDbTenantExtensions.BeginTenantTransactionAsync(mariaConn, context))
{
    await mariaTx.CommitAsync();
}
Assert(mySqlConn.Commands.Count >= 2 && mariaConn.Commands.Count >= 2,
    "MySqlTenantExtensions & MariaDbTenantExtensions session wrappers execute pure ADO.NET under AOT");

// Real SQLite engine execution under Native AOT
var sqliteFactory = new SqliteTenantConnectionFactory("Data Source=file:{TenantId}?mode=memory&cache=shared");
await using (var sqliteConn = new SqliteConnection("Data Source=:memory:"))
{
    await sqliteConn.OpenAsync();
    await using (var sqliteTx = await SqliteTenantExtensions.BeginTenantTransactionAsync(sqliteConn, context))
    {
        await using var checkCmd = sqliteConn.CreateCommand();
        checkCmd.Transaction = (SqliteTransaction)SqliteTenantExtensions.UnwrapTenantTransaction(sqliteTx);
        checkCmd.CommandText = "SELECT tenant_id FROM temp._current_tenant;";
        var activeTid = (string?)await checkCmd.ExecuteScalarAsync();
        Assert(activeTid == tenantId1.ToString(), "Real SQLite engine binds temp._current_tenant under Native AOT");
        await sqliteTx.CommitAsync();
    }
}
Assert(sqliteFactory.BuildConnectionString(new TenantInfo(tenantId1, "acme")).Contains(tenantId1.ToString(), StringComparison.Ordinal),
    "SqliteTenantConnectionFactory builds validated connection string under Native AOT");

Console.WriteLine("\n============================================================");
Console.WriteLine($" ALL {passedTests} 13-PACKAGE NATIVE AOT TESTS PASSED! ");
Console.WriteLine("=== AOT Validator: OK ===");
Console.WriteLine("============================================================");

internal sealed class AotStubHttpHandler(string jsonPayload) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        });
}
