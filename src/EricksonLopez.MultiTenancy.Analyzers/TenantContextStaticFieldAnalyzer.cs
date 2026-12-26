// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace EricksonLopez.MultiTenancy.Analyzers;

/// <summary>
/// Detects storage of scoped tenant and multi-plane context abstractions in static fields or properties.
/// </summary>
/// <remarks>
/// Emits diagnostic <c>ELMT001</c> for static fields or properties holding scoped tenant/multi-plane context types
/// or mutable static <c>TenantId</c> members, while permitting read-only <c>Empty</c> sentinels on
/// <c>TenantContext</c> and <c>MultiPlaneExecutionContext</c>.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TenantContextStaticFieldAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Defines the diagnostic identifier for ELMT001.
    /// </summary>
    public const string DiagnosticId = "ELMT001";

    private const string _helpUri = "https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt001.md";

    private static readonly LocalizableString _title = "Do not store tenant context in static fields";
    private static readonly LocalizableString _messageFormat = "{0} '{1}' is static and stores tenant context type '{2}', which can cause cross-tenant context leakage";
    private static readonly LocalizableString _description = "ITenantContext and ITenantContextAccessor are scoped abstractions. Storing them in static fields creates concurrency leaks across tenants.";
    private const string _category = "Safety";

    private static readonly DiagnosticDescriptor _rule = new(
        DiagnosticId,
        _title,
        _messageFormat,
        _category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: _description,
        helpLinkUri: _helpUri);

    private static readonly ImmutableHashSet<string> _excludedTypeNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "TenantContextBuilder",
        "TestTenantContext",
        "TestMultiPlaneContext",
        "MultiPlaneContextBuilder");

    private static readonly ImmutableHashSet<string> _fallbackScopedTypeNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "ITenantContext",
        "TenantContext",
        "ITenantContextAccessor",
        "ScopedTenantContextAccessor",
        "IMultiPlaneContext",
        "MultiPlaneExecutionContext",
        "IMultiPlaneContextAccessor",
        "ICompanyContext",
        "IBranchContext",
        "IOrganizationContext",
        "ITenantInfo",
        "TenantInfo");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(_rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            var symbols = new CompilationSymbols(compilationContext.Compilation);
            compilationContext.RegisterSymbolAction(ctx => AnalyzeField(ctx, symbols), SymbolKind.Field);
            compilationContext.RegisterSymbolAction(ctx => AnalyzeProperty(ctx, symbols), SymbolKind.Property);
        });
    }

    private static void AnalyzeField(SymbolAnalysisContext context, CompilationSymbols symbols)
    {
        var fieldSymbol = (IFieldSymbol)context.Symbol;

        if (!fieldSymbol.IsStatic)
        {
            return;
        }

        // Skip compiler-synthesized backing fields for properties; AnalyzeProperty handles the property cleanly.
        if (fieldSymbol.IsImplicitlyDeclared && fieldSymbol.AssociatedSymbol is IPropertySymbol)
        {
            return;
        }

        if (IsAllowedEmptySentinel(fieldSymbol.Name, fieldSymbol.IsReadOnly, fieldSymbol.ContainingType, fieldSymbol.Type))
        {
            return;
        }

        var isMutable = !fieldSymbol.IsReadOnly && !fieldSymbol.IsConst;
        if (symbols.IsTenantState(fieldSymbol.Type, isMutable))
        {
            var diagnostic = Diagnostic.Create(
                _rule,
                fieldSymbol.Locations[0],
                "Field",
                fieldSymbol.Name,
                fieldSymbol.Type.Name);

            context.ReportDiagnostic(diagnostic);
        }
    }

    private static void AnalyzeProperty(SymbolAnalysisContext context, CompilationSymbols symbols)
    {
        var propertySymbol = (IPropertySymbol)context.Symbol;

        if (!propertySymbol.IsStatic || propertySymbol.IsImplicitlyDeclared)
        {
            return;
        }

        var isReadOnly = propertySymbol.SetMethod is null;
        if (IsAllowedEmptySentinel(propertySymbol.Name, isReadOnly, propertySymbol.ContainingType, propertySymbol.Type))
        {
            return;
        }

        var isMutable = propertySymbol.SetMethod is not null;
        if (symbols.IsTenantState(propertySymbol.Type, isMutable))
        {
            var diagnostic = Diagnostic.Create(
                _rule,
                propertySymbol.Locations[0],
                "Property",
                propertySymbol.Name,
                propertySymbol.Type.Name);

            context.ReportDiagnostic(diagnostic);
        }
    }

    private static bool IsAllowedEmptySentinel(
        string memberName,
        bool isReadOnly,
        INamedTypeSymbol? containingType,
        ITypeSymbol memberType)
    {
        if (!isReadOnly || !string.Equals(memberName, "Empty", StringComparison.Ordinal) || containingType is null)
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(containingType.OriginalDefinition, memberType.OriginalDefinition))
        {
            return true;
        }

        return containingType.Name is "TenantContext" or "MultiPlaneExecutionContext";
    }

    private sealed class CompilationSymbols
    {
        private readonly HashSet<ISymbol> _stateTypes = new(SymbolEqualityComparer.Default);
        private readonly INamedTypeSymbol? _tenantIdType;

        public CompilationSymbols(Compilation compilation)
        {
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantContext`1"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantContext`1"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantContextAccessor"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ScopedTenantContextAccessor"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IMultiPlaneContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.MultiPlaneExecutionContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IMultiPlaneContextAccessor"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ICompanyContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IBranchContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IOrganizationContext"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantInfo"));
            AddIfNotNull(_stateTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantInfo"));

            _tenantIdType = compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantId");
        }

        public bool IsTenantState(ITypeSymbol type, bool isMutable)
        {
            if (_excludedTypeNames.Contains(type.Name))
            {
                return false;
            }

            if (_tenantIdType is not null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _tenantIdType))
            {
                return isMutable;
            }

            if (type.TypeKind == TypeKind.Error && string.Equals(type.Name, "TenantId", StringComparison.Ordinal))
            {
                return isMutable;
            }

            if (_stateTypes.Contains(type.OriginalDefinition))
            {
                return true;
            }

            foreach (var iface in type.AllInterfaces)
            {
                if (_stateTypes.Contains(iface.OriginalDefinition))
                {
                    return true;
                }
            }

            var baseType = type.BaseType;
            while (baseType is not null)
            {
                if (_excludedTypeNames.Contains(baseType.Name))
                {
                    return false;
                }

                if (_stateTypes.Contains(baseType.OriginalDefinition))
                {
                    return true;
                }

                baseType = baseType.BaseType;
            }

            if (type.TypeKind == TypeKind.Error && _fallbackScopedTypeNames.Contains(type.Name))
            {
                return true;
            }

            return false;
        }

        private static void AddIfNotNull(HashSet<ISymbol> target, INamedTypeSymbol? symbol)
        {
            if (symbol is not null)
            {
                target.Add(symbol);
            }
        }
    }
}
