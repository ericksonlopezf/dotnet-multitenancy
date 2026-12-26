// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.AspNetCore.Options;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.HealthChecks;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using EricksonLopez.MultiTenancy.Showcase;
using EricksonLopez.MultiTenancy.Showcase.Infrastructure;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level00_Conceptual;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level01_QuickStart;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level02_FullConfiguration;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level03_RealWorldUseCases;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level04_AdvancedIntegration;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level05_BackgroundProcessing;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level06_ErrorHandling;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level07_Scalability;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level08_Customization;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level09_Observability;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level10_EnterpriseArchitecture;
using EricksonLopez.MultiTenancy.Showcase.Levels.Level11_ComprehensiveApiCoverage;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

if (args.Length > 0 && args[0] == "--healthcheck")
{
    using var httpClient = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    using var response = await httpClient.GetAsync(new Uri("http://127.0.0.1:8080/health"));
    Environment.Exit(response.IsSuccessStatusCode ? 0 : 1);
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMultiTenancy();
builder.Services.AddAspNetCoreMultiTenancy();
builder.Services.AddHostNameTenantStrategy();
builder.Services.AddRouteTenantStrategy("tenantId");
builder.Services.AddInternalHeaderTenantResolution(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
builder.Services.AddBasePathStrategy(segmentIndex: 0);

builder.Services.AddInMemoryTenantStore<TenantInfo>(store =>
{
    store.AddOrUpdate(SeedTenants.CreateAcme());
    store.AddOrUpdate(SeedTenants.CreateGlobex());
    store.AddOrUpdate(SeedTenants.CreateInactiveTenant());
});

builder.Services.AddPerTenantOptions<SampleTenantSettings, TenantInfo>();
builder.Services.AddPerTenantAuthentication<TenantInfo>();
builder.Services.AddScoped<TenantCookieAuthenticationEvents<TenantInfo>>();
builder.Services.AddMultiTenancyOpenTelemetry();
builder.Services.AddMultiTenancyHealthCheck(options =>
{
    options.IncludeDiagnosticData = true;
    options.StoreProbe = async (store, ct) =>
    {
        var result = await store.GetTenantAsync(SeedTenants.AcmeId, ct);
        return result.IsSuccess;
    };
});
builder.Services.AddHealthChecks();

builder.Services.AddScoped<DbConnection, FakeDbConnection>();
builder.Services.AddScoped<IInvoiceRepository, InvoiceRepository>();
builder.Services.AddScoped<BackgroundProcessingDemo.TenantJobProcessor>();
AdvancedIntegrationDemo.ConfigureMultiPlanePipeline(builder.Services);

var app = builder.Build();

app.UseMultiTenancy();
app.UseMultiPlaneContext();
app.MapHealthChecks("/health");
app.MapGet("/", () => Results.Ok(new
{
    Title = "EricksonLopez.MultiTenancy Showcase",
    Description = "Official reference implementation, executable cookbook, and learning curriculum.",
    Docs = "https://github.com/ericksonlopezf/dotnet-multitenancy",
    Endpoints = new[]
    {
        "/api/showcase/info",
        "/api/quickstart/current-tenant",
        "/api/invoices",
        "/api/config/tenant-settings",
        "/health"
    }
}));

QuickStartDemo.ConfigureApp(app);
FullConfigurationDemo.MapConfigurationEndpoints(app);
RealWorldUseCasesDemo.MapEndpoints(app);
AdvancedIntegrationDemo.MapMultiPlaneEndpoints(app);
ComprehensiveApiCoverageDemo.MapEndpoints(app);
app.MapShowcaseRoutes();

if (args.Any(a => string.Equals(a, "--server", StringComparison.OrdinalIgnoreCase)))
{
    app.Run();
    return 0;
}

ILevel[] levels =
[
    new DelegateLevel(0, "Conceptual & Invariant Foundation", () => { ConceptualOverview.RunConceptualExamples(); return Task.CompletedTask; }),
    new DelegateLevel(1, "Quick Start & Registration", () => QuickStartDemo.RunQuickStartAsync()),
    new DelegateLevel(2, "Full Configuration, Builders & AOT JSON", () => FullConfigurationDemo.RunConfigurationVerificationAsync()),
    new DelegateLevel(3, "Real-World Domain Scenarios", () => RealWorldUseCasesDemo.RunRealWorldDemoAsync()),
    new DelegateLevel(4, "Advanced Dialects, 5-Plane RLS & Analyzers", () => AdvancedIntegrationDemo.RunAllLevel4Async()),
    new DelegateLevel(5, "Background Processing & 1:N Holding Jobs", () => BackgroundProcessingDemo.RunBackgroundProcessingDemoAsync()),
    new DelegateLevel(6, "Fault Models, Error Handling & Feature Gates", () => ErrorHandlingDemo.RunAllLevel6Async()),
    new DelegateLevel(7, "High-Throughput, DB-per-Tenant & Caching", () => ScalabilityDemo.RunAllLevel7Async()),
    new DelegateLevel(8, "Custom Extensibility & Seam Replacement", () => CustomizationDemo.RunAllLevel8Async()),
    new DelegateLevel(9, "Observability, OpenTelemetry & Health Checks", () => ObservabilityDemo.RunAllLevel9Async()),
    new DelegateLevel(10, "Enterprise Reference Architecture & Fixtures", () => EnterpriseArchitectureDemo.RunEnterpriseTestHarnessAsync()),
    new DelegateLevel(11, "Comprehensive Public API Coverage Gate", () => ComprehensiveApiCoverageDemo.RunAsync(app.Services))
];

bool runAll = args.Any(a => string.Equals(a, "--all", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "-a", StringComparison.OrdinalIgnoreCase));

if (runAll || Console.IsInputRedirected)
{
    return await RunAllLevelsAsync(levels);
}

while (true)
{
    if (!Console.IsOutputRedirected)
    {
        Console.Clear();
    }

    Console.WriteLine("==================================================================");
    Console.WriteLine(" EricksonLopez.MultiTenancy Showcase & Official Reference App    ");
    Console.WriteLine("==================================================================");
    foreach (var level in levels)
    {
        Console.WriteLine($"  [{level.LevelNumber:D2}] {level.Title}");
    }
    Console.WriteLine("  [A]  Run all levels (00-11)");
    Console.WriteLine("  [Q]  Quit");
    Console.Write("\nSelect option: ");

    var input = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(input) || string.Equals(input, "Q", StringComparison.OrdinalIgnoreCase))
    {
        return 0;
    }

    if (string.Equals(input, "A", StringComparison.OrdinalIgnoreCase))
    {
        var code = await RunAllLevelsAsync(levels);
        if (code != 0) return code;
        Console.WriteLine("\nPress Enter to continue...");
        Console.ReadLine();
        continue;
    }

    if (int.TryParse(input, out var selectedNumber))
    {
        var selected = levels.FirstOrDefault(l => l.LevelNumber == selectedNumber);
        if (selected is not null)
        {
            await selected.RunAsync();
            Console.WriteLine("\nPress Enter to continue...");
            Console.ReadLine();
        }
    }
}

static async Task<int> RunAllLevelsAsync(ILevel[] levels)
{
    Console.WriteLine("==================================================================");
    Console.WriteLine(" EricksonLopez.MultiTenancy Showcase & Official Reference App    ");
    Console.WriteLine("==================================================================");

    var totalSw = Stopwatch.StartNew();
    foreach (var level in levels.OrderBy(l => l.LevelNumber))
    {
        var sw = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"\n>>> Running Level {level.LevelNumber:D2}: {level.Title}...");
            await level.RunAsync();
            sw.Stop();
            Console.WriteLine($"<<< Completed Level {level.LevelNumber:D2} in {sw.ElapsedMilliseconds} ms.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            Console.Error.WriteLine($"[ERROR] Level {level.LevelNumber:D2} ({level.Title}) failed after {sw.ElapsedMilliseconds} ms: {ex}");
            return 1;
        }
    }

    totalSw.Stop();
    Console.WriteLine($"\nAll {levels.Length} multi-tenancy showcase levels (00-11) completed successfully in {totalSw.ElapsedMilliseconds} ms (exit 0).");
    return 0;
}

internal sealed class DelegateLevel(int levelNumber, string title, Func<Task> executeAsync) : ILevel
{
    public int LevelNumber { get; } = levelNumber;
    public string Title { get; } = title;
    public Task RunAsync() => executeAsync();
}
