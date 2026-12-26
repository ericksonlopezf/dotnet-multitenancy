// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public class AnalyzersTests
{
    private sealed class TestAnalysisContext : AnalysisContext
    {
        public GeneratedCodeAnalysisFlags GeneratedCodeFlags { get; private set; } = GeneratedCodeAnalysisFlags.Analyze;
        public bool ConcurrentExecutionEnabled { get; private set; }
        public bool SymbolActionRegistered { get; private set; }
        public bool SyntaxNodeActionRegistered { get; private set; }
        public bool CompilationStartActionRegistered { get; private set; }

        public override void ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags analysisFlags)
        {
            GeneratedCodeFlags = analysisFlags;
        }

        public override void EnableConcurrentExecution()
        {
            ConcurrentExecutionEnabled = true;
        }

        public override void RegisterSymbolAction(Action<SymbolAnalysisContext> action, ImmutableArray<SymbolKind> symbolKinds)
        {
            SymbolActionRegistered = true;
        }

        public override void RegisterSyntaxNodeAction<TLanguageKindEnum>(Action<SyntaxNodeAnalysisContext> action, ImmutableArray<TLanguageKindEnum> syntaxKinds)
        {
            SyntaxNodeActionRegistered = true;
        }

        public override void RegisterSyntaxTreeAction(Action<SyntaxTreeAnalysisContext> action) { }
        public override void RegisterCodeBlockAction(Action<CodeBlockAnalysisContext> action) { }
        public override void RegisterCompilationStartAction(Action<CompilationStartAnalysisContext> action)
        {
            CompilationStartActionRegistered = true;
        }
        public override void RegisterCompilationAction(Action<CompilationAnalysisContext> action) { }
        public override void RegisterSemanticModelAction(Action<SemanticModelAnalysisContext> action) { }
        public override void RegisterCodeBlockStartAction<TLanguageKindEnum>(Action<CodeBlockStartAnalysisContext<TLanguageKindEnum>> action) { }
        public override void RegisterOperationAction(Action<OperationAnalysisContext> action, ImmutableArray<OperationKind> operationKinds) { }
        public override void RegisterOperationBlockAction(Action<OperationBlockAnalysisContext> action) { }
        public override void RegisterOperationBlockStartAction(Action<OperationBlockStartAnalysisContext> action) { }
        public override void RegisterSymbolStartAction(Action<SymbolStartAnalysisContext> action, SymbolKind symbolKind) { }
    }

    private static MetadataReference[] GetStandardReferences()
    {
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            typeof(object).Assembly.Location,
            Path.Combine(coreAssemblyPath, "System.Runtime.dll"),
            Path.Combine(coreAssemblyPath, "netstandard.dll"),
            Path.Combine(coreAssemblyPath, "System.Collections.dll"),
            Path.Combine(coreAssemblyPath, "System.Collections.Concurrent.dll"),
            Path.Combine(coreAssemblyPath, "System.ComponentModel.Primitives.dll"),
            Path.Combine(coreAssemblyPath, "System.Linq.dll"),
            Path.Combine(coreAssemblyPath, "System.Threading.Tasks.dll"),
            typeof(System.Data.IDbConnection).Assembly.Location,
            typeof(System.Data.Common.DbConnection).Assembly.Location,
            typeof(ITenantContext).Assembly.Location,
            typeof(ScopedTenantContextAccessor).Assembly.Location,
            typeof(EricksonLopez.Result.Result).Assembly.Location,
            typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location,
            typeof(global::Dapper.SqlMapper).Assembly.Location,
            typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location,
        };

        return paths.Where(File.Exists).Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
#pragma warning restore IL3000
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
        DiagnosticAnalyzer analyzer,
        string source,
        bool includeReferences = true,
        bool isScript = false)
    {
        var parseOptions = isScript ? CSharpParseOptions.Default.WithKind(SourceCodeKind.Script) : CSharpParseOptions.Default;
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);

        var references = includeReferences
            ? GetStandardReferences()
            : Array.Empty<MetadataReference>();

        var compilationOptions = isScript
            ? new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithScriptClassName("Script")
            : new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            references,
            compilationOptions);

        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer));
        return await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    // ELMT001: TenantContextStaticFieldAnalyzer

    [Fact]
    public void ELMT001_DescriptorAndInitialization_AreConfiguredCorrectly()
    {
        var analyzer = new TenantContextStaticFieldAnalyzer();
        analyzer.SupportedDiagnostics.Should().ContainSingle();
        var rule = analyzer.SupportedDiagnostics[0];

        rule.Id.Should().Be("ELMT001");
        rule.Title.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Do not store tenant context in static fields");
        rule.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("{0} '{1}' is static and stores tenant context type '{2}', which can cause cross-tenant context leakage");
        rule.Description.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("ITenantContext and ITenantContextAccessor are scoped abstractions. Storing them in static fields creates concurrency leaks across tenants.");
        rule.Category.Should().Be("Safety");
        rule.DefaultSeverity.Should().Be(DiagnosticSeverity.Warning);
        rule.IsEnabledByDefault.Should().BeTrue();
        rule.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt001.md");

        var context = new TestAnalysisContext();
        analyzer.Initialize(context);
        context.GeneratedCodeFlags.Should().Be(GeneratedCodeAnalysisFlags.None);
        context.ConcurrentExecutionEnabled.Should().BeTrue();
        (context.SymbolActionRegistered || context.CompilationStartActionRegistered).Should().BeTrue();
    }

    [Fact]
    public async Task ELMT001_StaticTenantContextField_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderService
{
    private static ITenantContext _staticContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT001");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain("_staticContext").And.Contain("ITenantContext");
    }

    [Fact]
    public async Task ELMT001_StaticTenantContextAccessorField_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class PaymentService
{
    private static ITenantContextAccessor _accessor;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT001");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain("_accessor").And.Contain("ITenantContextAccessor");
    }

    [Fact]
    public async Task ELMT001_StaticConcreteTenantContextField_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class CustomTenantContext : ITenantContext
{
    public ITenantInfo? Tenant => null;
    public ITenantInfo RequiredTenant => null!;
    public bool HasResolvedTenant => false;
}

