// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Oracle.ManagedDataAccess.Client;

namespace EricksonLopez.MultiTenancy.Oracle;

/// <summary>
/// Represents a <see cref="DbTransaction"/> decorator that automatically resets Oracle VPD / client identifier context upon transaction completion or disposal,
/// ensuring that pooled connections returned to ADO.NET do not retain tenant context.
/// </summary>
internal sealed class OracleTenantSessionTransaction : DbTransaction
{
    private readonly DbTransaction _innerTransaction;
    private readonly DbConnection _connection;
    private readonly Func<DbConnection, Task> _resetAction;
    private readonly Action<DbConnection>? _syncResetAction;
    private bool _contextReset;
    private bool _disposed;

    public OracleTenantSessionTransaction(
        DbTransaction innerTransaction,
        DbConnection connection,
        Func<DbConnection, Task> resetAction)
        : this(innerTransaction, connection, resetAction, null)
    {
    }

    public OracleTenantSessionTransaction(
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

    public override IsolationLevel IsolationLevel => _innerTransaction.IsolationLevel;

    internal DbTransaction InnerTransaction => _innerTransaction;

    protected override DbConnection? DbConnection => _innerTransaction.Connection;

    public override void Commit()
    {
        _innerTransaction.Commit();
        ResetContextSync();
    }

    public override async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await _innerTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await ResetContextAsync().ConfigureAwait(false);
    }

    public override void Rollback()
    {
        _innerTransaction.Rollback();
        ResetContextSync();
    }

    public override async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        await _innerTransaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        await ResetContextAsync().ConfigureAwait(false);
    }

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
        EvictDriverPoolIfApplicable(_connection);

        try
        {
            _connection.Close();
            // Stryker disable once statement : Defensive disposal of severed connection
            _connection.Dispose();
        }
        catch
        {
            // Socket already faulted or closed
        }
    }

    internal static void EvictDriverPoolIfApplicable(DbConnection connection)
    {
        try
        {
            if (connection is OracleConnection oracleConnection)
            {
                OracleConnection.ClearPool(oracleConnection);
            }
        }
        catch
        {
            // Ignore pool eviction exceptions on uninitialized or disposed connections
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
