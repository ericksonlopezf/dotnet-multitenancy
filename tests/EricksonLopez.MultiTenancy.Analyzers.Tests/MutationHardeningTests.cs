// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class MutationHardeningTests
{
    private const string IsolatedMultiTenancyStubs = @"
namespace EricksonLopez.MultiTenancy
{
    public struct TenantId { public System.Guid Value { get; } }
    public interface ITenantContext { }
    public interface ITenantContext<T> { }
    public class TenantContext { }
    public class TenantContext<T> { }
    public interface ITenantContextAccessor { }
    public class ScopedTenantContextAccessor { }
    public interface IMultiPlaneContext { }
    public class MultiPlaneExecutionContext { }
    public interface IMultiPlaneContextAccessor { }
    public class AmbientMultiPlaneContextAccessor : IMultiPlaneContextAccessor { }
    public interface ICompanyContext { }
    public interface IBranchContext { }
    public interface IOrganizationContext { }
    public interface ITenantInfo { }
    public class TenantInfo { }
}
namespace EricksonLopez.MultiTenancy.Testing
{
    public class TenantContextBuilder : EricksonLopez.MultiTenancy.TenantContext { }
    public class TestTenantContext : EricksonLopez.MultiTenancy.TenantContext { }
    public class TestMultiPlaneContext : EricksonLopez.MultiTenancy.MultiPlaneExecutionContext { }
    public class MultiPlaneContextBuilder : EricksonLopez.MultiTenancy.MultiPlaneExecutionContext { }
}
namespace Microsoft.Extensions.Hosting
{
    public interface IHostedService { }
    public abstract class BackgroundService { }
}
";

    private sealed class DictionaryAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        private readonly IReadOnlyDictionary<string, string> _values;

        public DictionaryAnalyzerConfigOptions(IReadOnlyDictionary<string, string> values)
        {
            _values = values;
        }

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            _values.TryGetValue(key, out value);
    }

    private sealed class DictionaryAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _options;

        public DictionaryAnalyzerConfigOptionsProvider(IReadOnlyDictionary<string, string> values)
        {
            _options = new DictionaryAnalyzerConfigOptions(values);
        }

        public override AnalyzerConfigOptions GlobalOptions => _options;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
    }

    private static MetadataReference[] GetCoreRuntimeReferencesOnly()
    {
#pragma warning disable IL3000
        var coreDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            typeof(object).Assembly.Location,
            Path.Combine(coreDir, "System.Runtime.dll"),
            Path.Combine(coreDir, "netstandard.dll"),
            Path.Combine(coreDir, "System.Collections.dll"),
            Path.Combine(coreDir, "System.Linq.dll"),
            Path.Combine(coreDir, "System.Threading.Tasks.dll"),
            typeof(System.Data.IDbConnection).Assembly.Location,
            typeof(System.Data.Common.DbConnection).Assembly.Location,
            typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location,
            typeof(Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions).Assembly.Location,
            typeof(Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions).Assembly.Location,
            typeof(global::Dapper.SqlMapper).Assembly.Location,
        };

        return paths.Where(File.Exists).Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
#pragma warning restore IL3000
    }

    private static MetadataReference[] GetFullReferences()
    {
#pragma warning disable IL3000
        var refs = GetCoreRuntimeReferencesOnly().ToList();
        refs.Add(MetadataReference.CreateFromFile(typeof(ITenantContext).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(ScopedTenantContextAccessor).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(EricksonLopez.Result.Result).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions).Assembly.Location));
        return refs.ToArray();
#pragma warning restore IL3000
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        DiagnosticAnalyzer analyzer,
        string source,
        MetadataReference[] references,
        IReadOnlyDictionary<string, string>? configValues = null)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var compilation = CSharpCompilation.Create(
            "MutationTestAssembly",
            new[] { tree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var options = configValues is null
            ? new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty)
            : new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new DictionaryAnalyzerConfigOptionsProvider(configValues));

        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer), options);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static async Task<(string UpdatedText, ImmutableArray<CodeAction> Actions)> RunCodeFixAsync(
        DiagnosticAnalyzer analyzer,
        CodeFixProvider provider,
        string source,
        MetadataReference[] references,
        int actionIndex = 0)
    {
        using var workspace = new AdhocWorkspace();
        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            "FixProj",
            "FixProj",
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: references);

        var project = workspace.AddProject(projectInfo);
        var document = workspace.AddDocument(project.Id, "Test.cs", SourceText.From(source));

        var compilation = (await document.Project.GetCompilationAsync())!;
        var diags = await compilation.WithAnalyzers(ImmutableArray.Create(analyzer)).GetAnalyzerDiagnosticsAsync();
        diags.Should().NotBeEmpty();

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            diags[0],
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await provider.RegisterCodeFixesAsync(context);
        if (actions.Count == 0)
        {
            return (source, ImmutableArray<CodeAction>.Empty);
        }

        var operations = await actions[actionIndex].GetOperationsAsync(CancellationToken.None);
        var applyOp = operations.OfType<ApplyChangesOperation>().Single();
        var changedDoc = applyOp.ChangedSolution.GetDocument(document.Id)!;
        var text = (await changedDoc.GetTextAsync()).ToString();
        return (text, actions.ToImmutableArray());
    }

    [Theory]
    [InlineData("ITenantContext")]
    [InlineData("TenantContext")]
    [InlineData("ITenantContextAccessor")]
    [InlineData("ScopedTenantContextAccessor")]
    [InlineData("IMultiPlaneContext")]
    [InlineData("MultiPlaneExecutionContext")]
    [InlineData("IMultiPlaneContextAccessor")]
    [InlineData("ICompanyContext")]
    [InlineData("IBranchContext")]
    [InlineData("IOrganizationContext")]
    [InlineData("ITenantInfo")]
    [InlineData("TenantInfo")]
    public async Task UnresolvedErrorTypes_TriggerElmt001_Elmt002_And_Elmt003_Individually(string unresolvedTypeName)
    {
        var source = $@"
public class SampleServiceCache
{{
    public static {unresolvedTypeName} StaticLeak;
    private {unresolvedTypeName} _instanceLeak;

    public void Query(object db)
    {{
        db.Query(""SELECT 1"");
    }}
}}
";
        var elmt001 = await AnalyzeAsync(new TenantContextStaticFieldAnalyzer(), source, Array.Empty<MetadataReference>());
        elmt001.Should().ContainSingle(d => d.Id == "ELMT001");
        elmt001[0].GetMessage(CultureInfo.InvariantCulture).Should().StartWith("Field 'StaticLeak'");

        var elmt002 = await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), source, Array.Empty<MetadataReference>());
        elmt002.Should().ContainSingle(d => d.Id == "ELMT002");

        var elmt003 = await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), source, Array.Empty<MetadataReference>());
        elmt003.Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task UnresolvedErrorTypes_TenantIdMutability_And_UnknownTypes_DoNotFalsePositive()
    {
        var source = @"
public class UnresolvedNonTenantCache
{
    public static TenantId MutableId;
    public static readonly TenantId ImmutableId;
    public static CompletelyUnknownType UnknownStatic;
    private CompletelyUnknownType _unknownInstance;

    public void Query(object db)
    {
        db.Query(""SELECT 1"");
    }
}
";
        var elmt001 = await AnalyzeAsync(new TenantContextStaticFieldAnalyzer(), source, Array.Empty<MetadataReference>());
        elmt001.Should().ContainSingle(d => d.Id == "ELMT001");
        elmt001[0].GetMessage(CultureInfo.InvariantCulture).Should().Contain("MutableId");

        var elmt002 = await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), source, Array.Empty<MetadataReference>());
        elmt002.Should().BeEmpty();

        var elmt003 = await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), source, Array.Empty<MetadataReference>());
        elmt003.Should().ContainSingle(d => d.Id == "ELMT003");

        var nonAwareSource = @"
