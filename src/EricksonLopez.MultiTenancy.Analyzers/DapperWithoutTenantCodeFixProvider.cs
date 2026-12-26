// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EricksonLopez.MultiTenancy.Analyzers;

/// <summary>
/// Provides code fixes for <see cref="DapperWithoutTenantAnalyzer"/> (ELMT003) to automatically parameterize Dapper queries
/// with compile-safe tenant or multi-plane parameters.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DapperWithoutTenantCodeFixProvider)), Shared]
public sealed class DapperWithoutTenantCodeFixProvider : CodeFixProvider
{
    private const string _dapperExtensionsNamespace = "EricksonLopez.MultiTenancy.Dapper";

    private enum ContextVariableKind
    {
        TenantContext,
        MultiPlaneContext,
        CompanyContext,
        TenantInfo,
        TenantId,
        TenantContextAccessor
    }

    /// <inheritdoc />
    public sealed override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DapperWithoutTenantAnalyzer.DiagnosticId);

    /// <inheritdoc />
    public sealed override FixAllProvider GetFixAllProvider() =>
        WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        // Stryker disable once boolean : ConfigureAwait optimization
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        // Stryker disable once linq : Diagnostic collection non-empty contract
        var diagnostic = context.Diagnostics[0];
        var diagnosticSpan = diagnostic.Location.SourceSpan;

        var invocation = root.FindToken(diagnosticSpan.Start).Parent?.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        if (invocation is null || invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return;
        }

        // Stryker disable once boolean : ConfigureAwait optimization
        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        var (tenantContextVar, contextKind) = ResolveTenantContextVariable(invocation, semanticModel, context.CancellationToken);

        var paramArg = DapperWithoutTenantAnalyzer.ResolveParameterArgument(
            invocation,
            memberAccess,
            semanticModel,
            context.CancellationToken,
            out var paramPosition,
            out _);

        if (paramArg?.Expression is AnonymousObjectCreationExpressionSyntax anon)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: "Add tenant parameter to anonymous object",
                    createChangedDocument: _ => AddTenantParameterToAnonymousObjectAsync(context.Document, root, anon, tenantContextVar, contextKind),
                    equivalenceKey: "AddTenantParameterToAnonymousObject"),
                diagnostic);
            return;
        }

        var canCreateOrWrap = CanEmitDynamicParametersFix(paramArg, contextKind, semanticModel, context.CancellationToken);
        if (canCreateOrWrap)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    title: "Wrap parameters with .WithTenant(tenantContext)",
                    createChangedDocument: _ => AddWithTenantAsync(context.Document, root, invocation, paramArg, paramPosition, tenantContextVar, contextKind),
                    equivalenceKey: "WrapWithTenant"),
                diagnostic);
        }
    }

    private static bool CanEmitDynamicParametersFix(
        ArgumentSyntax? paramArg,
        ContextVariableKind contextKind,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken)
    {
        if (contextKind is not (ContextVariableKind.TenantContext or ContextVariableKind.MultiPlaneContext or ContextVariableKind.CompanyContext))
        {
            return false;
        }

        if (paramArg is null || paramArg.Expression.IsKind(SyntaxKind.NullLiteralExpression))
        {
            return true;
        }

        if (semanticModel is null)
        {
            return false;
        }

        var exprType = semanticModel.GetTypeInfo(paramArg.Expression, cancellationToken).Type;
        if (exprType is null)
        {
            return false;
        }

        return string.Equals(exprType.Name, "DynamicParameters", StringComparison.Ordinal) ||
               exprType.ToDisplayString() == "Dapper.DynamicParameters";
    }

    private static Task<Document> AddWithTenantAsync(
        Document document,
        SyntaxNode root,
        InvocationExpressionSyntax invocation,
        ArgumentSyntax? paramArg,
        int paramPosition,
        string tenantContextVar,
        ContextVariableKind contextKind)
    {
        var createMethodName = contextKind switch
        {
            ContextVariableKind.MultiPlaneContext => "CreateMultiPlaneParameters",
            ContextVariableKind.CompanyContext => "CreateCompanyParameters",
            _ => "CreateTenantParameters"
        };

        var wrapMethodName = contextKind switch
        {
            ContextVariableKind.MultiPlaneContext => "WithMultiPlaneContext",
            ContextVariableKind.CompanyContext => "WithRequiredCompany",
            _ => "WithTenant"
        };

        if (paramArg is null || paramArg.Expression.IsKind(SyntaxKind.NullLiteralExpression))
        {
            var createParamsExpr = SyntaxFactory.InvocationExpression(
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.IdentifierName(tenantContextVar),
                    SyntaxFactory.IdentifierName(createMethodName)));

            InvocationExpressionSyntax newInvocation;
            if (paramArg is not null)
            {
                var replacedNullArg = paramArg.NameColon is not null
                    ? paramArg.WithExpression(createParamsExpr)
                    : SyntaxFactory.Argument(createParamsExpr);
                var replacedNullArgs = invocation.ArgumentList.Arguments.Replace(paramArg, replacedNullArg);
                newInvocation = invocation.WithArgumentList(invocation.ArgumentList.WithArguments(replacedNullArgs));
            }
            else
            {
                var args = invocation.ArgumentList.Arguments;
                var hasPrecedingNamedArg = args.Take(Math.Min(paramPosition, args.Count)).Any(static a => a.NameColon is not null);

                if (hasPrecedingNamedArg || args.Count < paramPosition)
                {
                    var namedArg = SyntaxFactory.Argument(
                        SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("param")),
                        default,
                        createParamsExpr);
                    newInvocation = invocation.AddArgumentListArguments(namedArg);
                }
                else if (args.Count == paramPosition && args.All(static a => a.NameColon is null))
                {
                    newInvocation = invocation.AddArgumentListArguments(SyntaxFactory.Argument(createParamsExpr));
                }
                else if (args[paramPosition].NameColon is not null)
                {
                    var namedArg = SyntaxFactory.Argument(
                        SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("param")),
                        default,
                        createParamsExpr);
                    var insertedNamed = args.Insert(paramPosition, namedArg);
                    newInvocation = invocation.WithArgumentList(invocation.ArgumentList.WithArguments(insertedNamed));
                }
                else
                {
                    var insertedPositional = args.Insert(paramPosition, SyntaxFactory.Argument(createParamsExpr));
                    newInvocation = invocation.WithArgumentList(invocation.ArgumentList.WithArguments(insertedPositional));
                }
            }

            var newRoot = EnsureUsingDirective(root.ReplaceNode(invocation, newInvocation), _dapperExtensionsNamespace);
            return Task.FromResult(document.WithSyntaxRoot(newRoot));
        }

        var targetExpr = paramArg.Expression is ParenthesizedExpressionSyntax or IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ObjectCreationExpressionSyntax
            ? paramArg.Expression
            : SyntaxFactory.ParenthesizedExpression(paramArg.Expression);

        var wrappedExpr = SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                targetExpr,
                SyntaxFactory.IdentifierName(wrapMethodName)),
            SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Argument(SyntaxFactory.IdentifierName(tenantContextVar)))));

        var replacementArg = paramArg.NameColon is not null
            ? paramArg.WithNameColon(paramArg.NameColon).WithExpression(wrappedExpr)
            : SyntaxFactory.Argument(wrappedExpr);

        var replacedArgs = invocation.ArgumentList.Arguments.Replace(paramArg, replacementArg);
        var updatedInvocation = invocation.WithArgumentList(invocation.ArgumentList.WithArguments(replacedArgs));

        var updatedRoot = EnsureUsingDirective(root.ReplaceNode(invocation, updatedInvocation), _dapperExtensionsNamespace);
        return Task.FromResult(document.WithSyntaxRoot(updatedRoot));
    }

    private static Task<Document> AddTenantParameterToAnonymousObjectAsync(
        Document document,
        SyntaxNode root,
        AnonymousObjectCreationExpressionSyntax anon,
        string tenantContextVar,
        ContextVariableKind contextKind)
    {
        var memberName = contextKind == ContextVariableKind.CompanyContext ? "CompanyId" : "TenantId";
        var valueExpr = BuildAnonymousTenantIdValueExpression(tenantContextVar, contextKind);

        var tenantMember = SyntaxFactory.AnonymousObjectMemberDeclarator(
            SyntaxFactory.NameEquals(SyntaxFactory.IdentifierName(memberName)),
            valueExpr);

        var newAnon = anon.WithInitializers(anon.Initializers.Add(tenantMember));
        var newRoot = root.ReplaceNode(anon, newAnon);
        return Task.FromResult(document.WithSyntaxRoot(newRoot));
    }

    private static ExpressionSyntax BuildAnonymousTenantIdValueExpression(string variableName, ContextVariableKind kind)
    {
        return kind switch
        {
            // <mpCtx>.TenantId.Value
            ContextVariableKind.MultiPlaneContext => SyntaxFactory.ParseExpression($"{variableName}.TenantId.Value"),
            // <coCtx>.CompanyId
            ContextVariableKind.CompanyContext => SyntaxFactory.ParseExpression($"{variableName}.CompanyId"),
            // <tenantInfo>.Id.Value
            ContextVariableKind.TenantInfo => SyntaxFactory.ParseExpression($"{variableName}.Id.Value"),
            // <tenantId>.Value
            ContextVariableKind.TenantId => SyntaxFactory.ParseExpression($"{variableName}.Value"),
            // <accessor>.TenantContext!.RequiredTenant.Id.Value
            ContextVariableKind.TenantContextAccessor => SyntaxFactory.ParseExpression($"{variableName}.TenantContext!.RequiredTenant.Id.Value"),
            // <tenantContext>.RequiredTenant.Id.Value
            _ => SyntaxFactory.ParseExpression($"{variableName}.RequiredTenant.Id.Value")
        };
    }

    private static SyntaxNode EnsureUsingDirective(SyntaxNode root, string namespaceName)
    {
        if (root is not CompilationUnitSyntax compilationUnit)
        {
            return root;
        }

        foreach (var existing in compilationUnit.Usings)
        {
            if (existing.StaticKeyword.IsKind(SyntaxKind.None) &&
                existing.Alias is null &&
                string.Equals(existing.Name?.ToString(), namespaceName, StringComparison.Ordinal))
            {
                return root;
            }
        }

        foreach (var member in compilationUnit.Members)
        {
            if (member is BaseNamespaceDeclarationSyntax ns &&
                string.Equals(ns.Name.ToString(), namespaceName, StringComparison.Ordinal))
            {
                return root;
            }
        }

        var trailingTrivia = compilationUnit.Usings.Count > 0
            ? compilationUnit.Usings[compilationUnit.Usings.Count - 1].GetTrailingTrivia()
            : SyntaxFactory.TriviaList(SyntaxFactory.LineFeed);

        var usingDirective = SyntaxFactory.UsingDirective(
                SyntaxFactory.ParseName(namespaceName).WithLeadingTrivia(SyntaxFactory.Space))
            .WithTrailingTrivia(trailingTrivia);

        return compilationUnit.AddUsings(usingDirective);
    }

    private static (string Name, ContextVariableKind Kind) ResolveTenantContextVariable(
        SyntaxNode node,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken)
    {
        if (semanticModel is not null)
        {
            // 1. Check enclosing method / local function parameters first (closest lexical scope)
            var methodDecl = node.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
            if (methodDecl is not null)
            {
                foreach (var param in methodDecl.ParameterList.Parameters)
                {
                    if (param.Type is null)
                    {
                        continue;
                    }

                    var paramType = semanticModel.GetTypeInfo(param.Type, cancellationToken).Type;
                    if (paramType is not null && TryClassifyContextType(paramType, out var kind))
                    {
                        return (param.Identifier.ValueText, kind);
                    }
                }
            }

            // 2. Check enclosing type fields, primary constructor parameters, and properties
            var typeDecl = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            if (typeDecl is not null && semanticModel.GetDeclaredSymbol(typeDecl, cancellationToken) is INamedTypeSymbol typeSymbol)
            {
                foreach (var member in typeSymbol.GetMembers())
                {
                    if (member is IFieldSymbol field && !field.IsImplicitlyDeclared && TryClassifyContextType(field.Type, out var fKind))
                    {
                        return (field.Name, fKind);
                    }
                }

                if (typeDecl.ParameterList is not null)
                {
                    foreach (var primaryParam in typeDecl.ParameterList.Parameters)
                    {
                        if (primaryParam.Type is null)
                        {
                            continue;
                        }

                        var pType = semanticModel.GetTypeInfo(primaryParam.Type, cancellationToken).Type;
                        if (pType is not null && TryClassifyContextType(pType, out var pKind))
                        {
                            return (primaryParam.Identifier.ValueText, pKind);
                        }
                    }
                }

                foreach (var member in typeSymbol.GetMembers())
                {
                    if (member is IPropertySymbol prop && !prop.IsImplicitlyDeclared && TryClassifyContextType(prop.Type, out var propKind))
                    {
                        return (prop.Name, propKind);
                    }
                }
            }
        }

        return (ResolveFallbackSyntaxVariableName(node), ContextVariableKind.TenantContext);
    }

    private static bool TryClassifyContextType(ITypeSymbol type, out ContextVariableKind kind)
    {
        if (MatchesTypeOrInterface(type, "ITenantContext") || MatchesTypeOrInterface(type, "TenantContext") || MatchesTypeOrInterface(type, "IOrganizationContext"))
        {
            kind = ContextVariableKind.TenantContext;
            return true;
        }

        if (MatchesTypeOrInterface(type, "IMultiPlaneContext") || MatchesTypeOrInterface(type, "MultiPlaneExecutionContext"))
        {
            kind = ContextVariableKind.MultiPlaneContext;
            return true;
        }

        if (MatchesTypeOrInterface(type, "ICompanyContext"))
        {
            kind = ContextVariableKind.CompanyContext;
            return true;
        }

        if (MatchesTypeOrInterface(type, "ITenantContextAccessor") || MatchesTypeOrInterface(type, "ScopedTenantContextAccessor"))
        {
            kind = ContextVariableKind.TenantContextAccessor;
            return true;
        }

        if (MatchesTypeOrInterface(type, "ITenantInfo") || MatchesTypeOrInterface(type, "TenantInfo"))
        {
            kind = ContextVariableKind.TenantInfo;
            return true;
        }

        if (string.Equals(type.OriginalDefinition.Name, "TenantId", StringComparison.Ordinal))
        {
            kind = ContextVariableKind.TenantId;
            return true;
        }

        kind = ContextVariableKind.TenantContext;
        return false;
    }

    private static bool MatchesTypeOrInterface(ITypeSymbol type, string targetName)
    {
        if (string.Equals(type.OriginalDefinition.Name, targetName, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (string.Equals(iface.OriginalDefinition.Name, targetName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        var baseType = type.BaseType;
        while (baseType is not null)
        {
            if (string.Equals(baseType.OriginalDefinition.Name, targetName, StringComparison.Ordinal))
            {
                return true;
            }

            baseType = baseType.BaseType;
        }

        return false;
    }

    private static string ResolveFallbackSyntaxVariableName(SyntaxNode node)
    {
        var typeDecl = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (typeDecl is not null)
        {
            var field = typeDecl.Members.OfType<FieldDeclarationSyntax>()
                .SelectMany(static f => f.Declaration.Variables)
                .Select(static v => v.Identifier.ValueText)
                .FirstOrDefault(static name => name.IndexOf("tenant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               name.IndexOf("ctx", StringComparison.OrdinalIgnoreCase) >= 0);
            if (field is not null)
            {
                return field;
            }

            if (typeDecl.ParameterList is not null)
            {
                var primaryParam = typeDecl.ParameterList.Parameters
                    .Select(static p => p.Identifier.ValueText)
                    .FirstOrDefault(static name => name.IndexOf("tenant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                   name.IndexOf("ctx", StringComparison.OrdinalIgnoreCase) >= 0);
                if (primaryParam is not null)
                {
                    return primaryParam;
                }
            }

            var prop = typeDecl.Members.OfType<PropertyDeclarationSyntax>()
                .Select(static p => p.Identifier.ValueText)
                .FirstOrDefault(static name => name.IndexOf("tenant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               name.IndexOf("ctx", StringComparison.OrdinalIgnoreCase) >= 0);
            if (prop is not null)
            {
                return prop;
            }
        }

        var methodDecl = node.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (methodDecl is not null)
        {
            var param = methodDecl.ParameterList.Parameters
                .Select(static p => p.Identifier.ValueText)
                .FirstOrDefault(static name => name.IndexOf("tenant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                               name.IndexOf("ctx", StringComparison.OrdinalIgnoreCase) >= 0);
            if (param is not null)
            {
                return param;
            }
        }

        return "tenantContext";
    }
}
