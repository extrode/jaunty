#if NET8_0_OR_GREATER
using Extrode.Jaunty.Tests.Entities;
using Extrode.Jaunty.Tests.Integration.Execute;

using Microsoft.Data.Sqlite;

namespace Extrode.Jaunty.Tests.Integration.Write;

[Collection("Write Operations")]
public class BulkAsyncPrepareTests
{
    private static SqliteConnection CreateSqlite()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using SqliteCommand create = connection.CreateCommand();
        create.CommandText = """
            CREATE TABLE bulk_test (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, value INTEGER NOT NULL);
            INSERT INTO bulk_test (name, value) VALUES ('a', 1), ('b', 2);
            """;
        create.ExecuteNonQuery();
        return connection;
    }

    private static List<BulkTestEntity> Existing() =>
    [
        new() { Id = 1, Name = "x", Value = 10 },
        new() { Id = 2, Name = "y", Value = 20 }
    ];

    [Fact]
    public async Task BulkInsertAsync_PreparesAsynchronously()
    {
        using SqliteConnection sqlite = CreateSqlite();
        using var connection = new ExecuteBatchCollectionExpansionTests.PrepareCountingConnection(sqlite);

        await connection.BulkInsertAsync(new List<BulkTestEntity> { new() { Name = "c", Value = 3 }, new() { Name = "d", Value = 4 } });

        Assert.Equal(0, connection.PrepareCount);
        Assert.Equal(1, connection.PrepareAsyncCount);
    }

    [Fact]
    public async Task BulkUpdateAsync_PreparesAsynchronously()
    {
        using SqliteConnection sqlite = CreateSqlite();
        using var connection = new ExecuteBatchCollectionExpansionTests.PrepareCountingConnection(sqlite);

        await connection.BulkUpdateAsync(Existing());

        Assert.Equal(0, connection.PrepareCount);
        Assert.Equal(1, connection.PrepareAsyncCount);
    }

    [Fact]
    public async Task BulkDeleteAsync_PreparesAsynchronously()
    {
        using SqliteConnection sqlite = CreateSqlite();
        using var connection = new ExecuteBatchCollectionExpansionTests.PrepareCountingConnection(sqlite);

        await connection.BulkDeleteAsync(Existing());

        Assert.Equal(0, connection.PrepareCount);
        Assert.Equal(1, connection.PrepareAsyncCount);
    }
}
#endif