public class NonAwareClass
{
    private CompletelyUnknownType _other;
    public void Query(object db) { db.Query(""SELECT 1""); }
}
";
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), nonAwareSource, Array.Empty<MetadataReference>())).Should().BeEmpty();
    }

    [Theory]
    [InlineData("EricksonLopez.MultiTenancy.ITenantContext")]
    [InlineData("EricksonLopez.MultiTenancy.ITenantContext<int>")]
    [InlineData("EricksonLopez.MultiTenancy.TenantContext")]
    [InlineData("EricksonLopez.MultiTenancy.TenantContext<int>")]
    [InlineData("EricksonLopez.MultiTenancy.ITenantContextAccessor")]
    [InlineData("EricksonLopez.MultiTenancy.ScopedTenantContextAccessor")]
    [InlineData("EricksonLopez.MultiTenancy.IMultiPlaneContext")]
    [InlineData("EricksonLopez.MultiTenancy.MultiPlaneExecutionContext")]
    [InlineData("EricksonLopez.MultiTenancy.IMultiPlaneContextAccessor")]
    [InlineData("EricksonLopez.MultiTenancy.ICompanyContext")]
    [InlineData("EricksonLopez.MultiTenancy.IBranchContext")]
    [InlineData("EricksonLopez.MultiTenancy.IOrganizationContext")]
    [InlineData("EricksonLopez.MultiTenancy.ITenantInfo")]
    [InlineData("EricksonLopez.MultiTenancy.TenantInfo")]
    public async Task IsolatedMetadataStubs_WithoutInterfaceInheritance_AreDetectedIndividually(string fullTypeName)
    {
        var source = IsolatedMultiTenancyStubs + $@"
public class IsolatedTargetCache
{{
    public static {fullTypeName} StaticField = default!;
    private readonly {fullTypeName} _instanceField = default!;

    public void Execute(System.Data.IDbConnection db)
    {{
        Dapper.SqlMapper.Execute(db, ""DELETE FROM items"");
    }}
}}
";
        var refs = GetCoreRuntimeReferencesOnly();
        (await AnalyzeAsync(new TenantContextStaticFieldAnalyzer(), source, refs)).Should().ContainSingle(d => d.Id == "ELMT001");
        (await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), source, refs)).Should().ContainSingle(d => d.Id == "ELMT002");
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), source, refs)).Should().ContainSingle(d => d.Id == "ELMT003");
    }

    [Fact]
    public async Task ExcludedTestingTypeNames_InCustomNamespaceAndBaseClasses_SuppressElmt001AndElmt002()
    {
        var source = IsolatedMultiTenancyStubs + @"
namespace CustomTestFakes
{
    public class TenantContextBuilder : EricksonLopez.MultiTenancy.TenantContext { }
    public class TestTenantContext : EricksonLopez.MultiTenancy.TenantContext { }
    public class TestMultiPlaneContext : EricksonLopez.MultiTenancy.MultiPlaneExecutionContext { }
    public class MultiPlaneContextBuilder : EricksonLopez.MultiTenancy.MultiPlaneExecutionContext { }
    public class AmbientMultiPlaneContextAccessor : EricksonLopez.MultiTenancy.ScopedTenantContextAccessor { }

    public class SubBuilder : TenantContextBuilder { }
    public class SubTestCtx : TestTenantContext { }
    public class SubTestMp : TestMultiPlaneContext { }
    public class SubMpBuilder : MultiPlaneContextBuilder { }
    public class SubAmbient : AmbientMultiPlaneContextAccessor { }
}

public class ExcludedVerificationCache
{
    public static CustomTestFakes.TenantContextBuilder S1 = null!;
    public static CustomTestFakes.TestTenantContext S2 = null!;
    public static CustomTestFakes.TestMultiPlaneContext S3 = null!;
    public static CustomTestFakes.MultiPlaneContextBuilder S4 = null!;
    public static CustomTestFakes.SubBuilder S5 = null!;
    public static CustomTestFakes.SubTestCtx S6 = null!;
    public static CustomTestFakes.SubTestMp S7 = null!;
    public static CustomTestFakes.SubMpBuilder S8 = null!;

    public CustomTestFakes.TenantContextBuilder I1 = null!;
    public CustomTestFakes.TestTenantContext I2 = null!;
    public CustomTestFakes.TestMultiPlaneContext I3 = null!;
    public CustomTestFakes.MultiPlaneContextBuilder I4 = null!;
    public CustomTestFakes.AmbientMultiPlaneContextAccessor I5 = null!;
    public CustomTestFakes.SubBuilder I6 = null!;
    public CustomTestFakes.SubTestCtx I7 = null!;
    public CustomTestFakes.SubTestMp I8 = null!;
    public CustomTestFakes.SubMpBuilder I9 = null!;
    public CustomTestFakes.SubAmbient I10 = null!;
}
";
        var refs = GetCoreRuntimeReferencesOnly();
        (await AnalyzeAsync(new TenantContextStaticFieldAnalyzer(), source, refs)).Should().BeEmpty();
        (await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), source, refs)).Should().BeEmpty();
    }

    [Fact]
    public async Task Elmt001_Properties_Events_EmptySentinel_And_CodeFixTrivia_KillSurvivors()
    {
        var source = IsolatedMultiTenancyStubs + @"
public struct CustomTenantState : EricksonLopez.MultiTenancy.ITenantContext
{
    public static readonly CustomTenantState Empty = default;
    public static CustomTenantState MutableEmpty = default;
    public static readonly CustomTenantState NonEmptyName = default;
}

public class StaticPropertyAndEventTarget
{
    public static event System.Action? UnrelatedStaticEvent;
    public static EricksonLopez.MultiTenancy.TenantId ReadOnlyIdProp => default;
    public static EricksonLopez.MultiTenancy.TenantId MutableIdProp { get; set; }
}
";
        var refs = GetCoreRuntimeReferencesOnly();
        var diags = await AnalyzeAsync(new TenantContextStaticFieldAnalyzer(), source, refs);
        diags.Select(d => d.GetMessage(CultureInfo.InvariantCulture)).Should().BeEquivalentTo(
            "Field 'MutableEmpty' is static and stores tenant context type 'CustomTenantState', which can cause cross-tenant context leakage",
            "Field 'NonEmptyName' is static and stores tenant context type 'CustomTenantState', which can cause cross-tenant context leakage",
            "Property 'MutableIdProp' is static and stores tenant context type 'TenantId', which can cause cross-tenant context leakage");

        // CodeFix case 1: staticIndex == 0 with leading comment trivia and no remaining modifiers
        var leadingCommentAtZero = "using EricksonLopez.MultiTenancy;\npublic class C0 {\n    /*keep0*/ static ITenantContext? _f;\n}\n";
        var (fixed0, _) = await RunCodeFixAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            leadingCommentAtZero,
            GetFullReferences());
        fixed0.Should().Contain("/*keep0*/").And.NotContain("static");

        // CodeFix case 2: staticIndex == 1 with leading comment trivia AND a trailing 'readonly' modifier (staticIndex < newModifiers.Count)
        var midCommentBeforeReadonly = "using EricksonLopez.MultiTenancy;\npublic class C1 {\n    private\n    /*keep1*/\n    static readonly ITenantContext? _f;\n}\n";
        var (fixed1, _) = await RunCodeFixAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            midCommentBeforeReadonly,
            GetFullReferences());
        fixed1.Should().Contain("/*keep1*/").And.Contain("readonly ITenantContext? _f;").And.NotContain("static");

        // CodeFix case 3: staticIndex == 1 with only whitespace trivia (must NOT duplicate whitespace)
        var cleanSpacing = "using EricksonLopez.MultiTenancy;\npublic class C2 { private static ITenantContext? _f; }\n";
        var (fixed2, _) = await RunCodeFixAsync(
            new TenantContextStaticFieldAnalyzer(),
            new TenantContextStaticFieldCodeFixProvider(),
            cleanSpacing,
            GetFullReferences());
        fixed2.Should().Contain("private ITenantContext? _f;");
    }

    [Fact]
    public async Task Elmt002_AllRegistrationMethods_ServiceProviderResolvers_HostedTypes_And_AmbientExclusions_KillSurvivors()
    {
        var hostedAndShapes = IsolatedMultiTenancyStubs + @"
public struct StructCache
{
    public EricksonLopez.MultiTenancy.ITenantContext Ctx;
}

public static class StaticUtilityCache
{
    public static string Name => ""ok"";
}

public class PlainHostedRunner : Microsoft.Extensions.Hosting.IHostedService
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;
}

public class PlainBackgroundRunner : Microsoft.Extensions.Hosting.BackgroundService
{
    public EricksonLopez.MultiTenancy.ITenantContext PropCtx { get; set; } = null!;
    public static EricksonLopez.MultiTenancy.ITenantContext IgnoredStaticProp { get; set; } = null!;
    static PlainBackgroundRunner() { }
}
";
        var refs = GetCoreRuntimeReferencesOnly();
        var hostedDiags = await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), hostedAndShapes, refs);
        hostedDiags.Select(d => d.GetMessage(CultureInfo.InvariantCulture)).Should().BeEquivalentTo(
            "Type 'PlainHostedRunner' appears to be a singleton or cache and references scoped tenant context 'ITenantContext', which causes captive dependency leaks",
            "Type 'PlainBackgroundRunner' appears to be a singleton or cache and references scoped tenant context 'ITenantContext', which causes captive dependency leaks");

        var diRegistrations = @"
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

public interface IMyContract { }

public class NonSuffixedCaptiveService : IMyContract
{
    private readonly ITenantContext _ctx;
    public NonSuffixedCaptiveService(ITenantContext ctx) => _ctx = ctx;
}

public class AlreadyAnalyzedCache : IMyContract
{
    private readonly ITenantContext _ctx;
    public AlreadyAnalyzedCache(ITenantContext ctx) => _ctx = ctx;
}

public class FakeMultiPlaneAccessor : IMultiPlaneContextAccessor
{
    public IMultiPlaneContext Current => null!;
    public IDisposable BeginScope(IMultiPlaneContext context) => null!;
}

public static class CustomNonDescriptor
{
    public static void Singleton<T>() { }
    public static void KeyedSingleton<T>() { }
}

public static class DiSetup
{
    public static void Singleton() { }

