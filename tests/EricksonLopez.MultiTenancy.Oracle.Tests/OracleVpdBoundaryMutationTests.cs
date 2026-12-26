// Copyright © Erickson Lopez. MIT License.
#nullable enable
using System;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using NSubstitute;
using Xunit;

namespace EricksonLopez.MultiTenancy.Oracle.Tests;

public sealed class OracleVpdBoundaryMutationTests
{
    [Fact]
    public async Task SetTenantVpdIdentifierAsync_DbConnectionOverloadExceeding64Utf8Bytes_ThrowsArgumentException()
    {
        var conn = Substitute.For<DbConnection>();
        var tx = Substitute.For<DbTransaction>();
        var oversizedIdentifier = new string('X', 65);

        var act = () => conn.SetTenantVpdIdentifierAsync(tx, oversizedIdentifier);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public void Dispose_WhenDisposingIsFalse_DoesNotDisposeInnerTransactionOrResetContext()
    {
        var conn = Substitute.For<DbConnection>();
        conn.State.Returns(ConnectionState.Open);
        var innerTx = Substitute.For<DbTransaction>();
        var resetCalls = 0;
        var sessionTx = new OracleTenantSessionTransaction(
            innerTx,
            conn,
            _ => Task.CompletedTask,
            _ => resetCalls++);

        var disposeMethod = typeof(OracleTenantSessionTransaction).GetMethod(
            "Dispose",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(bool)],
            modifiers: null);
        disposeMethod.Should().NotBeNull();

        disposeMethod!.Invoke(sessionTx, [false]);

        resetCalls.Should().Be(0);
    }
}
