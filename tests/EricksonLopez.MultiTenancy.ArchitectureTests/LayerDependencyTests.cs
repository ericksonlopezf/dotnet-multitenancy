// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Analyzers;
using EricksonLopez.MultiTenancy.AspNetCore;
using EricksonLopez.MultiTenancy.AspNetCore.Strategies;
using EricksonLopez.MultiTenancy.Authentication;
using EricksonLopez.MultiTenancy.Caching;
using EricksonLopez.MultiTenancy.Configuration;
using EricksonLopez.MultiTenancy.Dapper;
using EricksonLopez.MultiTenancy.MariaDb;
using EricksonLopez.MultiTenancy.MySql;
using EricksonLopez.MultiTenancy.OpenTelemetry;
using EricksonLopez.MultiTenancy.Oracle;
using EricksonLopez.MultiTenancy.PostgreSql;
using EricksonLopez.MultiTenancy.Sqlite;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace EricksonLopez.MultiTenancy.ArchitectureTests;

public class LayerDependencyTests
{
    private static readonly System.Reflection.Assembly[] AllProductionAssemblies =
    [
        typeof(TenantId).Assembly, // 1. Abstractions
        typeof(TenantContext).Assembly, // 2. MultiTenancy (Core)
        typeof(TenantContextStaticFieldAnalyzer).Assembly, // 3. Analyzers
        typeof(TenantResolutionMiddleware).Assembly, // 4. AspNetCore
        typeof(TenantAuthenticationExtensions).Assembly, // 5. Authentication
        typeof(TenantDistributedCacheDecorator).Assembly, // 6. Caching
        typeof(ConfigurationTenantStore<>).Assembly, // 7. Configuration
        typeof(TenantDapperExtensions).Assembly, // 8. Dapper
        typeof(PostgreSqlRlsExtensions).Assembly, // 9. PostgreSql
        typeof(SqlServerSessionContextExtensions).Assembly, // 10. SqlServer
        typeof(MySqlTenantExtensions).Assembly, // 11. MySql
        typeof(MariaDbTenantExtensions).Assembly, // 12. MariaDb
        typeof(OracleVpdExtensions).Assembly, // 13. Oracle
        typeof(SqliteTenantExtensions).Assembly, // 14. Sqlite
        typeof(TenantActivitySource).Assembly, // 15. OpenTelemetry
        typeof(TestTenantContext).Assembly // 16. Testing
    ];

    private static readonly Architecture Architecture = new ArchLoader()
        .LoadAssemblies(AllProductionAssemblies)
        .Build();

    private static readonly string[] SqlProviderAssemblyNames =
    [
        "EricksonLopez.MultiTenancy.PostgreSql",
        "EricksonLopez.MultiTenancy.SqlServer",
        "EricksonLopez.MultiTenancy.MySql",
        "EricksonLopez.MultiTenancy.MariaDb",
        "EricksonLopez.MultiTenancy.Oracle",
        "EricksonLopez.MultiTenancy.Sqlite"
    ];

    private readonly IObjectProvider<IType> _abstractionsLayer =
        Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.Abstractions").As("Abstractions Layer");

    private readonly IObjectProvider<IType> _coreLayer =
        Types().That().ResideInAssembly("EricksonLopez.MultiTenancy").As("Core Layer");

    private readonly IObjectProvider<IType> _aspNetCoreAndAuthLayers =
        Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.AspNetCore")
        .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Authentication").As("ASP.NET Core & Authentication Layers");

    private readonly IObjectProvider<IType> _providerLayers =
        Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.PostgreSql")
        .Or().ResideInAssembly("EricksonLopez.MultiTenancy.SqlServer")
        .Or().ResideInAssembly("EricksonLopez.MultiTenancy.MySql")
        .Or().ResideInAssembly("EricksonLopez.MultiTenancy.MariaDb")
        .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Oracle")
        .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Sqlite").As("Database Provider Layers");