    public static void Configure(IServiceCollection services)
    {
        // Valid ambient exclusions (0 diagnostics)
        services.AddSingleton<IMultiPlaneContextAccessor, AmbientMultiPlaneContextAccessor>();
        services.AddSingleton<IMultiPlaneContextAccessor>(new AmbientMultiPlaneContextAccessor());
        services.AddSingleton<IMultiPlaneContextAccessor>(sp => new AmbientMultiPlaneContextAccessor());
        services.AddSingleton(typeof(IMultiPlaneContextAccessor), typeof(AmbientMultiPlaneContextAccessor));

        // Non-ServiceDescriptor calls named Singleton / KeyedSingleton (0 diagnostics)
        CustomNonDescriptor.Singleton<ITenantContext>();
        CustomNonDescriptor.KeyedSingleton<ITenantContext>();
        Singleton();

        // Violation 1: TryAddSingleton
        services.TryAddSingleton<ITenantContext>();
        // Violation 2: AddKeyedSingleton
        services.AddKeyedSingleton<ITenantContext>(""k1"");
        // Violation 3: TryAddKeyedSingleton
        services.TryAddKeyedSingleton<ITenantContextAccessor>(""k2"");
        // Violation 4: ServiceDescriptor.Singleton
        _ = ServiceDescriptor.Singleton<ITenantContext, ScopedTenantContextAccessor>();
        // Violation 5: ServiceDescriptor.KeyedSingleton
        _ = ServiceDescriptor.KeyedSingleton<ITenantContext, ScopedTenantContextAccessor>(""k3"");
        // Violation 6: IMultiPlaneContextAccessor with non-ambient implementation
        services.AddSingleton<IMultiPlaneContextAccessor, FakeMultiPlaneAccessor>();
        // Violation 7: IMultiPlaneContextAccessor typeof single arg
        services.AddSingleton(typeof(IMultiPlaneContextAccessor));

        // Violation 8: Generic lambda label -> IMyContract
        services.AddSingleton<IMyContract>(sp => { _ = sp.ToString(); _ = sp.GetService<ITenantContext>(); return null!; });
        // Violation 9: typeof lambda label -> IMyContract + GetKeyedService
        services.AddSingleton(typeof(IMyContract), sp => sp.GetKeyedService<ITenantContext>(""k"")!);
        // Violation 10: untyped lambda label -> SingletonFactory + GetRequiredKeyedService
        services.AddSingleton(sp => (object)sp.GetRequiredKeyedService<ITenantContext>(""k""));
        // Violation 11: GetServices inside enclosing object creation -> Tuple
        services.AddSingleton(sp => new Tuple<object>(sp.GetServices<ITenantContext>()));
        // Violation 12: typeof(ITenantContext) inside GetService(typeof(...))
        services.AddSingleton(sp => sp.GetService(typeof(ITenantContext))!);

        // Violation 13 & 14: NonSuffixedCaptiveService created directly and in lambda
        services.AddSingleton<IMyContract>(new NonSuffixedCaptiveService(null!));
        services.AddSingleton<IMyContract>(sp => new NonSuffixedCaptiveService(null!));

        // AlreadyAnalyzedCache must ONLY be reported ONCE on its field declaration (Violation 15), NOT re-reported here!
        services.AddSingleton<IMyContract>(new AlreadyAnalyzedCache(null!));
        services.AddSingleton<IMyContract>(sp => new AlreadyAnalyzedCache(null!));
    }
}
";
        var fullRefs = GetFullReferences();
        var diDiags = await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), diRegistrations, fullRefs);
        var messages = diDiags.Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();

        messages.Count(m => m.Contains("AlreadyAnalyzedCache")).Should().Be(1);
        messages.Count(m => m.Contains("NonSuffixedCaptiveService")).Should().Be(2);
        messages.Should().Contain(m => m.Contains("Type 'IMyContract'") && m.Contains("'ITenantContext'"));
        messages.Should().Contain(m => m.Contains("Type 'SingletonFactory'") && m.Contains("'ITenantContext'"));
        messages.Should().Contain(m => m.Contains("Type 'Tuple'") && m.Contains("'ITenantContext'"));
        messages.Should().HaveCount(18);

        // Unreferenced ServiceDescriptor fallback (.EndsWith("ServiceDescriptor"))
        var unrefDescriptor = @"
public class RawUsage
{
    public void Setup()
    {
        Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Singleton<ITenantContext>();
    }
}
";
        var unrefDiags = await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), unrefDescriptor, Array.Empty<MetadataReference>());
        unrefDiags.Should().ContainSingle(d => d.Id == "ELMT002");
    }

    [Fact]
    public async Task Elmt003_AnalyzerAndCodeFix_CommandDefinition_EditorConfig_SqlMapper_And_Fallbacks_KillSurvivors()
    {
        var fullRefs = GetFullReferences();

        // 1. SqlMapper static call with variable name NOT containing 'conn' or 'db', custom Dapper wrapper type, and CommandDefinition variants
        var cmdAndMapperSrc = @"
using System;
using System.Data;
using System.Threading.Tasks;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CustomDapperGateway
{
    public void Execute(string sql, object? parameters = null) { }
}

public class SubTenantEntity : TenantInfo
{
    public SubTenantEntity(TenantId id, string name) : base(id, name) { }
}

public class RepoWithSubEntity
{
    private readonly SubTenantEntity _sub = null!;
    public void RunOnHandle(IDbConnection handle)
    {
        _ = SqlMapper.Query<int>(handle, ""SELECT 1"");
    }
}

public class CommandDefAndWrapperRepo
{
    private readonly ITenantContext _tenant = null!;

    private static Guid FetchTenantId() => Guid.Empty;

    public async Task ValidCases(IDbConnection handle, CustomDapperGateway runner, Guid tid)
    {
        _ = await SqlMapper.QueryAsync<int>(handle, ""SELECT 1 WHERE tenant_id = @TenantId"", new { TenantId = tid });
        runner.Execute(""UPDATE items SET a = 1 WHERE tenant_id = @TenantId"", new { TenantId = tid });
        _ = await handle.QueryAsync<int>(new CommandDefinition(""SELECT 1 WHERE tenant_id = @TenantId"", new { TenantId = tid }));
        _ = await handle.QueryAsync<int>(new CommandDefinition(""SELECT 1 WHERE tenant_id = @TenantId"", parameters: new { TenantId = tid }));
        _ = await handle.QueryAsync<int>(""SELECT 1 WHERE tenant_id = @Filter"", new { Filter = FetchTenantId() });
    }

    public async Task InvalidCases(IDbConnection handle, CustomDapperGateway runner)
    {
        // 1. CustomDapperGateway missing parameters
        runner.Execute(""UPDATE items SET a = 1"");
        // 2. CommandDefinition with 1 arg
        _ = await handle.QueryAsync<int>(new CommandDefinition(""SELECT 1""));
        // 3. CommandDefinition with positional non-tenant 2nd arg
        _ = await handle.QueryAsync<int>(new CommandDefinition(""SELECT 1"", new { Status = 1 }));
        // 4. CommandDefinition with named non-parameter 2nd arg (cmdArgs[1].NameColon != null)
        _ = await handle.QueryAsync<int>(new CommandDefinition(""SELECT 1"", commandTimeout: 30));
    }
}
";
        var cmdDiags = await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), cmdAndMapperSrc, fullRefs);
        cmdDiags.Where(d => d.Id == "ELMT003").Should().HaveCount(5);

        // 2. Named SqlMapper & custom Dapper static receivers without 'conn'/'db' variable names + direct ResolveParameterArgument(semanticModel: null)
        var staticMappersSrc = IsolatedMultiTenancyStubs + @"
namespace CustomNs
{
    public static class SqlMapper
    {
        public static void Query(object h, string s, object? p = null) { }
    }
}
namespace MyDapperAdapter
{
    public static class Runner
    {
        public static void Execute(object h, string s, object? p = null) { }
    }
}
public class StaticMapperRepo
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;
    public void Run(object h)
    {
        CustomNs.SqlMapper.Query(h, ""SELECT 1"");
        MyDapperAdapter.Runner.Execute(h, ""DELETE FROM t"");
    }
}
";
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), staticMappersSrc, GetCoreRuntimeReferencesOnly()))
            .Where(d => d.Id == "ELMT003").Should().HaveCount(2);

        // 3. .editorconfig lowercase and short keys
        var customParamSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;

public class CustomConfigRepo
{
    private readonly ITenantContext _ctx = null!;
    public void Run(IDbConnection db, int customOrgKey)
    {
        _ = db.Query<int>(""SELECT 1 WHERE org_key = @custom_org"", new { custom_org = customOrgKey });
    }
}
";
        (await AnalyzeAsync(
            new DapperWithoutTenantAnalyzer(),
            customParamSrc,
            fullRefs,
            new Dictionary<string, string> { ["dotnet_diagnostic.elmt003.tenant_parameter_names"] = "custom_org" }))
            .Should().BeEmpty();

        (await AnalyzeAsync(
            new DapperWithoutTenantAnalyzer(),
            customParamSrc,
            fullRefs,
            new Dictionary<string, string> { ["elmt003.tenant_parameter_names"] = "custom_org" }))
            .Should().BeEmpty();

        // 4. CodeFix equivalence keys, IMultiPlaneContext WithMultiPlaneContext, NameColon preservation, preceding named args, and 0-usings / alias usings
        var anonSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;

public class AnonFixRepo
{
    private readonly ITenantContext _ctx = null!;
    public void Run(IDbConnection db)
    {
        _ = db.Query<int>(""SELECT 1"", new { Status = 1 });
    }
}
";
        var (anonFixed, anonActions) = await RunCodeFixAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            anonSrc,
            fullRefs);
        anonActions.Should().ContainSingle();
        anonActions[0].EquivalenceKey.Should().Be("AddTenantParameterToAnonymousObject");
        anonFixed.Should().Contain("TenantId = _ctx.RequiredTenant.Id.Value");

        var mpWrapNamedSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
