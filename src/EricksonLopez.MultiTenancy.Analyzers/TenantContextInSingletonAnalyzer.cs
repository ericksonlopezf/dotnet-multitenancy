// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace EricksonLopez.MultiTenancy.Analyzers;

/// <summary>
/// Detects injection, storage, or dependency-injection registration of scoped tenant and multi-plane context abstractions in singleton services.
/// </summary>
/// <remarks>
/// Emits diagnostic <c>ELMT002</c> when a class named as a singleton/cache/worker/hosted service stores or injects scoped
/// tenant abstractions, or when DI singleton registration methods (<c>AddSingleton</c>, <c>TryAddSingleton</c>,
/// <c>ServiceDescriptor.Singleton</c>) capture scoped tenant context dependencies.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TenantContextInSingletonAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Defines the diagnostic identifier for ELMT002.
    /// </summary>
    public const string DiagnosticId = "ELMT002";

    private const string _helpUri = "https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt002.md";

    private static readonly LocalizableString _title = "Do not reference scoped tenant context in singleton classes";
    private static readonly LocalizableString _messageFormat = "Type '{0}' appears to be a singleton or cache and references scoped tenant context '{1}', which causes captive dependency leaks";
    private static readonly LocalizableString _description = "ITenantContext and ITenantContextAccessor are scoped abstractions. Using them as fields or constructor parameters in singleton classes causes captive dependencies across requests.";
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

    private static readonly ImmutableArray<string> _singletonSuffixes = ImmutableArray.Create(
        "Singleton",
        "Cache",
        "MemoryStore",
        "HostedService",
        "BackgroundService",
        "Worker");

    private static readonly ImmutableHashSet<string> _singletonRegistrationMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "AddSingleton",
        "TryAddSingleton",
        "AddKeyedSingleton",
        "TryAddKeyedSingleton",
        "Singleton",
        "KeyedSingleton");

    private static readonly ImmutableHashSet<string> _serviceProviderResolveMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "GetService",
        "GetRequiredService",
        "GetKeyedService",
        "GetRequiredKeyedService",
        "GetServices");

    private static readonly ImmutableHashSet<string> _excludedTypeNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "TenantContextBuilder",
        "TestTenantContext",
        "TestMultiPlaneContext",
        "MultiPlaneContextBuilder",
        "AmbientMultiPlaneContextAccessor");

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
            compilationContext.RegisterSymbolAction(ctx => AnalyzeNamedType(ctx, symbols), SymbolKind.NamedType);
            compilationContext.RegisterSyntaxNodeAction(ctx => AnalyzeInvocation(ctx, symbols), SyntaxKind.InvocationExpression);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context, CompilationSymbols symbols)
    {
        var namedType = (INamedTypeSymbol)context.Symbol;
        if (namedType.TypeKind != TypeKind.Class || namedType.IsStatic)
        {
            return;
        }

        if (!CompilationSymbols.IsSingletonNamedOrHostedType(namedType))
        {
            return;
        }

        var reportedTypesOnMembers = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        foreach (var member in namedType.GetMembers())
        {
            if (member is IFieldSymbol field && !field.IsStatic && !field.IsImplicitlyDeclared)
            {
                if (symbols.IsScopedTenantContextType(field.Type))
                {
                    reportedTypesOnMembers.Add(field.Type.OriginalDefinition);
                    context.ReportDiagnostic(Diagnostic.Create(
                        _rule,
                        field.Locations[0],
                        namedType.Name,
                        field.Type.Name));
                }
            }
            else if (member is IPropertySymbol property && !property.IsStatic && !property.IsImplicitlyDeclared)
            {
                if (symbols.IsScopedTenantContextType(property.Type))
                {
                    reportedTypesOnMembers.Add(property.Type.OriginalDefinition);
                    context.ReportDiagnostic(Diagnostic.Create(
                        _rule,
                        property.Locations[0],
                        namedType.Name,
                        property.Type.Name));
                }
            }
        }

        // Inspect instance constructors (including C# 12 primary constructors) for scoped context parameters
        // that were not already reported via an explicit field or property on the same class.
        var reportedCtorParamTypes = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            foreach (var parameter in ctor.Parameters)
            {
                if (symbols.IsScopedTenantContextType(parameter.Type) &&
                    !reportedTypesOnMembers.Contains(parameter.Type.OriginalDefinition) &&
                    reportedCtorParamTypes.Add(parameter.Type.OriginalDefinition))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        _rule,
                        parameter.Locations[0],
                        namedType.Name,
                        parameter.Type.Name));
                }
            }
        }
    }

    [SuppressMessage("Major Code Smell", "S3776:Cognitive Complexity of methods should not be too high", Justification = "DI singleton registration analysis checks generic type args, typeof args, and factory lambdas.")]
    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context, CompilationSymbols symbols)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var methodName = GetInvokedMethodName(invocation.Expression, out var genericName);
        if (methodName is null || !_singletonRegistrationMethods.Contains(methodName))
        {
            return;
        }

        if ((methodName is "Singleton" or "KeyedSingleton") && !IsServiceDescriptorCall(invocation, context))
        {
            return;
        }

        var reportedPairs = new HashSet<string>(StringComparer.Ordinal);
        var resolvedMethod = context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol as IMethodSymbol;

        // 1. Check generic type arguments (e.g. AddSingleton<TSvc>(), AddSingleton<TISvc, TSvc>())
        var typeArgs = GetGenericTypeArguments(genericName, resolvedMethod, context);
        if (typeArgs.Count > 0)
        {
            var lastTypeArg = typeArgs[typeArgs.Count - 1];
            var isAmbientAccessorRegistration = IsAmbientMultiPlaneAccessorRegistration(typeArgs, invocation, context);

            if (!isAmbientAccessorRegistration)
            {
                foreach (var typeArg in typeArgs)
                {
                    if (symbols.IsScopedTenantContextType(typeArg))
                    {
                        ReportOnce(context, reportedPairs, invocation.GetLocation(), typeArg.Name, typeArg.Name);
                    }
                }

                if (lastTypeArg is INamedTypeSymbol implNamedType &&
                    !symbols.IsScopedTenantContextType(implNamedType) &&
                    !IsSourceTypeAlreadyAnalyzedAsSingleton(implNamedType, context.Compilation) &&
                    symbols.TryFindScopedDependency(implNamedType, out var capturedDep))
                {
                    ReportOnce(context, reportedPairs, invocation.GetLocation(), implNamedType.Name, capturedDep!.Name);
                }
            }
        }

        // 2. Check typeof(...) arguments and factory lambdas / direct instance arguments
        var typeofArgs = new List<ITypeSymbol>();
        foreach (var arg in invocation.ArgumentList.Arguments)
        {
            if (arg.Expression is TypeOfExpressionSyntax typeOfExpr)
            {
                var argType = context.SemanticModel.GetTypeInfo(typeOfExpr.Type, context.CancellationToken).Type;
                if (argType is not null)
                {
                    typeofArgs.Add(argType);
                }
            }
            else if (arg.Expression is AnonymousFunctionExpressionSyntax lambda)
            {
                var serviceLabel = typeArgs.Count > 0
                    ? typeArgs[0].Name
                    : (typeofArgs.Count > 0 ? typeofArgs[0].Name : "SingletonFactory");

                AnalyzeSingletonFactoryLambda(lambda, serviceLabel, context, symbols, reportedPairs);
            }
            else if (arg.Expression is BaseObjectCreationExpressionSyntax creation)
            {
                var createdType = context.SemanticModel.GetTypeInfo(creation, context.CancellationToken).Type as INamedTypeSymbol;
                if (createdType is not null &&
                    !IsSourceTypeAlreadyAnalyzedAsSingleton(createdType, context.Compilation) &&
                    symbols.TryFindScopedDependency(createdType, out var dep))
                {
                    ReportOnce(context, reportedPairs, creation.GetLocation(), createdType.Name, dep!.Name);
                }
            }
        }

        if (typeofArgs.Count > 0 && !IsAmbientMultiPlaneAccessorTypes(typeofArgs))
        {
            foreach (var argType in typeofArgs)
            {
                if (symbols.IsScopedTenantContextType(argType))
                {
                    ReportOnce(context, reportedPairs, invocation.GetLocation(), argType.Name, argType.Name);
                }
                else if (argType is INamedTypeSymbol namedArgType &&
                         !IsSourceTypeAlreadyAnalyzedAsSingleton(namedArgType, context.Compilation) &&
                         symbols.TryFindScopedDependency(namedArgType, out var dep))
                {
                    ReportOnce(context, reportedPairs, invocation.GetLocation(), namedArgType.Name, dep!.Name);
                }
            }
        }
    }

    private static void AnalyzeSingletonFactoryLambda(
        AnonymousFunctionExpressionSyntax lambda,
        string fallbackServiceName,
        SyntaxNodeAnalysisContext context,
        CompilationSymbols symbols,
        HashSet<string> reportedPairs)
    {
        foreach (var innerInvocation in lambda.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var innerMethodName = GetInvokedMethodName(innerInvocation.Expression, out var innerGeneric);
            if (innerMethodName is null || !_serviceProviderResolveMethods.Contains(innerMethodName))
            {
                continue;
            }

            var resolvedInner = context.SemanticModel.GetSymbolInfo(innerInvocation, context.CancellationToken).Symbol as IMethodSymbol;
            var innerTypeArgs = GetGenericTypeArguments(innerGeneric, resolvedInner, context);
            foreach (var innerType in innerTypeArgs)
            {
                if (symbols.IsScopedTenantContextType(innerType))
                {
                    var ownerName = ResolveEnclosingConstructedServiceName(innerInvocation, fallbackServiceName, context);
                    ReportOnce(context, reportedPairs, innerInvocation.GetLocation(), ownerName, innerType.Name);
                }
            }

            foreach (var arg in innerInvocation.ArgumentList.Arguments)
            {
                if (arg.Expression is TypeOfExpressionSyntax typeOfExpr)
                {
                    var argType = context.SemanticModel.GetTypeInfo(typeOfExpr.Type, context.CancellationToken).Type;
                    if (argType is not null && symbols.IsScopedTenantContextType(argType))
                    {
                        var ownerName = ResolveEnclosingConstructedServiceName(innerInvocation, fallbackServiceName, context);
                        ReportOnce(context, reportedPairs, innerInvocation.GetLocation(), ownerName, argType.Name);
                    }
                }
            }
        }

        foreach (var creation in lambda.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            var createdType = context.SemanticModel.GetTypeInfo(creation, context.CancellationToken).Type as INamedTypeSymbol;
            if (createdType is not null &&
                !IsSourceTypeAlreadyAnalyzedAsSingleton(createdType, context.Compilation) &&
                symbols.TryFindScopedDependency(createdType, out var dep))
            {
                ReportOnce(context, reportedPairs, creation.GetLocation(), createdType.Name, dep!.Name);
            }
        }
    }

    private static string ResolveEnclosingConstructedServiceName(
        SyntaxNode node,
        string fallbackName,
        SyntaxNodeAnalysisContext context)
    {
        var creation = node.Ancestors().OfType<BaseObjectCreationExpressionSyntax>().FirstOrDefault();
        if (creation is not null)
        {
            var type = context.SemanticModel.GetTypeInfo(creation, context.CancellationToken).Type;
            if (type is not null && !string.IsNullOrEmpty(type.Name))
            {
                return type.Name;
            }
        }

        return fallbackName;
    }

    private static bool IsAmbientMultiPlaneAccessorRegistration(
        List<ITypeSymbol> typeArgs,
        InvocationExpressionSyntax invocation,
        SyntaxNodeAnalysisContext context)
    {
        if (IsAmbientMultiPlaneAccessorTypes(typeArgs))
        {
            return true;
        }

        if (typeArgs.Count == 1 && string.Equals(typeArgs[0].Name, "IMultiPlaneContextAccessor", StringComparison.Ordinal))
        {
            foreach (var arg in invocation.ArgumentList.Arguments)
            {
                foreach (var creation in arg.Expression.DescendantNodesAndSelf().OfType<BaseObjectCreationExpressionSyntax>())
                {
                    var created = context.SemanticModel.GetTypeInfo(creation, context.CancellationToken).Type;
                    if (created is not null && string.Equals(created.Name, "AmbientMultiPlaneContextAccessor", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsAmbientMultiPlaneAccessorTypes(List<ITypeSymbol> types)
    {
        return types.Count >= 2 &&
               string.Equals(types[0].Name, "IMultiPlaneContextAccessor", StringComparison.Ordinal) &&
               string.Equals(types[types.Count - 1].Name, "AmbientMultiPlaneContextAccessor", StringComparison.Ordinal);
    }

    private static bool IsSourceTypeAlreadyAnalyzedAsSingleton(
        INamedTypeSymbol type,
        Compilation currentCompilation)
    {
        return SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, currentCompilation.Assembly) &&
               CompilationSymbols.IsSingletonNamedOrHostedType(type);
    }

    private static void ReportOnce(
        SyntaxNodeAnalysisContext context,
        HashSet<string> reportedPairs,
        Location location,
        string ownerName,
        string contextTypeName)
    {
        var key = ownerName + "|" + contextTypeName;
        if (reportedPairs.Add(key))
        {
            context.ReportDiagnostic(Diagnostic.Create(_rule, location, ownerName, contextTypeName));
        }
    }

    private static string? GetInvokedMethodName(ExpressionSyntax expression, out GenericNameSyntax? genericName)
    {
        genericName = null;
        if (expression is MemberAccessExpressionSyntax memberAccess)
        {
            if (memberAccess.Name is GenericNameSyntax g)
            {
                genericName = g;
                return g.Identifier.ValueText;
            }

            return memberAccess.Name.Identifier.ValueText;
        }

        if (expression is GenericNameSyntax directGeneric)
        {
            genericName = directGeneric;
            return directGeneric.Identifier.ValueText;
        }

        if (expression is IdentifierNameSyntax directId)
        {
            return directId.Identifier.ValueText;
        }

        return null;
    }

    private static bool IsServiceDescriptorCall(InvocationExpressionSyntax invocation, SyntaxNodeAnalysisContext context)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        var symbol = context.SemanticModel.GetSymbolInfo(memberAccess.Expression, context.CancellationToken).Symbol;
        if (symbol is INamedTypeSymbol named && string.Equals(named.Name, "ServiceDescriptor", StringComparison.Ordinal))
        {
            return true;
        }

        return memberAccess.Expression.ToString().EndsWith("ServiceDescriptor", StringComparison.Ordinal);
    }

    private static List<ITypeSymbol> GetGenericTypeArguments(
        GenericNameSyntax? genericName,
        IMethodSymbol? resolvedMethod,
        SyntaxNodeAnalysisContext context)
    {
        var result = new List<ITypeSymbol>();
        if (resolvedMethod is not null && resolvedMethod.TypeArguments.Length > 0)
        {
            result.AddRange(resolvedMethod.TypeArguments);
            return result;
        }

        if (genericName is not null)
        {
            foreach (var syntaxType in genericName.TypeArgumentList.Arguments)
            {
                var type = context.SemanticModel.GetTypeInfo(syntaxType, context.CancellationToken).Type;
                if (type is not null)
                {
                    result.Add(type);
                }
            }
        }

        return result;
    }

    private sealed class CompilationSymbols
    {
        private readonly HashSet<ISymbol> _scopedContextTypes = new(SymbolEqualityComparer.Default);

        public CompilationSymbols(Compilation compilation)
        {
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantContext`1"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantContext`1"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantContextAccessor"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ScopedTenantContextAccessor"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IMultiPlaneContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.MultiPlaneExecutionContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IMultiPlaneContextAccessor"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ICompanyContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IBranchContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.IOrganizationContext"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.ITenantInfo"));
            AddIfNotNull(_scopedContextTypes, compilation.GetTypeByMetadataName("EricksonLopez.MultiTenancy.TenantInfo"));
        }

        public static bool IsSingletonNamedOrHostedType(INamedTypeSymbol namedType)
        {
            var typeName = namedType.Name;
            foreach (var suffix in _singletonSuffixes)
            {
                if (typeName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            foreach (var iface in namedType.AllInterfaces)
            {
                if (string.Equals(iface.Name, "IHostedService", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            var baseType = namedType.BaseType;
            while (baseType is not null)
            {
                if (string.Equals(baseType.Name, "BackgroundService", StringComparison.Ordinal))
                {
                    return true;
                }

                baseType = baseType.BaseType;
            }

            return false;
        }

        public bool IsScopedTenantContextType(ITypeSymbol type)
        {
            if (_excludedTypeNames.Contains(type.Name))
            {
                return false;
            }

            if (_scopedContextTypes.Contains(type.OriginalDefinition))
            {
                return true;
            }

            foreach (var iface in type.AllInterfaces)
            {
                if (_scopedContextTypes.Contains(iface.OriginalDefinition))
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

                if (_scopedContextTypes.Contains(baseType.OriginalDefinition))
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

        public bool TryFindScopedDependency(INamedTypeSymbol implType, out ITypeSymbol? dependencyType)
        {
            if (_excludedTypeNames.Contains(implType.Name))
            {
                dependencyType = null;
                return false;
            }

            foreach (var member in implType.GetMembers())
            {
                if (member is IFieldSymbol field && !field.IsStatic && !field.IsImplicitlyDeclared && IsScopedTenantContextType(field.Type))
                {
                    dependencyType = field.Type;
                    return true;
                }

                if (member is IPropertySymbol property && !property.IsStatic && !property.IsImplicitlyDeclared && IsScopedTenantContextType(property.Type))
                {
                    dependencyType = property.Type;
                    return true;
                }
            }

            foreach (var ctor in implType.InstanceConstructors)
            {
                foreach (var param in ctor.Parameters)
                {
                    if (IsScopedTenantContextType(param.Type))
                    {
                        dependencyType = param.Type;
                        return true;
                    }
                }
            }

            dependencyType = null;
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
