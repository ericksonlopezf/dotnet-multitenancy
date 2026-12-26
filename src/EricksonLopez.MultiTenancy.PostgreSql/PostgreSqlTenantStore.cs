// Copyright © Erickson Lopez. MIT License.
using System;
using System.Data.Common;
using Microsoft.Extensions.Options;
using Npgsql;

namespace EricksonLopez.MultiTenancy.PostgreSql;

/// <summary>
/// Provides a PostgreSQL-backed store for resolving tenant metadata, using <see cref="TenantInfo"/> as the default metadata type.
/// </summary>
public sealed class PostgreSqlTenantStore : PostgreSqlTenantStore<TenantInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlTenantStore"/> class with configuration options.
    /// </summary>
    /// <param name="options">The store configuration options.</param>
    /// <param name="dataSource">The optional PostgreSQL data source.</param>
    /// <param name="customMapper">The optional custom mapping delegate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value of <paramref name="options"/> is <see langword="null"/>.</exception>
    public PostgreSqlTenantStore(
        IOptions<PostgreSqlTenantStoreOptions> options,
        NpgsqlDataSource? dataSource = null,
        Func<DbDataReader, TenantInfo>? customMapper = null)
        : base(options, dataSource, customMapper)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlTenantStore"/> class with a connection string.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="customMapper">The optional custom mapping delegate.</param>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is <see langword="null"/>, empty, or consists only of white-space characters.</exception>
    public PostgreSqlTenantStore(
        string connectionString,
        Func<DbDataReader, TenantInfo>? customMapper = null)
        : base(connectionString, customMapper)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlTenantStore"/> class with an <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">The PostgreSQL data source.</param>
    /// <param name="customMapper">The optional custom mapping delegate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is <see langword="null"/>.</exception>
    public PostgreSqlTenantStore(
        NpgsqlDataSource dataSource,
        Func<DbDataReader, TenantInfo>? customMapper = null)
        : base(dataSource, customMapper)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlTenantStore"/> class with a custom connection factory.
    /// </summary>
    /// <param name="connectionFactory">The delegate returning an open or openable <see cref="DbConnection"/>.</param>
    /// <param name="options">The optional custom store options.</param>
    /// <param name="customMapper">The optional custom mapping delegate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionFactory"/> is <see langword="null"/>.</exception>
    public PostgreSqlTenantStore(
        Func<DbConnection> connectionFactory,
        PostgreSqlTenantStoreOptions? options = null,
        Func<DbDataReader, TenantInfo>? customMapper = null)
        : base(connectionFactory, options, customMapper)
    {
    }
}