using static System.Math;
using DapperAlias = EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions;

public class MpWrapRepo
{
    public void Run(IDbConnection db, IMultiPlaneContext mp, DynamicParameters dp)
    {
        _ = db.Query<int>(""SELECT 1"", param: dp);
    }
}
";
        var (mpFixed, mpActions) = await RunCodeFixAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            mpWrapNamedSrc,
            fullRefs);
        mpActions.Should().ContainSingle();
        mpActions[0].EquivalenceKey.Should().Be("WrapWithTenant");
        mpFixed.Should().Contain("param: dp.WithMultiPlaneContext(mp)");
        mpFixed.Should().Contain("using EricksonLopez.MultiTenancy.Dapper;");

        // Zero-usings file + named param: null vs positional null + preceding named arg (sql: "SELECT 1") + trailing named arg (transaction: null)
        var zeroUsingsNamedNull = @"
public class ZeroUsingsRepo
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;
    public void RunNamedNull(System.Data.IDbConnection db)
    {
        _ = Dapper.SqlMapper.Query<int>(db, ""SELECT 1"", param: null);
    }
}
";
        var (zuFixed, _) = await RunCodeFixAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            zeroUsingsNamedNull,
            fullRefs);
        zuFixed.Should().StartWith("using EricksonLopez.MultiTenancy.Dapper;");
        zuFixed.Should().Contain("param: _ctx.CreateTenantParameters()");

        var posNullSrc = @"
public class PosNullRepo
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;
    public void RunPosNull(System.Data.IDbConnection db)
    {
        _ = Dapper.SqlMapper.Query<int>(db, ""SELECT 1"", null);
    }
}
";
        var (pnFixed, _) = await RunCodeFixAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            posNullSrc,
            fullRefs);
        pnFixed.Should().Contain("Query<int>(db, \"SELECT 1\", _ctx.CreateTenantParameters())");

        var precedingNamedSrc = @"
public class PrecedingNamedRepo
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;
    public void RunPrecedingNamed(System.Data.IDbConnection db)
    {
        _ = Dapper.SqlMapper.Query<int>(cnn: db, sql: ""SELECT 1"");
    }
}
";
        var (precFixed, _) = await RunCodeFixAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            precedingNamedSrc,
            fullRefs);
        precFixed.Should().Contain("param: _ctx.CreateTenantParameters()");

        var trailingNamedSrc = @"
public class TrailingNamedRepo
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;
    public void RunTrailingNamed(System.Data.IDbConnection db)
    {
        _ = Dapper.SqlMapper.Query<int>(db, ""SELECT 1"", transaction: null);
    }
}
";
        var (trailFixed, _) = await RunCodeFixAsync(
            new DapperWithoutTenantAnalyzer(),
            new DapperWithoutTenantCodeFixProvider(),
            trailingNamedSrc,
            fullRefs);
        trailFixed.Should().Contain("param: _ctx.CreateTenantParameters(), transaction: null");

        // 5. Isolated stub classification in CodeFix (TenantContext, MultiPlaneExecutionContext, ScopedTenantContextAccessor, TenantInfo)
        var stubRefs = GetCoreRuntimeReferencesOnly();
        foreach (var (stubType, expectedSnippet) in new[]
        {
            ("EricksonLopez.MultiTenancy.TenantContext", "ctx.RequiredTenant.Id.Value"),
            ("EricksonLopez.MultiTenancy.MultiPlaneExecutionContext", "ctx.TenantId.Value"),
            ("EricksonLopez.MultiTenancy.ScopedTenantContextAccessor", "ctx.TenantContext!.RequiredTenant.Id.Value"),
            ("EricksonLopez.MultiTenancy.TenantInfo", "ctx.Id.Value"),
        })
        {
            var stubFixSrc = IsolatedMultiTenancyStubs + $@"
public class StubCodeFixRepo
{{
    public void Run(System.Data.IDbConnection db, {stubType} ctx)
    {{
        _ = Dapper.SqlMapper.Query<int>(db, ""SELECT 1"", new {{ Status = 1 }});
    }}
}}
";
            var (stubFixed, _) = await RunCodeFixAsync(
                new DapperWithoutTenantAnalyzer(),
                new DapperWithoutTenantCodeFixProvider(),
                stubFixSrc,
                stubRefs);
            stubFixed.Should().Contain(expectedSnippet);
        }

        // 6. Syntax-only fallback variable resolution (semanticModel == null not possible via Workspace, but unresolved unknown types hit ResolveFallbackSyntaxVariableName!)
        foreach (var (memberDecl, extraParam, expectedVar) in new[]
        {
            ("private UnknownBox tenantHolder;", "", "tenantHolder"),
            ("private UnknownBox ctxHolder;", "", "ctxHolder"),
            ("public UnknownBox CtxProp { get; set; }", "", "CtxProp"),
            ("", ", UnknownBox tenantArg", "tenantArg"),
            ("", ", UnknownBox ctxArg", "ctxArg"),
        })
        {
            var fallbackSrc = $@"
public class FallbackRepo
{{
    private int _unrelated;
    {memberDecl}
    public void Run(object db{extraParam})
    {{
        db.Query(""SELECT 1"", new {{ Status = 1 }});
    }}
}}
";
            using var ws = new AdhocWorkspace();
            var proj = ws.AddProject("FallbackP", LanguageNames.CSharp);
            var doc = ws.AddDocument(proj.Id, "Fallback.cs", SourceText.From(fallbackSrc));
            var root = (await doc.GetSyntaxRootAsync())!;
            var inv = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var diag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], inv.GetLocation(), "Query", "FallbackRepo");
            var acts = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(doc, diag, (a, _) => acts.Add(a), CancellationToken.None));
            acts.Should().ContainSingle();
            var ops = await acts[0].GetOperationsAsync(CancellationToken.None);
            var updated = (await ops.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(doc.Id)!.GetTextAsync()).ToString();
            updated.Should().Contain($"{expectedVar}.RequiredTenant.Id.Value");
        }

        // Primary constructor fallback with unrelated first parameter
        foreach (var primaryName in new[] { "tenantPrimary", "ctxPrimary" })
        {
            var primaryFallbackSrc = $@"
public class PrimaryFallbackRepo(int count, UnknownBox {primaryName})
{{
    public void Run(object db)
    {{
        db.Query(""SELECT 1"", new {{ Status = 1 }});
    }}
}}
";
            using var ws = new AdhocWorkspace();
            var proj = ws.AddProject("PrimaryFallbackP", LanguageNames.CSharp);
            var doc = ws.AddDocument(proj.Id, "PrimaryFallback.cs", SourceText.From(primaryFallbackSrc));
            var root = (await doc.GetSyntaxRootAsync())!;
            var inv = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var diag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], inv.GetLocation(), "Query", "PrimaryFallbackRepo");
            var acts = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(doc, diag, (a, _) => acts.Add(a), CancellationToken.None));
            var ops = await acts.Single().GetOperationsAsync(CancellationToken.None);
            var updated = (await ops.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(doc.Id)!.GetTextAsync()).ToString();
            updated.Should().Contain($"{primaryName}.RequiredTenant.Id.Value");
        }
    }

    [Theory]
    [InlineData("Host=db;UID=sa")]
    [InlineData("Server=db;UID=sa")]
    [InlineData("Data Source=db;UID=sa")]
    [InlineData("Database=app;UID=sa")]
    [InlineData("Initial Catalog=app;UID=sa")]
    [InlineData("Addr=127.0.0.1;UID=sa")]
    [InlineData("Address=127.0.0.1;UID=sa")]
    [InlineData("Network Address=127.0.0.1;UID=sa")]
    [InlineData("mariadb://root:secret@localhost:3306/app")]
    [InlineData("postgres://postgres@localhost")]
    [InlineData("=ignored;   =ignored2;;Host = db ; User   Id = 'sa' ;")]
    [InlineData("Host='a''';UID=\"sa\"")]
    public async Task Elmt004_IndividualConnectionKeywords_Schemes_And_QuoteEdgeCases_EmitDiagnostic(string connectionString)
    {
        var escaped = connectionString.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var source = $@"
public static class ConnTarget
{{
    public static string Value => ""{escaped}"";
}}
";
        var diags = await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), source, GetCoreRuntimeReferencesOnly());
        diags.Should().ContainSingle(d => d.Id == "ELMT004");
    }

    [Theory]
    [InlineData("SELECT * FROM users WHERE note = 'Host=db;UID=sa'")]
    [InlineData("INSERT INTO logs VALUES ('Host=db;UID=sa')")]
    [InlineData("UPDATE logs SET msg = 'Host=db;UID=sa'")]
    [InlineData("DELETE FROM logs WHERE msg = 'Host=db;UID=sa'")]
    [InlineData("MERGE INTO logs USING src ON ('Host=db;UID=sa' = src.k)")]
    [InlineData("WITH cte AS (SELECT 'Host=db;UID=sa') SELECT * FROM cte")]
    [InlineData("CREATE TABLE t (x text DEFAULT 'Host=db;UID=sa')")]
    [InlineData("ALTER TABLE t ADD y text DEFAULT 'Host=db;UID=sa'")]
    [InlineData("DROP TABLE IF EXISTS /*Host=db;UID=sa*/ t")]
    [InlineData("TRUNCATE TABLE /*Host=db;UID=sa*/ t")]
    [InlineData("EXEC sp_executesql N'Host=db;UID=sa'")]
    [InlineData("EXECUTE( 'Host=db;UID=sa' )")]
    [InlineData("BEGIN /*Host=db;UID=sa*/ END;")]
    [InlineData("DECLARE @s nvarchar(100) = 'Host=db;UID=sa'")]
    [InlineData("GRANT/*Host=db;UID=sa*/ SELECT ON t TO app")]
    [InlineData("REVOKE(Host=db;UID=sa)")]
    [InlineData("postgres://@localhost/db")]
    [InlineData("postgres://:secret@localhost/db")]
    [InlineData("Host=db;UID='sa\"")]
    [InlineData("Host=db;UID=\"sa'")]
    [InlineData("Host=db;UID=''")]
    [InlineData("Host=a;b=c")]
    [InlineData("ABCDEFGHIJ")]
    [InlineData("Host;U=sa")]
    public async Task Elmt004_All16SqlVerbs_MalformedUris_MismatchedQuotes_And_Boundaries_DoNotFalsePositive(string literal)
    {
        var escaped = literal.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var source = $@"
public static class SafeSqlAndEdgeTarget
{{
    public static string Value => ""{escaped}"";
}}
";
        var diags = await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), source, GetCoreRuntimeReferencesOnly());
        diags.Should().BeEmpty();
    }

    [Fact]
    public async Task Elmt004_Utf8Literals_InterpolatedConcatenation_And_DynamicPlaceholders_KillSurvivors()
    {
        var source = @"
using System;

public static class Utf8AndConcatTarget
{
    private const string ConstUser = ""UID=sa"";

    public static ReadOnlySpan<byte> Utf8Direct() => ""Host=localhost;UID=sa""u8;

    public static int NonStringAddition(int a, int b) => a + b;

    public static string InterpolatedPlusConst(string host) => ($""Host={host};"") + ConstUser;

    public static string DynamicUserConcat(string runtimeUser) => ""Host=localhost;UID="" + runtimeUser;

    public static string DynamicUserInterpolated(string runtimeUser) => $""Host=localhost;UID={runtimeUser}"";

    public static string DigitLeadingConn() => ""123=456;Host=localhost;UID=root"";
}
";
        var diags = await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), source, GetCoreRuntimeReferencesOnly());
        diags.Where(d => d.Id == "ELMT004").Should().HaveCount(3);
    }

    [Theory]
    [InlineData("   SELECT x FROM t;Host=db;UID=sa")]
    [InlineData("   INSERT INTO t;Host=db;UID=sa")]
    [InlineData("   UPDATE t SET a=1;Host=db;UID=sa")]
    [InlineData("   DELETE FROM t;Host=db;UID=sa")]
    [InlineData("   MERGE INTO t;Host=db;UID=sa")]
    [InlineData("   WITH cte AS (SELECT 1);Host=db;UID=sa")]
    [InlineData("   CREATE TABLE t;Host=db;UID=sa")]
    [InlineData("   ALTER TABLE t;Host=db;UID=sa")]
    [InlineData("   DROP TABLE t;Host=db;UID=sa")]
    [InlineData("   TRUNCATE TABLE t;Host=db;UID=sa")]
    [InlineData("   EXEC sp_help;Host=db;UID=sa")]
    [InlineData("   EXECUTE(x);Host=db;UID=sa")]
    [InlineData("   BEGIN TRANSACTION;Host=db;UID=sa")]
    [InlineData("   DECLARE @x int;Host=db;UID=sa")]
    [InlineData("   GRANT/*c*/;Host=db;UID=sa")]
    [InlineData("   REVOKE(x);Host=db;UID=sa")]
    [InlineData("            ")]
    [InlineData("Host='a;UID=sa';UID=app_user")]
    [InlineData("Host='a'';UID=sa';UID=app_user")]
    public async Task Elmt004_UnquotedSqlVerbsWithLeadingSpaces_And_QuotedSemicolons_DoNotEmit(string literal)
    {
        var escaped = literal.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var source = $"public static class SqlVerbExact {{ public static string S => \"{escaped}\"; }}";
        var diags = await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), source, GetCoreRuntimeReferencesOnly());
        diags.Should().BeEmpty();
    }

    [Fact]
    public async Task Round2_SniperKills_AcrossAllFourAnalyzersAndBothCodeFixProviders()
    {
        // 1. ELMT004: SELECT=1 (nextChar == '='), URI path '@', IsPartOfEnclosingAddExpression exact single-report, Interpolated+Interpolated, mid-token placeholder
        var elmt004Src = @"
using System;

public static class Round2Elmt004
{
    public static string VerbWithEquals() => ""SELECT=1;Host=db;UID=sa"";
    public static string UriWithTrailingAtInPath() => ""postgres://postgres@localhost/api@v2"";
    public static string LiteralInsideAdd() => ""Host=db;UID=sa"" + "";ApplicationName=x"";
    public static string InterpolatedInsideAdd(string h) => $""Host={h};UID=sa"" + "";ApplicationName=x"";
    public static string BinaryInsideAdd() => (""Host=db;"" + ""UID=sa"") + "";ApplicationName=x"";
    public static string BothInterpolatedAdd(string h) => $""Host={h};"" + $""UID=sa"";
    public static string MidTokenConcatSafe(string mid) => ""Host=db;UID=s"" + mid + ""a"";
    public static string MidTokenInterpSafe(string mid) => $""Host=db;UID=s{mid}a"";
    public static string BeginWithoutDelimiter() => ""   BEGIN;Host=db;UID=sa"";
}
";
        var d4 = await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), elmt004Src, GetCoreRuntimeReferencesOnly());
        d4.Where(d => d.Id == "ELMT004").Should().HaveCount(7);

        // 2. BaseType inheritance without interfaces (DerivedStubTenantInfo : EricksonLopez.MultiTenancy.TenantInfo) across ELMT001, ELMT002, ELMT003 & CodeFix
        var derivedStubSrc = IsolatedMultiTenancyStubs + @"
