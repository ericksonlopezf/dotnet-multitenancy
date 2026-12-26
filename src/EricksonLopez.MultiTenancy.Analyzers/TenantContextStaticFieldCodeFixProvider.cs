// Copyright © Erickson Lopez. MIT License.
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
/// Provides a code fix for <see cref="TenantContextStaticFieldAnalyzer"/> (ELMT001) that removes the static modifier
/// from fields and properties while preserving leading comments and indentation trivia.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(TenantContextStaticFieldCodeFixProvider)), Shared]
public sealed class TenantContextStaticFieldCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public sealed override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(TenantContextStaticFieldAnalyzer.DiagnosticId);

    /// <inheritdoc />
    public sealed override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        // Stryker disable once boolean : ConfigureAwait optimization
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        // Stryker disable once linq : Diagnostic collection non-empty contract
        var diagnostic = context.Diagnostics.First();
        var diagnosticSpan = diagnostic.Location.SourceSpan;

        var declaration = root?.FindToken(diagnosticSpan.Start).Parent?.AncestorsAndSelf()
            .FirstOrDefault(static n => n is FieldDeclarationSyntax or PropertyDeclarationSyntax) as MemberDeclarationSyntax;
        if (declaration is null)
        {
            return;
        }

        var title = declaration is PropertyDeclarationSyntax
            ? "Remove static modifier from tenant context property"
            : "Remove static modifier from tenant context field";

        context.RegisterCodeFix(
            CodeAction.Create(
                title: title,
                createChangedDocument: c => RemoveStaticModifierAsync(context.Document, declaration, c),
                equivalenceKey: title),
            diagnostic);
    }

    private static async Task<Document> RemoveStaticModifierAsync(
        Document document,
        MemberDeclarationSyntax memberDecl,
        CancellationToken cancellationToken)
    {
        var modifiers = GetModifiers(memberDecl);
        var staticIndex = -1;
        for (int i = 0; i < modifiers.Count; i++)
        {
            if (modifiers[i].IsKind(SyntaxKind.StaticKeyword))
            {
                staticIndex = i;
                break;
            }
        }

        // Stryker disable once block : Defensive check for static modifier
        if (staticIndex < 0)
        {
            return document;
        }

        var staticModifier = modifiers[staticIndex];
        var newModifiers = modifiers.RemoveAt(staticIndex);
        var updatedMember = WithModifiers(memberDecl, newModifiers);

        // Preserve leading trivia (XML doc comments, single-line comments, indentation) when static was the leading modifier.
        if (staticIndex == 0 && staticModifier.HasLeadingTrivia)
        {
            var nextToken = newModifiers.Count > 0
                ? GetModifiers(updatedMember)[0]
                : GetMemberTypeFirstToken(updatedMember);

            if (nextToken != default)
            {
                var combinedTrivia = staticModifier.LeadingTrivia.AddRange(nextToken.LeadingTrivia);
                updatedMember = updatedMember.ReplaceToken(nextToken, nextToken.WithLeadingTrivia(combinedTrivia));
            }
        }
        else if (staticIndex > 0 && staticModifier.LeadingTrivia.Any(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia)))
        {
            var nextToken = staticIndex < newModifiers.Count
                ? GetModifiers(updatedMember)[staticIndex]
                : GetMemberTypeFirstToken(updatedMember);

            if (nextToken != default)
            {
                var nonWhitespace = staticModifier.LeadingTrivia.Where(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia));
                var combinedTrivia = SyntaxFactory.TriviaList(nonWhitespace).AddRange(nextToken.LeadingTrivia);
                updatedMember = updatedMember.ReplaceToken(nextToken, nextToken.WithLeadingTrivia(combinedTrivia));
            }
        }

        // Stryker disable once boolean : ConfigureAwait optimization
        var root = (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var newRoot = root.ReplaceNode(memberDecl, updatedMember);
        return document.WithSyntaxRoot(newRoot);
    }

    private static SyntaxTokenList GetModifiers(MemberDeclarationSyntax memberDecl) => memberDecl switch
    {
        FieldDeclarationSyntax field => field.Modifiers,
        PropertyDeclarationSyntax property => property.Modifiers,
        _ => default
    };

    private static MemberDeclarationSyntax WithModifiers(MemberDeclarationSyntax memberDecl, SyntaxTokenList modifiers) => memberDecl switch
    {
        FieldDeclarationSyntax field => field.WithModifiers(modifiers),
        PropertyDeclarationSyntax property => property.WithModifiers(modifiers),
        _ => memberDecl
    };

    private static SyntaxToken GetMemberTypeFirstToken(MemberDeclarationSyntax memberDecl) => memberDecl switch
    {
        FieldDeclarationSyntax field => field.Declaration.Type.GetFirstToken(),
        PropertyDeclarationSyntax property => property.Type.GetFirstToken(),
        _ => default
    };
}
