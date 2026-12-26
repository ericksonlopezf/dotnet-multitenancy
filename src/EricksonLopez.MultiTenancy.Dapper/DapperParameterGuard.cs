// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using Dapper;

namespace EricksonLopez.MultiTenancy.Dapper;

/// <summary>
/// Internal fail-closed parameter validation and case-variant collision detector for <see cref="DynamicParameters"/>.
/// </summary>
internal static class DapperParameterGuard
{
    internal static string ValidateParameterName(string parameterName, string argumentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameterName, argumentName);

        var cleanName = parameterName.TrimStart('@', ':', '?');
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            throw new ArgumentException(
                "SQL parameter name must contain at least one identifier character after stripping leading parameter prefixes.",
                argumentName);
        }

        return cleanName;
    }

    internal static void AddOrOverwriteExact(
        DynamicParameters parameters,
        string cleanParamName,
        Guid value,
        string reservedSnakeAlias)
    {
        foreach (var existing in parameters.ParameterNames)
        {
            if (string.Equals(existing, cleanParamName, StringComparison.Ordinal))
            {
                continue;
            }

            if (CollapsedEquals(existing, cleanParamName)
                || string.Equals(existing, reservedSnakeAlias, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Fail-closed Dapper parameter collision detected: existing parameter '{existing}' conflicts with security context parameter '{cleanParamName}'.");
            }
        }

        parameters.Add(cleanParamName, value, DbType.Guid);
    }

    internal static void EnsureNotPrePopulated(
        DynamicParameters parameters,
        string cleanParamName,
        string reservedSnakeAlias)
    {
        foreach (var existing in parameters.ParameterNames)
        {
            if (CollapsedEquals(existing, cleanParamName)
                || string.Equals(existing, reservedSnakeAlias, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Fail-closed Dapper parameter collision detected: parameter '{existing}' cannot be pre-populated when '{cleanParamName}' is absent from the active security context.");
            }
        }
    }

    private static bool CollapsedEquals(string left, string right)
    {
        var i = 0;
        var j = 0;

        while (true)
        {
            while (i < left.Length && left[i] == '_')
            {
                i++;
            }

            while (j < right.Length && right[j] == '_')
            {
                j++;
            }

            if (i == left.Length && j == right.Length)
            {
                return true;
            }

            if (i == left.Length || j == right.Length)
            {
                return false;
            }

            if (char.ToUpperInvariant(left[i]) != char.ToUpperInvariant(right[j]))
            {
                return false;
            }

            i++;
            j++;
        }
    }
}