public class DerivedStubTenantInfo : EricksonLopez.MultiTenancy.TenantInfo { }

public class RegularNonSingletonDisposable : System.IDisposable
{
    private readonly EricksonLopez.MultiTenancy.ITenantContext _okScoped = null!;
    public void Dispose() { }
}

public class CleanBackgroundRunner : Microsoft.Extensions.Hosting.BackgroundService
{
    public static EricksonLopez.MultiTenancy.ITenantContext StaticOnlyProp { get; set; } = null!;
}

public class DerivedStubCache
{
    public static DerivedStubTenantInfo StaticDerived = null!;
    private readonly DerivedStubTenantInfo _instanceDerived = null!;

    public void Run(System.Data.IDbConnection db)
    {
        Dapper.SqlMapper.Execute(db, ""DELETE FROM t"");
    }
}
";
        var stubRefs = GetCoreRuntimeReferencesOnly();
        (await AnalyzeAsync(new TenantContextStaticFieldAnalyzer(), derivedStubSrc, stubRefs)).Where(d => d.Id == "ELMT001").Should().HaveCount(2);
        (await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), derivedStubSrc, stubRefs)).Where(d => d.Id == "ELMT002").Should().ContainSingle();
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), derivedStubSrc, stubRefs)).Where(d => d.Id == "ELMT003").Should().ContainSingle();

        var derivedFixSrc = IsolatedMultiTenancyStubs + @"
public class DerivedFixRepo
{
    public void Run(System.Data.IDbConnection db, DerivedStubInfo sub)
    {
        _ = Dapper.SqlMapper.Query<int>(db, ""SELECT 1"", new { Status = 1 });
    }
}
public class DerivedStubInfo : EricksonLopez.MultiTenancy.TenantInfo { }
";
        var (dfText, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), derivedFixSrc, stubRefs);
        dfText.Should().Contain("TenantId = sub.Id.Value");

        // 3. ELMT002: distinct IMyGenericContract vs IMyTypeOfContract labels, multi-context ReportOnce key, TryFindScopedDependency static/explicit field, typeof(string) in lambda
        var elmt002Round2 = @"
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public interface IMyGenericContract { }
public interface IMyTypeOfContract { }
public class PlainDummy : IMyGenericContract { }
public class FakeTenantCtx : ITenantContext
{
    public ITenantInfo? Tenant => null;
    public bool IsResolved => false;
    public TenantResolutionSource Source => TenantResolutionSource.None;
}
public class ExplicitFieldOnlyCaptive
{
    private ITenantContext _explicitField = null!;
}
public class StaticFieldOnlyClean
{
    public static ITenantContext StaticOnly = null!;
}

