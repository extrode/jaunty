using System.Data.Common;

using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Tests.Helpers;

using Microsoft.Data.Sqlite;

namespace Extrode.Jaunty.Tests.Unit.Write;

[Collection(ConfigurationGenerationCollection.Name)]
public sealed class BulkUnreportedCountTests : IDisposable
{
    private sealed class BulkNoCountConnection(DbConnection inner) : ThrowingDbConnection(inner);

    [Table("nocount_widgets")]
    private sealed class Widget
    {
        [Key]
        [Column("id")]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        [Column("name")]
        public string Name { get; set; } = string.Empty;
    }

    private readonly BulkNoCountConnection _connection;

    public BulkUnreportedCountTests()
    {
        SqlDialectFactory.RegisterDialect(nameof(BulkNoCountConnection), new SqlServerDialect());
        _connection = new BulkNoCountConnection(new SqliteConnection("Data Source=:memory:"));
        _connection.Open();
    }

    public void Dispose() => _connection.Dispose();

    private static Widget[] Widgets(int count)
        => Enumerable.Range(1, count).Select(i => new Widget { Id = i, Name = "w" + i }).ToArray();

    private void Returning(params int[] results)
    {
        var queue = new Queue<int>(results);
        _connection.OnExecute = _ => queue.Dequeue();
    }

    [Fact]
    public void BulkDelete_EveryStatementUnreported_ReturnsMinusOne()
    {
        Returning(-1, -1, -1);

        Assert.Equal(-1, _connection.BulkDelete(Widgets(3)));
    }

    [Fact]
    public void BulkDelete_AReportedAndAnUnreportedStatement_ReturnMinusOne()
    {
        Returning(1, -1);

        Assert.Equal(-1, _connection.BulkDelete(Widgets(2)));
    }

    [Fact]
    public void BulkDelete_EveryStatementReported_ReturnsTheSum()
    {
        Returning(1, 0, 1);

        Assert.Equal(2, _connection.BulkDelete(Widgets(3)));
    }

    [Fact]
    public async Task BulkDeleteAsync_EveryStatementUnreported_ReturnsMinusOne()
    {
        Returning(-1, -1, -1);

        Assert.Equal(-1, await _connection.BulkDeleteAsync(Widgets(3)));
    }

    [Fact]
    public async Task BulkDeleteAsync_AReportedAndAnUnreportedStatement_ReturnMinusOne()
    {
        Returning(1, -1);

        Assert.Equal(-1, await _connection.BulkDeleteAsync(Widgets(2)));
    }

    [Fact]
    public async Task BulkDeleteAsync_EveryStatementReported_ReturnsTheSum()
    {
        Returning(1, 0, 1);

        Assert.Equal(2, await _connection.BulkDeleteAsync(Widgets(3)));
    }

    [Fact]
    public void BulkInsert_MultiRowStatementUnreported_CountsItsRows()
    {
        Returning(-1);

        Assert.Equal(3, _connection.BulkInsert(Widgets(3)));
    }

    [Fact]
    public void BulkInsert_SingleRowStatementUnreported_CountsOne()
    {
        Returning(-1);

        Assert.Equal(1, _connection.BulkInsert(Widgets(1)));
    }

    [Fact]
    public void BulkInsert_MultiRowStatementReported_ReturnsTheProviderCount()
    {
        Returning(2);

        Assert.Equal(2, _connection.BulkInsert(Widgets(3)));
    }

    [Fact]
    public async Task BulkInsertAsync_MultiRowStatementUnreported_CountsItsRows()
    {
        Returning(-1);

        Assert.Equal(3, await _connection.BulkInsertAsync(Widgets(3)));
    }

    [Fact]
    public async Task BulkInsertAsync_SingleRowStatementUnreported_CountsOne()
    {
        Returning(-1);

        Assert.Equal(1, await _connection.BulkInsertAsync(Widgets(1)));
    }

    [Fact]
    public async Task BulkInsertAsync_MultiRowStatementReported_ReturnsTheProviderCount()
    {
        Returning(2);

        Assert.Equal(2, await _connection.BulkInsertAsync(Widgets(3)));
    }
}
