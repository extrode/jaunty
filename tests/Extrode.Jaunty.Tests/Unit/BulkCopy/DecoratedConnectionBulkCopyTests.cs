using System.Data;
using System.Data.Common;
#if !NETFRAMEWORK
using System.Runtime.CompilerServices;
#endif

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Extensions.Reflection.BulkCopy;

using Microsoft.Data.SqlClient;

using Npgsql;

using Xunit;

namespace Extrode.Jaunty.Tests.Unit.BulkCopy;

public class DecoratedConnectionBulkCopyTests
{
    [Fact]
    public void SqlServer_CopyToServer_LooksThroughADecorator()
    {
        var decorated = new TransactionSpyConnection(new SqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);

        var ex = Record.Exception(() => new SqlServerBulkCopyProvider().CopyToServer(
            decorated, null, "widgets", reader, new BulkCopyOptions()));

        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public async Task SqlServer_CopyToServerAsync_LooksThroughADecorator()
    {
        var decorated = new TransactionSpyConnection(new SqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);

        var ex = await Record.ExceptionAsync(async () => await new SqlServerBulkCopyProvider().CopyToServerAsync(
            decorated, null, "widgets", reader, new BulkCopyOptions(), CancellationToken.None));

        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public void SqlServer_CopyToServer_LooksThroughADecoratedTransaction()
    {
        var decorated = new TransactionSpyConnection(new SqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);
        var options = new BulkCopyOptions { Transaction = new WrappingTransaction(decorated, UninitializedSqlTransaction()) };

        var ex = Record.Exception(() => new SqlServerBulkCopyProvider().CopyToServer(
            decorated, null, "widgets", reader, options));

        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public async Task SqlServer_CopyToServerAsync_LooksThroughADecoratedTransaction()
    {
        var decorated = new TransactionSpyConnection(new SqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);
        var options = new BulkCopyOptions { Transaction = new WrappingTransaction(decorated, UninitializedSqlTransaction()) };

        var ex = await Record.ExceptionAsync(async () => await new SqlServerBulkCopyProvider().CopyToServerAsync(
            decorated, null, "widgets", reader, options, CancellationToken.None));

        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public void SqlServer_CopyToServer_StillRejectsADecoratedTransactionWithNoSqlTransactionUnderneath()
    {
        var decorated = new TransactionSpyConnection(new SqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);
        var options = new BulkCopyOptions { Transaction = new WrappingTransaction(decorated, null) };

        Assert.Throws<ArgumentException>(() => new SqlServerBulkCopyProvider().CopyToServer(
            decorated, null, "widgets", reader, options));
    }

    private static DbTransaction UninitializedSqlTransaction() =>
#if NETFRAMEWORK
        (DbTransaction)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SqlTransaction));
#else
        (DbTransaction)RuntimeHelpers.GetUninitializedObject(typeof(SqlTransaction));
#endif

    private sealed class WrappingTransaction(DbConnection connection, DbTransaction? wrapped) : DbTransaction
    {
        public DbTransaction? WrappedTransaction { get; } = wrapped;

        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        protected override DbConnection DbConnection => connection;

        public override void Commit()
        {
        }

        public override void Rollback()
        {
        }
    }

    [Fact]
    public void PostgreSql_CopyToServer_LooksThroughADecorator()
    {
        var decorated = new TransactionSpyConnection(new NpgsqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);

        var ex = Record.Exception(() => new PostgreSqlBulkCopyProvider().CopyToServer(
            decorated, null, "widgets", reader, new BulkCopyOptions()));

        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public async Task PostgreSql_CopyToServerAsync_LooksThroughADecorator()
    {
        var decorated = new TransactionSpyConnection(new NpgsqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);

        var ex = await Record.ExceptionAsync(async () => await new PostgreSqlBulkCopyProvider().CopyToServerAsync(
            decorated, null, "widgets", reader, new BulkCopyOptions(), CancellationToken.None));

        Assert.IsType<InvalidOperationException>(ex);
    }

    [Fact]
    public void SqlServer_CopyToServer_StillRejectsAConnectionWithNoSqlConnectionUnderneath()
    {
        var decorated = new TransactionSpyConnection(new NpgsqlConnection());
        using var reader = new IntSequenceReader(rowCount: 2);

        Assert.Throws<ArgumentException>(() => new SqlServerBulkCopyProvider().CopyToServer(
            decorated, null, "widgets", reader, new BulkCopyOptions()));
    }
}