public static class Elmt002Round2Setup
{
    public static void Configure(IServiceCollection services)
    {
        // Clean registrations (0 ELMT002)
        services.AddSingleton<IMyGenericContract>(new PlainDummy());
        services.AddSingleton<StaticFieldOnlyClean>();
        services.AddSingleton(sp => sp.GetService(typeof(string))!);

        // Distinct labels & multi-context pair in single AddSingleton
        services.AddSingleton<IMyGenericContract>(sp => { _ = sp.GetService<ITenantContext>(); return null!; });
        services.AddSingleton(typeof(IMyTypeOfContract), sp => sp.GetService<ITenantContext>()!);
        services.AddSingleton(sp => new Tuple<object?, object?>(sp.GetService<ITenantContext>(), sp.GetService<ITenantContextAccessor>()));
        services.AddSingleton<ITenantContext>(new FakeTenantCtx());
        services.AddSingleton<ITenantContext, FakeTenantCtx>();
        services.AddSingleton<ExplicitFieldOnlyCaptive>();
    }
}
";
        var fullRefs = GetFullReferences();
        var d2 = (await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), elmt002Round2, fullRefs))
            .Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        d2.Should().Contain(m => m.Contains("Type 'IMyGenericContract'"));
        d2.Should().Contain(m => m.Contains("Type 'IMyTypeOfContract'"));
        d2.Count(m => m.Contains("Type 'Tuple'")).Should().Be(2);
        d2.Should().Contain(m => m.Contains("Type 'ExplicitFieldOnlyCaptive'"));

        // 4. ELMT003: non-Dapper static call negative test, index-2 param/parameters, custom CommandDefinition(param:), local non-tenant fn, direct ResolveParameterArgument(semanticModel: null), and CodeFix edge cases
        var elmt003Round2 = @"
using System;
using System.Data;
using EricksonLopez.MultiTenancy;

public static class PlainMathHelper
{
    public static void Query(int arg1, string s) { }
}

public class CustomOffsetDbConnection
{
    public void Execute(int flags, string sql, object? param = null) { }
    public void Query(int flags, string sql, object? parameters = null) { }
    public void ExecuteScalar(CommandDefinition cmd) { }
}

public struct CommandDefinition
{
    public CommandDefinition(string commandText, object? param = null) { }
}

public class NonAwareHost
{
    public void Outer(IDbConnection db)
    {
        void LocalNonTenant(int x)
        {
            PlainMathHelper.Query(x, ""SELECT 1"");
        }
        LocalNonTenant(1);
    }
}

public class AwareOffsetRepo
{
    private readonly ITenantContext _ctx = null!;
    public void ValidCalls(CustomOffsetDbConnection db, Guid tid)
    {
        PlainMathHelper.Query(1, ""SELECT 1"");
        db.Execute(0, ""UPDATE t SET a=1"", new { TenantId = tid });
        db.Query(0, ""SELECT 1"", new { TenantId = tid });
        db.ExecuteScalar(new CommandDefinition(""SELECT 1"", param: new { TenantId = tid }));
    }
}
";
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), elmt003Round2, fullRefs)).Should().BeEmpty();

        // Syntax fallback for IsStaticSqlMapperReceiver via unreferenced AdhocWorkspace (SqlMapper vs Dapper.SqlMapper vs instance db.Query)
        foreach (var (callText, expectedCall) in new[]
        {
            ("SqlMapper.Query(db, \"SELECT 1\");", "SqlMapper.Query(db, \"SELECT 1\", tenantBox.CreateTenantParameters());"),
            ("Dapper.SqlMapper.Query(db, \"SELECT 1\", null);", "Dapper.SqlMapper.Query(db, \"SELECT 1\", tenantBox.CreateTenantParameters());"),
            ("db.Query(\"SELECT 1\", null);", "db.Query(\"SELECT 1\", tenantBox.CreateTenantParameters());"),
        })
        {
            using var smWs = new AdhocWorkspace();
            var smProj = smWs.AddProject("SmP", LanguageNames.CSharp);
            var smDoc = smWs.AddDocument(smProj.Id, "Sm.cs", SourceText.From($"public class SmRepo {{ private UnknownBox tenantBox; public void Run(object db) {{ {callText} }} }}"));
            var smRoot = (await smDoc.GetSyntaxRootAsync())!;
            var smInv = smRoot.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var smDiag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], smInv.GetLocation(), "Query", "SmRepo");
            var smActs = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(smDoc, smDiag, (a, _) => smActs.Add(a), CancellationToken.None));
            var smOps = await smActs.Single().GetOperationsAsync(CancellationToken.None);
            var smText = (await smOps.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(smDoc.Id)!.GetTextAsync()).ToString();
            smText.Should().Contain(expectedCall);
        }

        // CodeFix: non-fixable TenantId null param (0 actions), non-fixable DTO param (0 actions), custom DynamicParameters, positional trivia stripping, using static/alias, top-level & empty primary ctor FirstOrDefault()
        var nonFixableTidSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
public class TidOnlyRepo { private TenantId _tid; public void M(IDbConnection db) { db.Query(""SELECT 1""); } }
";
        var (_, tidActions) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), nonFixableTidSrc, fullRefs);
        tidActions.Should().BeEmpty();

        var nonFixableDtoSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
public class Dto { public int X { get; set; } }
public class DtoRepo { private ITenantContext _ctx = null!; public void M(IDbConnection db, Dto dto) { db.Query(""SELECT 1"", dto); } }
";
        var (_, dtoActions) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), nonFixableDtoSrc, fullRefs);
        dtoActions.Should().BeEmpty();

        var customDpSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
using static EricksonLopez.MultiTenancy.Dapper.TenantDapperExtensions;
namespace OtherNs { public class DynamicParameters { } }
public class CustomDpRepo
{
    private ITenantContext _ctx = null!;
    public void M(IDbConnection db, OtherNs.DynamicParameters customDp) { db.Query(""SELECT 1"", customDp); }
}
";
        var (customDpFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), customDpSrc, fullRefs);
        customDpFixed.Should().Contain("using EricksonLopez.MultiTenancy.Dapper;");
        customDpFixed.Should().Contain("customDp.WithTenant(_ctx)");

        var stripTriviaNullSrc = "using System;\r\nusing DapperAlias = EricksonLopez.MultiTenancy.Dapper;\r\npublic class TriviaNullRepo {\r\n    private EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;\r\n    public void M(System.Data.IDbConnection db) { Dapper.SqlMapper.Query<int>(db, \"SELECT 1\", null /*drop*/); }\r\n}\r\n";
        var (stNullFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), stripTriviaNullSrc, fullRefs);
        stNullFixed.Should().Contain("using EricksonLopez.MultiTenancy.Dapper;\r\n");
        stNullFixed.Should().NotContain("/*drop*/");

        var stripTriviaDpSrc = "using System.Data;\nusing Dapper;\nusing EricksonLopez.MultiTenancy;\npublic class TriviaDpRepo {\n    private ITenantContext _ctx = null!;\n    public void M(IDbConnection db, DynamicParameters dp) { db.Query<int>(\"SELECT 1\", dp /*dropdp*/); }\n}\n";
        var (stDpFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), stripTriviaDpSrc, fullRefs);
        stDpFixed.Should().Contain("dp /*dropdp*/.WithTenant(_ctx)");

        var mixedNamedPosSrc = "public class MixedNamedRepo {\n    private EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;\n    public void M(System.Data.IDbConnection db) { Dapper.SqlMapper.Query<int>(db, sql: \"SELECT 1\"); }\n}\n";
        var (mnFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), mixedNamedPosSrc, fullRefs);
        mnFixed.Should().Contain("param: _ctx.CreateTenantParameters()");

        // Top-level statement in AdhocWorkspace (0 BaseMethodDeclarationSyntax & 0 TypeDeclarationSyntax ancestors -> kills .FirstOrDefault() -> .First())
        using (var topWs = new AdhocWorkspace())
        {
            var topProj = topWs.AddProject("TopP", LanguageNames.CSharp);
            var topDoc = topWs.AddDocument(topProj.Id, "Top.cs", SourceText.From("db.Query(\"SELECT 1\");"));
            var topRoot = (await topDoc.GetSyntaxRootAsync())!;
            var topInv = topRoot.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var topDiag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], topInv.GetLocation(), "Query", "Program");
            var topActs = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(topDoc, topDiag, (a, _) => topActs.Add(a), CancellationToken.None));
            topActs.Should().ContainSingle();
            var topOps = await topActs[0].GetOperationsAsync(CancellationToken.None);
            var topText = (await topOps.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(topDoc.Id)!.GetTextAsync()).ToString();
            topText.Should().Contain("tenantContext.CreateTenantParameters()");
        }

        // Empty primary constructor parameter list `class EmptyPrimary()` -> kills Parameters.FirstOrDefault() -> .First()
        using (var epWs = new AdhocWorkspace())
        {
            var epProj = epWs.AddProject("EpP", LanguageNames.CSharp);
            var epDoc = epWs.AddDocument(epProj.Id, "Ep.cs", SourceText.From("public class EmptyPrimary() { private UnknownBox tenantBox; public void Run(object db) { db.Query(\"SELECT 1\"); } }"));
            var epRoot = (await epDoc.GetSyntaxRootAsync())!;
            var epInv = epRoot.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var epDiag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], epInv.GetLocation(), "Query", "EmptyPrimary");
            var epActs = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(epDoc, epDiag, (a, _) => epActs.Add(a), CancellationToken.None));
            var epOps = await epActs.Single().GetOperationsAsync(CancellationToken.None);
            var epText = (await epOps.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(epDoc.Id)!.GetTextAsync()).ToString();
            epText.Should().Contain("tenantBox.CreateTenantParameters()");
        }

        // ELMT001 CodeFix with zero leading trivia on staticIndex == 0, and whitespace-only trivia on staticIndex > 0
        var noTriviaZeroStatic = "using EricksonLopez.MultiTenancy;\npublic class NoTriviaC {static ITenantContext? _f;}\n";
        var (ntzFixed, _) = await RunCodeFixAsync(new TenantContextStaticFieldAnalyzer(), new TenantContextStaticFieldCodeFixProvider(), noTriviaZeroStatic, fullRefs);
        ntzFixed.Should().Contain("{ITenantContext? _f;}");

        var wsLeadingAfterPublic = "using EricksonLopez.MultiTenancy;\npublic class WsAfterPublic {\n    public\n    static ITenantContext? _f;\n}\n";
        var (wsFixed, _) = await RunCodeFixAsync(new TenantContextStaticFieldAnalyzer(), new TenantContextStaticFieldCodeFixProvider(), wsLeadingAfterPublic, fullRefs);
        wsFixed.Should().Contain("{\n    public\nITenantContext? _f;\n}");
    }

    [Fact]
    public async Task Round3_FinalSniperKills_AcrossAllFourAnalyzersAndBothCodeFixProviders()
    {
        var fullRefs = GetFullReferences();
        var stubRefs = GetCoreRuntimeReferencesOnly();

        // 1. ELMT004: Utf8+Utf8 binary add, URI with second '/' after '@' in path, double-quoted semicolon value, and clean non-superuser URI & KV strings
        var elmt004R3 = @"
using System;
public static class R3Elmt004
{
    public static object Utf8Add() => ""Host=db;""u8 + ""UID=sa""u8;
    public static string UriPathWithAtAndSlash() => ""postgres://postgres@localhost/app@db/v2"";
    public static string QuotedDoubleSemicolonSafe() => ""Host=\""a;UID=sa\"";UID=app_user"";
    public static string CleanUriSafe() => ""postgres://app_user:secret@localhost:5432/app"";
    public static string CleanKvSafe() => ""Host=localhost;Database=app;UID=app_user;Password=secret"";
}
";
        var d4 = await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), elmt004R3, stubRefs);
        d4.Where(d => d.Id == "ELMT004").Should().HaveCount(2);

        // Exact double-quote semicolon check without verbatim backslash ambiguity
        var dqSafeSrc = "public static class DqSafe { public static string S => \"Host=\\\"a;UID=sa\\\";UID=app_user\"; }";
        (await AnalyzeAsync(new SuperuserConnectionStringAnalyzer(), dqSafeSrc, stubRefs)).Should().BeEmpty();

        // Non-static SqlMapper via type alias (receiverText == "MapperAlias" does not end with "SqlMapper") + lambda argument exprType == null in CodeFix + anonymous object owner name in AddSingleton
        var aliasMapperSrc = @"
