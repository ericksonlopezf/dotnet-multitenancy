// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace EricksonLopez.MultiTenancy.Sqlite;

/// <summary>
/// Represents a <see cref="DbTransaction"/> decorator that automatically drops the temporary SQLite tenant context table
/// (<c>temp._current_tenant</c>) upon transaction commit, rollback, or disposal, ensuring pooled <see cref="SqliteConnection"/>
/// handles do not leak tenant context across checkouts.
/// </summary>
public sealed class SqliteTenantSessionTransaction : DbTransaction
{
    private readonly DbTransaction _innerTransaction;
    private readonly DbConnection _connection;
    private readonly Func<DbConnection, Task> _resetAction;
    private readonly Action<DbConnection>? _syncResetAction;
    private bool _contextReset;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteTenantSessionTransaction"/> class.
    /// </summary>
    /// <param name="innerTransaction">The underlying provider transaction.</param>
    /// <param name="connection">The associated database connection.</param>
    /// <param name="resetAction">The asynchronous session cleanup callback executed with <see cref="CancellationToken.None"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="innerTransaction"/>, <paramref name="connection"/>, or <paramref name="resetAction"/> is <see langword="null"/>.</exception>
    public SqliteTenantSessionTransaction(
        DbTransaction innerTransaction,
        DbConnection connection,
        Func<DbConnection, Task> resetAction)
        : this(innerTransaction, connection, resetAction, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteTenantSessionTransaction"/> class with an optional synchronous cleanup callback.
    /// </summary>
    /// <param name="innerTransaction">The underlying provider transaction.</param>
    /// <param name="connection">The associated database connection.</param>
    /// <param name="resetAction">The asynchronous session cleanup callback executed with <see cref="CancellationToken.None"/>.</param>
    /// <param name="syncResetAction">An optional synchronous session cleanup callback for synchronous disposal/completion paths.</param>
    /// <exception cref="ArgumentNullException"><paramref name="innerTransaction"/>, <paramref name="connection"/>, or <paramref name="resetAction"/> is <see langword="null"/>.</exception>
    public SqliteTenantSessionTransaction(
        DbTransaction innerTransaction,
        DbConnection connection,
        Func<DbConnection, Task> resetAction,
        Action<DbConnection>? syncResetAction)
    {
        _innerTransaction = innerTransaction ?? throw new ArgumentNullException(nameof(innerTransaction));
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _resetAction = resetAction ?? throw new ArgumentNullException(nameof(resetAction));
        _syncResetAction = syncResetAction;
    }

    /// <summary>
    /// Gets the underlying provider <see cref="DbTransaction"/> wrapped by this session transaction.
    /// </summary>
    public DbTransaction InnerTransaction => _innerTransaction;

    /// <inheritdoc />
    public override IsolationLevel IsolationLevel => _innerTransaction.IsolationLevel;

    /// <inheritdoc />
    protected override DbConnection? DbConnection => _innerTransaction.Connection;

    /// <inheritdoc />
    public override void Commit()
    {
        _innerTransaction.Commit();
        ResetContextSync();
    }

    /// <inheritdoc />
    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await _innerTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await ResetContextAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Rollback()
    {
        _innerTransaction.Rollback();
        ResetContextSync();
    }

    /// <inheritdoc />
    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        await _innerTransaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        await ResetContextAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            if (disposing)
            {
                try
                {
                    _innerTransaction.Dispose();
                }
                finally
                {
                    ResetContextSync();
                }
            }
        }

        // Stryker disable once statement : Base DbTransaction disposal
        base.Dispose(disposing);
    }

    /// <summary>
    /// Asynchronously disposes the underlying <see cref="DbTransaction"/> and resets the SQLite temporary tenant context table.
    /// </summary>
    /// <remarks>
    /// Calling this method multiple times is safe and idempotent; context reset executes at most once.
    /// </remarks>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous disposal and context cleanup operation.</returns>
    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                // Stryker disable once boolean : ConfigureAwait optimization
                await _innerTransaction.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await ResetContextAsync().ConfigureAwait(false);
            }
        }

        // Stryker disable once boolean, statement : ConfigureAwait optimization
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void ResetContextSync()
    {
        if (_contextReset)
        {
            return;
        }

        _contextReset = true;

        try
        {
            if (_connection.State == ConnectionState.Open)
            {
                if (_syncResetAction != null)
                {
                    _syncResetAction(_connection);
                }
                else
                {
                    using (new NoSynchronizationContextScope())
                    {
                        _resetAction(_connection).GetAwaiter().GetResult();
                    }
                }
            }
        }
        catch
        {
            SeverConnection();
        }
    }

    private async Task ResetContextAsync()
    {
        if (_contextReset)
        {
            return;
        }

        _contextReset = true;

        try
        {
            if (_connection.State == ConnectionState.Open)
            {
                // Stryker disable once boolean : ConfigureAwait optimization
                await _resetAction(_connection).ConfigureAwait(false);
            }
        }
        catch
        {
            SeverConnection();
        }
    }

    private void SeverConnection()
    {
        try
        {
            if (_connection is SqliteConnection sqliteConnection)
            {
                SqliteConnection.ClearPool(sqliteConnection);
            }
        }
        catch
        {
            // Ignore pool eviction errors on disposed or invalid connections
        }

        try
        {
            _connection.Close();
            // Stryker disable once statement : Defensive disposal of severed connection
            _connection.Dispose();
        }
        catch
        {
            // Handle already closed or disposed connection
        }
    }

    private readonly struct NoSynchronizationContextScope : IDisposable
    {
        private readonly SynchronizationContext? _previous;

        public NoSynchronizationContextScope()
        {
            _previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
        }

        public void Dispose()
        {
            SynchronizationContext.SetSynchronizationContext(_previous);
        }
    }
}
