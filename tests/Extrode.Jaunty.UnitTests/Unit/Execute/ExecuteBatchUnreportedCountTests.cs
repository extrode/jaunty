using System.Data;
using System.Data.Common;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Tests.Helpers;

using Microsoft.Data.Sqlite;

namespace Extrode.Jaunty.Tests.Unit.Execute;

[Collection(ConfigurationGenerationCollection.Name)]
public sealed class ExecuteBatchUnreportedCountTests : IDisposable
{
    private sealed class BatchNoCountConnection(DbConnection inner) : ThrowingDbConnection(inner);

    private sealed class Order
    {
        public int Id { get; set; }
    }

    private readonly BatchNoCountConnection _connection;

    public ExecuteBatchUnreportedCountTests()
    {
        SqlDialectFactory.RegisterDialect(nameof(BatchNoCountConnection), new SqlServerDialect());
        _connection = new BatchNoCountConnection(new SqliteConnection("Data Source=:memory:"));
        _connection.Open();
    }

    public void Dispose() => _connection.Dispose();

    private void Returning(params int[] results)
    {
        var queue = new Queue<int>(results);
        _connection.OnExecute = _ => queue.Dequeue();
    }

    private static readonly object[] ThreeSets = [new Order { Id = 1 }, new Order { Id = 2 }, new Order { Id = 3 }];

    private static readonly CommandOptions Procedure = new(commandType: CommandType.StoredProcedure);

    [Fact]
    public void EverySetUnreported_ReturnsMinusOne()
    {
        Returning(-1, -1, -1);

        Assert.Equal(-1, _connection.ExecuteBatch("dbo.UpsertOrder", ThreeSets, Procedure));
    }

    [Fact]
    public void AReportedAndAnUnreportedSet_ReturnMinusOne_NotTheirSum()
    {
        Returning(2, -1);

        Assert.Equal(-1, _connection.ExecuteBatch("UPDATE orders SET x = 1 WHERE id = @Id", ThreeSets.Take(2)));
    }

    [Fact]
    public void AnUnreportedSet_StillExecutesEverySet()
    {
        int executed = 0;
        _connection.OnExecute = _ => { executed++; return executed == 1 ? -1 : 1; };

        _connection.ExecuteBatch("UPDATE orders SET x = 1 WHERE id = @Id", ThreeSets);

        Assert.Equal(3, executed);
    }

    [Fact]
    public void EverySetReported_ReturnsTheSum()
    {
        Returning(2, 0, 3);

        Assert.Equal(5, _connection.ExecuteBatch("UPDATE orders SET x = 1 WHERE id = @Id", ThreeSets));
    }

    [Fact]
    public async Task EverySetUnreported_ReturnsMinusOne_Async()
    {
        Returning(-1, -1, -1);

        Assert.Equal(-1, await _connection.ExecuteBatchAsync("dbo.UpsertOrder", ThreeSets, Procedure));
    }

    [Fact]
    public async Task AReportedAndAnUnreportedSet_ReturnMinusOne_NotTheirSum_Async()
    {
        Returning(2, -1);

        Assert.Equal(-1, await _connection.ExecuteBatchAsync("UPDATE orders SET x = 1 WHERE id = @Id", ThreeSets.Take(2)));
    }

    [Fact]
    public async Task EverySetReported_ReturnsTheSum_Async()
    {
        Returning(2, 0, 3);

        Assert.Equal(5, await _connection.ExecuteBatchAsync("UPDATE orders SET x = 1 WHERE id = @Id", ThreeSets));
    }
}