using System;
using System.Data;
using EricksonLopez.MultiTenancy;
using MapperAlias = NonStaticHolder.SqlMapper;

public static class NonStaticHolder
{
    public class SqlMapper
    {
        public static void Query(IDbConnection c, string sql, object? args = null) { }
    }
}

public class AliasMapperRepo
{
    private readonly ITenantContext _ctx = null!;
    public void Ok(IDbConnection db, Guid tid)
    {
        MapperAlias.Query(db, ""SELECT 1"", new { TenantId = tid });
    }
}
";
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), aliasMapperSrc, fullRefs)).Should().BeEmpty();

        var lambdaArgSrc = @"
using System;
using System.Data;
using EricksonLopez.MultiTenancy;
public static class LambdaDapperExt { public static void Query(this IDbConnection c, string s, Action param) { } }
public class LambdaParamRepo
{
    private readonly ITenantContext _ctx = null!;
    public void Bad(IDbConnection db) { db.Query(""SELECT 1"", () => { }); }
}
";
        var (_, lambdaActions) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), lambdaArgSrc, fullRefs);
        lambdaActions.Should().BeEmpty();

        var anonSingletonSrc = @"
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

public static class ThreeGenericExt
{
    public static void AddSingleton<T1, T2, T3>(this IServiceCollection s) { }
}

public class AmbientFakeHolder
{
    public class FakeCtx : ITenantContext
    {
        public ITenantInfo? Tenant => null;
        public bool IsResolved => false;
        public TenantResolutionSource Source => TenantResolutionSource.None;
    }
}

public static class AnonOwnerSetup
{
    public static void Reg(IServiceCollection services)
    {
        services.AddSingleton(sp => new { Ctx = sp.GetService<ITenantContext>() });
        services.AddSingleton<ITenantContext, object, AmbientMultiPlaneContextAccessor>();
    }
}
";
        var dAnon = (await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), anonSingletonSrc, fullRefs))
            .Where(d => d.Id == "ELMT002")
            .Select(d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToList();
        dAnon.Should().HaveCount(2);
        dAnon.Should().Contain(m => m.Contains("Type 'SingletonFactory'"));

        // 2. ELMT003: local function with non-tenant param in non-tenant class, missing leading param syntax (, ITenantContext),
        // CommandDefinition positional 2nd arg & missing CommandDefinition arg at index i, non-static SqlMapper + static Dapper runner with 'args' param, and local variable initializer Any vs All
        var elmt003CleanR3 = @"
using System;
using System.Data;
using EricksonLopez.MultiTenancy;

public struct CommandDefinition
{
    public CommandDefinition(string commandText, object? parameters = null) { }
}

public class NonStaticMapperHolder
{
    public class SqlMapper
    {
        public static void Query(IDbConnection c, string sql, object? args = null) { }
    }
}

public static class DapperCustomStaticRunner
{
    public static void Query(IDbConnection c, string sql, object? args = null) { }
}

public class OffsetCmdDbConnection
{
    public void ExecuteScalar(int flag, CommandDefinition cmd = default) { }
}

public class NonTenantLocalFnHost
{
    public void Run(IDbConnection db)
    {
        void LocalPlain(int plainInt)
        {
            NonStaticMapperHolder.SqlMapper.Query(db, ""SELECT 1"");
        }
        LocalPlain(1);
    }
}

public class TenantAwareR3Repo
{
    private readonly ITenantContext _ctx = null!;

    public void ValidCalls(IDbConnection db, OffsetCmdDbConnection offsetDb, Guid tid)
    {
        offsetDb.ExecuteScalar(0, new CommandDefinition(""SELECT 1"", new { TenantId = tid }));
        NonStaticMapperHolder.SqlMapper.Query(db, ""SELECT 1"", new { TenantId = tid });
        DapperCustomStaticRunner.Query(db, ""SELECT 1"", new { TenantId = tid });
        var localParams = new { TenantId = tid };
        NonStaticMapperHolder.SqlMapper.Query(db, ""SELECT 1"", localParams);
    }
}
";
        (await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), elmt003CleanR3, fullRefs)).Should().BeEmpty();

        // Missing CommandDefinition argument at index i (offsetDb.ExecuteScalar(0)) + malformed leading comma (, ITenantContext) in method & local function
        var elmt003MalformedAndShortR3 = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;

public struct CommandDefinition { public CommandDefinition(string s, object? p = null) { } }
public class OffsetCmdDbConnection { public void ExecuteScalar(int flag, CommandDefinition cmd = default) { } }

public class MissingParamSyntaxHost
{
    private readonly ITenantContext _fieldCtx = null!;
    public void ShortCall(OffsetCmdDbConnection offsetDb)
    {
        offsetDb.ExecuteScalar(0);
    }
}

public class OnlyViaParamHost
{
    public void MethodWithMissingFirstParam(, ITenantContext ctx, IDbConnection db)
    {
        db.Query(""SELECT 1"");
    }

    public void Outer(IDbConnection db)
    {
        void LocalWithMissingFirstParam(, ITenantContext lctx)
        {
            db.Query(""SELECT 1"");
        }
    }
}
";
        var d3Malformed = await AnalyzeAsync(new DapperWithoutTenantAnalyzer(), elmt003MalformedAndShortR3, fullRefs);
        d3Malformed.Where(d => d.Id == "ELMT003").Should().HaveCount(3);

        // CodeFix with missing leading comma parameter (, ITenantContext ctx)
        var missingCommaFixSrc = @"
using System.Data;
using Dapper;
using EricksonLopez.MultiTenancy;
public class CommaFixHost
{
    public void M(, ITenantContext a, IDbConnection db) { db.Query(""SELECT 1""); }
}
";
        var (commaFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), missingCommaFixSrc, fullRefs);
        commaFixed.Should().Contain("a.CreateTenantParameters()");

        // 3. ELMT003 CodeFix: disjoint ITenantContext / TenantContext / IOrganizationContext / ISubOrg, non-invocation diagnostic span, newline leading trivia on null & dp, commandTimeout trailing named arg, truly empty primary ctor
        const string disjointStubs = @"
