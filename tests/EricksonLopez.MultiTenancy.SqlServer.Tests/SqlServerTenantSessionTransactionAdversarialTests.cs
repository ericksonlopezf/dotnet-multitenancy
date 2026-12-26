// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.MultiTenancy.SqlServer;
using EricksonLopez.MultiTenancy.Testing;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.UnitTests;

public sealed class SqlServerTenantSessionTransactionAdversarialTests
{
    [Fact]
    public void Dispose_UnderSingleThreadedSynchronizationContext_WithSyncResetAction_ExecutesInlineWithoutDeadlockAndZeroDispatches()
    {
        using var syncContext = new SingleThreadSynchronizationContext();

        syncContext.Run(() =>
        {
            var innerTx = Substitute.For<DbTransaction>();
            var connection = new FakeDbConnection();
            connection.Open();

            int executingThreadId = -1;
            bool syncExecuted = false;

            var sessionTx = new TenantSessionTransaction(
                innerTx,
                connection,
                _ => Task.CompletedTask,
                _ =>
                {
                    executingThreadId = Environment.CurrentManagedThreadId;
                    syncExecuted = true;
                });

            var initialDispatches = syncContext.DispatchedCount;

            // Act - Dispose must run inline on the single thread
            sessionTx.Dispose();

            // Assert
            syncExecuted.Should().BeTrue();
            executingThreadId.Should().Be(syncContext.ThreadId, "Reset must execute inline on the calling single thread");
            syncContext.DispatchedCount.Should().Be(initialDispatches, "Must NOT dispatch any work to SynchronizationContext");
            connection.State.Should().Be(ConnectionState.Open);
            innerTx.Received(1).Dispose();
        });
    }

    [Fact]
    public void Dispose_UnderSingleThreadedSynchronizationContext_WithoutSyncResetAction_ExecutesWithoutDeadlockAndRestoresContext()
    {
        using var syncContext = new SingleThreadSynchronizationContext();

        syncContext.Run(() =>
        {
            var innerTx = Substitute.For<DbTransaction>();
            var connection = new FakeDbConnection();
            connection.Open();

            bool asyncResetCompleted = false;

            // Reset action performs an async yield to simulate real async I/O
            Func<DbConnection, Task> asyncReset = async _ =>
            {
                await Task.Yield();
                asyncResetCompleted = true;
            };

            var sessionTx = new TenantSessionTransaction(
                innerTx,
                connection,
                asyncReset);

            var contextBefore = SynchronizationContext.Current;
            contextBefore.Should().BeSameAs(syncContext);

            // Act - Dispose must suppress sync context and complete via ThreadPool without deadlocking the pump thread
            sessionTx.Dispose();

            // Assert
            asyncResetCompleted.Should().BeTrue();
            SynchronizationContext.Current.Should().BeSameAs(syncContext, "Must restore original SynchronizationContext");
            connection.State.Should().Be(ConnectionState.Open);
            innerTx.Received(1).Dispose();
        });
    }

    [Fact]
    public void Dispose_WhenSyncResetActionThrows_UnderSingleThreadedSyncContext_SeversConnectionAndDisposesInnerTx()
    {
        using var syncContext = new SingleThreadSynchronizationContext();

        syncContext.Run(() =>
        {
            var innerTx = Substitute.For<DbTransaction>();
            var connection = new FakeDbConnection();
            connection.Open();

            var sessionTx = new TenantSessionTransaction(
                innerTx,
                connection,
                _ => Task.CompletedTask,
                _ => throw new TimeoutException("Simulated SQL Server session reset timeout!"));

            // Act - Dispose catches reset exception and severs connection
            var act = () => sessionTx.Dispose();
            act.Should().NotThrow();

            // Assert - Connection MUST be closed/severed to protect ADO.NET pool from tainted context
            connection.State.Should().Be(ConnectionState.Closed);
            innerTx.Received(1).Dispose();
        });
    }

    [Fact]
    public void Dispose_StressTest_HighVolumeConcurrentDisposalsUnderSingleThreadedSyncContexts()
    {
        const int concurrentWorkers = 50;
        var exceptions = new ConcurrentBag<Exception>();

        Parallel.For(0, concurrentWorkers, i =>
        {
            try
            {
                using var syncContext = new SingleThreadSynchronizationContext();
                syncContext.Run(() =>
                {
                    var innerTx = Substitute.For<DbTransaction>();
                    var connection = new FakeDbConnection();
                    connection.Open();

                    bool shouldFail = (i % 3 == 0);
                    bool syncRan = false;

                    var sessionTx = new TenantSessionTransaction(
                        innerTx,
                        connection,
                        _ => Task.CompletedTask,
                        _ =>
                        {
                            syncRan = true;
                            if (shouldFail)
                            {
                                throw new InvalidOperationException("Fault injection during stress test");
                            }
                        });

                    sessionTx.Dispose();

                    syncRan.Should().BeTrue();
                    if (shouldFail)
                    {
                        connection.State.Should().Be(ConnectionState.Closed, "Failed resets must sever connection");
                    }
                    else
                    {
                        connection.State.Should().Be(ConnectionState.Open);
                    }

                    innerTx.Received(1).Dispose();
                });
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        });

        exceptions.Should().BeEmpty("Zero exceptions or deadlocks permitted across concurrent single-threaded contexts");
    }

    private sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;
        private int _disposed;
        private int _dispatchedCount;

        public int DispatchedCount => _dispatchedCount;
        public int ThreadId => _thread.ManagedThreadId;

        public SingleThreadSynchronizationContext()
        {
            _thread = new Thread(Pump) { IsBackground = true, Name = "SingleThreadSyncContext" };
            _thread.Start();
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _dispatchedCount);
            _queue.Add((d, state));
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
            {
                d(state);
            }
            else
            {
                using var mres = new ManualResetEventSlim();
                Exception? caught = null;
                Post(_ =>
                {
                    try { d(state); }
                    catch (Exception ex) { caught = ex; }
                    finally { mres.Set(); }
                }, null);
                mres.Wait();
                if (caught != null) ExceptionDispatchInfo.Capture(caught).Throw();
            }
        }

        public void Run(Action action)
        {
            Send(_ => action(), null);
        }

        private void Pump()
        {
            SetSynchronizationContext(this);
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                try { item.Callback(item.State); }
                catch { }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _queue.CompleteAdding();
                _thread.Join(2000);
                _queue.Dispose();
            }
        }
    }
}
