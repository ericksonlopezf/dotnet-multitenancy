// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace EricksonLopez.MultiTenancy.Testing;

/// <summary>
/// Provides reusable PostgreSQL integration-test bootstrap and runtime connection-string helpers enforcing
/// least-privilege <c>app_user</c> (<c>NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE</c>) execution so
/// PostgreSQL <c>FORCE ROW LEVEL SECURITY</c> policies are exercised identically to production.
/// </summary>
public sealed partial class MultiPlanePostgresContainerFixture : IAsyncDisposable
{
    private static readonly SearchValues<char> _prohibitedPasswordChars = SearchValues.Create("'$;\"\r\n\0");

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.None, 1000)]
    private static partial Regex SafeRoleOrSchemaIdentifierRegex();

    private readonly Func<CancellationToken, ValueTask>? _disposeCallback;

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiPlanePostgresContainerFixture"/> class.
    /// </summary>
    /// <param name="adminConnectionString">The superuser/migration connection string used strictly for DDL and role provisioning.</param>
    /// <param name="appRoleName">The least-privilege runtime role name (default: <c>app_user</c>).</param>
    /// <param name="appRolePassword">The password assigned to <paramref name="appRoleName"/>.</param>
    /// <param name="disposeCallback">Optional callback invoked when disposing an underlying container.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="adminConnectionString"/> is <see langword="null"/> or whitespace, <paramref name="appRoleName"/> is invalid or matches the administrative role or <c>postgres</c>, or <paramref name="appRolePassword"/> contains invalid characters.
    /// </exception>
    public MultiPlanePostgresContainerFixture(
        string adminConnectionString,
        string appRoleName = "app_user",
        string appRolePassword = "app_user_test_secret_!2026",
        Func<CancellationToken, ValueTask>? disposeCallback = null)
    {
        if (string.IsNullOrWhiteSpace(adminConnectionString))
        {
            throw new ArgumentException("Admin connection string cannot be null or whitespace.", nameof(adminConnectionString));
        }

        RuntimeConnectionString = BuildRuntimeConnectionString(adminConnectionString, appRoleName, appRolePassword);
        AdminConnectionString = adminConnectionString;
        AppRoleName = appRoleName;
        AppRolePassword = appRolePassword;
        _disposeCallback = disposeCallback;
    }

    /// <summary>
    /// Gets the administrative connection string reserved strictly for schema migrations.
    /// </summary>
    public string AdminConnectionString { get; }

    /// <summary>
    /// Gets the least-privilege runtime PostgreSQL role name (<c>NOSUPERUSER NOBYPASSRLS</c>).
    /// </summary>
    public string AppRoleName { get; }

    /// <summary>
    /// Gets the password configured for <see cref="AppRoleName"/>.
    /// </summary>
    public string AppRolePassword { get; }

    /// <summary>
    /// Gets the rewritten runtime connection string authenticating as <see cref="AppRoleName"/> (<c>NOSUPERUSER NOBYPASSRLS</c>).
    /// </summary>
    public string RuntimeConnectionString { get; }

    /// <summary>
    /// Generates idempotent PostgreSQL DDL creating <paramref name="appRoleName"/> with <c>LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE</c>
    /// and granting DML + sequence privileges across <paramref name="schemas"/>.
    /// </summary>
    /// <param name="appRoleName">The least-privilege PostgreSQL role name to create or update. The default value is <c>app_user</c>.</param>
    /// <param name="appRolePassword">The password assigned to <paramref name="appRoleName"/>.</param>
    /// <param name="schemas">Optional list of schema names to grant privileges on; defaults to <c>public</c> when <see langword="null"/> or empty.</param>
    /// <returns>The idempotent PostgreSQL DDL script string for provisioning the role and schema grants.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="appRoleName"/>, <paramref name="appRolePassword"/>, or any entry in <paramref name="schemas"/> fails identifier or character validation, or <paramref name="appRoleName"/> is <c>postgres</c>.
    /// </exception>
    public static string BuildLeastPrivilegeRoleBootstrapSql(
        string appRoleName = "app_user",
        string appRolePassword = "app_user_test_secret_!2026",
        IReadOnlyList<string>? schemas = null)
    {
        ValidateRuntimeRoleName(appRoleName, nameof(appRoleName));
        ValidatePassword(appRolePassword, nameof(appRolePassword));

        var targetSchemas = schemas is { Count: > 0 } ? schemas : ["public"];
        var grants = new StringBuilder();
        for (var i = 0; i < targetSchemas.Count; i++)
        {
            var schema = targetSchemas[i];
            ValidateIdentifier(schema, nameof(schemas));
            grants.AppendLine(CultureInfo.InvariantCulture, $"GRANT USAGE ON SCHEMA \"{schema}\" TO \"{appRoleName}\";");
            grants.AppendLine(CultureInfo.InvariantCulture, $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA \"{schema}\" TO \"{appRoleName}\";");
            grants.AppendLine(CultureInfo.InvariantCulture, $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA \"{schema}\" TO \"{appRoleName}\";");
            grants.AppendLine(CultureInfo.InvariantCulture, $"ALTER DEFAULT PRIVILEGES IN SCHEMA \"{schema}\" GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO \"{appRoleName}\";");
            grants.AppendLine(CultureInfo.InvariantCulture, $"ALTER DEFAULT PRIVILEGES IN SCHEMA \"{schema}\" GRANT USAGE, SELECT ON SEQUENCES TO \"{appRoleName}\";");
        }

        return $$"""
            DO $elmt_bootstrap$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{{appRoleName}}') THEN
                    CREATE ROLE "{{appRoleName}}" LOGIN PASSWORD '{{appRolePassword}}' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                ELSE
                    ALTER ROLE "{{appRoleName}}" WITH LOGIN PASSWORD '{{appRolePassword}}' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                END IF;
            END
            $elmt_bootstrap$;
            {{grants}}
            """;
    }

    /// <summary>
    /// Rewrites a PostgreSQL connection string so <c>Username</c>/<c>User ID</c> authenticates as <paramref name="appRoleName"/> rather than the administrative owner role.
    /// </summary>
    /// <param name="baseConnectionString">The base administrative connection string to rewrite.</param>
    /// <param name="appRoleName">The least-privilege PostgreSQL role name to substitute. The default value is <c>app_user</c>.</param>
    /// <param name="appRolePassword">The password for <paramref name="appRoleName"/>.</param>
    /// <returns>A connection string containing the original non-credential settings paired with <paramref name="appRoleName"/> and <paramref name="appRolePassword"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="baseConnectionString"/> is <see langword="null"/>, whitespace, or malformed; <paramref name="appRoleName"/> is invalid, equals <c>postgres</c>, or matches the administrative role in <paramref name="baseConnectionString"/>; or <paramref name="appRolePassword"/> contains invalid characters.
    /// </exception>
    public static string BuildRuntimeConnectionString(
        string baseConnectionString,
        string appRoleName = "app_user",
        string appRolePassword = "app_user_test_secret_!2026")
    {
        if (string.IsNullOrWhiteSpace(baseConnectionString))
        {
            throw new ArgumentException("Base connection string cannot be null or whitespace.", nameof(baseConnectionString));
        }

        ValidateRuntimeRoleName(appRoleName, nameof(appRoleName));
        ValidatePassword(appRolePassword, nameof(appRolePassword));

        var segments = SplitConnectionStringSegments(baseConnectionString);
        var kept = new List<string>(segments.Count + 2);
        string? adminUsername = null;

        for (var i = 0; i < segments.Count; i++)
        {
            var kv = segments[i];
            var eq = kv.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = kv[..eq].Trim();
            var rawVal = kv[(eq + 1)..].Trim();
            if (IsUsernameKey(key))
            {
                adminUsername = UnquoteValue(rawVal);
                continue;
            }

            if (IsPasswordKey(key))
            {
                continue;
            }

            kept.Add(kv);
        }

        if (!string.IsNullOrWhiteSpace(adminUsername)
            && string.Equals(adminUsername, appRoleName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Runtime RLS test role '{appRoleName}' cannot match the administrative/owner role in baseConnectionString.",
                nameof(appRoleName));
        }

        kept.Add($"Username={appRoleName}");
        kept.Add($"Password={appRolePassword}");
        return string.Join(";", kept);
    }

    /// <summary>
    /// Provisions the least-privilege <see cref="AppRoleName"/> role against an open administrative <see cref="DbConnection"/>.
    /// </summary>
    /// <param name="adminConnection">The administrative database connection used to execute the bootstrap DDL.</param>
    /// <param name="schemas">Optional list of schema names to grant privileges on; defaults to <c>public</c> when <see langword="null"/> or empty.</param>
    /// <param name="cancellationToken">A token to observe while awaiting database operations.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous role provisioning operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="adminConnection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="AppRoleName"/>, <see cref="AppRolePassword"/>, or any entry in <paramref name="schemas"/> fails identifier or character validation.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public async Task ProvisionLeastPrivilegeRoleAsync(
        DbConnection adminConnection,
        IReadOnlyList<string>? schemas = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(adminConnection);
        if (adminConnection.State != ConnectionState.Open)
        {
            await adminConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var cmd = adminConnection.CreateCommand();
        cmd.CommandText = BuildLeastPrivilegeRoleBootstrapSql(AppRoleName, AppRolePassword, schemas);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asynchronously invokes the optional container disposal callback configured on this fixture.
    /// </summary>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous dispose operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposeCallback is not null)
        {
            await _disposeCallback(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void ValidateRuntimeRoleName(string appRoleName, string paramName)
    {
        ValidateIdentifier(appRoleName, paramName);
        if (string.Equals(appRoleName, "postgres", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Runtime RLS test role cannot be the 'postgres' superuser.", paramName);
        }
    }

    private static void ValidateIdentifier(string identifier, string paramName)
    {
        if (string.IsNullOrWhiteSpace(identifier) || !SafeRoleOrSchemaIdentifierRegex().IsMatch(identifier))
        {
            throw new ArgumentException($"Invalid PostgreSQL identifier '{identifier}'.", paramName);
        }
    }

    private static void ValidatePassword(string appRolePassword, string paramName)
    {
        if (string.IsNullOrWhiteSpace(appRolePassword) || appRolePassword.AsSpan().IndexOfAny(_prohibitedPasswordChars) >= 0)
        {
            throw new ArgumentException(
                "App role password must be non-empty and must not contain quotes, dollar signs, semicolons, or control characters.",
                paramName);
        }
    }

    private static bool IsUsernameKey(string key) =>
        key.Equals("Username", StringComparison.OrdinalIgnoreCase)
        || key.Equals("User ID", StringComparison.OrdinalIgnoreCase)
        || key.Equals("UserId", StringComparison.OrdinalIgnoreCase)
        || key.Equals("UID", StringComparison.OrdinalIgnoreCase)
        || key.Equals("User", StringComparison.OrdinalIgnoreCase);

    private static bool IsPasswordKey(string key) =>
        key.Equals("Password", StringComparison.OrdinalIgnoreCase)
        || key.Equals("PWD", StringComparison.OrdinalIgnoreCase);

    internal static string UnquoteValue(string value)
    {
        if (value.Length >= 2 && ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"')))
        {
            return value[1..^1];
        }

        return value;
    }

    internal static List<string> SplitConnectionStringSegments(string connectionString)
    {
        var segments = new List<string>();
        var current = new StringBuilder();
        char quoteChar = '\0';

        for (var i = 0; i < connectionString.Length; i++)
        {
            var c = connectionString[i];
            if (quoteChar != '\0')
            {
                current.Append(c);
                if (c == quoteChar)
                {
                    quoteChar = '\0';
                }
            }
            else if (c is '\'' or '"')
            {
                quoteChar = c;
                current.Append(c);
            }
            else if (c == ';')
            {
                segments.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (quoteChar != '\0')
        {
            throw new ArgumentException("Connection string contains an unterminated quoted value.", nameof(connectionString));
        }

        segments.Add(current.ToString().Trim());
        return segments;
    }
}