namespace Dapper
{
    public class DynamicParameters { }
    public static class SqlMapper
    {
        public static System.Collections.Generic.IEnumerable<T> Query<T>(
            this System.Data.IDbConnection cnn,
            string sql,
            object? param = null,
            System.Data.IDbTransaction? transaction = null,
            bool buffered = true,
            int? commandTimeout = null) => null!;
    }
}
namespace EricksonLopez.MultiTenancy
{
    public interface ITenantContext { }
    public class TenantContext { }
    public interface IOrganizationContext { }
    public interface ISubOrg : IOrganizationContext { }
}
";
        foreach (var ctxTypeName in new[]
        {
            "EricksonLopez.MultiTenancy.ITenantContext",
            "EricksonLopez.MultiTenancy.TenantContext",
            "EricksonLopez.MultiTenancy.IOrganizationContext",
            "EricksonLopez.MultiTenancy.ISubOrg"
        })
        {
            var disjSrc = disjointStubs + $@"
public class DisjRepo
{{
    public void Run(System.Data.IDbConnection db, {ctxTypeName} a)
    {{
        _ = Dapper.SqlMapper.Query<int>(db, ""SELECT 1"");
    }}
}}
";
            var (disjFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), disjSrc, stubRefs);
            disjFixed.Should().Contain("a.CreateTenantParameters()");
        }

        // Non-invocation diagnostic span -> RegisterCodeFixesAsync returns early with 0 actions
        using (var nonInvWs = new AdhocWorkspace())
        {
            var p = nonInvWs.AddProject("NonInvP", LanguageNames.CSharp);
            var doc = nonInvWs.AddDocument(p.Id, "NonInv.cs", SourceText.From("public class PlainEmptyClass { }"));
            var root = (await doc.GetSyntaxRootAsync())!;
            var classDecl = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
            var fakeDiag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], classDecl.Identifier.GetLocation(), "Query", "PlainEmptyClass");
            var acts = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(doc, fakeDiag, (a, _) => acts.Add(a), CancellationToken.None));
            acts.Should().BeEmpty();
        }

        // Newline leading comment on positional null & positional DynamicParameters, plus trailing named commandTimeout: 30
        var nlNullSrc = "public class NlNullRepo {\n    private EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;\n    public void M(System.Data.IDbConnection db) {\n        _ = Dapper.SqlMapper.Query<int>(db, \"SELECT 1\",\n            /*leadnull*/ null);\n    }\n}\n";
        var (nlNullFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), nlNullSrc, fullRefs);
        nlNullFixed.Should().NotContain("/*leadnull*/");

        var nlDpSrc = "using System.Data;\nusing Dapper;\nusing EricksonLopez.MultiTenancy;\npublic class NlDpRepo {\n    private ITenantContext _ctx = null!;\n    public void M(IDbConnection db, DynamicParameters dp) {\n        _ = db.Query<int>(\"SELECT 1\",\n            /*leaddp*/ dp);\n    }\n}\n";
        var (nlDpFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), nlDpSrc, fullRefs);
        nlDpFixed.Should().Contain("/*leaddp*/ dp.WithTenant(_ctx)");

        var cmdTimeoutSrc = "public class CmdTimeoutRepo {\n    private EricksonLopez.MultiTenancy.ITenantContext _ctx = null!;\n    public void M(System.Data.IDbConnection db) {\n        _ = Dapper.SqlMapper.Query<int>(db, \"SELECT 1\", commandTimeout: 30);\n    }\n}\n";
        var (cmdTimeoutFixed, _) = await RunCodeFixAsync(new DapperWithoutTenantAnalyzer(), new DapperWithoutTenantCodeFixProvider(), cmdTimeoutSrc, fullRefs);
        cmdTimeoutFixed.Should().Contain("param: _ctx.CreateTenantParameters(), commandTimeout: 30");

        // Truly empty primary constructor `class TrulyEmptyPrimary()` with NO fields -> reaches line 460 with 0 parameters!
        using (var tepWs = new AdhocWorkspace())
        {
            var tepProj = tepWs.AddProject("TepP", LanguageNames.CSharp);
            var tepDoc = tepWs.AddDocument(tepProj.Id, "Tep.cs", SourceText.From("public class TrulyEmptyPrimary() { public void Run(object db) { db.Query(\"SELECT 1\"); } }"));
            var tepRoot = (await tepDoc.GetSyntaxRootAsync())!;
            var tepInv = tepRoot.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var tepDiag = Diagnostic.Create(new DapperWithoutTenantAnalyzer().SupportedDiagnostics[0], tepInv.GetLocation(), "Query", "TrulyEmptyPrimary");
            var tepActs = new List<CodeAction>();
            await new DapperWithoutTenantCodeFixProvider().RegisterCodeFixesAsync(
                new CodeFixContext(tepDoc, tepDiag, (a, _) => tepActs.Add(a), CancellationToken.None));
            var tepOps = await tepActs.Single().GetOperationsAsync(CancellationToken.None);
            var tepText = (await tepOps.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(tepDoc.Id)!.GetTextAsync()).ToString();
            tepText.Should().Contain("tenantContext.CreateTenantParameters()");
        }

        // 4. ELMT002: static ctor with parameter (CS0132 AST), Console.WriteLine(typeof(ITenantContext)) inside lambda, typeof(string) inside new Wrapper,
        // FooI|TenantContext vs Foo|ITenantContext ReportOnce separator, user Singleton<T>() method, SD alias for ServiceDescriptor, FakeMpAccessor vs Ambient, CustomNs.TestTenantContext AddSingleton, and unresolved generic AddSingleton
        var elmt002R3 = @"
using System;
using EricksonLopez.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using SD = Microsoft.Extensions.DependencyInjection.ServiceDescriptor;

namespace CustomShortNameFakes
{
    public class TestTenantContext
    {
        public ITenantContext Inner = null!;
    }
}

public class BadStaticCtorCache
{
    static BadStaticCtorCache(ITenantContext c) { }
}

public class BadStaticCtorPlain
{
    static BadStaticCtorPlain(ITenantContext c) { }
}

public class FakeMpAccessor : IMultiPlaneContextAccessor
{
    public IMultiPlaneContext Current => null!;
    public IDisposable BeginScope(IMultiPlaneContext context) => null!;
}

public class WrapperBox
{
    public WrapperBox(object? x) { }
}
public class FooI
{
    public FooI(object? x) { }
}
public class Foo
{
    public Foo(object? x) { }
}
public class PlainDummyR3 { }

public static class Elmt002R3Setup
{
    private static void Singleton<T>() { }

    public static void ConfigureClean(IServiceCollection services)
    {
        Singleton<ITenantContext>();
        services.AddSingleton<BadStaticCtorPlain>();
        services.AddSingleton<CustomShortNameFakes.TestTenantContext>();
        services.AddSingleton(sp => { Console.WriteLine(typeof(ITenantContext)); return new PlainDummyR3(); });
        services.AddSingleton(sp => new WrapperBox(sp.GetRequiredService(typeof(string))));
    }

    public static void ConfigureViolations(IServiceCollection services)
    {
        services.AddSingleton(typeof(IMultiPlaneContextAccessor));
        services.AddSingleton<IMultiPlaneContextAccessor, FakeMpAccessor>();
        services.AddSingleton<IMultiPlaneContextAccessor>(new FakeMpAccessor());
        services.Add(SD.Singleton<ITenantContext>(sp => null!));
        services.AddSingleton(sp => new WrapperBox(sp.GetRequiredService(typeof(ITenantContext))));
        services.AddSingleton(sp => new object[] { new FooI(sp.GetService<TenantContext>()), new Foo(sp.GetService<ITenantContext>()) });
    }
}
";
        var d2R3 = await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), elmt002R3, fullRefs);
        var d2Msgs = d2R3.Where(d => d.Id == "ELMT002").Select(d => d.GetMessage(CultureInfo.InvariantCulture)).ToList();
        d2Msgs.Should().HaveCount(9);
        d2Msgs.Should().Contain(m => m.Contains("Type 'WrapperBox'"));
        d2Msgs.Should().Contain(m => m.Contains("Type 'FooI'"));
        d2Msgs.Should().Contain(m => m.Contains("Type 'Foo'"));

        // Unresolved generic AddSingleton<ITenantContext>() without M.E.DependencyInjection reference (resolvedMethod == null, genericName != null)
        var unresolvedDiSrc = IsolatedMultiTenancyStubs + @"
public static class UnresolvedDi
{
    public static void Reg(object services)
    {
        services.AddSingleton<EricksonLopez.MultiTenancy.ITenantContext>();
    }
}
";
        (await AnalyzeAsync(new TenantContextInSingletonAnalyzer(), unresolvedDiSrc, stubRefs))
            .Where(d => d.Id == "ELMT002").Should().ContainSingle();

        // 5. ELMT001 CodeFix: duplicate static modifier (break; at first static) and non-whitespace comment trivia before static at index > 0
        var dupStaticSrc = "using EricksonLopez.MultiTenancy;\npublic class DupStaticC { /*first*/ static public static ITenantContext? _f; }\n";
        var (dupStaticFixed, _) = await RunCodeFixAsync(new TenantContextStaticFieldAnalyzer(), new TenantContextStaticFieldCodeFixProvider(), dupStaticSrc, fullRefs);
        dupStaticFixed.Should().Contain("/*first*/ public static ITenantContext? _f;");

        var commentBeforeStaticIdx1 = "using EricksonLopez.MultiTenancy;\npublic class CmtIdx1 {\n    public\n    /*keep1*/ static ITenantContext? _f;\n}\n";
        var (cmtFixed, _) = await RunCodeFixAsync(new TenantContextStaticFieldAnalyzer(), new TenantContextStaticFieldCodeFixProvider(), commentBeforeStaticIdx1, fullRefs);
        cmtFixed.Should().Contain("/*keep1*/");
    }
}
