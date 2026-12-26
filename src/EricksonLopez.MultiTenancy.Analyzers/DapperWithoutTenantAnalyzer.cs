// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace EricksonLopez.MultiTenancy.Analyzers;

/// <summary>
/// Detects Dapper database queries executed in tenant-aware contexts without explicit tenant parameterization.
/// </summary>
/// <remarks>
/// Emits diagnostic <c>ELMT003</c> when a Dapper method (<c>Query*</c>, <c>Execute*</c>) is invoked on a database
/// connection inside a tenant-aware type or method without passing a recognized tenant parameter or helper
/// (<c>WithTenant</c>, <c>CreateTenantParameters</c>, <c>WithMultiPlaneContext</c>, <c>WithCompany</c>).
/// Custom parameter names can be configured via <see cref="TenantParameterNamesConfigKey"/>.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DapperWithoutTenantAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Defines the diagnostic identifier for ELMT003.
    /// </summary>
    public const string DiagnosticId = "ELMT003";

    private const string _helpUri = "https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt003.md";

    private static readonly LocalizableString _title = "Dapper query executed without tenant parameter in tenant-aware context";
    private static readonly LocalizableString _messageFormat = "Dapper invocation '{0}' in tenant-aware context '{1}' does not provide tenant parameters via WithTenant() or CreateTenantParameters()";
    private static readonly LocalizableString _description = "In multi-tenant services and repositories with an active ITenantContext, executing Dapper queries without explicit tenant parameters risks cross-tenant data exposure.";
    private const string _category = "Security";

    private static readonly DiagnosticDescriptor _rule = new(
        DiagnosticId,
        _title,
        _messageFormat,
        _category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: _description,
        helpLinkUri: _helpUri);

    private static readonly ImmutableHashSet<string> _dapperMethodNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Query", "QueryAsync",
        "QueryFirst", "QueryFirstAsync",
        "QueryFirstOrDefault", "QueryFirstOrDefaultAsync",
        "QuerySingle", "QuerySingleAsync",
        "QuerySingleOrDefault", "QuerySingleOrDefaultAsync",
        "QueryMultiple", "QueryMultipleAsync",
        "QueryUnbufferedAsync",
        "Execute", "ExecuteAsync",
        "ExecuteScalar", "ExecuteScalarAsync",
        "ExecuteReader", "ExecuteReaderAsync"
    );

    private static readonly ImmutableHashSet<string> _tenantTypeNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "ITenantContext",
        "TenantContext",
        "ITenantContextAccessor",
        "ScopedTenantContextAccessor",
        "IMultiPlaneContext",
        "MultiPlaneExecutionContext",
        "IMultiPlaneContextAccessor",
        "IOrganizationContext",
        "ICompanyContext",
        "IBranchContext",
        "ITenantInfo",
        "TenantInfo",
        "TenantId");

    private static readonly ImmutableArray<string> _tenantHelperMethods = ImmutableArray.Create(
        "WithTenant",
        "CreateTenantParameters",
        "WithOrganization",
        "WithMultiPlaneContext",
        "CreateMultiPlaneParameters",
        "WithRequiredCompany",
        "CreateCompanyParameters",
        "WithCompany");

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

        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return;
        }

        var methodName = memberAccess.Name.Identifier.ValueText;
        if (!_dapperMethodNames.Contains(methodName))
        {
            return;
        }

        // Verify if target receiver is a DbConnection or Dapper method
        if (!IsDatabaseConnectionOrDapperCall(memberAccess, context))
        {
            return;
        }

        // Verify if the enclosing scope (method or class) is tenant-aware
        var enclosingType = context.ContainingSymbol?.ContainingType;
        if (enclosingType is null || (!IsTypeTenantAware(enclosingType) && !IsMethodTenantAware(invocation, context)))
        {
            return;
        }

        // Check the arguments passed to the Dapper method
        var tenantParameterNames = GetTenantParameterNames(context);
        if (!HasTenantParameter(invocation, memberAccess, tenantParameterNames, context.SemanticModel, context.CancellationToken))
        {
            var diagnostic = Diagnostic.Create(
                _rule,
                memberAccess.Name.GetLocation(),
                methodName,
                enclosingType.Name);

            context.ReportDiagnostic(diagnostic);
        }
    }

    private static bool IsDatabaseConnectionOrDapperCall(MemberAccessExpressionSyntax memberAccess, SyntaxNodeAnalysisContext context)
    {
        var symbolInfo = context.SemanticModel.GetSymbolInfo(memberAccess.Expression, context.CancellationToken);
        if (symbolInfo.Symbol is INamespaceSymbol)
        {
            return false;
        }

        if (symbolInfo.Symbol is INamedTypeSymbol namedReceiver &&
            (string.Equals(namedReceiver.Name, "SqlMapper", StringComparison.Ordinal) ||
             ContainsIgnoreCase(namedReceiver.ToDisplayString(), "Dapper")))
        {
            return true;
        }

        var typeInfo = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
        if (typeInfo is not null && IsDatabaseConnectionType(typeInfo))
        {
            return true;
        }

        var exprText = memberAccess.Expression.ToString();
        return ContainsIgnoreCase(exprText, "conn") || ContainsIgnoreCase(exprText, "db");
    }

    private static bool IsDatabaseConnectionType(ITypeSymbol type)
    {
        var current = type;
        while (current is not null)
        {
            var fullName = current.ToDisplayString();
            // Stryker disable once string : Exact type match fallback
            if (fullName is "System.Data.IDbConnection" or "System.Data.Common.DbConnection")
            {
                return true;
            }

            if (ContainsIgnoreCase(fullName, "DbConnection") || ContainsIgnoreCase(fullName, "Dapper"))
            {
                return true;
            }

            // Stryker disable once equality, string, logical : Subsumed interface match
            if (current.AllInterfaces.Any(static i =>
                i.ToDisplayString() == "System.Data.IDbConnection" ||
                ContainsIgnoreCase(i.ToDisplayString(), "DbConnection")))
            {
                return true;
            }

            current = current.BaseType;
        }

        return false;
    }

    [SuppressMessage("Major Code Smell", "S3776:Cognitive Complexity of methods should not be too high", Justification = "Roslyn member examination requires checking fields, properties, and constructors.")]
    private static bool IsTypeTenantAware(INamedTypeSymbol namedType)
    {
        foreach (var member in namedType.GetMembers())
        {
            if (member is IFieldSymbol field && IsTenantType(field.Type))
            {
                return true;
            }

            if (member is IPropertySymbol prop && IsTenantType(prop.Type))
            {
                return true;
            }

            if (member is IMethodSymbol method && method.MethodKind == MethodKind.Constructor && method.Parameters.Any(static p => IsTenantType(p.Type)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMethodTenantAware(InvocationExpressionSyntax invocation, SyntaxNodeAnalysisContext context)
    {
        var methodDecl = invocation.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (methodDecl is not null)
        {
            foreach (var param in methodDecl.ParameterList.Parameters)
            {
                if (param.Type is null)
                {
                    continue;
                }

                var type = context.SemanticModel.GetTypeInfo(param.Type, context.CancellationToken).Type;
                if (type is not null && IsTenantType(type))
                {
                    return true;
                }
            }
        }

        var localFunc = invocation.Ancestors().OfType<LocalFunctionStatementSyntax>().FirstOrDefault();
        if (localFunc is not null)
        {
            foreach (var param in localFunc.ParameterList.Parameters)
            {
                if (param.Type is null)
                {
                    continue;
                }

                var type = context.SemanticModel.GetTypeInfo(param.Type, context.CancellationToken).Type;
                if (type is not null && IsTenantType(type))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool IsTenantType(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error)
        {
            return _tenantTypeNames.Contains(type.Name);
        }

        if (_tenantTypeNames.Contains(type.OriginalDefinition.Name))
        {
            return true;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (_tenantTypeNames.Contains(iface.OriginalDefinition.Name))
            {
                return true;
            }
        }

        var baseType = type.BaseType;
        while (baseType is not null)
        {
            if (_tenantTypeNames.Contains(baseType.OriginalDefinition.Name))
            {
                return true;
            }

            baseType = baseType.BaseType;
        }

        return false;
    }

    /// <summary>
    /// Option key in .editorconfig for declaring custom tenant parameter discriminator names.
    /// </summary>
    public const string TenantParameterNamesConfigKey = "dotnet_diagnostic.ELMT003.tenant_parameter_names";

    private static readonly ImmutableHashSet<string> _defaultTenantParameterNames = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "TenantId",
        "tenant_id",
        "TenantIdentifier",
        "tenant_identifier",
        "Tenant",
        "CompanyId",
        "company_id"
    );

    private static readonly char[] _configSeparators = { ',', ';' };

    private static ImmutableHashSet<string> GetTenantParameterNames(SyntaxNodeAnalysisContext context)
    {
        try
        {
            var configOptions = context.Options.AnalyzerConfigOptionsProvider.GetOptions(context.Node.SyntaxTree);
            if (configOptions.TryGetValue(TenantParameterNamesConfigKey, out var configuredNames) ||
                configOptions.TryGetValue("dotnet_diagnostic.elmt003.tenant_parameter_names", out configuredNames) ||
                configOptions.TryGetValue("elmt003.tenant_parameter_names", out configuredNames))
            {
                if (!string.IsNullOrWhiteSpace(configuredNames))
                {
                    var builder = ImmutableHashSet.CreateBuilder(StringComparer.OrdinalIgnoreCase);
                    builder.UnionWith(_defaultTenantParameterNames);

                    var parts = configuredNames.Split(_configSeparators, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var part in parts)
                    {
                        var trimmed = part.Trim();
                        if (!string.IsNullOrEmpty(trimmed))
                        {
                            builder.Add(trimmed);
                        }
                    }

                    return builder.ToImmutable();
                }
            }
        }
        catch
        {
            // Defensive fallback to defaults on config read failure
        }

        return _defaultTenantParameterNames;
    }

    internal static ArgumentSyntax? ResolveParameterArgument(
        InvocationExpressionSyntax invocation,
        MemberAccessExpressionSyntax memberAccess,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken,
        out int resolvedParamPosition,
        out bool isStaticSqlMapperCall)
    {
        var arguments = invocation.ArgumentList.Arguments;
        isStaticSqlMapperCall = IsStaticSqlMapperCall(memberAccess, semanticModel, cancellationToken);
        resolvedParamPosition = isStaticSqlMapperCall ? 2 : 1;

        var namedParam = arguments.FirstOrDefault(static a =>
            a.NameColon is not null &&
            (string.Equals(a.NameColon.Name.Identifier.ValueText, "param", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(a.NameColon.Name.Identifier.ValueText, "parameters", StringComparison.OrdinalIgnoreCase)));

        if (namedParam is not null)
        {
            return namedParam;
        }

        if (semanticModel is not null)
        {
            var resolvedMethod = semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
            if (resolvedMethod is not null)
            {
                for (int i = 0; i < resolvedMethod.Parameters.Length; i++)
                {
                    var pName = resolvedMethod.Parameters[i].Name;
                    if (string.Equals(pName, "param", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(pName, "parameters", StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedParamPosition = i;
                        if (arguments.Count > i && arguments[i].NameColon is null)
                        {
                            return arguments[i];
                        }

                        return null;
                    }

                    if (string.Equals(resolvedMethod.Parameters[i].Type.Name, "CommandDefinition", StringComparison.Ordinal))
                    {
                        if (arguments.Count > i && arguments[i].Expression is BaseObjectCreationExpressionSyntax cmdCreation &&
                            cmdCreation.ArgumentList is not null)
                        {
                            return ExtractCommandDefinitionParameterArg(cmdCreation.ArgumentList.Arguments);
                        }

                        return null;
                    }
                }
            }
        }

        if (arguments.Count > resolvedParamPosition && arguments[resolvedParamPosition].NameColon is null)
        {
            return arguments[resolvedParamPosition];
        }

        return null;
    }

    private static ArgumentSyntax? ExtractCommandDefinitionParameterArg(SeparatedSyntaxList<ArgumentSyntax> cmdArgs)
    {
        var named = cmdArgs.FirstOrDefault(static a =>
            a.NameColon is not null &&
            (string.Equals(a.NameColon.Name.Identifier.ValueText, "parameters", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(a.NameColon.Name.Identifier.ValueText, "param", StringComparison.OrdinalIgnoreCase)));

        if (named is not null)
        {
            return named;
        }

        if (cmdArgs.Count > 1 && cmdArgs[1].NameColon is null)
        {
            return cmdArgs[1];
        }

        return null;
    }

    private static bool IsStaticSqlMapperCall(
        MemberAccessExpressionSyntax memberAccess,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken)
    {
        if (semanticModel is not null)
        {
            var receiverSymbol = semanticModel.GetSymbolInfo(memberAccess.Expression, cancellationToken).Symbol;
            if (receiverSymbol is INamedTypeSymbol namedType &&
                (string.Equals(namedType.Name, "SqlMapper", StringComparison.Ordinal) || namedType.IsStatic))
            {
                return true;
            }
        }

        var receiverText = memberAccess.Expression.ToString();
        return string.Equals(receiverText, "SqlMapper", StringComparison.Ordinal) ||
               receiverText.EndsWith(".SqlMapper", StringComparison.Ordinal);
    }

    [SuppressMessage("Major Code Smell", "S3776:Cognitive Complexity of methods should not be too high", Justification = "Roslyn AST parameter and syntax inspection requires checking multiple syntax forms.")]
    private static bool HasTenantParameter(
        InvocationExpressionSyntax invocation,
        MemberAccessExpressionSyntax memberAccess,
        ImmutableHashSet<string> tenantNames,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var paramArg = ResolveParameterArgument(
            invocation,
            memberAccess,
            semanticModel,
            cancellationToken,
            out _,
            out _);

        if (paramArg is null)
        {
            return false;
        }

        var paramExpr = paramArg.Expression;

        if (paramExpr is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.NullLiteralExpression))
        {
            return false;
        }

        if (paramExpr is AnonymousObjectCreationExpressionSyntax anon)
        {
            foreach (var init in anon.Initializers)
            {
                if (init.NameEquals is not null)
                {
                    var name = init.NameEquals.Name.Identifier.ValueText;
                    if (tenantNames.Contains(name))
                    {
                        return true;
                    }
                }

                // Do not treat unrelated string literals like new { Tag = "tenant-signup" } as tenant discriminators.
                if (init.Expression is LiteralExpressionSyntax)
                {
                    continue;
                }

                var initText = init.Expression.ToString();
                if (tenantNames.Any(t => ContainsIgnoreCase(initText, t)) ||
                    ContainsIgnoreCase(initText, "TenantContext") ||
                    ContainsIgnoreCase(initText, "MultiPlaneContext") ||
                    ContainsIgnoreCase(initText, "OrganizationContext") ||
                    ContainsIgnoreCase(initText, "CompanyContext"))
                {
                    return true;
                }
            }

            return false;
        }

        if (paramExpr is IdentifierNameSyntax identifier)
        {
            var varName = identifier.Identifier.ValueText;
            // Stryker disable once string : Snake case identifier match
            if (tenantNames.Contains(varName))
            {
                return true;
            }

            // Stryker disable once linq : Ancestor method declaration search
            var enclosingMethod = invocation.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
            if (enclosingMethod is not null)
            {
                // 1. Check variable declarations: var x = ...
                var declarators = enclosingMethod.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                    .Where(v => v.Identifier.ValueText == varName);

                foreach (var decl in declarators)
                {
                    if (decl.Initializer?.Value is { } initExpr)
                    {
                        var initText = initExpr.ToString();
                        if (ContainsTenantHelperCall(initText) ||
                            tenantNames.Any(t => ContainsIgnoreCase(initText, t)))
                        {
                            return true;
                        }
                    }
                }

                // 2. Check variable assignments: x = ...
                var assignments = enclosingMethod.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                    .Where(a => a.Left is IdentifierNameSyntax id && id.Identifier.ValueText == varName);

                foreach (var assign in assignments)
                {
                    var rightText = assign.Right.ToString();
                    // Stryker disable once string, logical : Assignment text heuristic
                    if (ContainsTenantHelperCall(rightText) ||
                        tenantNames.Any(t => ContainsIgnoreCase(rightText, t)))
                    {
                        return true;
                    }
                }

                // 3. Check methods configuring the variable: x.WithTenant(...), x.WithMultiPlaneContext(...), or x.Add("TenantId", ...)
                var invocations = enclosingMethod.DescendantNodes().OfType<InvocationExpressionSyntax>();
                foreach (var inv in invocations)
                {
                    // Stryker disable once statement, block : Skip current invocation
                    if (inv == invocation)
                    {
                        continue;
                    }

                    if (inv.Expression is MemberAccessExpressionSyntax ma &&
                        ma.Expression is IdentifierNameSyntax id &&
                        id.Identifier.ValueText == varName)
                    {
                        var memberName = ma.Name.Identifier.ValueText;
                        if (IsTenantHelperMethodName(memberName))
                        {
                            return true;
                        }

                        if (string.Equals(memberName, "Add", StringComparison.OrdinalIgnoreCase))
                        {
                            var argsText = inv.ArgumentList.ToString();
                            if (tenantNames.Any(t => ContainsIgnoreCase(argsText, $"\"{t}\"")))
                            {
                                return true;
                            }
                        }
                    }

                    // Stryker disable once logical, linq : Helper invocation argument matching
                    if (inv.Expression is IdentifierNameSyntax fnId &&
                        IsTenantHelperMethodName(fnId.Identifier.ValueText) &&
                        inv.ArgumentList.Arguments.Any(a => a.Expression is IdentifierNameSyntax argId && argId.Identifier.ValueText == varName))
                    {
                        return true;
                    }
                    // Stryker disable once logical, linq : Helper invocation argument matching
                    else if (inv.Expression is MemberAccessExpressionSyntax staticMa &&
                             IsTenantHelperMethodName(staticMa.Name.Identifier.ValueText) &&
                             inv.ArgumentList.Arguments.Any(a => a.Expression is IdentifierNameSyntax argId && argId.Identifier.ValueText == varName))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // Check expression text
        if (paramExpr is LiteralExpressionSyntax)
        {
            return false;
        }

        var exprText = paramExpr.ToString();
        return ContainsTenantHelperCall(exprText) ||
               tenantNames.Any(t => ContainsIgnoreCase(exprText, t));
    }

    private static bool IsTenantHelperMethodName(string methodName)
    {
        foreach (var helper in _tenantHelperMethods)
        {
            if (string.Equals(methodName, helper, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsTenantHelperCall(string text)
    {
        foreach (var helper in _tenantHelperMethods)
        {
            if (ContainsIgnoreCase(text, helper))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsIgnoreCase(string source, string value)
    {
        return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
