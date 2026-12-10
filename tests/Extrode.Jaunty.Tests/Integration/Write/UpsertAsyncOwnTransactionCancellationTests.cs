using Extrode.Jaunty.Tests.Helpers;

using Microsoft.Data.Sqlite;

namespace Extrode.Jaunty.Tests.Integration.Write;

[Collection("Write Operations")]
public class UpsertAsyncOwnTransactionCancellationTests
{
    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task CancellationAfterTheStatementRan_ReportsSuccessForTheCommittedWrite()
    {
        var inner = new SqliteConnection("Data Source=:memory:");
        inner.Open();
        using (var cmd = inner.CreateCommand())
        {
            cmd.CommandText = $"CREATE TABLE {UpsertGeneratedKeyEntity.TableName} (id INTEGER PRIMARY KEY AUTOINCREMENT, name VARCHAR(50) NOT NULL, score INT NULL, note VARCHAR(50) NULL);";
            cmd.ExecuteNonQuery();
        }

        using var connection = new RecordingDbConnection(inner);
        using var cts = new CancellationTokenSource();
        connection.AfterExecuteNonQueryAsync = cts.Cancel;

        int affected = await connection.UpsertAsync(new UpsertGeneratedKeyEntity { Name = "new" }, cts.Token);

        Assert.Equal(1, affected);
        Assert.Equal(1L, Scalar(inner, $"SELECT COUNT(*) FROM {UpsertGeneratedKeyEntity.TableName}"));
    }
}
