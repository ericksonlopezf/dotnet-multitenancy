// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Collections.Frozen;
using System.Data.Common;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace EricksonLopez.MultiTenancy.Sqlite;

/// <summary>
/// Provides a factory that resolves per-tenant SQLite connection strings from a parameterized template
/// and ensures that the target database file directories exist before returning a connection.
/// </summary>
public sealed partial class SqliteTenantConnectionFactory : ISqliteTenantConnectionFactory
{
    private static readonly char[] _placeholderBraces = ['{', '}'];
    private static readonly char[] _pathSeparators = ['/', '\\'];

    private static readonly FrozenSet<string> _reservedWindowsDeviceNames = new[]
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[a-zA-Z0-9_-]{1,64}$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SafeTenantSlugRegex();

    private readonly string _connectionStringTemplate;
    private readonly Func<string, DbConnection>? _connectionFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteTenantConnectionFactory"/> class.
    /// </summary>
    /// <param name="connectionStringTemplate">
    /// The template connection string. Supported placeholders: <c>{TenantId}</c>, <c>{Name}</c>.
    /// Example: <c>"Data Source=data/{TenantId}.db;"</c>.
    /// </param>
    /// <param name="connectionFactory">
    /// An optional direct factory delegate that constructs a <see cref="DbConnection"/> for a given connection string.
    /// If <see langword="null"/>, defaults to directly instantiating <see cref="SqliteConnection"/> (fully Native AOT compatible).
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="connectionStringTemplate"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    public SqliteTenantConnectionFactory(
        string connectionStringTemplate,
        Func<string, DbConnection>? connectionFactory = null)
    {
        if (string.IsNullOrWhiteSpace(connectionStringTemplate))
        {
            throw new ArgumentException("Connection string template must not be null or whitespace.", nameof(connectionStringTemplate));
        }

        _connectionStringTemplate = connectionStringTemplate;
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    /// <exception cref="TenantNotFoundException"><paramref name="tenant"/> has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="TenantInactiveException"><paramref name="tenant"/> is marked as inactive.</exception>
    public string BuildConnectionString(ITenantInfo tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        if (tenant.Id.IsEmpty)
        {
            throw new TenantNotFoundException("Tenant identifier cannot be empty when resolving a SQLite connection string.");
        }

        if (!tenant.IsActive)
        {
            throw new TenantInactiveException(tenant.Id);
        }

        var templateBuilder = new SqliteConnectionStringBuilder(_connectionStringTemplate);
        var templateBaseDirectory = TryResolveTemplateBaseDirectory(templateBuilder, _connectionStringTemplate);

        if (!string.IsNullOrWhiteSpace(tenant.ConnectionString))
        {
            var explicitBuilder = new SqliteConnectionStringBuilder(tenant.ConnectionString);
            if (!IsInMemoryConnection(explicitBuilder, tenant.ConnectionString))
            {
                var explicitPath = NormalizeAndValidateDataSourcePath(explicitBuilder.DataSource, nameof(tenant));
                EnsureWithinRootDirectory(explicitPath, templateBaseDirectory, nameof(tenant));
            }

            return tenant.ConnectionString;
        }

        var scrubbedTemplateBuilder = new SqliteConnectionStringBuilder(_connectionStringTemplate)
        {
            DataSource = "placeholder.db"
        };
        if (scrubbedTemplateBuilder.ToString().AsSpan().ContainsAny(_placeholderBraces))
        {
            throw new ArgumentException(
                "Connection string template placeholders are only permitted inside the Data Source property.",
                nameof(tenant));
        }

        var tenantIdStr = tenant.Id.Value.ToString();
        var expectedDataSource = templateBuilder.DataSource.Replace("{TenantId}", tenantIdStr, StringComparison.OrdinalIgnoreCase);
        var connectionString = _connectionStringTemplate.Replace("{TenantId}", tenantIdStr, StringComparison.OrdinalIgnoreCase);

        if (_connectionStringTemplate.Contains("{Name}", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(tenant.Name))
            {
                throw new ArgumentException(
                    "Tenant name must not be null or whitespace when {Name} placeholder is used in connection string template.",
                    nameof(tenant));
            }

            if (!SafeTenantSlugRegex().IsMatch(tenant.Name) || _reservedWindowsDeviceNames.Contains(tenant.Name))
            {
                throw new ArgumentException(
                    $"Tenant name '{tenant.Name}' contains invalid path characters or directory traversal sequences.",
                    nameof(tenant));
            }

            expectedDataSource = expectedDataSource.Replace("{Name}", tenant.Name, StringComparison.OrdinalIgnoreCase);
            connectionString = connectionString.Replace("{Name}", tenant.Name, StringComparison.OrdinalIgnoreCase);
        }

        if (expectedDataSource.AsSpan().ContainsAny(_placeholderBraces))
        {
            throw new ArgumentException(
                "Connection string template contains unexpanded placeholder tokens after tenant substitution.",
                nameof(tenant));
        }

        var resolvedBuilder = new SqliteConnectionStringBuilder(connectionString);
        if (!string.Equals(resolvedBuilder.DataSource, expectedDataSource, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Tenant placeholder substitution modified connection string keywords outside Data Source.",
                nameof(tenant));
        }

        if (!IsInMemoryConnection(resolvedBuilder, connectionString))
        {
            var resolvedPath = NormalizeAndValidateDataSourcePath(resolvedBuilder.DataSource, nameof(tenant));
            EnsureWithinRootDirectory(resolvedPath, templateBaseDirectory, nameof(tenant));
        }

        return connectionString;
    }

    /// <inheritdoc />
    /// <exception cref="TenantNotFoundException"><paramref name="tenant"/> has an empty <see cref="TenantId"/>.</exception>
    /// <exception cref="TenantInactiveException"><paramref name="tenant"/> is marked as inactive.</exception>
    public DbConnection CreateConnection(ITenantInfo tenant)
    {
        var connectionString = BuildConnectionString(tenant);

        EnsureDatabaseDirectoryExists(connectionString);

        if (_connectionFactory is not null)
        {
            return _connectionFactory(connectionString);
        }

        return new SqliteConnection(connectionString);
    }

    internal static string NormalizeAndValidateDataSourcePath(string? dataSource, string paramName)
    {
        if (string.IsNullOrWhiteSpace(dataSource))
        {
            throw new ArgumentException("SQLite Data Source path must not be empty.", paramName);
        }

        var path = dataSource.Trim();

        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var uriBody = path[5..];
            var queryIndex = uriBody.IndexOf('?');
            if (queryIndex >= 0)
            {
                uriBody = uriBody[..queryIndex];
            }

            if (uriBody.StartsWith("//", StringComparison.Ordinal))
            {
                var afterAuthoritySlashes = uriBody[2..];
                var slashIdx = afterAuthoritySlashes.IndexOf('/');
                var authority = slashIdx >= 0 ? afterAuthoritySlashes[..slashIdx] : afterAuthoritySlashes;
                if (authority.Length > 0 && !string.Equals(authority, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Remote network authorities in SQLite file: URIs are prohibited.", paramName);
                }

                uriBody = slashIdx >= 0 ? afterAuthoritySlashes[slashIdx..] : string.Empty;
                if (uriBody.Length >= 3 && uriBody[0] == '/' && char.IsAsciiLetter(uriBody[1]) && uriBody[2] == ':')
                {
                    uriBody = uriBody[1..];
                }
            }

            path = uriBody;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("SQLite Data Source path must not be empty.", paramName);
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("UNC network paths are prohibited for SQLite tenant databases.", paramName);
        }

        var segments = path.Split(_pathSeparators, StringSplitOptions.RemoveEmptyEntries);
        for (var idx = 0; idx < segments.Length; idx++)
        {
            if (string.Equals(segments[idx], "..", StringComparison.Ordinal))
            {
                throw new ArgumentException("Directory traversal ('..') segments are prohibited in SQLite Data Source paths.", paramName);
            }
        }

        if (segments.Length == 1 && string.Equals(segments[0], ".", StringComparison.Ordinal))
        {
            throw new ArgumentException("SQLite Data Source cannot resolve to the current directory '.'.", paramName);
        }

        return path;
    }

    private static string? TryResolveTemplateBaseDirectory(SqliteConnectionStringBuilder templateBuilder, string rawTemplate)
    {
        if (IsInMemoryConnection(templateBuilder, rawTemplate) || string.IsNullOrWhiteSpace(templateBuilder.DataSource))
        {
            return null;
        }

        var dummySource = templateBuilder.DataSource
            .Replace("{TenantId}", "00000000-0000-0000-0000-000000000001", StringComparison.OrdinalIgnoreCase)
            .Replace("{Name}", "placeholder", StringComparison.OrdinalIgnoreCase);

        var normalizedDummy = NormalizeAndValidateDataSourcePath(dummySource, "connectionStringTemplate");
        var fullDummyPath = Path.GetFullPath(normalizedDummy);
        var baseDir = Path.GetDirectoryName(fullDummyPath);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            return null;
        }

        return TrimTrailingSeparators(baseDir);
    }

