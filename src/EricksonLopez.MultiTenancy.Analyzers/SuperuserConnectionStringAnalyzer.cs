// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace EricksonLopez.MultiTenancy.Analyzers;

/// <summary>
/// Detects database connection strings configured with superuser accounts (such as <c>postgres</c>, <c>sa</c>, <c>root</c>, <c>sys</c>, <c>system</c>)
/// which bypass database Row-Level Security (RLS) and Virtual Private Database (VPD) policies.
/// </summary>
/// <remarks>
/// Emits diagnostic <c>ELMT004</c> for string literals, UTF-8 string literals, interpolated strings, and string
/// concatenation expressions representing URI or key-value connection strings that specify a superuser account.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SuperuserConnectionStringAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// Defines the diagnostic identifier for ELMT004.
    /// </summary>
    public const string DiagnosticId = "ELMT004";

    private const string _helpUri = "https://github.com/ericksonlopezf/dotnet-multitenancy/blob/main/docs/rules/elmt004.md";

    private static readonly LocalizableString _title = "Do not use database superuser accounts in multi-tenant connection strings";
    private static readonly LocalizableString _messageFormat = "Connection string contains superuser credential '{0}', which bypasses multi-tenant Row-Level Security isolation";
    private static readonly LocalizableString _description = "Database superuser accounts (such as 'postgres', 'sa', 'root') bypass PostgreSQL Row-Level Security (BYPASSRLS) and SQL Server session context isolation. Multi-tenant applications must use non-superuser accounts.";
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

    private static readonly ImmutableArray<string> _superUsers = ImmutableArray.Create(
        "postgres",
        "sa",
        "root",
        "sys",
        "system");

    private static readonly ImmutableHashSet<string> _userKeys = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "user id",
        "user",
        "username",
        "uid",
        "user name");

    private static readonly ImmutableHashSet<string> _connectionKeywords = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "host",
        "server",
        "data source",
        "database",
        "initial catalog",
        "addr",
        "address",
        "network address");

    private static readonly ImmutableArray<string> _uriSchemes = ImmutableArray.Create(
        "postgres://",
        "postgresql://",
        "mysql://",
        "mariadb://");

    private static readonly ImmutableHashSet<string> _sqlStatementKeywords = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "SELECT",
        "INSERT",
        "UPDATE",
        "DELETE",
        "MERGE",
        "WITH",
        "CREATE",
        "ALTER",
        "DROP",
        "TRUNCATE",
        "EXEC",
        "EXECUTE",
        "BEGIN",
        "DECLARE",
        "GRANT",
        "REVOKE");

    private const string _interpolatedPlaceholder = "__interpolated__";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(_rule);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        // Stryker disable once statement : Roslyn configuration
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        // Stryker disable once statement : Roslyn configuration
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(
            AnalyzeLiteral,
            SyntaxKind.StringLiteralExpression,
            SyntaxKind.Utf8StringLiteralExpression);

        context.RegisterSyntaxNodeAction(
            AnalyzeInterpolatedString,
            SyntaxKind.InterpolatedStringExpression);

        context.RegisterSyntaxNodeAction(
            AnalyzeBinaryConcatenation,
            SyntaxKind.AddExpression);
    }

    private static void AnalyzeLiteral(SyntaxNodeAnalysisContext context)
    {
        var literal = (LiteralExpressionSyntax)context.Node;
        if (IsPartOfEnclosingAddExpression(literal))
        {
            return;
        }

        EvaluateCandidateString(context, literal.Token.ValueText, literal.GetLocation());
    }

    private static void AnalyzeInterpolatedString(SyntaxNodeAnalysisContext context)
    {
        var interpolated = (InterpolatedStringExpressionSyntax)context.Node;
        if (IsPartOfEnclosingAddExpression(interpolated))
        {
            return;
        }

        var reconstructed = ReconstructInterpolatedString(interpolated, context.SemanticModel, context.CancellationToken);
        EvaluateCandidateString(context, reconstructed, interpolated.GetLocation());
    }

    private static void AnalyzeBinaryConcatenation(SyntaxNodeAnalysisContext context)
    {
        var binary = (BinaryExpressionSyntax)context.Node;
        if (IsPartOfEnclosingAddExpression(binary))
        {
            return;
        }

        var sb = new StringBuilder();
        var hasStringPart = false;
        AppendConcatenatedParts(binary, context.SemanticModel, sb, ref hasStringPart, context.CancellationToken);

        if (!hasStringPart)
        {
            return;
        }

        EvaluateCandidateString(context, sb.ToString(), binary.GetLocation());
    }

    private static bool IsPartOfEnclosingAddExpression(ExpressionSyntax expression)
    {
        SyntaxNode? current = expression.Parent;
        while (current is ParenthesizedExpressionSyntax)
        {
            current = current.Parent;
        }

        return current is BinaryExpressionSyntax parentBinary && parentBinary.IsKind(SyntaxKind.AddExpression);
    }

    private static void AppendConcatenatedParts(
        ExpressionSyntax expr,
        SemanticModel semanticModel,
        StringBuilder sb,
        ref bool hasStringPart,
        CancellationToken cancellationToken)
    {
        while (expr is ParenthesizedExpressionSyntax paren)
        {
            expr = paren.Expression;
        }

        if (expr is BinaryExpressionSyntax add && add.IsKind(SyntaxKind.AddExpression))
        {
            AppendConcatenatedParts(add.Left, semanticModel, sb, ref hasStringPart, cancellationToken);
            AppendConcatenatedParts(add.Right, semanticModel, sb, ref hasStringPart, cancellationToken);
            return;
        }

        if (expr is LiteralExpressionSyntax lit &&
            (lit.IsKind(SyntaxKind.StringLiteralExpression) || lit.IsKind(SyntaxKind.Utf8StringLiteralExpression)))
        {
            hasStringPart = true;
            sb.Append(lit.Token.ValueText);
            return;
        }

        if (expr is InterpolatedStringExpressionSyntax interpolated)
        {
            hasStringPart = true;
            sb.Append(ReconstructInterpolatedString(interpolated, semanticModel, cancellationToken));
            return;
        }

        var constVal = semanticModel.GetConstantValue(expr, cancellationToken);
        if (constVal.HasValue && constVal.Value is string constStr)
        {
            hasStringPart = true;
            sb.Append(constStr);
            return;
        }

        sb.Append(_interpolatedPlaceholder);
    }

    private static string ReconstructInterpolatedString(
        InterpolatedStringExpressionSyntax interpolated,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        foreach (var content in interpolated.Contents)
        {
            if (content is InterpolatedStringTextSyntax textPart)
            {
                sb.Append(textPart.TextToken.ValueText);
            }
            else if (content is InterpolationSyntax hole)
            {
                var constVal = semanticModel.GetConstantValue(hole.Expression, cancellationToken);
                if (constVal.HasValue && constVal.Value is string constStr)
                {
                    sb.Append(constStr);
                }
                else
                {
                    sb.Append(_interpolatedPlaceholder);
                }
            }
        }

        return sb.ToString();
    }

    private static void EvaluateCandidateString(SyntaxNodeAnalysisContext context, string text, Location location)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 10)
        {
            return;
        }

        if (StartsWithSqlDmlKeyword(text))
        {
            return;
        }

        if (TryExtractSuperuserFromUri(text, out var uriSuperuser) ||
            TryExtractSuperuserFromKeyValuePairs(text, out uriSuperuser))
        {
            context.ReportDiagnostic(Diagnostic.Create(_rule, location, uriSuperuser));
        }
    }

    private static bool StartsWithSqlDmlKeyword(string text)
    {
        int start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        int end = start;
        while (end < text.Length && char.IsLetter(text[end]))
        {
            end++;
        }

        if (end == start || end >= text.Length)
        {
            return false;
        }

        // Only treat as SQL statement when followed by whitespace, comment, or '(' — never '=' (e.g. key=value).
        var nextChar = text[end];
        if (!char.IsWhiteSpace(nextChar) && nextChar != '(' && nextChar != '/')
        {
            return false;
        }

        var firstWord = text.Substring(start, end - start);
        return _sqlStatementKeywords.Contains(firstWord);
    }

    private static bool TryExtractSuperuserFromUri(string text, out string? matchedUser)
    {
        matchedUser = null;
        var trimmed = text.Trim();

        string? matchedScheme = null;
        foreach (var scheme in _uriSchemes)
        {
            if (trimmed.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                matchedScheme = scheme;
                break;
            }
        }

        if (matchedScheme is null)
        {
            return false;
        }

        var afterScheme = trimmed.Substring(matchedScheme.Length);
        var authorityEnd = afterScheme.Length;
        for (int i = 0; i < afterScheme.Length; i++)
        {
            if (afterScheme[i] is '/' or '?')
            {
                authorityEnd = i;
                break;
            }
        }

        var authority = afterScheme.Substring(0, authorityEnd);
        var atIndex = authority.LastIndexOf('@');
        if (atIndex <= 0)
        {
            return false;
        }

        var userInfo = authority.Substring(0, atIndex);
        var colonIndex = userInfo.IndexOf(':');
        var rawUser = colonIndex >= 0 ? userInfo.Substring(0, colonIndex) : userInfo;
        var candidate = UnquoteValue(Uri.UnescapeDataString(rawUser.Trim()));

        return TryMatchSuperuserName(candidate, out matchedUser);
    }

    private static bool TryExtractSuperuserFromKeyValuePairs(string text, out string? matchedUser)
    {
        matchedUser = null;
        bool hasConnectionKeyword = false;
        string? candidateSuperuser = null;

        foreach (var segment in SplitSemicolonRespectingQuotes(text))
        {
            int eqIndex = segment.IndexOf('=');
            if (eqIndex <= 0)
            {
                continue;
            }

            var rawKey = segment.Substring(0, eqIndex);
            var normalizedKey = NormalizeKey(rawKey);
            if (normalizedKey.Length == 0)
            {
                continue;
            }

            if (_connectionKeywords.Contains(normalizedKey))
            {
                hasConnectionKeyword = true;
            }

            if (_userKeys.Contains(normalizedKey))
            {
                var rawValue = segment.Substring(eqIndex + 1);
                var unquoted = UnquoteValue(rawValue.Trim());
                if (TryMatchSuperuserName(unquoted, out var superuser))
                {
                    candidateSuperuser = superuser;
                }
            }
        }

        if (hasConnectionKeyword && candidateSuperuser is not null)
        {
            matchedUser = candidateSuperuser;
            return true;
        }

        return false;
    }

    private static List<string> SplitSemicolonRespectingQuotes(string text)
    {
        var segments = new List<string>();
        int segmentStart = 0;
        char activeQuote = '\0';

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (activeQuote != '\0')
            {
                if (c == activeQuote)
                {
                    // Handle doubled escape quotes '' or ""
                    if (i + 1 < text.Length && text[i + 1] == activeQuote)
                    {
                        i++;
                    }
                    else
                    {
                        activeQuote = '\0';
                    }
                }
            }
            else if (c is '\'' or '"')
            {
                activeQuote = c;
            }
            else if (c == ';')
            {
                if (i > segmentStart)
                {
                    segments.Add(text.Substring(segmentStart, i - segmentStart));
                }

                segmentStart = i + 1;
            }
        }

        if (segmentStart < text.Length)
        {
            segments.Add(text.Substring(segmentStart));
        }

        return segments;
    }

    private static string NormalizeKey(string rawKey)
    {
        var sb = new StringBuilder(rawKey.Length);
        bool previousWasSpace = false;

        for (int i = 0; i < rawKey.Length; i++)
        {
            char c = rawKey[i];
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && !previousWasSpace)
                {
                    sb.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                previousWasSpace = false;
            }
        }

        if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    private static string UnquoteValue(string value)
    {
        if (value.Length >= 2)
        {
            char first = value[0];
            char last = value[value.Length - 1];
            if ((first == '\'' && last == '\'') || (first == '"' && last == '"'))
            {
                return value.Substring(1, value.Length - 2).Trim();
            }
        }

        return value;
    }

    private static bool TryMatchSuperuserName(string candidate, out string? matchedUser)
    {
        matchedUser = null;
        if (string.IsNullOrEmpty(candidate) || string.Equals(candidate, _interpolatedPlaceholder, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var superUser in _superUsers)
        {
            if (string.Equals(candidate, superUser, StringComparison.OrdinalIgnoreCase))
            {
                matchedUser = superUser;
                return true;
            }
        }

        return false;
    }
}
