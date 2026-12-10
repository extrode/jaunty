using System.Collections.Concurrent;
using System.Data;
using System.Reflection;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Extensions.Reflection.BulkCopy;
using Extrode.Jaunty.Tests.Helpers;

using Npgsql;

using Xunit;

namespace Extrode.Jaunty.Tests.Unit.BulkCopy;

/// <summary>
/// Integration tests for PostgreSqlBulkCopyProvider (AUD-R11 batch-06): NpgsqlBinaryImporter
/// driven entirely via reflection to avoid a hard Npgsql dependency in the provider itself.
/// Previously uncovered: no test in tests/ referenced this provider at all, and it's
/// unreachable via BulkCopyIntegrationTests.cs because that suite never calls
/// UseNativeBulkCopy() (see BulkCopyDialectFactoryTests.cs for that gap).
/// Skipped dynamically when no local PostgreSQL server is reachable.
/// </summary>
public class PostgreSqlBulkCopyProviderTests
{
    private static NpgsqlConnection OpenOrSkip()
    {
        if (!TestConfiguration.HasPostgreSql)
        {
            Assert.Skip("PostgreSQL not configured. Set JAUNTY_TEST_POSTGRESQL or ConnectionStrings:PostgreSql.");
        }

        var conn = new NpgsqlConnection(TestConfiguration.PostgreSqlConnectionString);
        try
        {
            conn.Open();
        }
        catch (Exception ex)
        {
            conn.Dispose();
            Assert.Skip($"PostgreSQL not reachable: {ex.Message}");
        }
        return conn;
    }

    private static DataTable MakeTable(int rows)
    {
        var table = new DataTable();
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("price", typeof(decimal));
        table.Columns.Add("stock", typeof(int));
        table.Columns.Add("discontinued", typeof(bool));
        for (int i = 0; i < rows; i++)
        {
            var row = table.NewRow();
            row["name"] = i % 97 == 0 ? (object)DBNull.Value : $"prod-{i}";
            row["price"] = 0.5m + i;
            row["stock"] = i % 250;
            row["discontinued"] = i % 3 == 0;
            table.Rows.Add(row);
        }
        return table;
    }