public class OrderService
{
    private static CustomTenantContext _customContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT001");
    }

    [Fact]
    public async Task ELMT001_InstanceTenantContextField_NoDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderService
{
    private readonly ITenantContext _tenantContext;
    public OrderService(ITenantContext tenantContext) => _tenantContext = tenantContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT001_StaticNonTenantField_NoDiagnostic()
    {
        var source = @"
public class OrderService
{
    private static readonly string GlobalPrefix = ""ORDER_"";
    private static int _counter = 0;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT001_StaticTenantInfoField_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderService
{
    private static ITenantInfo _staticTenant;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT001");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain("_staticTenant").And.Contain("ITenantInfo");
    }

    [Fact]
    public async Task ELMT001_StaticTenantIdField_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderService
{
    private static TenantId _staticTenantId;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT001");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain("_staticTenantId").And.Contain("TenantId");
    }

    // ELMT002: TenantContextInSingletonAnalyzer

    [Fact]
    public void ELMT002_DescriptorAndInitialization_AreConfiguredCorrectly()
    {
        var analyzer = new TenantContextInSingletonAnalyzer();
        analyzer.SupportedDiagnostics.Should().ContainSingle();
        var rule = analyzer.SupportedDiagnostics[0];

        rule.Id.Should().Be("ELMT002");
        rule.Title.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Do not reference scoped tenant context in singleton classes");
        rule.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Type '{0}' appears to be a singleton or cache and references scoped tenant context '{1}', which causes captive dependency leaks");
        rule.Description.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("ITenantContext and ITenantContextAccessor are scoped abstractions. Using them as fields or constructor parameters in singleton classes causes captive dependencies across requests.");
        rule.Category.Should().Be("Safety");
        rule.DefaultSeverity.Should().Be(DiagnosticSeverity.Warning);
        rule.IsEnabledByDefault.Should().BeTrue();
        rule.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt002.md");

        var context = new TestAnalysisContext();
        analyzer.Initialize(context);
        context.GeneratedCodeFlags.Should().Be(GeneratedCodeAnalysisFlags.None);
        context.ConcurrentExecutionEnabled.Should().BeTrue();
        (context.SymbolActionRegistered || context.CompilationStartActionRegistered).Should().BeTrue();
    }

    [Theory]
    [InlineData("UserCache")]
    [InlineData("CustomerSingleton")]
    [InlineData("CatalogMemoryStore")]
    [InlineData("OrderHostedService")]
    [InlineData("PaymentBackgroundService")]
    [InlineData("EmailWorker")]
    public async Task ELMT002_SingletonClassWithTenantContextField_EmitsDiagnostic(string className)
    {
        var source = $@"
using EricksonLopez.MultiTenancy;

public class {className}
{{
    private readonly ITenantContext _tenantContext;
    public {className}(ITenantContext tenantContext) => _tenantContext = tenantContext;
}}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT002");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain(className).And.Contain("ITenantContext");
    }

    [Fact]
    public async Task ELMT002_SingletonClassWithTenantContextAccessor_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class ProductCache
{
    private readonly ITenantContextAccessor _accessor;
    public ProductCache(ITenantContextAccessor accessor) => _accessor = accessor;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT002");
    }

    [Fact]
    public async Task ELMT002_SingletonClassWithConcreteTenantContext_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class AppTenantContext : ITenantContext
{
    public ITenantInfo? Tenant => null;
    public ITenantInfo RequiredTenant => null!;
    public bool HasResolvedTenant => false;
}

public class OrderCache
{
    private readonly AppTenantContext _tenantContext;
    public OrderCache(AppTenantContext tenantContext) => _tenantContext = tenantContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT002");
    }

    [Fact]
    public async Task ELMT002_SingletonClassWithTenantContextProperty_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderCache
{
    public ITenantContext TenantContext { get; }
    public OrderCache(ITenantContext tenantContext) => TenantContext = tenantContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT002");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain("OrderCache").And.Contain("ITenantContext");
    }

    [Fact]
    public async Task ELMT002_StaticSingletonClass_NoDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public static class GlobalCache
{
    private static ITenantContext? _context;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT002_ScopedService_NoDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderRepository
{
    private readonly ITenantContext _tenantContext;
    public OrderRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT002_AllowedBuildersAndTestContexts_NoDiagnostic()
    {
        var source = @"
public class TenantContextBuilderCache
{
    private readonly object _builder;
}

public class TestTenantContextCache
{
    private readonly object _testContext;
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    // ELMT003: DapperWithoutTenantAnalyzer

    [Fact]
    public void ELMT003_DescriptorAndInitialization_AreConfiguredCorrectly()
    {
        var analyzer = new DapperWithoutTenantAnalyzer();
        analyzer.SupportedDiagnostics.Should().ContainSingle();
        var rule = analyzer.SupportedDiagnostics[0];

        rule.Id.Should().Be("ELMT003");
        rule.Title.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Dapper query executed without tenant parameter in tenant-aware context");
        rule.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Dapper invocation '{0}' in tenant-aware context '{1}' does not provide tenant parameters via WithTenant() or CreateTenantParameters()");
        rule.Description.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("In multi-tenant services and repositories with an active ITenantContext, executing Dapper queries without explicit tenant parameters risks cross-tenant data exposure.");
        rule.Category.Should().Be("Security");
        rule.DefaultSeverity.Should().Be(DiagnosticSeverity.Warning);
        rule.IsEnabledByDefault.Should().BeTrue();
        rule.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt003.md");

        var context = new TestAnalysisContext();
        analyzer.Initialize(context);
        context.GeneratedCodeFlags.Should().Be(GeneratedCodeAnalysisFlags.None);
        context.ConcurrentExecutionEnabled.Should().BeTrue();
        context.SyntaxNodeActionRegistered.Should().BeTrue();
    }

    [Theory]
    [InlineData("Query")]
    [InlineData("QueryAsync")]
    [InlineData("QueryFirst")]
    [InlineData("QueryFirstAsync")]
    [InlineData("QueryFirstOrDefault")]
    [InlineData("QueryFirstOrDefaultAsync")]
    [InlineData("QuerySingle")]
    [InlineData("QuerySingleAsync")]
    [InlineData("QuerySingleOrDefault")]
    [InlineData("QuerySingleOrDefaultAsync")]
    [InlineData("QueryMultiple")]
    [InlineData("QueryMultipleAsync")]
    [InlineData("QueryUnbufferedAsync")]
    [InlineData("Execute")]
    [InlineData("ExecuteAsync")]
    [InlineData("ExecuteScalar")]
    [InlineData("ExecuteScalarAsync")]
    [InlineData("ExecuteReader")]
    [InlineData("ExecuteReaderAsync")]
    public async Task ELMT003_AllDapperMethods_WithoutTenantParam_EmitDiagnostic(string dapperMethod)
    {
        var source = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task ExecuteQueryAsync(IDbConnection connection)
    {{
        await connection.{dapperMethod}(""SELECT * FROM invoices"");
    }}
}}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain(dapperMethod).And.Contain("InvoiceRepository");
    }

    [Fact]
    public async Task ELMT003_DbConnectionBaseClass_WithoutTenantParam_EmitsDiagnostic()
    {
        var source = @"
using System.Data.Common;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class DbConnRepo
{
    private readonly ITenantContext _tenantContext;
    public DbConnRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task RunAsync(DbConnection dbConnection)
    {
        await dbConnection.QueryAsync(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Theory]
    [InlineData("conn")]
    [InlineData("db")]
    [InlineData("connection")]
    [InlineData("dbConnection")]
    public async Task ELMT003_FallbackIdentifierHeuristic_EmitsDiagnostic(string varName)
    {
        var source = $@"
using EricksonLopez.MultiTenancy;

public class DynamicRepo
{{
    private readonly ITenantContext _tenantContext;
    public DynamicRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public void Run(dynamic {varName})
    {{
        {varName}.Query(""SELECT * FROM invoices"");
    }}
}}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_UnrelatedReceiverName_NoDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class UnrelatedRepo
{
    private readonly ITenantContext _tenantContext;
    public UnrelatedRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public void Run(dynamic searcher)
    {
        searcher.Query(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepositoryViaProperty_QueryWithoutParameters_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class PropertyTenantRepo
{
    public ITenantContext Context { get; set; } = null!;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepositoryViaConstructorParam_QueryWithoutParameters_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CtorTenantRepo
{
    public CtorTenantRepo(ITenantContext context) {}

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareMethodViaParameter_QueryWithoutParameters_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class HelperRepo
{
    public async Task GetInvoicesAsync(IDbConnection connection, ITenantContext tenantContext)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithWithTenantExtension_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", new { Status = ""Active"" }.WithTenant(_tenantContext));
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithCreateTenantParameters_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", _tenantContext.CreateTenantParameters(new { Status = ""Active"" }));
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithAnonymousObjectTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", new { TenantId = _tenantContext.RequiredTenant.Id });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithAnonymousObjectSnakeCaseTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @tenant_id"", new { tenant_id = 123 });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithAnonymousObjectExpressionContainingTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var myTenantId = _tenantContext.RequiredTenant.Id;
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @id"", new { id = myTenantId });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithAnonymousObjectExpressionContainingTenantContext_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @id"", new { id = _tenantContext.Tenant?.Id });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithParametersMissingTenantId_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection, int id)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE id = @id"", new { Id = id });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithNullLiteralParam_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"", param: null);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithNamedParameters_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"", parameters: new { TenantId = 1 });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithNamedParam_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"", param: new { TenantId = 1 });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithConfiguredVariableInMethod_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public class InvoiceRepository
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var dp = new DynamicParameters();
        dp.WithTenant(_tenantContext);
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", dp);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithVariableAddTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class DynamicParamRepo
{
    private readonly ITenantContext _tenantContext;
    public DynamicParamRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var dp = new DynamicParameters();
        dp.Add(""TenantId"", 123);
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", dp);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithVariableAddSnakeCaseTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class SnakeCaseRepo
{
    private readonly ITenantContext _tenantContext;
    public SnakeCaseRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var dp = new DynamicParameters();
        dp.Add(""tenant_id"", 123);
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @tenant_id"", dp);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithVariableAddOtherField_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class OtherFieldRepo
{
    private readonly ITenantContext _tenantContext;
    public OtherFieldRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var dp = new DynamicParameters();
        dp.Add(""OtherField"", 123);
        await connection.QueryAsync(""SELECT * FROM invoices WHERE id = @OtherField"", dp);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithWithTenantMethodCallOnVar_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class HelperWithTenantRepo
{
    private readonly ITenantContext _tenantContext;
    public HelperWithTenantRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var dp = new DynamicParameters();
        WithTenant(dp);
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", dp);
    }

    private void WithTenant(DynamicParameters dp) {}
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithCreateTenantParametersInBody_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class HelperCreateTenantRepo
{
    private readonly ITenantContext _tenantContext;
    public HelperCreateTenantRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        var parameters = CreateTenantParameters();
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", parameters);
    }

    private object CreateTenantParameters() => new { TenantId = 1 };
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithPositionalValidParam_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class PositionalParamRepo
{
    private readonly ITenantContext _tenantContext;
    public PositionalParamRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices WHERE tenant_id = @TenantId"", new { TenantId = 123 }, null, 30);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_CustomExtensionOnDbConnection_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;

public static class CustomExtensions
{
    public static void Query(this IDbConnection conn, string sql) {}
}

public class CustomExtRepo
{
    private readonly ITenantContext _tenantContext;
    public CustomExtRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public void Run(IDbConnection connection)
    {
        connection.Query(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_NonTenantClassWithPropertyQuery_NoDiagnostic()
    {
        var source = @"
using System.Data;
using Dapper;

public class NonTenantClassWithPropertyQuery
{
    public int Count => ((IDbConnection)null!).ExecuteScalar<int>(""SELECT 1"");
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithNonTenantInvocationParam_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvocationParamRepo
{
    private readonly ITenantContext _tenantContext;
    public InvocationParamRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"", GetParams());
    }

    private object GetParams() => new { other = 1 };
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithIntegerParam_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class IntParamRepo
{
    private readonly ITenantContext _tenantContext;
    public IntParamRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"", 123);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_QueryWithNamedParamFollowedByOtherArgs_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class BreakRepo
{
    private readonly ITenantContext _tenantContext;
    public BreakRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM invoices"", param: new { TenantId = 1 }, transaction: null, commandTimeout: 30);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_PropertyGetterInvocationWithIdentifier_NoDiagnostic()
    {
        var source = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;

public class PropertyRepoWithIdentifier
{
    private readonly ITenantContext _ctx;
    public PropertyRepoWithIdentifier(ITenantContext ctx) => _ctx = ctx;

    public int Count => ((IDbConnection)null!).ExecuteScalar<int>(""SELECT 1"", TenantId);
    private static int TenantId => 1;
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_NonTenantAwareClass_QueryWithoutParameters_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;

public class SystemMigrationRunner
{
    public async Task ApplyMigrationsAsync(IDbConnection connection)
    {
        await connection.ExecuteAsync(""CREATE TABLE IF NOT EXISTS schema_history (version int)"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_TenantProperty_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class PropertyTenantRepo
{
    public ITenantContext TenantContext => null!;

    public async Task LoadAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM items"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_TopLevelStatementInvocation_NoDiagnostic()
    {
        var source = @"
using System.Data;
using Dapper;

IDbConnection conn = null!;
conn.Query(""SELECT 1"");
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_UnresolvedMethodOnDbConnectionReceiver_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using EricksonLopez.MultiTenancy;

public class UnresolvedMethodRepo
{
    private readonly ITenantContext _tenantContext;
    public UnresolvedMethodRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public void Run(IDbConnection alpha)
    {
        alpha.Query(""SELECT * FROM items"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_NonDbConnectionQuery_NoDiagnostic()
    {
        var source = @"
using System.Collections.Generic;
using EricksonLopez.MultiTenancy;

public class CustomCollection
{
    public void Query(string sql) {}
}

public class CollectionRepo
{
    private readonly ITenantContext _ctx;
    public CollectionRepo(ITenantContext ctx) => _ctx = ctx;

    public void Run(CustomCollection collection)
    {
        collection.Query(""SELECT * FROM items"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_TenantAwareRepository_VariableNamedTargetWithoutConnOrDb_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class TargetVariableRepo
{
    private readonly ITenantContext _ctx;
    public TargetVariableRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection target)
    {
        await target.QueryAsync(""SELECT * FROM users"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_AnonymousObjectWithInferredTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InferredTenantRepo
{
    private readonly ITenantContext _ctx;
    public InferredTenantRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection connection)
    {
        string TenantId = ""tenant-1"";
        await connection.QueryAsync(""SELECT * FROM users"", new { TenantId });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_InvocationWithoutMemberAccess_NoDiagnostic()
    {
        var source = @"
public class LocalInvocationClass
{
    public void Test()
    {
        Query();
    }

    private void Query() {}
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_NonDapperMethodOnConnection_NoDiagnostic()
    {
        var source = @"
using System.Data;
using EricksonLopez.MultiTenancy;

public class ConnectionHelper
{
    private readonly ITenantContext _ctx;
    public ConnectionHelper(ITenantContext ctx) => _ctx = ctx;

    public void OpenConn(IDbConnection connection)
    {
        connection.Open();
        connection.Close();
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ITenantInfo")]
    [InlineData("TenantInfo")]
    [InlineData("TenantId")]
    public async Task ELMT003_TenantAwareViaDifferentFieldTypes_EmitsDiagnostic(string typeName)
    {
        var source = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CustomTenantRepo
{{
    private readonly {typeName} _tenantInfo;

    public async Task QueryAsync(IDbConnection connection)
    {{
        await connection.QueryAsync(""SELECT * FROM users"");
    }}
}}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Theory]
    [InlineData("ITenantInfo")]
    [InlineData("TenantInfo")]
    [InlineData("TenantId")]
    public async Task ELMT003_TenantAwareViaDifferentPropertyTypes_EmitsDiagnostic(string typeName)
    {
        var source = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CustomPropRepo
{{
    public {typeName} TenantRef {{ get; set; }}

    public async Task QueryAsync(IDbConnection connection)
    {{
        await connection.QueryAsync(""SELECT * FROM users"");
    }}
}}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Theory]
    [InlineData("ITenantInfo")]
    [InlineData("TenantInfo")]
    [InlineData("TenantId")]
    public async Task ELMT003_TenantAwareViaConstructorParameter_EmitsDiagnostic(string typeName)
    {
        var source = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CustomCtorRepo
{{
    public CustomCtorRepo({typeName} tenantParam, int other) {{}}

    public async Task QueryAsync(IDbConnection connection)
    {{
        await connection.QueryAsync(""SELECT * FROM users"");
    }}
}}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Theory]
    [InlineData("ITenantInfo")]
    [InlineData("TenantInfo")]
    [InlineData("TenantId")]
    public async Task ELMT003_TenantAwareViaMethodParameter_EmitsDiagnostic(string typeName)
    {
        var source = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class MethodParamRepo
{{
    public async Task QueryAsync(IDbConnection connection, {typeName} tenantRef)
    {{
        await connection.QueryAsync(""SELECT * FROM users"");
    }}
}}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_ClassWithDefaultConstructorAndNonTenantParams_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;

public class PlainRepo
{
    public PlainRepo() {}
    public PlainRepo(string connString, int timeout) {}

    public async Task QueryAsync(IDbConnection connection, int userId)
    {
        await connection.QueryAsync(""SELECT * FROM users WHERE id = @userId"", new { userId });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_AnonymousObjectWithMixedCaseTenantId_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class MixedCaseRepo
{
    private readonly ITenantContext _ctx;
    public MixedCaseRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM users"", new { TENANTID = ""t-1"" });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_QueryWithExpressionContainingTenantIdDirectly_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class DirectTenantIdRepo
{
    private readonly ITenantContext _ctx;
    public DirectTenantIdRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection connection)
    {
        await connection.QueryAsync(""SELECT * FROM users"", (object)TenantId.New());
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT002_ClassWithStaticFieldOnly_NoDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class StaticCache
{
    private static ITenantContext? _staticCtx;
    public string Name { get; set; } = """";
    public void Clear() {}
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT002_ClassWithNonTenantInstanceFields_NoDiagnostic()
    {
        var source = @"
public class DataCache
{
    private readonly string _cacheKey;
    private int _hitCount;

    public DataCache(string cacheKey)
    {
        _cacheKey = cacheKey;
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_SqlMapperDirectCall_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class SqlMapperRepo
{
    private readonly ITenantContext _ctx;
    public SqlMapperRepo(ITenantContext ctx) => _ctx = ctx;

    public void Run(IDbConnection connection)
    {
        SqlMapper.Query(connection, ""SELECT * FROM users"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_NonTenantMethodWithNonTenantParams_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;

public class HelperService
{
    public async Task RunAsync(IDbConnection db, int id, string name)
    {
        await db.QueryAsync(""SELECT * FROM users WHERE id = @id"", new { id });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_NonDbReceiverWithDbName_EmitsDiagnostic()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class CustomExecutor
{
    public void Query(string sql) {}
}

public class DynamicDbRepo
{
    private readonly ITenantContext _ctx;
    public DynamicDbRepo(ITenantContext ctx) => _ctx = ctx;

    public void Run(CustomExecutor db)
    {
        db.Query(""SELECT * FROM users"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_UnresolvedExpressionType_FallsBackToIdentifierHeuristic()
    {
        var source = @"
public class UnresolvedRepo
{
    public void Run()
    {
        conn.Query(""SELECT 1"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source, includeReferences: false);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_UndefinedParameterType_NoDiagnostic()
    {
        var source = @"
using System.Data;

public class UndefinedParamRepo
{
    public void Run(IDbConnection db, MissingTypeParam invalid)
    {
        db.Query(""SELECT 1"", new { id = 1 });
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source, includeReferences: false);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_ScriptSource_NoDiagnostic()
    {
        var source = @"
using System.Data;
using Dapper;

IDbConnection db = null!;
db.Query(""SELECT 1"");
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source, includeReferences: true, isScript: true);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_NamespaceReceiver_FallsBackToIdentifier()
    {
        var source = @"
using System.Data;
using EricksonLopez.MultiTenancy;

public class NamespaceRepo
{
    private readonly ITenantContext _ctx;
    public NamespaceRepo(ITenantContext ctx) => _ctx = ctx;

    public void Run()
    {
        System.Data.Query(""SELECT 1"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_SemanticDbConnectionReceiver_NamedSessionWithoutHeuristic_EmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class SessionRepo
{
    private readonly ITenantContext _tenantContext;
    private readonly IDbConnection _session;

    public SessionRepo(ITenantContext tenantContext, IDbConnection session)
    {
        _tenantContext = tenantContext;
        _session = session;
    }

    public async Task GetInvoicesAsync()
    {
        await _session.QueryAsync(""SELECT * FROM invoices"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT004_PostgresSuperuserConnectionString_ReportsDiagnostic()
    {
        var source = @"
public class DbConfig
{
    public const string Connection = ""Host=localhost;Database=myapp;User Id=postgres;Password=secret"";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT004");
        diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Connection string contains superuser credential 'postgres', which bypasses multi-tenant Row-Level Security isolation");
        diagnostics[0].Descriptor.Title.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Do not use database superuser accounts in multi-tenant connection strings");
        diagnostics[0].Descriptor.Description.ToString(System.Globalization.CultureInfo.InvariantCulture).Should().Be("Database superuser accounts (such as 'postgres', 'sa', 'root') bypass PostgreSQL Row-Level Security (BYPASSRLS) and SQL Server session context isolation. Multi-tenant applications must use non-superuser accounts.");
        diagnostics[0].Descriptor.HelpLinkUri.Should().Be("https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt004.md");
    }

    [Fact]
    public async Task ELMT004_SqlServerSuperuserConnectionString_ReportsDiagnostic()
    {
        var source = @"
public class DbConfig
{
    public const string Connection = ""Server=localhost;Database=myapp;User Id=sa;Password=secret"";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT004");
    }

    [Fact]
    public async Task ELMT004_ApplicationUserConnectionString_NoDiagnostic()
    {
        var source = @"
public class DbConfig
{
    public const string Connection = ""Host=localhost;Database=myapp;User Id=app_tenant_user;Password=secret"";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT004_NonConnectionStringLiteral_NoDiagnostic()
    {
        var source = @"
public class OtherConfig
{
    public const string Message = ""Welcome to our tenant application!"";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    // ─────────────────────────────────────────────────────────
    // ELMT001: TenantContextStaticFieldCodeFixProvider Tests
    // ─────────────────────────────────────────────────────────

    [Fact]
    public void ELMT001_CodeFixProvider_Properties_AreConfiguredCorrectly()
    {
        var provider = new TenantContextStaticFieldCodeFixProvider();
        provider.FixableDiagnosticIds.Should().ContainSingle().Which.Should().Be("ELMT001");
        provider.GetFixAllProvider().Should().NotBeNull();
    }

    [Fact]
    public async Task ELMT001_CodeFix_RemovesStaticModifier()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderService
{
    private static ITenantContext _staticContext;
}
";
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(coreAssemblyPath, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TenantId).Assembly.Location),
        };
#pragma warning restore IL3000

        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var compilation = CSharpCompilation.Create("TestAssembly", new[] { syntaxTree }, references, compilationOptions);
        var analyzer = new TenantContextStaticFieldAnalyzer();
        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer));
        var diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT001");

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddMetadataReferences(projectId, references)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostics[0], (a, _) => actions.Add(a), CancellationToken.None);

        var provider = new TenantContextStaticFieldCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().ContainSingle();
        actions[0].Title.Should().Be("Remove static modifier from tenant context field");
        actions[0].EquivalenceKey.Should().Be("Remove static modifier from tenant context field");

        var operations = await actions[0].GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDoc = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDoc.GetTextAsync()).ToString();

        changedText.Should().NotContain("static ITenantContext");
        changedText.Should().Contain("private ITenantContext _staticContext;");
    }

    [Fact]
    public async Task ELMT001_CodeFix_NonFieldDiagnostic_DoesNotRegisterCodeFix()
    {
        var source = "public class OrderService {}";
        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;
        var syntaxTree = await document.GetSyntaxTreeAsync();
        var descriptor = new TenantContextStaticFieldAnalyzer().SupportedDiagnostics[0];
        var diagnostic = Diagnostic.Create(descriptor, Location.Create(syntaxTree!, new Microsoft.CodeAnalysis.Text.TextSpan(0, 5)), "Field", "OrderService", "ITenantContext");

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None);
        var provider = new TenantContextStaticFieldCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT001_CodeFix_NonStaticFieldDiagnostic_ReturnsDocumentUnchanged()
    {
        var source = @"
using EricksonLopez.MultiTenancy;

public class OrderService
{
    private ITenantContext _instanceContext;
}
";
        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;
        var syntaxTree = (await document.GetSyntaxTreeAsync())!;
        var descriptor = new TenantContextStaticFieldAnalyzer().SupportedDiagnostics[0];
        var fieldToken = syntaxTree.GetRoot().DescendantTokens().First(t => t.ValueText == "_instanceContext");
        var diagnostic = Diagnostic.Create(descriptor, Location.Create(syntaxTree, fieldToken.Span), "Field", "_instanceContext", "ITenantContext");

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None);
        var provider = new TenantContextStaticFieldCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().ContainSingle();
        var operations = await actions[0].GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDoc = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDoc.GetTextAsync()).ToString();

        changedText.Should().Be(source);
    }

    // ─────────────────────────────────────────────────────────
    // ELMT004: Additional Superuser Connection String Tests
    // ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ELMT004_ShortOrWhitespaceString_NoDiagnostic()
    {
        var source = @"
public class DbConfig
{
    public const string Short = ""Host=x;"";
    public const string Spaces = ""             "";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT004_SuperuserWithoutTrailingSemicolon_ReportsDiagnostic()
    {
        var source = @"
public class DbConfig
{
    public const string Connection = ""Server=localhost;Database=myapp;User Id=postgres"";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT004");
    }

    [Fact]
    public async Task ELMT004_VariousSuperuserFormats_ReportsDiagnostic()
    {
        var source = @"
public class DbConfig
{
    public const string Conn1 = ""Server=localhost;Database=mydb;uid=root;Password=secret"";
    public const string Conn2 = ""Server=localhost;Database=mydb;username=postgres;Password=secret"";
    public const string Conn3 = ""Server=localhost;Database=mydb;user=sa;Password=secret"";
}
";
        var diagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), source);
        diagnostics.Should().HaveCount(3);
    }

    // ─────────────────────────────────────────────────────────
    // ELMT003: Additional Dapper Query Without Tenant Tests
    // ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ELMT003_InterfaceExtendingIDbConnection_ReportsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public interface ICustomAppSession : IDbConnection
{
}

public class CustomSessionRepo
{
    private readonly ITenantContext _ctx;
    public CustomSessionRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(ICustomAppSession session)
    {
        await session.QueryAsync(""SELECT 1"");
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_VariableAssignment_WithTenant_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class AssignedRepo
{
    private readonly ITenantContext _ctx;
    public AssignedRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        object p = null!;
        p = new { TenantId = _ctx.Tenant.Id };
        await db.QueryAsync(""SELECT 1"", p);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_StaticMethodWithTenant_ConfiguringVariable_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public static class ParameterHelper
{
    public static void WithTenant(object param) {}
}

public class StaticHelperRepo
{
    private readonly ITenantContext _ctx;
    public StaticHelperRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        var p = new object();
        ParameterHelper.WithTenant(p);
        await db.QueryAsync(""SELECT 1"", p);
    }
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_LocalMethodWithTenant_ConfiguringVariable_NoDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class LocalHelperRepo
{
    private readonly ITenantContext _ctx;
    public LocalHelperRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        var p = new object();
        WithTenant(p);
        await db.QueryAsync(""SELECT 1"", p);
    }

    private void WithTenant(object param) {}
}
";
        var diagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), source);
        diagnostics.Should().BeEmpty();
    }

    // ─────────────────────────────────────────────────────────
    // ELMT003: CodeFix Provider & .editorconfig Custom Discriminators
    // ─────────────────────────────────────────────────────────

    private sealed class CustomAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _options;

        public CustomAnalyzerConfigOptionsProvider(IDictionary<string, string> options)
        {
            _options = new DictionaryAnalyzerConfigOptions(options);
        }

        public override AnalyzerConfigOptions GlobalOptions => _options;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;

        private sealed class DictionaryAnalyzerConfigOptions : AnalyzerConfigOptions
        {
            private readonly IDictionary<string, string> _options;

            public DictionaryAnalyzerConfigOptions(IDictionary<string, string> options)
            {
                _options = options;
            }

            public override bool TryGetValue(string key, out string value)
            {
                return _options.TryGetValue(key, out value!);
            }
        }
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzerWithOptionsAsync(
        DiagnosticAnalyzer analyzer,
        string source,
        IDictionary<string, string> options)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(coreAssemblyPath, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(System.Data.IDbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Data.Common.DbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TenantId).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(global::Dapper.SqlMapper).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location),
        };
#pragma warning restore IL3000

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var optionsProvider = new CustomAnalyzerConfigOptionsProvider(options);
        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, optionsProvider);
        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer), analyzerOptions);
        return await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Fact]
    public void ELMT003_CodeFixProvider_Properties_AreConfiguredCorrectly()
    {
        var provider = new DapperWithoutTenantCodeFixProvider();
        provider.FixableDiagnosticIds.Should().ContainSingle().Which.Should().Be("ELMT003");
        provider.GetFixAllProvider().Should().NotBeNull();
    }

    [Fact]
    public async Task ELMT003_CodeFix_WrapsDynamicParameters_WithTenant()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepo
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection db)
    {
        var p = new DynamicParameters();
        await db.QueryAsync(""SELECT * FROM invoices"", p);
    }
}
";
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(coreAssemblyPath, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(System.Data.IDbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Data.Common.DbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TenantId).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(global::Dapper.SqlMapper).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location),
        };
#pragma warning restore IL3000

        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var compilation = CSharpCompilation.Create("TestAssembly", new[] { syntaxTree }, references, compilationOptions);
        var analyzer = new DapperWithoutTenantAnalyzer();
        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer));
        var diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddMetadataReferences(projectId, references)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostics[0], (a, _) => actions.Add(a), CancellationToken.None);

        var provider = new DapperWithoutTenantCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().Contain(a => a.Title == "Wrap parameters with .WithTenant(tenantContext)");
        var action = actions.First(a => a.Title == "Wrap parameters with .WithTenant(tenantContext)");
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDoc = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDoc.GetTextAsync()).ToString();

        changedText.Should().Contain("p.WithTenant(_tenantContext)");
    }

    [Fact]
    public async Task ELMT003_CodeFix_AnonymousObject_AddsTenantParameter()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepo
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection db)
    {
        await db.QueryAsync(""SELECT * FROM invoices"", new { Status = ""Pending"" });
    }
}
";
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(coreAssemblyPath, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(System.Data.IDbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Data.Common.DbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TenantId).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(global::Dapper.SqlMapper).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location),
        };
#pragma warning restore IL3000

        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var compilation = CSharpCompilation.Create("TestAssembly", new[] { syntaxTree }, references, compilationOptions);
        var analyzer = new DapperWithoutTenantAnalyzer();
        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer));
        var diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddMetadataReferences(projectId, references)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostics[0], (a, _) => actions.Add(a), CancellationToken.None);

        var provider = new DapperWithoutTenantCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().Contain(a => a.Title == "Add tenant parameter to anonymous object");
        var action = actions.First(a => a.Title == "Add tenant parameter to anonymous object");
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDoc = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDoc.GetTextAsync()).ToString();

        changedText.Should().Contain("TenantId = _tenantContext.RequiredTenant.Id.Value");
    }

    [Fact]
    public async Task ELMT003_CodeFix_QueryWithoutParams_AddsCreateTenantParameters()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceRepo
{
    private readonly ITenantContext _tenantContext;
    public InvoiceRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetInvoicesAsync(IDbConnection db)
    {
        await db.QueryAsync(""SELECT * FROM invoices"");
    }
}
";
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(coreAssemblyPath, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(System.Data.IDbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Data.Common.DbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TenantId).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(global::Dapper.SqlMapper).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location),
        };
#pragma warning restore IL3000

        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var compilation = CSharpCompilation.Create("TestAssembly", new[] { syntaxTree }, references, compilationOptions);
        var analyzer = new DapperWithoutTenantAnalyzer();
        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer));
        var diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddMetadataReferences(projectId, references)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostics[0], (a, _) => actions.Add(a), CancellationToken.None);

        var provider = new DapperWithoutTenantCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().ContainSingle();
        actions[0].Title.Should().Be("Wrap parameters with .WithTenant(tenantContext)");
        var operations = await actions[0].GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDoc = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDoc.GetTextAsync()).ToString();

        changedText.Should().Contain("_tenantContext.CreateTenantParameters()");
    }

    [Fact]
    public async Task ELMT003_CodeFix_NonDapperDiagnostic_DoesNotRegisterCodeFix()
    {
        var source = "public class OrderService {}";
        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;
        var syntaxTree = await document.GetSyntaxTreeAsync();
        var descriptor = new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0];
        var diagnostic = Diagnostic.Create(descriptor, Location.Create(syntaxTree!, new Microsoft.CodeAnalysis.Text.TextSpan(0, 5)), "QueryAsync", "OrderService");

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None);
        var provider = new DapperWithoutTenantCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        actions.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_CodeFix_MethodParameterTenantContext_ResolvesParameterName()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class StandaloneRepo
{
    public async Task ProcessInvoicesAsync(IDbConnection db, ITenantContext ctx)
    {
        var p = new DynamicParameters();
        await db.QueryAsync(""SELECT * FROM invoices"", p);
    }
}
";
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
#pragma warning disable IL3000
        var coreAssemblyPath = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(coreAssemblyPath, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(typeof(System.Data.IDbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Data.Common.DbConnection).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TenantId).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(global::Dapper.SqlMapper).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location),
        };
#pragma warning restore IL3000

        var compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var compilation = CSharpCompilation.Create("TestAssembly", new[] { syntaxTree }, references, compilationOptions);
        var analyzer = new DapperWithoutTenantAnalyzer();
        var compilationWithAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer));
        var diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "TestProject", "TestProject", LanguageNames.CSharp)
            .AddMetadataReferences(projectId, references)
            .AddDocument(documentId, "Test.cs", source);
        var document = solution.GetDocument(documentId)!;

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostics[0], (a, _) => actions.Add(a), CancellationToken.None);

        var provider = new DapperWithoutTenantCodeFixProvider();
        await provider.RegisterCodeFixesAsync(context);

        var action = actions.First(a => a.Title == "Wrap parameters with .WithTenant(tenantContext)");
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDoc = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDoc.GetTextAsync()).ToString();

        changedText.Should().Contain("p.WithTenant(ctx)");
    }

    [Fact]
    public async Task ELMT003_EditorConfig_CustomAnonymousObjectParameter_SuppressesDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class AccountRepo
{
    private readonly ITenantContext _ctx;
    public AccountRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        await db.QueryAsync(""SELECT 1"", new { AccountId = 123 });
    }
}
";
        var options = new Dictionary<string, string>
        {
            [DapperWithoutTenantAnalyzer.TenantParameterNamesConfigKey] = "AccountId, OrgId"
        };
        var diagnostics = await RunAnalyzerWithOptionsAsync(new DapperWithoutTenantAnalyzer(), source, options);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_EditorConfig_CustomDynamicParametersAdd_SuppressesDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class OrgRepo
{
    private readonly ITenantContext _ctx;
    public OrgRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        var p = new DynamicParameters();
        p.Add(""org_id"", 456);
        await db.QueryAsync(""SELECT 1"", p);
    }
}
";
        var options = new Dictionary<string, string>
        {
            [DapperWithoutTenantAnalyzer.TenantParameterNamesConfigKey] = "AccountId;org_id"
        };
        var diagnostics = await RunAnalyzerWithOptionsAsync(new DapperWithoutTenantAnalyzer(), source, options);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_EditorConfig_CaseInsensitiveMatching_SuppressesDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CaseRepo
{
    private readonly ITenantContext _ctx;
    public CaseRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        await db.QueryAsync(""SELECT 1"", new { companyid = 789 });
    }
}
";
        var options = new Dictionary<string, string>
        {
            [DapperWithoutTenantAnalyzer.TenantParameterNamesConfigKey] = "CompanyId"
        };
        var diagnostics = await RunAnalyzerWithOptionsAsync(new DapperWithoutTenantAnalyzer(), source, options);
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ELMT003_EditorConfig_UnrelatedParameterName_StillEmitsDiagnostic()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class UnrelatedRepo
{
    private readonly ITenantContext _ctx;
    public UnrelatedRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        await db.QueryAsync(""SELECT 1"", new { CustomerId = 123 });
    }
}
";
        var options = new Dictionary<string, string>
        {
            [DapperWithoutTenantAnalyzer.TenantParameterNamesConfigKey] = "AccountId, OrgId"
        };
        var diagnostics = await RunAnalyzerWithOptionsAsync(new DapperWithoutTenantAnalyzer(), source, options);
        diagnostics.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ELMT003_EditorConfig_DefaultNames_StillWorkWithCustomConfig()
    {
        var source = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class DefaultRepo
{
    private readonly ITenantContext _ctx;
    public DefaultRepo(ITenantContext ctx) => _ctx = ctx;

    public async Task RunAsync(IDbConnection db)
    {
        await db.QueryAsync(""SELECT 1"", new { TenantId = 999 });
    }
}
";
        var options = new Dictionary<string, string>
        {
            [DapperWithoutTenantAnalyzer.TenantParameterNamesConfigKey] = "CustomId"
        };
        var diagnostics = await RunAnalyzerWithOptionsAsync(new DapperWithoutTenantAnalyzer(), source, options);
        diagnostics.Should().BeEmpty();
    }

    // ─────────────────────────────────────────────────────────
    // Adversarial Verification Suite: MT-ADV-046 .. MT-ADV-049
    // ─────────────────────────────────────────────────────────

    private static async Task<(string ChangedText, ImmutableArray<Diagnostic> CompilerErrors, ImmutableArray<Diagnostic> PostFixAnalyzerDiagnostics)> ApplyCodeFixAndCompileAsync(
        DiagnosticAnalyzer analyzer,
        CodeFixProvider codeFixProvider,
        string source,
        string? expectedActionTitle = null)
    {
        var references = GetStandardReferences();
        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable);

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var solution = workspace.CurrentSolution
            .AddProject(projectId, "AdversarialTestProject", "AdversarialTestProject", LanguageNames.CSharp)
            .WithProjectCompilationOptions(projectId, compilationOptions)
            .WithProjectParseOptions(projectId, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest))
            .AddMetadataReferences(projectId, references)
            .AddDocument(documentId, "Test.cs", source);

        var project = solution.GetProject(projectId)!;
        var initialCompilation = (await project.GetCompilationAsync())!;
        var analyzerDiagnostics = await initialCompilation
            .WithAnalyzers(ImmutableArray.Create(analyzer))
            .GetAnalyzerDiagnosticsAsync();

        analyzerDiagnostics.Should().NotBeEmpty("source must trigger target analyzer diagnostic before CodeFix");

        var document = solution.GetDocument(documentId)!;
        var actions = new List<CodeAction>();
        var fixContext = new CodeFixContext(document, analyzerDiagnostics[0], (a, _) => actions.Add(a), CancellationToken.None);
        await codeFixProvider.RegisterCodeFixesAsync(fixContext);

        actions.Should().NotBeEmpty("CodeFixProvider must register at least one CodeAction");
        var selectedAction = expectedActionTitle is null
            ? actions[0]
            : actions.Single(a => a.Title == expectedActionTitle);

        var operations = await selectedAction.GetOperationsAsync(CancellationToken.None);
        var changedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var changedDocument = changedSolution.GetDocument(documentId)!;
        var changedText = (await changedDocument.GetTextAsync()).ToString();

        var postCompilation = (await changedDocument.Project.GetCompilationAsync())!;
        var compilerErrors = postCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();

        var postAnalyzerDiagnostics = await postCompilation
            .WithAnalyzers(ImmutableArray.Create(analyzer))
            .GetAnalyzerDiagnosticsAsync();

        return (changedText, compilerErrors, postAnalyzerDiagnostics);
    }

    [Fact]
    public async Task MT_ADV_046_ELMT001_StaticAutoProperty_MultiPlane_And_LeadingTriviaPreservation_CompilesCleanly()
    {
        var propSource = @"
using EricksonLopez.MultiTenancy;

public class MultiPlaneHolder
{
    /// <summary>Active multi-plane execution context.</summary>
    static IMultiPlaneContext? Plane { get; set; }
}
";
        var propDiagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), propSource);
        propDiagnostics.Should().ContainSingle(d => d.Id == "ELMT001");
        var propMessage = propDiagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        propMessage.Should().StartWith("Property 'Plane' is static");
        propMessage.Should().NotContain("k__BackingField");

        var (changedPropText, propCompilerErrors, postPropDiagnostics) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            propSource,
            "Remove static modifier from tenant context property");

        propCompilerErrors.Should().BeEmpty();
        postPropDiagnostics.Should().BeEmpty();
        changedPropText.Should().Contain("    /// <summary>Active multi-plane execution context.</summary>");
        changedPropText.Should().Contain("    IMultiPlaneContext? Plane { get; set; }");

        var fieldLeadingStaticSource = @"
using EricksonLopez.MultiTenancy;

public class LeadingStaticFieldHolder
{
    /// <summary>Scoped organization context.</summary>
    static readonly IOrganizationContext? _orgContext;
}
";
        var (changedFieldText, fieldCompilerErrors, postFieldDiagnostics) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            fieldLeadingStaticSource,
            "Remove static modifier from tenant context field");

        fieldCompilerErrors.Should().BeEmpty();
        postFieldDiagnostics.Should().BeEmpty();
        changedFieldText.Should().Contain("    /// <summary>Scoped organization context.</summary>");
        changedFieldText.Should().Contain("    readonly IOrganizationContext? _orgContext;");
    }

    [Fact]
    public async Task MT_ADV_046_ELMT001_DetectsAllScopedContexts_And_ExcludesImmutableSeedsAndGenericStores()
    {
        var positiveSource = @"
using System;
using System.Collections.Generic;
using EricksonLopez.MultiTenancy;

public sealed class WorkspaceScope : ITenantContext
{
    public ITenantInfo? Tenant => null;
    public bool IsResolved => false;
    public TenantResolutionSource Source => TenantResolutionSource.None;
}

public class LeakCatalog
{
    private static IMultiPlaneContext? _plane;
    private static MultiPlaneExecutionContext? _concretePlane;
    private static IMultiPlaneContextAccessor? _planeAccessor;
    private static ICompanyContext? _company;
    private static IBranchContext? _branch;
    private static IOrganizationContext? _organization;
    private static WorkspaceScope? _customImpl;
    public static ITenantContext? Current { get; set; }
}
";
        var positiveDiagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), positiveSource);
        positiveDiagnostics.Where(d => d.Id == "ELMT001").Should().HaveCount(8);

        var negativeSource = @"
using System;
using System.Collections.Concurrent;
using EricksonLopez.MultiTenancy;

public class SafeStaticCatalog
{
    public static readonly TenantId AcmeSeedId = TenantId.Create(Guid.Empty);
    private static readonly ITenantStore<TenantInfo>? _tenantStore;
    private static readonly ConcurrentDictionary<TenantId, string> _perTenantMap = new();
}
";
        var negativeDiagnostics = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), negativeSource);
        negativeDiagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task MT_ADV_047_ELMT002_DetectsPrimaryConstructors_HostedServices_And_DiSingletonRegistrations()
    {
        var positiveSource = @"
using System;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

public interface IHostedService
{
    Task StartAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct);
}

public abstract class BackgroundService : IHostedService
{
    public virtual Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public virtual Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}

public class PrimaryConstructorCache(ITenantContext ctx)
{
    public ITenantInfo? Current => ctx.Tenant;
}

public class CtorOnlyReportWorker
{
    private readonly Guid _snapshotId;
    public CtorOnlyReportWorker(IMultiPlaneContext plane) => _snapshotId = plane.TenantId.Value;
}

public class OutboxDispatcher : BackgroundService
{
    private readonly IOrganizationContext _organizationContext;
    public OutboxDispatcher(IOrganizationContext organizationContext) => _organizationContext = organizationContext;
}

public interface IInvoiceExporter { }

public class InvoiceExporter : IInvoiceExporter
{
    private readonly ICompanyContext _companyContext;
    public InvoiceExporter(ICompanyContext companyContext) => _companyContext = companyContext;
}

public static class DiBootstrap
{
    public static void Configure(IServiceCollection services)
    {
        services.AddSingleton<InvoiceExporter>();
        services.TryAddSingleton<IInvoiceExporter, InvoiceExporter>();
        services.AddKeyedSingleton<IInvoiceExporter, InvoiceExporter>(""primary"");
        services.Add(ServiceDescriptor.Singleton<IInvoiceExporter, InvoiceExporter>());
        services.AddSingleton(typeof(IInvoiceExporter), typeof(InvoiceExporter));
        services.AddSingleton<IInvoiceExporter>(sp => new InvoiceExporter(sp.GetRequiredService<ICompanyContext>()));
    }
}
";
        var positiveDiagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), positiveSource);
        positiveDiagnostics.Where(d => d.Id == "ELMT002").Should().HaveCountGreaterThanOrEqualTo(9);

        var negativeSource = @"
using System.Collections.Concurrent;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public class SafeJobRunnerWorker(ITenantScopeFactory scopeFactory, ITenantStore<TenantInfo> tenantStore)
{
    private readonly ConcurrentDictionary<TenantId, string> _state = new();
    public ITenantScopeFactory Factory => scopeFactory;
    public ITenantStore<TenantInfo> Store => tenantStore;
}

public static class SafeDiRegistration
{
    public static void Configure(IServiceCollection services)
    {
        services.AddSingleton<IMultiPlaneContextAccessor, AmbientMultiPlaneContextAccessor>();
        services.AddSingleton<ITenantStore<TenantInfo>, InMemoryTenantStore<TenantInfo>>();
    }
}
";
        var negativeDiagnostics = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), negativeSource);
        negativeDiagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task MT_ADV_048_ELMT003_SqlMapperIndexing_MultiPlaneHelpers_And_CodeFixZeroCompilerErrors()
    {
        // 1. Static SqlMapper.* positional indexing & string-literal bypass protection
        var sqlMapperBypassAttempt = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class AuditRepository
{
    private readonly ITenantContext _tenantContext;
    public AuditRepository(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task RunAsync(IDbConnection conn)
    {
        await SqlMapper.QueryAsync<int>(conn, ""SELECT id FROM tenant_orders"");
        await conn.QuerySingleOrDefaultAsync<int>(""SELECT id FROM orders WHERE tag = @Tag"", new { Tag = ""tenant-signup"" });
    }
}
";
        var bypassDiagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), sqlMapperBypassAttempt);
        bypassDiagnostics.Where(d => d.Id == "ELMT003").Should().HaveCount(2);

        // 2. Multi-plane & Organization Dapper extensions produce 0 false positives
        var multiPlaneCleanSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public class MultiPlaneRepository(IMultiPlaneContext plane, IOrganizationContext org, ICompanyContext company)
{
    public async Task RunAsync(IDbConnection conn)
    {
        await SqlMapper.QueryAsync<int>(conn, ""SELECT 1"", plane.CreateMultiPlaneParameters());
        var dp1 = new DynamicParameters().WithMultiPlaneContext(plane);
        await conn.QuerySingleOrDefaultAsync<int>(""SELECT 1"", dp1);
        var dp2 = new DynamicParameters().WithOrganization(org);
        await conn.QueryAsync<int>(""SELECT 1"", dp2);
        await conn.ExecuteAsync(""UPDATE t SET x = 1"", company.CreateCompanyParameters());
    }
}
";
        var multiPlaneDiagnostics = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), multiPlaneCleanSource);
        multiPlaneDiagnostics.Should().BeEmpty();

        // 3. CodeFix A: Anonymous object rewrite emits RequiredTenant.Id.Value, offers no invalid .WithTenant, and compiles with 0 errors
        var anonCodeFixSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceAnonRepo(ITenantContext tenantCtx)
{
    public async Task GetAsync(IDbConnection db)
    {
        _ = await db.QuerySingleOrDefaultAsync<int>(""SELECT id FROM invoices WHERE status = @Status AND tenant_id = @TenantId"", new { Status = ""Open"" });
    }
}
";
        var (anonChangedText, anonErrors, anonPostAnalyzer) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            anonCodeFixSource,
            "Add tenant parameter to anonymous object");

        anonErrors.Should().BeEmpty();
        anonPostAnalyzer.Should().BeEmpty();
        anonChangedText.Should().Contain("TenantId = tenantCtx.RequiredTenant.Id.Value");

        // 4. CodeFix B: DynamicParameters without 'using EricksonLopez.MultiTenancy.Dapper;' adds using + .WithTenant and compiles with 0 errors
        var dpCodeFixSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class InvoiceDpRepo
{
    private readonly ITenantContext _tenantContext;
    public InvoiceDpRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetAsync(IDbConnection db)
    {
        var dp = new DynamicParameters();
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"", dp);
    }
}
";
        var (dpChangedText, dpErrors, dpPostAnalyzer) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            dpCodeFixSource,
            "Wrap parameters with .WithTenant(tenantContext)");

        dpErrors.Should().BeEmpty();
        dpPostAnalyzer.Should().BeEmpty();
        dpChangedText.Should().Contain("using EricksonLopez.MultiTenancy.Dapper;");
        dpChangedText.Should().Contain("dp.WithTenant(_tenantContext)");

        // 5. CodeFix C: Static SqlMapper.QueryAsync without param inserts CreateTenantParameters() at index 2 and compiles with 0 errors
        var sqlMapperCodeFixSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class SqlMapperFixRepo
{
    private readonly ITenantContext _tenantContext;
    public SqlMapperFixRepo(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public async Task GetAsync(IDbConnection db)
    {
        _ = await SqlMapper.QueryAsync<int>(db, ""SELECT id FROM invoices WHERE tenant_id = @TenantId"");
    }
}
";
        var (sqlMapperChangedText, sqlMapperErrors, sqlMapperPostAnalyzer) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            sqlMapperCodeFixSource,
            "Wrap parameters with .WithTenant(tenantContext)");

        sqlMapperErrors.Should().BeEmpty();
        sqlMapperPostAnalyzer.Should().BeEmpty();
        sqlMapperChangedText.Should().Contain("using EricksonLopez.MultiTenancy.Dapper;");
        sqlMapperChangedText.Should().Contain("_tenantContext.CreateTenantParameters()");
    }

    [Fact]
    public async Task MT_ADV_049_ELMT004_DetectsQuotedWhitespaceInterpolatedConcatenatedUriAndOracleSuperusers_WithoutSqlDmlFalsePositives()
    {
        var positiveSource = @"
public class SuperuserBypassCatalog
{
    private const string ConstAdmin = ""postgres"";

    public static void Configure(string host, string password)
    {
        var wsAndQuotes = ""Host = localhost; Database = app; User Id = 'postgres'; Password = secret"";
        var userNameAlias = ""Server=localhost;Database=app;User Name=\""sa\"";Password=secret"";
        var rawLiteral = """"""
            Host=localhost;Database=app;User Id=postgres;Password=secret
            """""";
        var concatenated = ""Host=localhost;Database=app;"" + ""User Id=postgres;Password=secret"";
        var interpolatedLiteralUser = $""Host={host};Database=app;User Id=postgres;Password={password}"";
        var interpolatedConstUser = $""Host={host};Database=app;User Id={ConstAdmin};Password={password}"";
        var pgUri = ""postgres://postgres:secret@localhost:5432/app"";
        var mysqlUri = ""mysql://root:secret@127.0.0.1:3306/app"";
        var oracleSys = ""Data Source=//localhost:1521/FREEPDB1;User Id=SYS;Password=secret"";
        var oracleSystem = ""Data Source=ora_db;User Id=system;Password=secret"";
    }
}
";
        var positiveDiagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), positiveSource);
        positiveDiagnostics.Where(d => d.Id == "ELMT004").Should().HaveCount(10);

        var negativeSource = @"
public class SafeQueriesAndConnections
{
    public static void Execute(string host, string runtimeUser)
    {
        const string Sql1 = ""SELECT root_cause, user_name FROM sales_audit"";
        const string Sql2 = ""SELECT 1 FROM audit_logs WHERE host = 'prod' AND user = 'root'"";
        const string KeyBoundary = ""Host=localhost;Database=app;EndUser=sa;User Id=tenant_app_role;Password=secret"";
        var interpolatedRuntimeUser = $""Host={host};Database=app;User Id={runtimeUser};Password=secret"";
    }
}
";
        var negativeDiagnostics = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), negativeSource);
        negativeDiagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task AnalyzersAndCodeFixes_ExtendedPermutations_MultiPlane_Company_CommandDefinition_SingletonForms_AndConcatenations()
    {
        // 1. ELMT003 + CodeFix with IMultiPlaneContext, ICompanyContext, ITenantContextAccessor, ITenantInfo, TenantId, named args, and null param
        var multiPlaneNullParamSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class MpFixRepo(IMultiPlaneContext mpCtx)
{
    public async Task GetAsync(IDbConnection db)
    {
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"", param: null);
    }
}
";
        var (mpText, mpErrs, mpDiags) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            multiPlaneNullParamSource,
            "Wrap parameters with .WithTenant(tenantContext)");
        mpErrs.Should().BeEmpty();
        mpDiags.Should().BeEmpty();
        mpText.Should().Contain("mpCtx.CreateMultiPlaneParameters()");

        var companyNamedPrecedingSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public class CoFixRepo
{
    public ICompanyContext CoCtx { get; set; } = null!;

    public async Task GetAsync(IDbConnection db)
    {
        _ = await db.QueryAsync<int>(sql: ""SELECT id FROM invoices WHERE company_id = @CompanyId"", commandTimeout: 15);
    }
}
";
        var (coText, coErrs, coDiags) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            companyNamedPrecedingSource,
            "Wrap parameters with .WithTenant(tenantContext)");
        coErrs.Should().BeEmpty();
        coDiags.Should().BeEmpty();
        coText.Should().Contain("CoCtx.CreateCompanyParameters()");

        var companyWrapExprSource = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CoWrapRepo
{
    public async Task GetAsync(IDbConnection db, ICompanyContext coCtx, bool alt, DynamicParameters dp1, DynamicParameters dp2)
    {
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE company_id = @CompanyId"", param: alt ? dp1 : dp2);
    }
}
";
        var (coWrapText, coWrapErrs, coWrapDiags) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            companyWrapExprSource,
            "Wrap parameters with .WithTenant(tenantContext)");
        coWrapErrs.Should().BeEmpty();
        coWrapDiags.Should().BeEmpty();
        coWrapText.Should().Contain("(alt ? dp1 : dp2).WithRequiredCompany(coCtx)");

        // Anonymous object CodeFix across Accessor, ITenantInfo, TenantId, IMultiPlaneContext, and ICompanyContext
        foreach (var (paramDecl, expectedExpr) in new[]
        {
            ("ITenantContextAccessor acc", "TenantId = acc.TenantContext!.RequiredTenant.Id.Value"),
            ("ITenantInfo info", "TenantId = info.Id.Value"),
            ("TenantId tid", "TenantId = tid.Value"),
            ("IMultiPlaneContext mp", "TenantId = mp.TenantId.Value"),
            ("ICompanyContext co", "CompanyId = co.CompanyId")
        })
        {
            var anonSrc = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class AnonRepo
{{
    public async Task GetAsync(IDbConnection db, {paramDecl})
    {{
        _ = await db.QueryAsync<int>(""SELECT 1"", new {{ Id = 1 }});
    }}
}}
";
            var (anonFixed, anonErrs, _) = await ApplyCodeFixAndCompileAsync(
                new DapperWithoutTenantAnalyzer(),
                new DapperWithoutTenantCodeFixProvider(),
                anonSrc,
                "Add tenant parameter to anonymous object");
            anonErrs.Should().BeEmpty();
            anonFixed.Should().Contain(expectedExpr);
        }

        // CommandDefinition named/positional/variable forms in ELMT003
        var cmdDefSource = @"
using System;
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CmdDefCases
{
    public async Task RunAsync(IDbConnection db, TenantId tenantId)
    {
        async Task LocalHelper(ITenantContext localCtx)
        {
            _ = await db.QueryAsync<int>(new CommandDefinition(""SELECT id FROM invoices"", parameters: new { Id = 1 }));
        }

        await LocalHelper(null!);
        _ = await db.QueryAsync<int>(new CommandDefinition(""SELECT id FROM invoices"", new { Id = 1 }));
        _ = await db.QueryAsync<int>(new CommandDefinition(""SELECT id FROM invoices"", parameters: new { Id = 1, TenantId = tenantId.Value }));
    }
}
";
        var cmdDefDiags = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), cmdDefSource);
        cmdDefDiags.Where(d => d.Id == "ELMT003").Should().HaveCount(2);

        // 2. ELMT002 non-generic typeof, direct instance creation, lambda typeof resolution, and legitimate AmbientMultiPlaneContextAccessor registrations
        var elmt002Extended = @"
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public class ExternalCaptiveHolder
{
    public ExternalCaptiveHolder(object dep) { }
}

public static class DiSetup
{
    public static void Configure(IServiceCollection services)
    {
        services.AddSingleton(typeof(ITenantContext));
        services.AddSingleton(sp => new ExternalCaptiveHolder(sp.GetService(typeof(ITenantContext))!));
        services.AddSingleton<IMultiPlaneContextAccessor>(new AmbientMultiPlaneContextAccessor());
        services.AddSingleton(typeof(IMultiPlaneContextAccessor), typeof(AmbientMultiPlaneContextAccessor));
    }
}
";
        var elmt002Diags = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), elmt002Extended);
        elmt002Diags.Where(d => d.Id == "ELMT002").Should().HaveCount(2);

        // 3. ELMT004 parenthesized concatenation + interpolated + const + UTF-8 string literal
        var elmt004Extended = @"
using System;

public static class SuperuserExtended
{
    private const string RoleSegment = "";User Id=postgres;"";

    public static void Build(string host, string pwd)
    {
        var complexConcat = (""Host="" + host) + $"";Database=app"" + RoleSegment + (""Password="" + pwd);
        ReadOnlySpan<byte> utf8Super = ""Host=localhost;Database=app;User Id=sa;Password=secret""u8;
    }
}
";
        var elmt004Diags = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), elmt004Extended);
        elmt004Diags.Where(d => d.Id == "ELMT004").Should().HaveCount(2);

        // 4. Unreferenced (TypeKind.Error) & syntax fallback branches across ELMT001, ELMT002, ELMT003 + CodeFixes
        var elmt001Unref = @"
public class CustomHolder : ITenantContext
{
    public static readonly CustomHolder Empty = new CustomHolder();
    public static TenantId MutableId;
    public static readonly TenantId SafeReadonlyId;
    public static ITenantContext LeakedCtx;
}

public class TenantContext
{
    public static readonly ITenantContext Empty = null!;
}
";
        var elmt001UnrefDiags = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), elmt001Unref, includeReferences: false);
        elmt001UnrefDiags.Where(d => d.Id == "ELMT001").Should().HaveCount(2);

        var elmt002UnrefAndDirect = @"
using static Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public static class FakeFactory
{
    public static object Singleton() => new object();
}

public class ExternalCaptive2(ITenantContext ctx)
{
    public ITenantContext Ctx => ctx;
}

public static class DirectCallBootstrap
{
    public static void Configure(IServiceCollection services, ITenantContext ctx)
    {
        _ = FakeFactory.Singleton();
        AddSingleton<ITenantContext>(services);
        services.AddSingleton(new ExternalCaptive2(ctx));
    }
}
";
        var elmt002DirectDiags = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), elmt002UnrefAndDirect);
        elmt002DirectDiags.Where(d => d.Id == "ELMT002").Should().HaveCountGreaterThanOrEqualTo(2);

        var elmt002ErrorFallback = @"
public class UnrefCacheService
{
    private readonly ITenantContext _ctx;
    public static void Register(dynamic services)
    {
        services.AddSingleton<ITenantContext>();
    }
}
";
        var elmt002ErrDiags = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), elmt002ErrorFallback, includeReferences: false);
        elmt002ErrDiags.Where(d => d.Id == "ELMT002").Should().NotBeEmpty();

        // ELMT003 CodeFix inside EricksonLopez.MultiTenancy.Dapper namespace, zero-usings file, static/alias usings, and positional insertion
        var inDapperNsSource = @"
using Dapper;

namespace EricksonLopez.MultiTenancy.Dapper
{
    public class InNamespaceRepo
    {
        private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx;
        public InNamespaceRepo(EricksonLopez.MultiTenancy.ITenantContext ctx) => _ctx = ctx;

        public System.Threading.Tasks.Task GetAsync(System.Data.IDbConnection db) =>
            db.QueryAsync<int>(""SELECT id FROM invoices"", param: null);
    }
}
";
        var (inNsFixed, inNsErrs, _) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            inDapperNsSource,
            "Wrap parameters with .WithTenant(tenantContext)");
        inNsErrs.Should().BeEmpty();
        inNsFixed.Should().NotContain("using EricksonLopez.MultiTenancy.Dapper;");
        inNsFixed.Should().Contain("_ctx.CreateTenantParameters()");

        var staticAliasUsingSource = @"
using static System.Math;
using SysStr = System.String;
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class StaticAliasRepo
{
    private readonly ITenantContext _ctx;
    public StaticAliasRepo(ITenantContext ctx) => _ctx = ctx;

    public Task GetAsync(IDbConnection db) =>
        SqlMapper.QueryAsync<int>(db, ""SELECT id FROM invoices"", null, null, 15);
}
";
        var (saFixed, saErrs, _) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            staticAliasUsingSource,
            "Wrap parameters with .WithTenant(tenantContext)");
        saErrs.Should().BeEmpty();
        saFixed.Should().Contain("using EricksonLopez.MultiTenancy.Dapper;");
        saFixed.Should().Contain("_ctx.CreateTenantParameters()");

        // 5. Fallback syntax variable resolution in DapperWithoutTenantCodeFixProvider when semantic types are unresolved
        foreach (var (memberDecl, methodParamDecl, expectedVar) in new[]
        {
            ("private UnknownType _tenantField;", "", "_tenantField"),
            ("", "UnknownType methodCtx", "methodCtx"),
            ("public UnknownType PrimaryProp { get; set; } public UnknownType TenantProp { get; set; }", "", "TenantProp"),
            ("", "", "tenantContext")
        })
        {
            var unrefFixSrc = $@"
public class UnrefFixRepo
{{
    {memberDecl}
    public void Run(UnknownDb db{(string.IsNullOrEmpty(methodParamDecl) ? "" : ", " + methodParamDecl)})
    {{
        db.Query(""SELECT id FROM invoices"", new {{ Id = 1 }});
    }}
}}
";
            using var ws = new AdhocWorkspace();
            var proj = ws.AddProject("UnrefProj", LanguageNames.CSharp);
            var doc = ws.AddDocument(proj.Id, "Unref.cs", Microsoft.CodeAnalysis.Text.SourceText.From(unrefFixSrc));
            var root = (await doc.GetSyntaxRootAsync())!;
            var inv = root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var fakeDiag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], inv.GetLocation(), "Query");
            var actions = new List<CodeAction>();
            var fixProvider = new DapperWithoutTenantCodeFixProvider();
            _ = fixProvider.GetFixAllProvider();
            await fixProvider.RegisterCodeFixesAsync(new CodeFixContext(doc, fakeDiag, (a, _) => actions.Add(a), CancellationToken.None));
            actions.Should().ContainSingle();
            var ops = await actions[0].GetOperationsAsync(CancellationToken.None);
            ops.OfType<ApplyChangesOperation>().Single().Apply(ws, CancellationToken.None);
            var updatedText = (await ws.CurrentSolution.GetDocument(doc.Id)!.GetTextAsync()).ToString();
            updatedText.Should().Contain($"{expectedVar}.RequiredTenant.Id.Value");
        }

        // 6. Primary constructor unreferenced fallback, named-arg insertion at paramPosition, non-fixable DTO param, script mode, and local function inside non-tenant class
        var unrefPrimarySrc = @"
public class UnrefPrimaryRepo(UnknownType primaryTenantCtx)
{
    public void Run(UnknownDb db)
    {
        db.Query(""SELECT id FROM invoices"", new { Id = 1 });
    }
}
";
        using (var wsP = new AdhocWorkspace())
        {
            var projP = wsP.AddProject("UnrefP", LanguageNames.CSharp);
            var docP = wsP.AddDocument(projP.Id, "UnrefP.cs", Microsoft.CodeAnalysis.Text.SourceText.From(unrefPrimarySrc));
            var rootP = (await docP.GetSyntaxRootAsync())!;
            var invP = rootP.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var diagP = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], invP.GetLocation(), "Query");
            var actionsP = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(new CodeFixContext(docP, diagP, (a, _) => actionsP.Add(a), CancellationToken.None));
            var opsP = await actionsP[0].GetOperationsAsync(CancellationToken.None);
            opsP.OfType<ApplyChangesOperation>().Single().Apply(wsP, CancellationToken.None);
            (await wsP.CurrentSolution.GetDocument(docP.Id)!.GetTextAsync()).ToString().Should().Contain("primaryTenantCtx.RequiredTenant.Id.Value");
        }

        // Positional SQL followed by named commandTimeout: 15 (inserts named param: before commandTimeout) + zero-usings file
        var positionalThenNamedSrc = @"
public class ZeroUsingRepo
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx;
    public ZeroUsingRepo(EricksonLopez.MultiTenancy.ITenantContext ctx) => _ctx = ctx;

    public System.Threading.Tasks.Task GetAsync(System.Data.IDbConnection db) =>
        Dapper.SqlMapper.QueryAsync<int>(db, ""SELECT id FROM invoices"", commandTimeout: 15);
}
";
        var (ptnFixed, ptnErrs, _) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            positionalThenNamedSrc,
            "Wrap parameters with .WithTenant(tenantContext)");
        ptnErrs.Should().BeEmpty();
        ptnFixed.Should().Contain("param: _ctx.CreateTenantParameters()");

        // Local function with ITenantContext inside a class that is NOT tenant-aware + Dapper helper exemptions + DTO non-fixable param
        var localFnAndHelpersSrc = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public sealed class PlainDto { public int Id { get; set; } }

public class NonTenantOuterClass
{
    public async Task ExecuteAll(IDbConnection db, IMultiPlaneContext mp, ICompanyContext co)
    {
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"", mp.CreateMultiPlaneParameters());
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE company_id = @CompanyId"", co.CreateCompanyParameters());
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"", new DynamicParameters().WithMultiPlaneContext(mp));
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE company_id = @CompanyId"", new DynamicParameters().WithRequiredCompany(co));
    }

    public async Task OuterWithoutTenant(IDbConnection db)
    {
        async Task InnerTenantLocal(ITenantContext localTenant)
        {
            _ = await db.QueryAsync<int>(""SELECT id FROM invoices"", new PlainDto { Id = 5 });
        }

        await InnerTenantLocal(null!);
    }
}
";
        var localFnDiags = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), localFnAndHelpersSrc);
        localFnDiags.Where(d => d.Id == "ELMT003").Should().ContainSingle();

        // Initialize(null!) guards across analyzers & ELMT001 middle-comment static modifier removal
        Assert.Throws<ArgumentNullException>(() => new SuperuserConnectionStringAnalyzer().Initialize(null!));
        Assert.Throws<ArgumentNullException>(() => new TenantContextInSingletonAnalyzer().Initialize(null!));
        Assert.Throws<ArgumentNullException>(() => new DapperWithoutTenantAnalyzer().Initialize(null!));
        Assert.Throws<ArgumentNullException>(() => new TenantContextStaticFieldAnalyzer().Initialize(null!));

        var middleCommentStaticSrc = @"
using EricksonLopez.MultiTenancy;

public class CommentedStaticHolder
{
    private /* remark */ static readonly ITenantContext? _ctx;
}
";
        var (mcFixed, mcErrs, _) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            middleCommentStaticSrc,
            "Remove static modifier from tenant context field");
        mcErrs.Should().BeEmpty();
        mcFixed.Should().Contain("/* remark */");
        mcFixed.Should().NotContain("static");

        // 7. Additional analyzer & CodeFix branches: non-readonly commented static field/property, direct AddSingleton(...), static ctor, inheritance/exclusion chains, variable tracking
        var noReadonlyCommentFieldSrc = @"
using EricksonLopez.MultiTenancy;

public class CommentedNoReadonlyHolder
{
    private /* remark */ static ITenantContext? _ctx;
}
";
        var (nrcFixed, nrcErrs, _) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            noReadonlyCommentFieldSrc,
            "Remove static modifier from tenant context field");
        nrcErrs.Should().BeEmpty();
        nrcFixed.Should().Contain("/* remark */");

        var commentStaticPropSrc = @"
using EricksonLopez.MultiTenancy;

public class CommentedStaticPropHolder
{
    public /* remark */ static ITenantContext? Ctx { get; set; }
}
";
        var (cspFixed, cspErrs, _) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            commentStaticPropSrc,
            "Remove static modifier from tenant context property");
        cspErrs.Should().BeEmpty();
        cspFixed.Should().Contain("/* remark */");

        // Verify sentinel + custom ITenantContext inheritance hierarchy without sealed-type error
        var sentinelDiags = await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), @"
using EricksonLopez.MultiTenancy;

public class MultiPlaneExecutionContext
{
    public static IMultiPlaneContext Empty => null!;
    public static string NonTenantStaticProp => ""ok"";
}
");
        sentinelDiags.Where(d => d.Id == "ELMT001").Should().BeEmpty();

        var elmt002DeepBranches = @"
using static Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public class CustomTenantBase : ITenantContext
{
    public ITenantInfo? Tenant => null;
    public ITenantInfo RequiredTenant => null!;
    public bool IsResolved => false;
    public TenantResolutionSource Source => TenantResolutionSource.None;
}

public class CustomTenantDerived : CustomTenantBase { }

public class CaptiveWithStaticCtor
{
    static CaptiveWithStaticCtor() { }
    public CaptiveWithStaticCtor(int retries, string label, CustomTenantDerived badSub) { }
}

public static class UnqualifiedCalls
{
    public static void Singleton() { }

    public static void Setup(IServiceCollection services)
    {
        Singleton();
        AddSingleton(services, typeof(CaptiveWithStaticCtor));
    }
}
";
        var elmt002DeepDiags = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), elmt002DeepBranches);
        elmt002DeepDiags.Where(d => d.Id == "ELMT002").Should().ContainSingle();

        var unrefHostedAndBg = @"
public interface IHostedService { }
public abstract class BackgroundService { }
public class MyRawHosted : IHostedService { private ITenantContext _ctx; }
public class MyRawBg : BackgroundService { private ITenantContext _ctx; }
";
        var unrefHostedDiags = await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), unrefHostedAndBg, includeReferences: false);
        unrefHostedDiags.Where(d => d.Id == "ELMT002").Should().HaveCount(2);

        // ELMT003 variable reassignment tracking, derived tenant-aware base class, custom ITenantContext sub-interface, and non-fixable TenantInfo null param
        var elmt003Deep = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using EricksonLopez.MultiTenancy.Dapper;

public interface ISubTenantCtx : ITenantContext { }

public abstract class BaseAwareRepo
{
    protected ITenantContext BaseCtx = null!;
}

public class DerivedAwareRepo : BaseAwareRepo
{
    public async Task QueryReassigned(IDbConnection db, ISubTenantCtx subCtx)
    {
        DynamicParameters dp;
        dp = new DynamicParameters();
        dp = dp.WithTenant(subCtx);
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"", dp);
    }

    public async Task QueryMissing(IDbConnection db, ISubTenantCtx subCtx)
    {
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices"");
    }
}
";
        var elmt003DeepDiags = await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), elmt003Deep);
        elmt003DeepDiags.Where(d => d.Id == "ELMT003").Should().ContainSingle();

        // 8. Final exhaustive branch sweep across ELMT001-ELMT004 & CodeFixes
        var elmt004Sweep = @"
public static class SuperuserSweep
{
    public static int PureMath() => 10 + 20;

    public static void Cases()
    {
        var leadWsNoColonQuery = ""   postgres://postgres@localhost?sslmode=disable"";
        var noAtUri = ""postgres://localhost/app"";
        var bareScheme = ""postgres://"";
        var multiSpaceAndEscapedQuotes = ""Host=localhost;Database=app;User   Id='';User   Id='a''b';Password=\""c\""\""d\"";User   Id=sa"";
    }
}
";
        var elmt004SweepDiags = await RunAnalyzerAsync(new SuperuserConnectionStringAnalyzer(), elmt004Sweep);
        elmt004SweepDiags.Where(d => d.Id == "ELMT004").Should().HaveCount(2);

        // Newline comment before static (making comment LeadingTrivia of static!) on field without readonly and on property
        var newlineCommentFieldSrc = "using EricksonLopez.MultiTenancy;\npublic class NlField {\n    private\n    /* lead */\n    static ITenantContext? _ctx;\n}\n";
        var (nlfText, nlfErr, _) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            newlineCommentFieldSrc,
            "Remove static modifier from tenant context field");
        nlfErr.Should().BeEmpty();
        nlfText.Should().Contain("/* lead */");

        var newlineCommentPropSrc = "using EricksonLopez.MultiTenancy;\npublic class NlProp {\n    public\n    /* lead */\n    static\n    readonly string Dummy = \"\";\n    public\n    /* lead2 */\n    static ITenantContext? Ctx { get; set; }\n}\n";
        var (nlpText, nlpErr, _) = await ApplyCodeFixAndCompileAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            newlineCommentPropSrc,
            "Remove static modifier from tenant context property");
        nlpErr.Should().BeEmpty();
        nlpText.Should().Contain("/* lead2 */");

        // SubTenantInfo : TenantInfo inheritance across ELMT001, ELMT002, ELMT003 + unreferenced TestTenantContext exclusion
        var subTenantInfoSrc = @"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public record class SubTenantInfo : TenantInfo
{
    public SubTenantInfo(TenantId id, string name) : base(id, name) { }
}

public static class FakeKeyedFactory
{
    public static object KeyedSingleton() => new object();
}

public class SingletonWithPropsAndSub
{
    public static string StaticLabel => ""ok"";
    public SubTenantInfo CapturedInfo { get; set; } = null!;
    public static SubTenantInfo LeakedStaticSub = null!;

    public async Task RunDapper(IDbConnection db, SubTenantInfo sub, IOrganizationContext orgCtx)
    {
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices"");
    }

    public static void Configure(IServiceCollection services)
    {
        _ = FakeKeyedFactory.KeyedSingleton();
        services.AddScoped<ITenantContext, ScopedTenantContextAccessor>();
        services.AddSingleton(typeof(SingletonWithPropsAndSub), sp => sp.GetRequiredService<ITenantContext>());
    }
}
";
        (await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), subTenantInfoSrc)).Where(d => d.Id == "ELMT001").Should().ContainSingle();
        (await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), subTenantInfoSrc)).Where(d => d.Id == "ELMT002").Should().HaveCountGreaterThanOrEqualTo(2);
        (await RunAnalyzerAsync(new DapperWithoutTenantAnalyzer(), subTenantInfoSrc)).Where(d => d.Id == "ELMT003").Should().ContainSingle();

        var unrefExcludedHierarchy = @"
public class TestTenantContext { }
public class SubTestCtx : TestTenantContext { }
public class UnrefExcludedCache
{
    public static TestTenantContext S1;
    public static SubTestCtx S2;
    public TestTenantContext I1;
    public SubTestCtx I2;
}
";
        (await RunAnalyzerAsync(new TenantContextStaticFieldAnalyzer(), unrefExcludedHierarchy, includeReferences: false)).Should().BeEmpty();
        (await RunAnalyzerAsync(new TenantContextInSingletonAnalyzer(), unrefExcludedHierarchy, includeReferences: false)).Should().BeEmpty();

        // DapperWithoutTenantCodeFixProvider expression shapes: (dp), new DynamicParameters(), GetDp(), this.Dp, field-initializer (methodDecl == null), IOrganizationContext, and non-fixable TenantInfo null param
        foreach (var exprSnippet in new[] { "(dp)", "new DynamicParameters()", "GetDp()", "this.Dp" })
        {
            var exprFixSrc = $@"
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class ExprShapeRepo
{{
    public DynamicParameters Dp {{ get; set; }} = new DynamicParameters();
    public DynamicParameters GetDp() => Dp;

    public async Task Run(IDbConnection db, IOrganizationContext orgCtx, DynamicParameters dp)
    {{
        _ = await db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"", {exprSnippet});
    }}
}}
";
            var (efText, efErr, _) = await ApplyCodeFixAndCompileAsync(
                new DapperWithoutTenantAnalyzer(),
                new DapperWithoutTenantCodeFixProvider(),
                exprFixSrc,
                "Wrap parameters with .WithTenant(tenantContext)");
            efErr.Should().BeEmpty();
            efText.Should().Contain(".WithTenant(orgCtx)");
        }

        // Field initializer query (methodDecl is null) + non-fixable TenantInfo null param + non-invocation diagnostic guard + "ctx" fallback name
        var fieldInitFixSrc = @"
using System.Data;
using System.Collections.Generic;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class FieldInitRepo
{
    private static readonly IDbConnection Db = null!;
    private readonly ITenantContext _ctx = null!;
    private readonly Task<IEnumerable<int>> _lazy;

    public FieldInitRepo()
    {
        _lazy = Db.QueryAsync<int>(""SELECT id FROM invoices WHERE tenant_id = @TenantId"");
    }
}
";
        var (fiText, fiErr, _) = await ApplyCodeFixAndCompileAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            fieldInitFixSrc,
            "Wrap parameters with .WithTenant(tenantContext)");
        fiErr.Should().BeEmpty();
        fiText.Should().Contain("_ctx.CreateTenantParameters()");

        using (var wsExtra = new AdhocWorkspace())
        {
            var projE = wsExtra.AddProject("ExtraP", LanguageNames.CSharp);
            var docE = wsExtra.AddDocument(projE.Id, "Extra.cs", Microsoft.CodeAnalysis.Text.SourceText.From(
                "public class CtxFallbackRepo(UnknownType primaryCtx) { public void Run(UnknownDb db, UnknownType mCtx) { db.Query(\"SELECT 1\", new { Id = 1 }); } }"));
            var rootE = (await docE.GetSyntaxRootAsync())!;

            // Non-invocation token diagnostic -> 0 actions registered on both CodeFixProviders
            var classTokenLoc = rootE.DescendantTokens().First(t => t.ValueText == "CtxFallbackRepo").GetLocation();
            var emptyActions = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(docE, Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], classTokenLoc, "x"), (a, _) => emptyActions.Add(a), CancellationToken.None));
            await new TenantContextStaticFieldCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(docE, Diagnostic.Create(new TenantContextStaticFieldAnalyzer().SupportedDiagnostics[0], classTokenLoc, "x", "y"), (a, _) => emptyActions.Add(a), CancellationToken.None));
            emptyActions.Should().BeEmpty();

            var invE = rootE.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var ctxActions = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(docE, Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], invE.GetLocation(), "Query"), (a, _) => ctxActions.Add(a), CancellationToken.None));
            ctxActions.Should().ContainSingle();
        }
    }
}



