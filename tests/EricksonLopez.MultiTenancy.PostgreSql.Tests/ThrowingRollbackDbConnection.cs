// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.MultiTenancy.Testing;

namespace EricksonLopez.MultiTenancy.PostgreSql.Tests;

internal sealed class ThrowingRollbackDbConnection : FakeDbConnection
{
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        var transaction = new ThrowingRollbackDbTransaction(this, isolationLevel);
        Transactions.Add(transaction);
        return transaction;
    }

    protected override ValueTask<DbTransaction> BeginDbTransactionAsync(
        IsolationLevel isolationLevel,
        CancellationToken cancellationToken)
    {
        var transaction = new ThrowingRollbackDbTransaction(this, isolationLevel);
        Transactions.Add(transaction);
        return new ValueTask<DbTransaction>(transaction);
    }
}
