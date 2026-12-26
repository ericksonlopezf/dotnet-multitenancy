// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

internal sealed class ThrowingRollbackDbTransaction : FakeDbTransaction
{
    public ThrowingRollbackDbTransaction(DbConnection connection, IsolationLevel isolationLevel)
        : base(connection, isolationLevel)
    {
    }

    public override Task RollbackAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Simulated socket teardown failure during transaction rollback.");
}