    [Fact]
    public void MTN000_Architecture_MustLoadAllSixteenProductionAssemblies()
    {
        var loadedNames = AllProductionAssemblies
            .Select(static a => a.GetName().Name!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        loadedNames.Should().HaveCount(16);
        loadedNames.Should().Contain([
            "EricksonLopez.MultiTenancy.Abstractions",
            "EricksonLopez.MultiTenancy",
            "EricksonLopez.MultiTenancy.Analyzers",
            "EricksonLopez.MultiTenancy.AspNetCore",
            "EricksonLopez.MultiTenancy.Authentication",
            "EricksonLopez.MultiTenancy.Caching",
            "EricksonLopez.MultiTenancy.Configuration",
            "EricksonLopez.MultiTenancy.Dapper",
            "EricksonLopez.MultiTenancy.PostgreSql",
            "EricksonLopez.MultiTenancy.SqlServer",
            "EricksonLopez.MultiTenancy.MySql",
            "EricksonLopez.MultiTenancy.MariaDb",
            "EricksonLopez.MultiTenancy.Oracle",
            "EricksonLopez.MultiTenancy.Sqlite",
            "EricksonLopez.MultiTenancy.OpenTelemetry",
            "EricksonLopez.MultiTenancy.Testing"
        ]);
    }

    [Fact]
    public void MTN001_DatabaseProviders_MustNotDependOn_CoreOrWebLayers()
    {
        var rule = Types().That().Are(_providerLayers)
            .Should().NotDependOnAny(_coreLayer)
            .AndShould().NotDependOnAny(_aspNetCoreAndAuthLayers)
            .WithoutRequiringPositiveResults();

        rule.Check(Architecture);
    }

    [Fact]
    public void MTN002_AbstractionsLayer_MustNotDependOn_CoreWebOrProviders()
    {
        var nonAbstractionsLayers = Types().That().ResideInAssembly("EricksonLopez.MultiTenancy")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Analyzers")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.AspNetCore")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Authentication")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Caching")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Configuration")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Dapper")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.OpenTelemetry")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Testing")
            .Or().Are(_providerLayers);

        var rule = Types().That().Are(_abstractionsLayer)
            .Should().NotDependOnAny(nonAbstractionsLayers)
            .WithoutRequiringPositiveResults();

        rule.Check(Architecture);
    }

    [Fact]
    public void MTN003_AbstractionsLayer_MustNotDependOn_DatabaseDrivers()
    {
        var dbDriverTypes = Types().That().ResideInNamespaceMatching(@"^Npgsql(\..+)?$")
            .Or().ResideInNamespaceMatching(@"^Microsoft\.Data\.SqlClient(\..+)?$")
            .Or().ResideInNamespaceMatching(@"^MySqlConnector(\..+)?$")
            .Or().ResideInNamespaceMatching(@"^Oracle\.ManagedDataAccess(\..+)?$")
            .Or().ResideInNamespaceMatching(@"^Microsoft\.Data\.Sqlite(\..+)?$")
            .Or().ResideInNamespaceMatching(@"^Dapper(\..+)?$");

        var rule = Types().That().Are(_abstractionsLayer)
            .Should().NotDependOnAny(dbDriverTypes)
            .WithoutRequiringPositiveResults();

        rule.Check(Architecture);
    }

    [Fact]
    public void MTN004_DatabaseProviders_MustEnforceFull30PairSymmetricSiblingIsolation()
    {
        int verifiedDirectedPairs = 0;

        foreach (var sourceProvider in SqlProviderAssemblyNames)
        {
            var sourceTypes = Types().That().ResideInAssembly(sourceProvider).As(sourceProvider);

            foreach (var targetProvider in SqlProviderAssemblyNames)
            {
                if (string.Equals(sourceProvider, targetProvider, StringComparison.Ordinal))
                {
                    continue;
                }

                var siblingTypes = Types().That().ResideInAssembly(targetProvider).As(targetProvider);
                var isolationRule = Types().That().Are(sourceTypes)
                    .Should().NotDependOnAny(siblingTypes)
                    .Because($"{sourceProvider} must remain 100% isolated from sibling SQL provider {targetProvider}")
                    .WithoutRequiringPositiveResults();

                isolationRule.Check(Architecture);
                verifiedDirectedPairs++;
            }

            // Also verify zero dependencies on horizontal leaf packages
            var horizontalLeafLayers = Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.Caching")
                .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Configuration")
                .Or().ResideInAssembly("EricksonLopez.MultiTenancy.OpenTelemetry")
                .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Testing")
                .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Analyzers");

            Types().That().Are(sourceTypes)
                .Should().NotDependOnAny(horizontalLeafLayers)
                .WithoutRequiringPositiveResults()
                .Check(Architecture);
        }

        verifiedDirectedPairs.Should().Be(30);
    }

    [Fact]
    public void DIR001_OpenTelemetry_MustNotDependOn_CoreWebOrDatabaseProviders()
    {
        var otelTypes = Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.OpenTelemetry");

        var rule = Types().That().Are(otelTypes)
            .Should().NotDependOnAny(_coreLayer)
            .AndShould().NotDependOnAny(_aspNetCoreAndAuthLayers)
            .AndShould().NotDependOnAny(_providerLayers)
            .WithoutRequiringPositiveResults();

        rule.Check(Architecture);
    }

    [Fact]
    public void MTN005_LeafInfrastructurePackages_MustDependOnlyOnAbstractions()
    {
        var leafPackages = Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.Caching")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Configuration")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Dapper")
            .Or().ResideInAssembly("EricksonLopez.MultiTenancy.Testing");

        var rule = Types().That().Are(leafPackages)
            .Should().NotDependOnAny(_coreLayer)
            .AndShould().NotDependOnAny(_aspNetCoreAndAuthLayers)
            .AndShould().NotDependOnAny(_providerLayers)
            .WithoutRequiringPositiveResults();

        rule.Check(Architecture);

        var analyzerTypes = Types().That().ResideInAssembly("EricksonLopez.MultiTenancy.Analyzers");
        var runtimeTypes = Types().That().Are(_abstractionsLayer)
            .Or().Are(_coreLayer)
            .Or().Are(_aspNetCoreAndAuthLayers)
            .Or().Are(_providerLayers)
            .Or().Are(leafPackages);

        Types().That().Are(analyzerTypes)
            .Should().NotDependOnAny(runtimeTypes)
            .WithoutRequiringPositiveResults()
            .Check(Architecture);
    }

    [Fact]
    public void MTN006_DiRegistrations_MustNeverRegisterScopedTenantContextOrAccessorAsSingleton()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        services.AddMultiTenancy<TenantInfo>();
        services.AddMultiPlaneExecutionContext();
        services.AddAspNetCoreMultiTenancy();
        services.AddMultiPlaneAspNetCore();
        services.AddHostNameTenantStrategy();
        services.AddRouteTenantStrategy();
        services.AddInternalHeaderTenantResolution("gateway-shared-secret");
        services.AddBasePathStrategy();
        services.AddInMemoryTenantStore<TenantInfo>();
        services.AddPerTenantAuthentication<TenantInfo>();
        services.AddTenantDistributedCache();
        services.AddConfigurationTenantStore<TenantInfo>(static _ => { });
        services.AddMultiTenancyOpenTelemetry();

        var strictlyScopedTypes = new[]
        {
            typeof(ITenantContextAccessor),
            typeof(ScopedTenantContextAccessor),
            typeof(ITenantContext),
            typeof(ITenantContext<TenantInfo>),
            typeof(TenantInfo),
            typeof(IMultiPlaneContext)
        };

        foreach (var scopedType in strictlyScopedTypes)
        {
            var matchingDescriptors = services
                .Where(d => d.ServiceType == scopedType || d.ImplementationType == scopedType)
                .ToArray();

            if (scopedType != typeof(ScopedTenantContextAccessor))
            {
                matchingDescriptors.Should().NotBeEmpty($"{scopedType.Name} must be registered in the DI container");
            }

            foreach (var descriptor in matchingDescriptors)
            {
                descriptor.Lifetime.Should().Be(
                    ServiceLifetime.Scoped,
                    $"{scopedType.Name} must strictly be registered as Scoped (never Singleton) to prevent cross-tenant captive dependency leaks");
            }
        }

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IMultiPlaneContext>().Should().NotBeNull();
    }

    [Fact]
    public void MTN007_PipelineHandlersStrategiesAndAccessors_MustUpholdNativeAotZeroReflectionInvariants()
    {
        // 1. Zero System.Reflection.Emit usage across all 16 assemblies
        var reflectionEmitTypes = Types().That().ResideInNamespaceMatching(@"^System\.Reflection\.Emit(\..+)?$")
            .Or().HaveFullNameMatching(@"^System\.Reflection\.Emit\..*");

        Types().That().ResideInNamespaceMatching(@"^EricksonLopez\.MultiTenancy(\..+)?$")
            .Should().NotDependOnAny(reflectionEmitTypes)
            .WithoutRequiringPositiveResults()
            .Check(Architecture);

        // 2. Pipeline middlewares, resolution strategies, filters, and context accessors must not invoke System.Reflection
        //    or carry [RequiresDynamicCode] / [RequiresUnreferencedCode].
        var pipelineTypes = new[]
        {
            typeof(TenantResolutionMiddleware),
            typeof(MultiPlaneContextMiddleware),
            typeof(RequireTenantFilter),
            typeof(RequireExecutionPlaneFilter),
            typeof(ClaimTenantResolutionStrategy),
            typeof(HeaderTenantResolutionStrategy),
            typeof(InternalGatewayHeaderTenantResolutionStrategy),
            typeof(HostNameTenantResolutionStrategy),
            typeof(RouteTenantResolutionStrategy),
            typeof(BasePathTenantResolutionStrategy),
            typeof(DelegateTenantResolutionStrategy),
            typeof(StaticTenantResolutionStrategy),
            typeof(ScopedTenantContextAccessor),
            typeof(AmbientMultiPlaneContextAccessor),
            typeof(TenantContext),
            typeof(MultiPlaneExecutionContext)
        };

        foreach (var pipelineType in pipelineTypes)
        {
            pipelineType.IsDefined(typeof(RequiresDynamicCodeAttribute), inherit: true).Should().BeFalse(
                $"{pipelineType.Name} is on the request resolution hot path and must be 100% Native AOT compatible");
            pipelineType.IsDefined(typeof(RequiresUnreferencedCodeAttribute), inherit: true).Should().BeFalse(
                $"{pipelineType.Name} is on the request resolution hot path and must be 100% trim-safe");

            foreach (var method in pipelineType.GetMethods(
                         System.Reflection.BindingFlags.Public |
                         System.Reflection.BindingFlags.NonPublic |
                         System.Reflection.BindingFlags.Instance |
                         System.Reflection.BindingFlags.Static |
                         System.Reflection.BindingFlags.DeclaredOnly))
            {
                method.IsDefined(typeof(RequiresDynamicCodeAttribute), inherit: false).Should().BeFalse(
                    $"{pipelineType.Name}.{method.Name} must not require dynamic code under Native AOT");
                method.IsDefined(typeof(RequiresUnreferencedCodeAttribute), inherit: false).Should().BeFalse(
                    $"{pipelineType.Name}.{method.Name} must not require unreferenced code under trimming");
            }
        }

        // 3. BCL System.Reflection verification: all ITenantResolutionStrategy implementations in AspNetCore are sealed and free of System.Reflection.Emit
        var aspNetCoreAssembly = typeof(TenantResolutionMiddleware).Assembly;
        aspNetCoreAssembly.GetReferencedAssemblies()
            .Select(static a => a.Name ?? string.Empty)
            .Should()
            .NotContain(
                static name => name.Equals("System.Reflection.Emit", StringComparison.Ordinal)
                    || name.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal),
                "EricksonLopez.MultiTenancy.AspNetCore must not reference System.Reflection.Emit");

        var strategyImplementations = aspNetCoreAssembly
            .GetTypes()
            .Where(static t => t is { IsInterface: false, IsAbstract: false } && typeof(ITenantResolutionStrategy).IsAssignableFrom(t))
            .ToArray();

        strategyImplementations.Should().NotBeEmpty(
            "EricksonLopez.MultiTenancy.AspNetCore must contain concrete ITenantResolutionStrategy implementations");

        foreach (var strategyType in strategyImplementations)
        {
            strategyType.IsSealed.Should().BeTrue(
                $"{strategyType.FullName} implements {nameof(ITenantResolutionStrategy)} and must be sealed");
            HasNamespaceDependency(strategyType, "System.Reflection.Emit").Should().BeFalse(
                $"{strategyType.FullName} must not depend on System.Reflection.Emit");
        }
    }

    private static bool HasNamespaceDependency(System.Type rootType, string forbiddenNamespace)
    {
        const System.Reflection.BindingFlags allDeclaredMembers =
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.DeclaredOnly;

        var inspectedOwners = new System.Collections.Generic.List<System.Type> { rootType };
        inspectedOwners.AddRange(rootType.GetNestedTypes(allDeclaredMembers));

        var visited = new System.Collections.Generic.HashSet<System.Type>();
        var queue = new System.Collections.Generic.Queue<System.Type>();

        void EnqueueType(System.Type? candidate)
        {
            if (candidate is null)
            {
                return;
            }

            while (candidate.HasElementType)
            {
                candidate = candidate.GetElementType()!;
            }

            if (!visited.Add(candidate))
            {
                return;
            }

            queue.Enqueue(candidate);
            if (candidate.IsGenericType)
            {
                foreach (var arg in candidate.GetGenericArguments())
                {
                    EnqueueType(arg);
                }
            }
        }

        foreach (var owner in inspectedOwners)
        {
            EnqueueType(owner.BaseType);
            foreach (var iface in owner.GetInterfaces())
            {
                EnqueueType(iface);
            }

            foreach (var field in owner.GetFields(allDeclaredMembers))
            {
                EnqueueType(field.FieldType);
            }

            foreach (var property in owner.GetProperties(allDeclaredMembers))
            {
                EnqueueType(property.PropertyType);
            }

            foreach (var ctor in owner.GetConstructors(allDeclaredMembers))
            {
                foreach (var param in ctor.GetParameters())
                {
                    EnqueueType(param.ParameterType);
                }

                if (ctor.GetMethodBody() is { } ctorBody)
                {
                    foreach (var local in ctorBody.LocalVariables)
                    {
                        EnqueueType(local.LocalType);
                    }
                }
            }

            foreach (var method in owner.GetMethods(allDeclaredMembers))
            {
                EnqueueType(method.ReturnType);
                foreach (var param in method.GetParameters())
                {
                    EnqueueType(param.ParameterType);
                }

                if (method.GetMethodBody() is { } methodBody)
                {
                    foreach (var local in methodBody.LocalVariables)
                    {
                        EnqueueType(local.LocalType);
                    }
                }
            }
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var ns = current.Namespace;
            if (ns is not null && (string.Equals(ns, forbiddenNamespace, StringComparison.Ordinal)
                || ns.StartsWith(forbiddenNamespace + ".", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