    private static void CreateTable(NpgsqlConnection conn, string name)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            DROP TABLE IF EXISTS "{name}";
            CREATE TABLE "{name}" (
                id BIGSERIAL PRIMARY KEY,
                name TEXT NULL,
                price NUMERIC(18,2) NOT NULL,
                stock INTEGER NOT NULL,
                discontinued BOOLEAN NOT NULL)
            """;
        cmd.ExecuteNonQuery();
    }

    private static long Count(NpgsqlConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void CreateSchemaQualifiedTable(NpgsqlConnection conn, string schema, string name)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE SCHEMA IF NOT EXISTS "{schema}";
            DROP TABLE IF EXISTS "{schema}"."{name}";
            CREATE TABLE "{schema}"."{name}" (
                id BIGSERIAL PRIMARY KEY,
                name TEXT NULL,
                price NUMERIC(18,2) NOT NULL,
                stock INTEGER NOT NULL,
                discontinued BOOLEAN NOT NULL)
            """;
        cmd.ExecuteNonQuery();
    }

    private static long Count(NpgsqlConnection conn, string schema, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{schema}\".\"{table}\"";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static IDataReader Columns(params string[] names)
    {
        var table = new DataTable();
        foreach (string name in names)
            table.Columns.Add(name, typeof(string));
        return table.CreateDataReader();
    }

    [Fact]
    public void BuildCopyCommand_QuotesOnlyKeywords_LikeTheDialect()
    {
        string sql = PostgreSqlBulkCopyProvider.BuildCopyCommand(null, "Products", Columns("ProductName", "order"));

        Assert.Equal("COPY Products (ProductName, \"order\") FROM STDIN BINARY", sql);
    }

    [Fact]
    public void BuildCopyCommand_SchemaQualified_UsesTheDialectsQualification()
    {
        string sql = PostgreSqlBulkCopyProvider.BuildCopyCommand("Sales", "user", Columns("Id"));

        Assert.Equal("COPY Sales.\"user\" (Id) FROM STDIN BINARY", sql);
    }

    [Fact]
    public void BuildCopyCommand_EmptySchema_IsUnqualified()
    {
        string sql = PostgreSqlBulkCopyProvider.BuildCopyCommand("", "products", Columns("id"));

        Assert.Equal("COPY products (id) FROM STDIN BINARY", sql);
    }

    [Fact]
    public void BuildCopyCommand_InvalidColumnName_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            PostgreSqlBulkCopyProvider.BuildCopyCommand(null, "products", Columns("name\"; DROP TABLE users; --")));
    }

    public enum Priority { Low = 1, High = 2 }

    [Fact]
    public void BuildColumnTypeProbe_SelectsTheCopyColumnsWithNoRows()
    {
        string sql = PostgreSqlBulkCopyProvider.BuildColumnTypeProbe("Sales", "Products", Columns("ProductName", "order"));

        Assert.Equal("SELECT ProductName, \"order\" FROM Sales.Products LIMIT 0", sql);
    }

    [Theory]
    [InlineData(42, typeof(long), 42L)]
    [InlineData(42, typeof(short), (short)42)]
    [InlineData((short)7, typeof(int), 7)]
    [InlineData(2.5f, typeof(double), 2.5d)]
    public void ConvertToColumnType_NumericOfAnotherType_ConvertsToTheColumnType(object value, Type columnType, object expected)
    {
        object converted = PostgreSqlBulkCopyProvider.ConvertToColumnType(value, columnType);

        Assert.IsType(columnType, converted);
        Assert.Equal(expected, converted);
    }

    [Fact]
    public void ConvertToColumnType_DoubleToNumericColumn_ConvertsToDecimal()
    {
        Assert.Equal(1.25m, PostgreSqlBulkCopyProvider.ConvertToColumnType(1.25d, typeof(decimal)));
    }

    [Fact]
    public void ConvertToColumnType_EnumToSmallintColumn_ConvertsToShort()
    {
        object converted = PostgreSqlBulkCopyProvider.ConvertToColumnType(Priority.High, typeof(short));

        Assert.Equal((short)2, Assert.IsType<short>(converted));
    }

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(long))]
    [InlineData(typeof(short))]
    public void ConvertToColumnType_FractionalToIntegerColumn_ReturnsTheValueUnchanged(Type columnType)
    {
        Assert.Equal(2.5m, PostgreSqlBulkCopyProvider.ConvertToColumnType(2.5m, columnType));
        Assert.Equal(2.5d, PostgreSqlBulkCopyProvider.ConvertToColumnType(2.5d, columnType));
    }

    [Fact]
    public void ConvertToColumnType_ValueThatDoesNotFit_Throws()
    {
        Assert.Throws<OverflowException>(() => PostgreSqlBulkCopyProvider.ConvertToColumnType(70000, typeof(short)));
    }

    [Fact]
    public void ConvertToColumnType_NonNumericOrUnknownColumn_ReturnsTheValueUnchanged()
    {
        var guid = Guid.NewGuid();

        Assert.Same("abc", PostgreSqlBulkCopyProvider.ConvertToColumnType("abc", typeof(long)));
        Assert.Equal(guid, PostgreSqlBulkCopyProvider.ConvertToColumnType(guid, typeof(string)));
        Assert.Equal(5, PostgreSqlBulkCopyProvider.ConvertToColumnType(5, null));
        Assert.Equal(5, PostgreSqlBulkCopyProvider.ConvertToColumnType(5, typeof(string)));
    }

    private static void CreateWideningTable(NpgsqlConnection conn, string name)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            DROP TABLE IF EXISTS "{name}";
            CREATE TABLE "{name}" (quantity BIGINT NOT NULL, priority SMALLINT NOT NULL)
            """;
        cmd.ExecuteNonQuery();
    }

    private static IDataReader WideningRows()
    {
        var table = new DataTable();
        table.Columns.Add("quantity", typeof(int));
        table.Columns.Add("priority", typeof(Priority));
        table.Rows.Add(3, Priority.High);
        table.Rows.Add(int.MaxValue, Priority.Low);
        return table.CreateDataReader();
    }

    [Fact]
    public void CopyToServer_IntAndEnumIntoBigintAndSmallint_Inserts()
    {
        using var conn = OpenOrSkip();
        CreateWideningTable(conn, "bulk_pg_widen_sync");

        using var reader = WideningRows();
        int inserted = new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "bulk_pg_widen_sync", reader, new BulkCopyOptions());

        Assert.Equal(2, inserted);
        using var check = conn.CreateCommand();
        check.CommandText = "SELECT SUM(quantity), SUM(priority) FROM \"bulk_pg_widen_sync\"";
        using var r = check.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal(3L + int.MaxValue, Convert.ToInt64(r.GetValue(0)));
        Assert.Equal(3L, Convert.ToInt64(r.GetValue(1)));
    }

    [Fact]
    public async Task CopyToServerAsync_IntAndEnumIntoBigintAndSmallint_Inserts()
    {
        using var conn = OpenOrSkip();
        CreateWideningTable(conn, "bulk_pg_widen_async");

        using var reader = WideningRows();
        int inserted = await new PostgreSqlBulkCopyProvider().CopyToServerAsync(
            conn, null, "bulk_pg_widen_async", reader, new BulkCopyOptions(), CancellationToken.None);

        Assert.Equal(2, inserted);
        Assert.Equal(2, Count(conn, "bulk_pg_widen_async"));
    }

    [Fact]
    public void CopyToServer_MixedCaseNames_ResolveToTheSameFoldedTableAsInsert()
    {
        using var conn = OpenOrSkip();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                DROP TABLE IF EXISTS bulkpgmixedcase;
                CREATE TABLE BulkPgMixedCase (Id BIGSERIAL PRIMARY KEY, ProductName TEXT NOT NULL)
                """;
            cmd.ExecuteNonQuery();
        }

        var data = new DataTable();
        data.Columns.Add("ProductName", typeof(string));
        data.Rows.Add("first");
        data.Rows.Add("second");

        int copied = new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "BulkPgMixedCase", data.CreateDataReader(), new BulkCopyOptions());

        Assert.Equal(2, copied);
        Assert.Equal(2, Count(conn, "bulkpgmixedcase"));
    }

    private static IDataReader DuplicateNames(NpgsqlConnection conn, string table)
    {
        CreateTable(conn, table);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"ALTER TABLE \"{table}\" ADD CONSTRAINT \"{table}_name_key\" UNIQUE (name)";
            cmd.ExecuteNonQuery();
        }

        DataTable data = MakeTable(0);
        data.Rows.Add("same", 1m, 1, false);
        data.Rows.Add("same", 2m, 2, false);
        return data.CreateDataReader();
    }

    [Fact]
    public void CopyToServer_ServerError_SurfacesThePostgresException()
    {
        using var conn = OpenOrSkip();
        IDataReader data = DuplicateNames(conn, "bulk_pg_dup_sync");

        var ex = Assert.Throws<PostgresException>(() =>
            new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "bulk_pg_dup_sync", data, new BulkCopyOptions()));

        Assert.Equal("23505", ex.SqlState);
    }

    [Fact]
    public async Task CopyToServerAsync_ServerError_SurfacesThePostgresException()
    {
        using var conn = OpenOrSkip();
        IDataReader data = DuplicateNames(conn, "bulk_pg_dup_async");

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
            await new PostgreSqlBulkCopyProvider().CopyToServerAsync(conn, null, "bulk_pg_dup_async", data, new BulkCopyOptions(), CancellationToken.None));

        Assert.Equal("23505", ex.SqlState);
    }

    [Fact]
    public void IsSupported_NpgsqlReferenced_IsTrue()
    {
        Assert.True(new PostgreSqlBulkCopyProvider().IsSupported);
    }

    [Fact]
    public void CopyToServer_MultipleChunks_InsertsAllRowsAndValues()
    {
        using var conn = OpenOrSkip();
        CreateTable(conn, "bulk_pg_sync");

        using var reader = MakeTable(1200).CreateDataReader();
        int inserted = new PostgreSqlBulkCopyProvider().CopyToServer(
            conn, null, "bulk_pg_sync", reader, new BulkCopyOptions());

        Assert.Equal(1200, inserted);
        Assert.Equal(1200, Count(conn, "bulk_pg_sync"));

        using (var check = conn.CreateCommand())
        {
            check.CommandText = "SELECT name, price, stock, discontinued FROM \"bulk_pg_sync\" ORDER BY id OFFSET 1 LIMIT 1";
            using var r = check.ExecuteReader();
            Assert.True(r.Read());
            Assert.Equal("prod-1", r.GetString(0));
            Assert.Equal(1.5m, r.GetDecimal(1));
            Assert.Equal(1, r.GetInt32(2));
            Assert.False(r.GetBoolean(3));
        }

        // NULL round-trip (every 97th row has a DBNull name)
        using var nullCheck = conn.CreateCommand();
        nullCheck.CommandText = "SELECT COUNT(*) FROM \"bulk_pg_sync\" WHERE name IS NULL";
        Assert.Equal(1200 / 97 + 1, Convert.ToInt32(nullCheck.ExecuteScalar()));
    }

    [Fact]
    public async Task CopyToServerAsync_InsertsAllRows()
    {
        using var conn = OpenOrSkip();
        CreateTable(conn, "bulk_pg_async");

        using var reader = MakeTable(750).CreateDataReader();
        int inserted = await new PostgreSqlBulkCopyProvider().CopyToServerAsync(
            conn, null, "bulk_pg_async", reader, new BulkCopyOptions(), CancellationToken.None);

        Assert.Equal(750, inserted);
        Assert.Equal(750, Count(conn, "bulk_pg_async"));
    }

    // AUD-R18 batch-6: CopyToServer used to take only a bare tableName, so BuildCopyCommand always
    // emitted COPY "table" - any entity mapped to a non-default schema silently targeted the wrong
    // table. Passing schemaName now produces COPY "schema"."table" for real.
    [Fact]
    public void CopyToServer_SchemaQualifiedTable_InsertsIntoCorrectSchema()
    {
        using var conn = OpenOrSkip();
        CreateSchemaQualifiedTable(conn, "bulk_pg_schema", "bulk_pg_sync_schema");

        using var reader = MakeTable(50).CreateDataReader();
        int inserted = new PostgreSqlBulkCopyProvider().CopyToServer(
            conn, "bulk_pg_schema", "bulk_pg_sync_schema", reader, new BulkCopyOptions());

        Assert.Equal(50, inserted);
        Assert.Equal(50, Count(conn, "bulk_pg_schema", "bulk_pg_sync_schema"));
    }

    [Fact]
    public async Task CopyToServerAsync_SchemaQualifiedTable_InsertsIntoCorrectSchema()
    {
        using var conn = OpenOrSkip();
        CreateSchemaQualifiedTable(conn, "bulk_pg_schema", "bulk_pg_async_schema");

        using var reader = MakeTable(50).CreateDataReader();
        int inserted = await new PostgreSqlBulkCopyProvider().CopyToServerAsync(
            conn, "bulk_pg_schema", "bulk_pg_async_schema", reader, new BulkCopyOptions(), CancellationToken.None);

        Assert.Equal(50, inserted);
        Assert.Equal(50, Count(conn, "bulk_pg_schema", "bulk_pg_async_schema"));
    }

    [Fact]
    public void CopyToServer_InvalidTableName_ThrowsArgumentException()
    {
        using var conn = OpenOrSkip();

        using var reader = MakeTable(1).CreateDataReader();
        Assert.Throws<ArgumentException>(() => new PostgreSqlBulkCopyProvider().CopyToServer(
            conn, null, "products\"; DROP TABLE users; --", reader, new BulkCopyOptions()));
    }

    [Fact]
    public void CopyToServer_InvalidSchemaName_ThrowsArgumentException()
    {
        using var conn = OpenOrSkip();

        using var reader = MakeTable(1).CreateDataReader();
        Assert.Throws<ArgumentException>(() => new PostgreSqlBulkCopyProvider().CopyToServer(
            conn, "public\"; DROP TABLE users; --", "products", reader, new BulkCopyOptions()));
    }

    [Fact]
    public void CopyToServer_NonNpgsqlConnection_ThrowsArgumentException()
    {
        using var conn = new System.Data.SQLite.SQLiteConnection("Data Source=:memory:");
        conn.Open();
        using var reader = MakeTable(1).CreateDataReader();

        var ex = Assert.Throws<ArgumentException>(() =>
            new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "irrelevant", reader, new BulkCopyOptions()));

        Assert.Contains("NpgsqlConnection", ex.Message);
    }

    [Fact]
    public async Task CopyToServerAsync_NonNpgsqlConnection_ThrowsArgumentException()
    {
        using var conn = new System.Data.SQLite.SQLiteConnection("Data Source=:memory:");
        conn.Open();
        using var reader = MakeTable(1).CreateDataReader();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            new PostgreSqlBulkCopyProvider().CopyToServerAsync(conn, null, "irrelevant", reader, new BulkCopyOptions(), CancellationToken.None).AsTask());

        Assert.Contains("NpgsqlConnection", ex.Message);
    }

    private static ConcurrentDictionary<Type, MethodInfo> GetWriteMethodCache(string fieldName)
        => (ConcurrentDictionary<Type, MethodInfo>)typeof(PostgreSqlBulkCopyProvider)
            .GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;

    // AUD-R23 batch-6: CopyToServer/CopyToServerAsync used to call
    // WriteGenericMethod/WriteAsyncGenericMethod.MakeGenericMethod(value.GetType()) once per
    // non-null cell of every row, instead of once per distinct runtime Type - a per-cell
    // reflection cost that works against the entire point of using the native binary COPY path
    // for bulk-insert performance. Proven here by asserting the per-type MethodInfo cache holds
    // at most one entry per distinct column type after inserting many rows, not one entry per
    // cell (500 rows x up to 4 non-null cells = up to 2000 MakeGenericMethod calls pre-fix).
    [Fact]
    public void CopyToServer_MultipleRowsSameTypes_CachesWriteMethodPerType()
    {
        using var conn = OpenOrSkip();
        CreateTable(conn, "bulk_pg_cache_sync");

        var cache = GetWriteMethodCache("WriteMethodCache");
        cache.Clear();

        using var reader = MakeTable(500).CreateDataReader();
        new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "bulk_pg_cache_sync", reader, new BulkCopyOptions());

        // Columns: name(string), price(decimal), stock(int), discontinued(bool).
        Assert.Equal(4, cache.Count);
    }

    [Fact]
    public async Task CopyToServerAsync_MultipleRowsSameTypes_CachesWriteMethodPerType()
    {
        using var conn = OpenOrSkip();
        CreateTable(conn, "bulk_pg_cache_async");

        var cache = GetWriteMethodCache("WriteAsyncMethodCache");
        cache.Clear();

        using var reader = MakeTable(500).CreateDataReader();
        await new PostgreSqlBulkCopyProvider().CopyToServerAsync(
            conn, null, "bulk_pg_cache_async", reader, new BulkCopyOptions(), CancellationToken.None);

        Assert.Equal(4, cache.Count);
    }

    // ------------------------------------------------------------------
    // AUD-R34-036 (round-33 carry-forward, coverage): the ValidateTransaction guard.
    //
    // AUD-R32-008 added it and nothing exercised it. None of these needs a live server - the guard
    // runs before the connection is touched - which is the point: the whole guard was reachable
    // only through tests that skip on every machine without PostgreSQL.
    // ------------------------------------------------------------------

    [Fact]
    public void CopyToServer_TransactionFromAnotherConnection_IsRejected()
    {
        using var conn = new NpgsqlConnection("Host=localhost;Database=none");
        using var reader = MakeTable(1).CreateDataReader();
        var options = new BulkCopyOptions { Transaction = new ForeignTransaction(new NpgsqlConnection()) };

        var ex = Assert.Throws<ArgumentException>(() =>
            new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "irrelevant", reader, options));

        Assert.Contains("must belong to the connection", ex.Message, StringComparison.Ordinal);
        Assert.Equal("transaction", ex.ParamName);
    }

    [Fact]
    public async Task CopyToServerAsync_TransactionFromAnotherConnection_IsRejected()
    {
        using var conn = new NpgsqlConnection("Host=localhost;Database=none");
        using var reader = MakeTable(1).CreateDataReader();
        var options = new BulkCopyOptions { Transaction = new ForeignTransaction(new NpgsqlConnection()) };

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            new PostgreSqlBulkCopyProvider().CopyToServerAsync(
                conn, null, "irrelevant", reader, options, CancellationToken.None).AsTask());

        Assert.Contains("must belong to the connection", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A transaction with no connection at all - a disposed or committed one reports null - is the
    /// same mismatch and must not slip through the ReferenceEquals.
    /// </summary>
    [Fact]
    public void CopyToServer_TransactionWithNoConnection_IsRejected()
    {
        using var conn = new NpgsqlConnection("Host=localhost;Database=none");
        using var reader = MakeTable(1).CreateDataReader();
        var options = new BulkCopyOptions { Transaction = new ForeignTransaction(null) };

        Assert.Throws<ArgumentException>(() =>
            new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "irrelevant", reader, options));
    }

    /// <summary>
    /// And the normal case - no transaction, the copy joins whatever is ambient - passes the guard.
    /// Proven by the failure being about the closed connection rather than the transaction.
    /// </summary>
    [Fact]
    public void CopyToServer_NullTransaction_IsNotRejectedByTheGuard()
    {
        using var conn = new NpgsqlConnection("Host=localhost;Database=none");
        using var reader = MakeTable(1).CreateDataReader();

        Exception? ex = Record.Exception(() =>
            new PostgreSqlBulkCopyProvider().CopyToServer(conn, null, "irrelevant", reader, new BulkCopyOptions()));

        Assert.NotNull(ex);
        Assert.DoesNotContain("must belong to the connection", ex.Message, StringComparison.Ordinal);
    }

    private sealed class ForeignTransaction(IDbConnection? connection) : IDbTransaction
    {
        public IDbConnection? Connection => connection;
        public IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        public void Commit() { }
        public void Rollback() { }
        public void Dispose() { }
    }
}