    private static void EnsureWithinRootDirectory(string normalizedPath, string? templateBaseDirectory, string paramName)
    {
        if (string.IsNullOrWhiteSpace(templateBaseDirectory))
        {
            return;
        }

        var fullTarget = Path.GetFullPath(normalizedPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootWithSep = templateBaseDirectory + Path.DirectorySeparatorChar;

        if (!fullTarget.StartsWith(rootWithSep, comparison))
        {
            throw new ArgumentException(
                "Resolved SQLite Data Source path escapes the configured template root directory.",
                paramName);
        }
    }

    private static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsInMemoryConnection(SqliteConnectionStringBuilder builder, string rawConnectionString)
    {
        var dataSource = builder.DataSource;
        return builder.Mode == SqliteOpenMode.Memory
            || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
            || dataSource.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase)
            || rawConnectionString.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase)
            || dataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureDatabaseDirectoryExists(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (IsInMemoryConnection(builder, connectionString) || string.IsNullOrWhiteSpace(builder.DataSource))
        {
            return;
        }

        var normalizedPath = NormalizeAndValidateDataSourcePath(builder.DataSource, nameof(connectionString));
        var directory = Path.GetDirectoryName(normalizedPath);
        if (!string.IsNullOrWhiteSpace(directory) && directory != "." && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
