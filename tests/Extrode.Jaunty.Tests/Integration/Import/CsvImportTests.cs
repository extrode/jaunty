using System.Data.Common;
using System.Data.SQLite;
using System.Reflection;
using System.Text;

using Extrode.Jaunty;
using Extrode.Jaunty.Tests.Helpers;
using Extrode.Jaunty.Tests.Helpers.Dialects;

using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

using MySql.Data.MySqlClient;

using Npgsql;

namespace Extrode.Jaunty.Tests.Integration.Import;

public class CsvImportTests : IClassFixture<DialectFixture>
{
    private const string TableName = "csv_import_test";
    private const int ExpectedRowCount = 5;

    private static string ResolveCsvPath()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (var i = 0; i < 8; i++)
        {
            var candidate = Path.Combine(dir, "data", "basic.csv");
            if (File.Exists(candidate))
                return candidate;

            var parent = Directory.GetParent(dir);
            if (parent is null) break;
            dir = parent.FullName;
        }

        throw new FileNotFoundException("Could not locate data/basic.csv from test output directory.");
    }

    // System.Data.SQLite's pool holds an idle handle through a WeakReference, so a GC between a
    // Close and the next Open discards it and the reopen gets a fresh handle with nothing attached
    // (CI run 33624807719, 2026-09-02; reproducible with DOTNET_GCgen0size=0x8000). The tests that
    // assert on a handle surviving Close run that window inside a no-GC region.
    private static IDisposable PinPooledHandles() => new NoGcRegion();

    private sealed class NoGcRegion : IDisposable
    {
        public NoGcRegion()
        {
            if (!GC.TryStartNoGCRegion(16 * 1024 * 1024))
                throw new InvalidOperationException("The runtime declined a 16 MB no-GC region.");
        }

        public void Dispose() => GC.EndNoGCRegion();
    }

    private static void CreateTable(IDbConnection connection, DialectProvider provider)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = provider switch
        {
            DialectProvider.SqlServer => @"
                IF OBJECT_ID('dbo.csv_import_test', 'U') IS NOT NULL DROP TABLE dbo.csv_import_test;
                CREATE TABLE dbo.csv_import_test (
                    Name NVARCHAR(255),
                    Age INT,
                    City NVARCHAR(255),
                    Email NVARCHAR(255)
                );",
            DialectProvider.Postgres => @"
                DROP TABLE IF EXISTS csv_import_test;
                CREATE TABLE csv_import_test (
                    ""Name"" TEXT,
                    ""Age"" INTEGER,
                    ""City"" TEXT,
                    ""Email"" TEXT
                );",
            DialectProvider.MariaDb => @"
                DROP TABLE IF EXISTS csv_import_test;
                CREATE TABLE csv_import_test (
                    Name VARCHAR(255),
                    Age INT,
                    City VARCHAR(255),
                    Email VARCHAR(255)
                );",
            _ => @"
                DROP TABLE IF EXISTS csv_import_test;
                CREATE TABLE csv_import_test (
                    Name TEXT,
                    Age INTEGER,
                    City TEXT,
                    Email TEXT
                );"
        };
        cmd.ExecuteNonQuery();
    }

    private static long GetRowCount(IDbConnection connection, DialectProvider provider)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = provider == DialectProvider.SqlServer
            ? "SELECT COUNT(*) FROM dbo.csv_import_test"
            : "SELECT COUNT(*) FROM csv_import_test";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string GetFirstName(IDbConnection connection, DialectProvider provider)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = provider switch
        {
            DialectProvider.SqlServer => "SELECT TOP 1 Name FROM dbo.csv_import_test ORDER BY Name",
            DialectProvider.Postgres => @"SELECT ""Name"" FROM csv_import_test ORDER BY ""Name"" LIMIT 1",
            _ => "SELECT Name FROM csv_import_test ORDER BY Name LIMIT 1"
        };
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    private static string GetFirstEmail(IDbConnection connection, DialectProvider provider)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = provider switch
        {
            DialectProvider.SqlServer => "SELECT TOP 1 Email FROM dbo.csv_import_test ORDER BY Name",
            DialectProvider.Postgres => @"SELECT ""Email"" FROM csv_import_test ORDER BY ""Name"" LIMIT 1",
            _ => "SELECT Email FROM csv_import_test ORDER BY Name LIMIT 1"
        };
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    // =============================================
    // SQLite in-memory (prepared statement fallback)
    // =============================================

    [Fact]
    public void ImportCsv_SqliteInMemory_ImportsAllRows()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SystemSqlite));
    }

    [Fact]
    public void ImportCsv_SqliteInMemory_DataIsCorrect()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        connection.ImportCsv(TableName, csvPath);

        // "Alice Brown" should be first alphabetically
        Assert.Equal("Alice Brown", GetFirstName(connection, DialectProvider.SystemSqlite));
    }

    [Fact]
    public void ImportCsv_SqliteInMemory_ReturnsCorrectRowCount()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
    }

    [Fact]
    public void ImportCsv_MicrosoftSqliteInMemory_ImportsAllRows()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.MicrosoftSqlite);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.MicrosoftSqlite));
    }

    // =============================================
    // SQLite file-based (sqlite3 CLI path)
    // =============================================

    [Fact]
    public void ImportCsv_SqliteFile_ImportsAllRows()
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_test_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();
            CreateTable(connection, DialectProvider.SystemSqlite);
            connection.Close();

            // ImportCsv with file-based SQLite uses sqlite3 CLI
            using var importConn = new SQLiteConnection($"Data Source={tempDb}");
            long rows = importConn.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            importConn.Open();
            Assert.Equal(ExpectedRowCount, GetRowCount(importConn, DialectProvider.SystemSqlite));
            Assert.Equal("Alice Brown", GetFirstName(importConn, DialectProvider.SystemSqlite));
        }
        finally
        {
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_SqliteNamedSharedMemoryDatabase_ImportsIntoTheCallersDatabase()
    {
        var csvPath = ResolveCsvPath();
        string name = $"jaunty_csv_shared_{Guid.NewGuid():N}";
        using var connection = new SqliteConnection($"Data Source={name};Mode=Memory;Cache=Shared");
        connection.Open();
        CreateTable(connection, DialectProvider.MicrosoftSqlite);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.MicrosoftSqlite));
        Assert.False(File.Exists(name));
    }

    [Fact]
    public void ImportCsv_SqliteQuotedDataSource_ImportsIntoThatFile()
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_quoted_{Guid.NewGuid():N}.db");
        string connectionString = $"Data Source='{tempDb}';Pooling=False";

        try
        {
            using (var setup = new SqliteConnection(connectionString))
            {
                setup.Open();
                CreateTable(setup, DialectProvider.MicrosoftSqlite);
            }

            using var importConn = new SqliteConnection(connectionString);
            long rows = importConn.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);
            importConn.Open();
            Assert.Equal(ExpectedRowCount, GetRowCount(importConn, DialectProvider.MicrosoftSqlite));
            Assert.False(File.Exists($"'{tempDb}'"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_SqliteFilenameKeyword_ImportsIntoThatFile()
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_filename_{Guid.NewGuid():N}.db");
        string connectionString = $"Filename={tempDb};Pooling=False";

        try
        {
            using (var setup = new SqliteConnection(connectionString))
            {
                setup.Open();
                CreateTable(setup, DialectProvider.MicrosoftSqlite);
            }

            using var importConn = new SqliteConnection(connectionString);
            long rows = importConn.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);
            importConn.Open();
            Assert.Equal(ExpectedRowCount, GetRowCount(importConn, DialectProvider.MicrosoftSqlite));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    // AUD-R22: sqlite3 doesn't report a row count itself, so ImportViaSqliteCli falls back to
    // CountCsvRows, which used to count physical lines via raw StreamReader.ReadLine() instead of
    // the RFC4180-aware ReadCsvRecord helper. A quoted field with an embedded newline was therefore
    // miscounted as two rows even though sqlite3's own .import correctly imported it as one.
    [Fact]
    public void ImportCsv_SqliteFile_QuotedFieldWithEmbeddedNewline_ReturnsCorrectRowCount()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_test_{Guid.NewGuid():N}.db");

        var csv =
            "Name,Age,City,Email\n" +
            "\"Alice\nSmith\",30,NYC,alice@example.com\n" +
            "Bob,25,LA,bob@example.com\n";
        var path = WriteTempCsv(csv);

        try
        {
            using (var setup = new SQLiteConnection($"Data Source={tempDb}"))
            {
                setup.Open();
                CreateTable(setup, DialectProvider.SystemSqlite);
            }

            using var importConn = new SQLiteConnection($"Data Source={tempDb}");
            long rows = importConn.ImportCsv(TableName, path);

            // Without the fix, the embedded newline inflates the count to 3 rows instead of 2.
            Assert.Equal(2L, rows);

            importConn.Open();
            Assert.Equal(2L, GetRowCount(importConn, DialectProvider.SystemSqlite));
        }
        finally
        {
            File.Delete(path);
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    // AUD-R23: CountCsvRows used to always open the file with a plain new StreamReader(filePath)
    // (default lenient UTF-8 decoding) instead of the caller-supplied CsvImportOptions.Encoding
    // that every other read path in this file honors. Proven here by configuring a strict
    // (throwing) UTF-8 decoder as options.Encoding and feeding it a byte that is invalid on its
    // own in UTF-8: pre-fix, the encoding argument was silently ignored and the built-in lenient
    // StreamReader(filePath) default swallowed the bad byte without complaint; post-fix,
    // CountCsvRows actually decodes with the configured strict encoding and throws.
    [Fact]
    public void CountCsvRows_UsesConfiguredEncoding_ThrowsOnInvalidByteForStrictEncoding()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jaunty_csv_reg_{Guid.NewGuid():N}.csv");
        // 'N','a','m','e','\n', then a lone UTF-8 continuation byte (0x80) - invalid on its own.
        File.WriteAllBytes(path, [(byte)'N', (byte)'a', (byte)'m', (byte)'e', (byte)'\n', 0x80, (byte)'\n']);

        try
        {
            Encoding strictUtf8 = Encoding.GetEncoding(
                "utf-8", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

            MethodInfo method = typeof(CsvImportExtensions).GetMethod(
                "CountCsvRows", BindingFlags.NonPublic | BindingFlags.Static)!;

            var ex = Assert.Throws<TargetInvocationException>(() =>
                method.Invoke(null, [path, false, ',', '"', strictUtf8]));
            Assert.IsType<DecoderFallbackException>(ex.InnerException);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportViaSqliteCli_DbPathWithQuote_IsRejected()
    {
        var csvPath = ResolveCsvPath();

        // ExtractSqliteDbPath just parses "Data Source=..." out of the connection string as
        // plain text and never opens a real file, so a quote character used to reach
        // ImportViaSqliteCli unvalidated - it would break out of the quoted sqlite3 CLI process
        // argument and let extra command-line switches be injected. Invoked directly via
        // reflection (ImportViaSqliteCli is private) rather than through the public ImportCsv
        // entry point, because System.Data.SQLite's own SQLiteConnection connection-string
        // parser already rejects unbalanced quote characters before Extrode.Jaunty's code ever runs -
        // that's a property of this specific ADO.NET provider, not proof that Extrode.Jaunty's own
        // dbPath validation (defense-in-depth for other providers/programmatically-built
        // connection strings) is doing anything.
        MethodInfo method = typeof(CsvImportExtensions).GetMethod(
            "ImportViaSqliteCli", BindingFlags.NonPublic | BindingFlags.Static)!;

        var maliciousDbPath = Path.GetTempPath() + "jaunty_csv_sec\"evil.db";

        var ex = Assert.Throws<TargetInvocationException>(() =>
            method.Invoke(null, [maliciousDbPath, TableName, csvPath, new CsvImportOptions(), true, CancellationToken.None]));
        Assert.IsType<ArgumentException>(ex.InnerException);
    }

    [Fact]
    public void ImportCsv_SqliteCli_KeywordTableName_ImportsSuccessfully()
    {
        // "GROUP" is a SQLite reserved keyword (SQLiteDialect.Keywords). ImportViaPreparedStatements
        // already escapes it via the dialect; ImportViaSqliteCli's .import dot-command must match
        // that behavior instead of embedding the bare keyword and failing with a syntax error.
        const string keywordTableName = "GROUP";
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_kw_{Guid.NewGuid():N}.db");

        try
        {
            using (var setup = new SQLiteConnection($"Data Source={tempDb}"))
            {
                setup.Open();
                using var cmd = setup.CreateCommand();
                cmd.CommandText = "CREATE TABLE \"GROUP\" (Name TEXT, Age INTEGER, City TEXT, Email TEXT);";
                cmd.ExecuteNonQuery();
            }

            using var importConn = new SQLiteConnection($"Data Source={tempDb}");
            long rows = importConn.ImportCsv(keywordTableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            importConn.Open();
            using var countCmd = importConn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM \"GROUP\"";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(countCmd.ExecuteScalar()));
        }
        finally
        {
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_TempSchema_ImportsIntoTheCallersConnection()
    {
        // The sqlite3 CLI is a separate process with its own temp database, so "--schema temp"
        // there exits 0, imports into a database that dies with the process, and leaves the
        // caller's connection seeing nothing while the reported row count comes from the CSV.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_temp_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv("temp." + TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var count = connection.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(count.ExecuteScalar()));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_AttachedSchema_ImportsIntoTheAttachedFile()
    {
        var csvPath = ResolveCsvPath();
        var dir = Path.Combine(Path.GetTempPath(), $"jaunty_csv_attach_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var mainDb = Path.Combine(dir, "main.db");
        var archiveDb = Path.Combine(dir, "archive.db");

        try
        {
            using (var seed = new SQLiteConnection($"Data Source={archiveDb}"))
            {
                seed.Open();
                CreateTable(seed, DialectProvider.SystemSqlite);
            }

            using var connection = new SQLiteConnection($"Data Source={mainDb}");
            connection.Open();
            CreateTable(connection, DialectProvider.SystemSqlite);

            using (var attach = connection.CreateCommand())
            {
                attach.CommandText = $"ATTACH DATABASE '{archiveDb.Replace("'", "''")}' AS archive";
                attach.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv("archive." + TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var archiveCount = connection.CreateCommand();
            archiveCount.CommandText = $"SELECT COUNT(*) FROM archive.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(archiveCount.ExecuteScalar()));

            using var mainCount = connection.CreateCommand();
            mainCount.CommandText = $"SELECT COUNT(*) FROM main.{TableName}";
            Assert.Equal(0L, Convert.ToInt64(mainCount.ExecuteScalar()));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_SecondAliasForTheSameFile_ImportsIntoThatFile()
    {
        // The same file attached under a second alias is reachable by the CLI, which holds that
        // file open as its own main - so the schema check compares files, not the name "main".
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_alias_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();
            CreateTable(connection, DialectProvider.SystemSqlite);

            using (var attach = connection.CreateCommand())
            {
                attach.CommandText = $"ATTACH DATABASE '{tempDb.Replace("'", "''")}' AS alias2";
                attach.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv("alias2." + TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);
            Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SystemSqlite));

            // Both paths write to this one file, so the row counts above hold either way. Only the
            // CLI path rejects a non-default quote character, so this is what proves the alias was
            // resolved to the CLI's own file rather than falling through to prepared statements.
            Assert.Throws<NotSupportedException>(() =>
                connection.ImportCsv("alias2." + TableName, csvPath, new CsvImportOptions { Quote = '\'' }));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameShadowedByTempTable_ImportsIntoTheTempTable()
    {
        // No dot is needed to hit the wrong database: SQLite resolves a bare name against temp
        // first, while the CLI resolves it against its own main and creates the table there.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_temp_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var tempCount = connection.CreateCommand();
            tempCount.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(tempCount.ExecuteScalar()));

            Assert.False(SchemaHasObjectNamed(connection, "main", TableName));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_PoolHoldingTwoHandles_ProbesAndImportsOnTheSameOne()
    {
        // The pool is FIFO. A check that opens and closes hands its handle to the back of the
        // queue, so the import that follows takes the next one - which has no temp table, and
        // whose main does hold a table of that name. The rows would land in main.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_two_handles_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={tempDb};Pooling=True";

        try
        {
            var withTemp = new SQLiteConnection(connectionString);
            var withoutTemp = new SQLiteConnection(connectionString);
            withTemp.Open();
            withoutTemp.Open();

            CreateTable(withTemp, DialectProvider.SystemSqlite);

            using (var create = withTemp.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            using var connection = new SQLiteConnection(connectionString);
            long rows;

            using (PinPooledHandles())
            {
                withTemp.Close();
                withoutTemp.Close();
                rows = connection.ImportCsv(TableName, csvPath);
                connection.Open();
            }

            Assert.Equal(ExpectedRowCount, rows);

            using var mainCount = connection.CreateCommand();
            mainCount.CommandText = $"SELECT COUNT(*) FROM main.{TableName}";
            Assert.Equal(0L, Convert.ToInt64(mainCount.ExecuteScalar()));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_PooledConnectionClosedWithASecondAlias_StaysOnTheCliPath()
    {
        // The alias survives the Close on a pooled connection, so the schema check has to open the
        // connection and read it rather than treat "main" as the only name for the CLI's own file.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_alias_pooled_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={tempDb};Pooling=True";

        try
        {
            var setup = new SQLiteConnection(connectionString);
            setup.Open();
            CreateTable(setup, DialectProvider.SystemSqlite);

            using (var attach = setup.CreateCommand())
            {
                attach.CommandText = $"ATTACH DATABASE '{tempDb.Replace("'", "''")}' AS alias2";
                attach.ExecuteNonQuery();
            }

            using var connection = new SQLiteConnection(connectionString);

            using (PinPooledHandles())
            {
                setup.Dispose();

                Assert.Throws<NotSupportedException>(() =>
                    connection.ImportCsv("alias2." + TableName, csvPath, new CsvImportOptions { Quote = '\'' }));
            }
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameInDifferentCaseFromTheTempTable_ImportsIntoTheTempTable()
    {
        // SQLite resolves identifiers case-insensitively but stores the name as written, and
        // sqlite_master.name compares as BINARY, so the shadow check has to fold case itself.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_case_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv(TableName.ToUpperInvariant(), csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var tempCount = connection.CreateCommand();
            tempCount.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(tempCount.ExecuteScalar()));

            Assert.False(SchemaHasObjectNamed(connection, "main", TableName));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_PooledConnectionClosedWithATempTable_ImportsIntoTheTempTable()
    {
        // A pooled connection hands the same native handle back on the next Open, so the temp
        // table built before the Close is still there and still shadows the name. Treating a
        // closed connection as having nothing attached puts the rows in main instead.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_pooled_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={tempDb};Pooling=True";

        try
        {
            var setup = new SQLiteConnection(connectionString);
            setup.Open();

            using (var create = setup.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            using var connection = new SQLiteConnection(connectionString);
            long rows;

            using (PinPooledHandles())
            {
                setup.Dispose();
                rows = connection.ImportCsv(TableName, csvPath);
                connection.Open();
            }

            Assert.Equal(ExpectedRowCount, rows);

            using var tempCount = connection.CreateCommand();
            tempCount.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(tempCount.ExecuteScalar()));

            Assert.False(SchemaHasObjectNamed(connection, "main", TableName));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameInBothTempAndMain_ImportsIntoTemp()
    {
        // The one case the search order decides: both schemas hold the name, and SQLite gives it
        // to temp while the CLI can only give it to main.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_shadow_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();
            CreateTable(connection, DialectProvider.SystemSqlite);

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var tempCount = connection.CreateCommand();
            tempCount.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(tempCount.ExecuteScalar()));

            using var mainCount = connection.CreateCommand();
            mainCount.CommandText = $"SELECT COUNT(*) FROM main.{TableName}";
            Assert.Equal(0L, Convert.ToInt64(mainCount.ExecuteScalar()));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameShadowedByTempView_FailsInsteadOfImportingElsewhere()
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_view_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP VIEW {TableName} AS SELECT 'a' AS Name, 1 AS Age, 'b' AS City, 'c' AS Email";
                create.ExecuteNonQuery();
            }

            // SQLiteException, not any exception: a missing sqlite3 CLI would also throw, and
            // would leave main empty too, so a looser assertion passes with the routing wrong.
            Assert.Throws<SQLiteException>(() => connection.ImportCsv(TableName, csvPath));

            Assert.False(SchemaHasObjectNamed(connection, "main", TableName));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameOnlyInAttachedFile_ImportsIntoTheAttachedFile()
    {
        var csvPath = ResolveCsvPath();
        var dir = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_attach_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var mainDb = Path.Combine(dir, "main.db");
        var archiveDb = Path.Combine(dir, "archive.db");

        try
        {
            using (var seed = new SQLiteConnection($"Data Source={archiveDb}"))
            {
                seed.Open();
                CreateTable(seed, DialectProvider.SystemSqlite);
            }

            using var connection = new SQLiteConnection($"Data Source={mainDb}");
            connection.Open();

            using (var attach = connection.CreateCommand())
            {
                attach.CommandText = $"ATTACH DATABASE '{archiveDb.Replace("'", "''")}' AS archive";
                attach.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var archiveCount = connection.CreateCommand();
            archiveCount.CommandText = $"SELECT COUNT(*) FROM archive.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(archiveCount.ExecuteScalar()));

            Assert.False(SchemaHasObjectNamed(connection, "main", TableName));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameInBothMainAndAttached_ImportsIntoMain()
    {
        var csvPath = ResolveCsvPath();
        var dir = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_both_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var mainDb = Path.Combine(dir, "main.db");
        var archiveDb = Path.Combine(dir, "archive.db");

        try
        {
            using (var seed = new SQLiteConnection($"Data Source={archiveDb}"))
            {
                seed.Open();
                CreateTable(seed, DialectProvider.SystemSqlite);
            }

            using var connection = new SQLiteConnection($"Data Source={mainDb}");
            connection.Open();
            CreateTable(connection, DialectProvider.SystemSqlite);

            using (var attach = connection.CreateCommand())
            {
                attach.CommandText = $"ATTACH DATABASE '{archiveDb.Replace("'", "''")}' AS archive";
                attach.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);
            Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SystemSqlite));

            using var archiveCount = connection.CreateCommand();
            archiveCount.CommandText = $"SELECT COUNT(*) FROM archive.{TableName}";
            Assert.Equal(0L, Convert.ToInt64(archiveCount.ExecuteScalar()));

            // Both paths write to main here, so the counts above hold either way. Only the CLI
            // path rejects a non-default quote character.
            Assert.Throws<NotSupportedException>(() =>
                connection.ImportCsv(TableName, csvPath, new CsvImportOptions { Quote = '\'' }));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImportCsv_Sqlite_UnqualifiedNameInNoSchema_StaysOnTheCliPath()
    {
        // Nothing resolves the name, so there is no other table to confuse it with and the CLI's
        // create-from-header behaviour is kept. The rejected quote character is what shows which
        // path was taken without leaving a table behind.
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_bare_none_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            Assert.Throws<NotSupportedException>(() =>
                connection.ImportCsv(TableName, csvPath, new CsvImportOptions { Quote = '\'' }));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    private static long CountSqliteRows(SQLiteConnection connection, string table)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void ImportCsv_SqliteCli_MissingTableWithHeader_CreatesItFromTheHeaderAndImportsEveryRow()
    {
        var csvPath = WriteTempCsv("h1,h2\n1,2\n3,4\n");
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_missing_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            long rows = connection.ImportCsv("people", csvPath);

            Assert.Equal(2, rows);
            Assert.Equal(2, CountSqliteRows(connection, "people"));
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT h1 FROM people ORDER BY h1 LIMIT 1";
            Assert.Equal("1", Convert.ToString(cmd.ExecuteScalar()));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
            File.Delete(csvPath);
        }
    }

    [Fact]
    public void ImportCsv_SqliteCli_MissingTableWithoutHeader_ThrowsAndCreatesNothing()
    {
        var csvPath = WriteTempCsv("1,2\n3,4\n");
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_missing_nohdr_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();

            Assert.Throws<InvalidOperationException>(() =>
                connection.ImportCsv("people", csvPath, new CsvImportOptions { HasHeader = false }));
            Assert.False(SchemaHasObjectNamed(connection, "main", "people"));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
            File.Delete(csvPath);
        }
    }

    [Fact]
    public void ImportCsv_SqliteCli_RecordWithSurplusFields_ThrowsInvalidDataExceptionAndImportsNothing()
    {
        var csvPath = WriteTempCsv("a,b\n1,2\n1,2,3\n");
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_surplus_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE pairs (a TEXT, b TEXT)";
                cmd.ExecuteNonQuery();
            }

            Assert.Throws<InvalidDataException>(() => connection.ImportCsv("pairs", csvPath));
            Assert.Equal(0, CountSqliteRows(connection, "pairs"));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
            File.Delete(csvPath);
        }
    }

    [Fact]
    public async Task ImportCsvAsync_SqliteCli_CancelledWhileTheCliRuns_KillsItAndThrows()
    {
        var csv = new StringBuilder("a\n");
        for (int i = 0; i < 200; i++)
            csv.Append(i).Append('\n');
        var csvPath = WriteTempCsv(csv.ToString());
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_cancel_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    "CREATE TABLE slow (a TEXT);" +
                    "CREATE TRIGGER slow_insert AFTER INSERT ON slow BEGIN " +
                    "SELECT count(*) FROM (WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 3000000) SELECT x FROM c); " +
                    "END;";
                cmd.ExecuteNonQuery();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await connection.ImportCsvAsync("slow", csvPath, cancellationToken: cts.Token));

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Import ran for {stopwatch.Elapsed} after cancellation.");
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
            File.Delete(csvPath);
        }
    }

    [Fact]
    public async Task ImportCsvAsync_SqliteCli_CliThatFillsStdout_StillCompletes()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            return;

        string originalPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string? realSqlite = originalPath.Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, "sqlite3"))
            .FirstOrDefault(File.Exists);
        Assert.NotNull(realSqlite);

        var shimDir = Path.Combine(Path.GetTempPath(), $"jaunty_sqlite3_shim_{Guid.NewGuid():N}");
        Directory.CreateDirectory(shimDir);
        var shim = Path.Combine(shimDir, "sqlite3");
        var marker = Path.Combine(shimDir, "ran");
        File.WriteAllText(shim,
            "#!/bin/sh\n" +
            $"touch '{marker}'\n" +
            "line=xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\n" +
            "i=0\n" +
            "while [ $i -lt 16384 ]; do echo $line; i=$((i+1)); done\n" +
            $"exec '{realSqlite}' \"$@\"\n");
        using (var chmod = System.Diagnostics.Process.Start("chmod", $"+x \"{shim}\""))
            chmod!.WaitForExit();

        var csvPath = WriteTempCsv("a\n1\n2\n");
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_stdout_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            connection.Open();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE drained (a TEXT)";
                cmd.ExecuteNonQuery();
            }

            Environment.SetEnvironmentVariable("PATH", shimDir + Path.PathSeparator + originalPath);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            long rows = await connection.ImportCsvAsync("drained", csvPath, cancellationToken: cts.Token);

            Assert.True(File.Exists(marker));
            Assert.Equal(2, rows);
            Assert.Equal(2, CountSqliteRows(connection, "drained"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            SQLiteConnection.ClearAllPools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
            File.Delete(csvPath);
            File.Delete(shim);
            if (File.Exists(marker))
                File.Delete(marker);
            Directory.Delete(shimDir);
        }
    }

    // =============================================
    // SQLite file-based, both providers
    // =============================================
    //
    // Every file-backed SQLite test above opens System.Data.SQLite. Microsoft.Data.Sqlite parses
    // the same "Data Source=" key, pools by default since 6.0 and keeps temp tables across
    // Close() the same way, so the routing has to be proven on it too, not assumed from the
    // other provider. These theories run each case on both.

    public static TheoryData<DialectProvider> SqliteProviders =>
        new() { DialectProvider.SystemSqlite, DialectProvider.MicrosoftSqlite };

    private static DbConnection OpenSqliteFile(DialectProvider provider, string path, string settings = "")
    {
        string connectionString = $"Data Source={path};{settings}";
        DbConnection connection = provider == DialectProvider.MicrosoftSqlite
            ? new SqliteConnection(connectionString)
            : new SQLiteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static void ClearSqlitePools()
    {
        SQLiteConnection.ClearAllPools();
        SqliteConnection.ClearAllPools();
    }

    [Theory]
    [MemberData(nameof(SqliteProviders))]
    public void ImportCsv_SqliteFile_EitherProvider_ImportsAllRowsThroughTheCli(DialectProvider provider)
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_{provider}_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = OpenSqliteFile(provider, tempDb);
            CreateTable(connection, provider);

            // Quote is rejected by the CLI path alone, so this proves which path was taken.
            Assert.Throws<NotSupportedException>(() =>
                connection.ImportCsv(TableName, csvPath, new CsvImportOptions { Quote = '\'' }));

            long rows = connection.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);
            Assert.Equal(ExpectedRowCount, GetRowCount(connection, provider));
            Assert.Equal("Alice Brown", GetFirstName(connection, provider));
        }
        finally
        {
            ClearSqlitePools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Theory]
    [MemberData(nameof(SqliteProviders))]
    public void ImportCsv_SqliteFile_EitherProvider_TempTableShadow_ImportsIntoTheTempTable(DialectProvider provider)
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_{provider}_temp_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = OpenSqliteFile(provider, tempDb);

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            long rows = connection.ImportCsv(TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            using var tempCount = connection.CreateCommand();
            tempCount.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(tempCount.ExecuteScalar()));

            Assert.False(SchemaHasObjectNamed(connection, "main", TableName));
        }
        finally
        {
            ClearSqlitePools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Theory]
    [MemberData(nameof(SqliteProviders))]
    public void ImportCsv_SqliteFile_EitherProvider_ClosedPooledConnectionWithATempTable_ImportsIntoTheTempTable(DialectProvider provider)
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_{provider}_pool_{Guid.NewGuid():N}.db");

        try
        {
            // Microsoft.Data.Sqlite pools by default and System.Data.SQLite does not; the case
            // under test is a pooled handle coming back with its temp table, so both are told.
            using var connection = OpenSqliteFile(provider, tempDb, "Pooling=True");
            CreateTable(connection, provider);

            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    $"CREATE TEMP TABLE {TableName} (Name TEXT, Age INTEGER, City TEXT, Email TEXT)";
                create.ExecuteNonQuery();
            }

            long rows;

            using (PinPooledHandles())
            {
                connection.Close();
                rows = connection.ImportCsv(TableName, csvPath);
                connection.Open();
            }

            Assert.Equal(ExpectedRowCount, rows);

            using var tempCount = connection.CreateCommand();
            tempCount.CommandText = $"SELECT COUNT(*) FROM temp.{TableName}";
            Assert.Equal((long)ExpectedRowCount, Convert.ToInt64(tempCount.ExecuteScalar()));

            using var mainCount = connection.CreateCommand();
            mainCount.CommandText = $"SELECT COUNT(*) FROM main.{TableName}";
            Assert.Equal(0L, Convert.ToInt64(mainCount.ExecuteScalar()));
        }
        finally
        {
            ClearSqlitePools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Theory]
    [MemberData(nameof(SqliteProviders))]
    public void ImportCsv_SqliteFile_EitherProvider_MainQualifiedName_ImportsThroughTheCli(DialectProvider provider)
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_{provider}_main_{Guid.NewGuid():N}.db");

        try
        {
            using var connection = OpenSqliteFile(provider, tempDb);
            CreateTable(connection, provider);

            Assert.Throws<NotSupportedException>(() =>
                connection.ImportCsv("main." + TableName, csvPath, new CsvImportOptions { Quote = '\'' }));

            long rows = connection.ImportCsv("main." + TableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);
            Assert.Equal(ExpectedRowCount, GetRowCount(connection, provider));
        }
        finally
        {
            ClearSqlitePools();
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    private static bool SchemaHasObjectNamed(DbConnection connection, string schema, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT 1 FROM \"{schema}\".sqlite_master WHERE type IN ('table', 'view') AND name = @name COLLATE NOCASE LIMIT 1";

        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "@name";
        parameter.Value = name;
        command.Parameters.Add(parameter);

        return command.ExecuteScalar() is not null;
    }

    [Fact]
    public void ImportCsv_SqliteCli_DotQualifiedTableName_ImportsSuccessfully()
    {
        // Regression test: the top-level ImportCsv/ImportCsvAsync entry point's own
        // ValidateIdentifier regex explicitly accepts a dot-qualified name (e.g. "main.MyTable",
        // for importing into an ATTACHed database), and every other import path
        // (ImportViaPreparedStatements, Postgres, MySQL, SQL Server) correctly splits it via
        // EscapeQualifiedTableName before escaping. ImportViaSqliteCli used to pass the whole
        // dot-qualified name unsplit to EscapeTableName, which rejects dots and throws
        // ArgumentException - the only import path where this same, explicitly-accepted input
        // shape failed. "main" is SQLite's always-present schema name for the primary database
        // file, so no ATTACH is needed to exercise the dot-qualified path.
        const string dotQualifiedTableName = "main." + TableName;
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_dotqualified_{Guid.NewGuid():N}.db");

        try
        {
            using (var setup = new SQLiteConnection($"Data Source={tempDb}"))
            {
                setup.Open();
                CreateTable(setup, DialectProvider.SystemSqlite);
            }

            using var importConn = new SQLiteConnection($"Data Source={tempDb}");
            long rows = importConn.ImportCsv(dotQualifiedTableName, csvPath);

            Assert.Equal(ExpectedRowCount, rows);

            importConn.Open();
            Assert.Equal(ExpectedRowCount, GetRowCount(importConn, DialectProvider.SystemSqlite));

            // The sqlite3 CLI's ".import" takes a bare table name. Handed "main.csv_import_test" as
            // one argument it creates a table with that literal dotted name, fills it, and exits 0 -
            // so the row count above is the only thing between this path and a silent wrong target,
            // and this asserts the wrong target was not created either.
            using var cmd = importConn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE '%.%'";
            Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
        finally
        {
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    // =============================================
    // Async (SQLite in-memory)
    // =============================================

    [Fact]
    public async Task ImportCsvAsync_SqliteInMemory_ImportsAllRows()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        long rows = await connection.ImportCsvAsync(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SystemSqlite));
    }

    // =============================================
    // PostgreSQL (COPY FROM STDIN)
    // =============================================

    [Theory]
    [Postgres]
    public void ImportCsv_Postgres_ImportsAllRows(DialectInfo dialect)
    {
        var csvPath = ResolveCsvPath();
        using var connection = new NpgsqlConnection(TestConfiguration.PostgreSqlConnectionString);
        connection.Open();
        CreateTable(connection, DialectProvider.Postgres);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.Postgres));
        Assert.Equal("Alice Brown", GetFirstName(connection, DialectProvider.Postgres));
    }

    [Theory]
    [Postgres]
    public async Task ImportCsvAsync_Postgres_ImportsAllRows(DialectInfo dialect)
    {
        var csvPath = ResolveCsvPath();
        using var connection = new NpgsqlConnection(TestConfiguration.PostgreSqlConnectionString);
        await connection.OpenAsync();
        CreateTable(connection, DialectProvider.Postgres);

        long rows = await connection.ImportCsvAsync(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.Postgres));
    }

    // =============================================
    // SQL Server (BULK INSERT)
    // =============================================
    //
    // These four cases require the SQL Server instance to be able to read the path the test hands
    // it. BULK INSERT resolves the path on the *server* host, under the account SQL Server runs as,
    // so a containerised or remote instance without a bind mount covering the repository will fail
    // no matter what the test does - the file exists here and not there.
    //
    // AUD-R26 (batch 4). That requirement was never stated, here or in the API, and this suite is
    // itself an instance of the finding: it hands a developer-machine path to a container and the
    // client-side File.Exists check passed it straight through. The check has since been moved to
    // the paths that actually read the file here, and a server-side failure now says which machine
    // resolved the path - so when these fail on a machine without the mount, the error says so
    // rather than reporting a file that plainly exists.

    [Theory]
    [SqlServer]
    public void ImportCsv_SqlServer_ImportsAllRows(DialectInfo dialect)
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SqlConnection(TestConfiguration.SqlServerConnectionString);
        connection.Open();
        CreateTable(connection, DialectProvider.SqlServer);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SqlServer));
        Assert.Equal("Alice Brown", GetFirstName(connection, DialectProvider.SqlServer));
    }

    [Theory]
    [SqlServer]
    public async Task ImportCsvAsync_SqlServer_ImportsAllRows(DialectInfo dialect)
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SqlConnection(TestConfiguration.SqlServerConnectionString);
        await connection.OpenAsync();
        CreateTable(connection, DialectProvider.SqlServer);

        long rows = await connection.ImportCsvAsync(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SqlServer));
    }

    // =============================================
    // MariaDB/MySQL (LOAD DATA LOCAL INFILE)
    // =============================================

    [Theory]
    [MariaDB]
    public void ImportCsv_MariaDb_ImportsAllRows(DialectInfo dialect)
    {
        var csvPath = ResolveCsvPath();
        var connString = TestConfiguration.MariaDbConnectionString;
        // LOAD DATA LOCAL INFILE requires AllowLoadLocalInfile=true
        if (connString.IndexOf("AllowLoadLocalInfile", StringComparison.OrdinalIgnoreCase) < 0)
            connString += ";AllowLoadLocalInfile=true";

        using var connection = new MySqlConnection(connString);
        connection.Open();
        CreateTable(connection, DialectProvider.MariaDb);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.MariaDb));
        Assert.Equal("Alice Brown", GetFirstName(connection, DialectProvider.MariaDb));
    }

    [Theory]
    [MariaDB]
    public async Task ImportCsvAsync_MariaDb_ImportsAllRows(DialectInfo dialect)
    {
        var csvPath = ResolveCsvPath();
        var connString = TestConfiguration.MariaDbConnectionString;
        if (connString.IndexOf("AllowLoadLocalInfile", StringComparison.OrdinalIgnoreCase) < 0)
            connString += ";AllowLoadLocalInfile=true";

        using var connection = new MySqlConnection(connString);
        await connection.OpenAsync();
        CreateTable(connection, DialectProvider.MariaDb);

        long rows = await connection.ImportCsvAsync(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.MariaDb));
    }

    // =============================================
    // Validation tests
    // =============================================

    [Fact]
    public void ImportCsv_NullConnection_ThrowsArgumentNullException()
    {
        IDbConnection connection = null!;
        Assert.Throws<ArgumentNullException>(() => connection.ImportCsv("table", "file.csv"));
    }

    [Fact]
    public void ImportCsv_EmptyTableName_ThrowsArgumentException()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        Assert.Throws<ArgumentException>(() => connection.ImportCsv("", ResolveCsvPath()));
    }

    [Fact]
    public void ImportCsv_EmptyFilePath_ThrowsArgumentException()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        Assert.Throws<ArgumentException>(() => connection.ImportCsv("table", ""));
    }

    // AUD-R35-100 (round-35 batch 03a). CsvImportOptions.Encoding is non-nullable with an unguarded
    // public setter, so null is reachable; unvalidated it surfaced from deep inside the reader as an
    // ArgumentNullException naming "encoding", with nothing tying it to CsvImportOptions.

    [Fact]
    public void ImportCsv_NullEncoding_ThrowsArgumentNullExceptionNamingTheOption()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        var options = new CsvImportOptions { Encoding = null! };

        var ex = Assert.Throws<ArgumentNullException>(() => connection.ImportCsv(TableName, ResolveCsvPath(), options));

        Assert.Contains("CsvImportOptions.Encoding", ex.Message);
    }

    [Fact]
    public async Task ImportCsvAsync_NullEncoding_ThrowsArgumentNullExceptionNamingTheOption()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        var options = new CsvImportOptions { Encoding = null! };

        var ex = await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await connection.ImportCsvAsync(TableName, ResolveCsvPath(), options));

        Assert.Contains("CsvImportOptions.Encoding", ex.Message);
    }

    [Fact]
    public void ImportCsv_NonExistentFile_ThrowsFileNotFoundException()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        Assert.Throws<FileNotFoundException>(() => connection.ImportCsv("table", "/nonexistent/file.csv"));
    }

    [Fact]
    public void ImportCsv_ClosedConnection_OpensAndImports()
    {
        // A private ":memory:" connection destroys its database on Close(), so reopening the
        // same connection object would hit an empty database. A shared-cache in-memory database
        // ("file::memory:?cache=shared") survives as long as at least one connection to it stays
        // open - keepAlive holds that open connection for the test's duration while `connection`
        // itself is closed and reopened, genuinely exercising ImportViaPreparedStatements' closed-
        // connection auto-open path. Uses "FullUri=" rather than "Data Source=" because
        // System.Data.SQLite path-validates a "Data Source" value (rejecting the colons in this
        // URI on Windows); "FullUri" bypasses that and is parsed as a raw SQLite URI. ExtractSqliteDbPath
        // (CsvImport.cs) only recognizes "Data Source=", so "FullUri=" also still correctly falls
        // through to the prepared-statement path rather than the sqlite3 CLI path.
        const string sharedCacheDataSource = "FullUri=file::memory:?cache=shared";
        var csvPath = ResolveCsvPath();
        using var keepAlive = new SQLiteConnection(sharedCacheDataSource);
        keepAlive.Open();
        using var connection = new SQLiteConnection(sharedCacheDataSource);
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);
        connection.Close();
        Assert.Equal(ConnectionState.Closed, connection.State);

        long rows = connection.ImportCsv(TableName, csvPath);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    // =============================================
    // CsvImportOptions tests
    // =============================================

    [Fact]
    public void ImportCsv_WithExplicitOptions_ImportsCorrectly()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var options = new CsvImportOptions
        {
            Delimiter = ',',
            HasHeader = true,
            Quote = '"'
        };

        long rows = connection.ImportCsv(TableName, csvPath, options);

        Assert.Equal(ExpectedRowCount, rows);
        Assert.Equal(ExpectedRowCount, GetRowCount(connection, DialectProvider.SystemSqlite));
    }

    // =============================================
    // ParseCsvLine unit tests (internal helper)
    // =============================================

    [Fact]
    public void ParseCsvLine_SimpleFields_ParsesCorrectly()
    {
        var fields = CsvImportExtensions.ParseCsvLine("John,32,New York", ',', '"');
        Assert.Equal(3, fields.Length);
        Assert.Equal("John", fields[0]);
        Assert.Equal("32", fields[1]);
        Assert.Equal("New York", fields[2]);
    }

    [Fact]
    public void ParseCsvLine_QuotedField_ParsesCorrectly()
    {
        var fields = CsvImportExtensions.ParseCsvLine("\"John Doe\",32,\"New York\"", ',', '"');
        Assert.Equal(3, fields.Length);
        Assert.Equal("John Doe", fields[0]);
        Assert.Equal("32", fields[1]);
        Assert.Equal("New York", fields[2]);
    }

    [Fact]
    public void ParseCsvLine_EscapedQuote_ParsesCorrectly()
    {
        var fields = CsvImportExtensions.ParseCsvLine("\"He said \"\"hello\"\"\",42", ',', '"');
        Assert.Equal(2, fields.Length);
        Assert.Equal("He said \"hello\"", fields[0]);
        Assert.Equal("42", fields[1]);
    }

    [Fact]
    public void ParseCsvLine_EmptyFields_ParsesCorrectly()
    {
        var fields = CsvImportExtensions.ParseCsvLine("a,,c", ',', '"');
        Assert.Equal(3, fields.Length);
        Assert.Equal("a", fields[0]);
        Assert.Equal("", fields[1]);
        Assert.Equal("c", fields[2]);
    }

    [Fact]
    public void ParseCsvLine_TabDelimited_ParsesCorrectly()
    {
        var fields = CsvImportExtensions.ParseCsvLine("John\t32\tNew York", '\t', '"');
        Assert.Equal(3, fields.Length);
        Assert.Equal("John", fields[0]);
        Assert.Equal("32", fields[1]);
        Assert.Equal("New York", fields[2]);
    }

    // =============================================
    // Security & correctness regression tests
    // =============================================

    private static string WriteTempCsv(string content)
    {
        // Written under the test output directory rather than the OS temp dir: SQL Server's
        // BULK INSERT reads the file server-side, and CI only bind-mounts the repo workspace
        // (which the output directory is under) into the mssql container - not /tmp.
        var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"jaunty_csv_reg_{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void ImportCsv_InjectionShapedTableName_IsRejectedNotExecuted()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        Assert.Throws<ArgumentException>(() =>
            connection.ImportCsv("csv_import_test\"); DROP TABLE csv_import_test;--", csvPath));

        // The table must still exist: the malicious name was rejected, not executed as SQL.
        Assert.Equal(0L, GetRowCount(connection, DialectProvider.SystemSqlite));
    }

    [Fact]
    public void ImportCsv_InjectionShapedColumnHeader_IsRejectedNotExecuted()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,x); DROP TABLE csv_import_test;--\n" +
            "Alice,30,NYC,alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            Assert.Throws<ArgumentException>(() => connection.ImportCsv(TableName, path));

            // Table untouched: the injection-shaped header never reached executable SQL.
            Assert.Equal(0L, GetRowCount(connection, DialectProvider.SystemSqlite));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportCsv_SqliteCli_TableNameWithShellInjection_IsRejected()
    {
        var csvPath = ResolveCsvPath();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_sec_{Guid.NewGuid():N}.db");
        try
        {
            using (var setup = new SQLiteConnection($"Data Source={tempDb}"))
            {
                setup.Open();
                CreateTable(setup, DialectProvider.SystemSqlite);
            }

            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            // A newline would turn the sqlite3 CLI .import token into extra dot-commands (e.g. .shell);
            // it must be rejected before any CLI process is started.
            var malicious = "csv_import_test\n.shell echo pwned";
            Assert.Throws<ArgumentException>(() => connection.ImportCsv(malicious, csvPath));
        }
        finally
        {
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportCsv_ShortRow_FillsNullInsteadOfReusingPreviousValue()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "Alice,30,NYC,alice@example.com\n" +
            "Bob,25\n";
        var path = WriteTempCsv(csv);
        try
        {
            long rows = connection.ImportCsv(TableName, path);
            Assert.Equal(2L, rows);

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT City FROM csv_import_test WHERE Name = 'Bob'";
            var city = cmd.ExecuteScalar();

            // Bob's row was short; City must be NULL, not a reuse of Alice's 'NYC'.
            Assert.True(city is null || city == DBNull.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // AUD-R24: the short-row case above is handled deliberately and safely, but the mirror-image
    // case had no handling at all - the binding loop only ran parameters.Length times, so a row
    // with *more* fields than the header imported as a truncated row with the surplus dropped
    // and no error, warning or log. An unescaped delimiter inside an unquoted value is the
    // everyday way to produce one.
    [Fact]
    public void ImportCsv_LongRow_ThrowsInsteadOfSilentlyDiscardingExtraFields()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "Alice,30,NYC,alice@example.com\n" +
            "Bob,25,LA,bob@example.com,extra\n";
        var path = WriteTempCsv(csv);
        try
        {
            var ex = Assert.Throws<InvalidDataException>(() => connection.ImportCsv(TableName, path));

            // The message has to identify which record and by how much, or a large file is
            // undiagnosable. Record 3 == header + Alice + Bob.
            Assert.Contains("record 3", ex.Message);
            Assert.Contains("5 fields", ex.Message);
            Assert.Contains("defines 4", ex.Message);

            // The whole import is rolled back - Alice's good row must not survive a failed batch.
            Assert.Equal(0L, GetRowCount(connection, DialectProvider.SystemSqlite));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Same guard via Microsoft.Data.Sqlite, mirroring
    // ImportCsv_MicrosoftSqliteInMemory_ImportsAllRows: the check lives in the shared
    // prepared-statement path, so it must not depend on which SQLite provider got there.
    [Fact]
    public void ImportCsv_MicrosoftSqliteInMemory_LongRow_Throws()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.MicrosoftSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "Bob,25,LA,bob@example.com,extra\n";
        var path = WriteTempCsv(csv);
        try
        {
            Assert.Throws<InvalidDataException>(() => connection.ImportCsv(TableName, path));
            Assert.Equal(0L, GetRowCount(connection, DialectProvider.MicrosoftSqlite));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportCsv_NoHeader_LongRow_ThrowsAgainstFirstRecordWidth()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        // Without a header the first data row defines the layout, so the second row is the
        // ragged one.
        var csv =
            "Alice,30,NYC,alice@example.com\n" +
            "Bob,25,LA,bob@example.com,extra\n";
        var path = WriteTempCsv(csv);
        try
        {
            var ex = Assert.Throws<InvalidDataException>(
                () => connection.ImportCsv(TableName, path, new CsvImportOptions { HasHeader = false }));

            Assert.Contains("first record", ex.Message);
            Assert.Equal(0L, GetRowCount(connection, DialectProvider.SystemSqlite));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportCsv_QuotedValueContainingDelimiter_IsNotTreatedAsARaggedRow()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        // The remedy the error message points at must actually work: a properly quoted value
        // containing the delimiter parses as one field and imports normally.
        var csv =
            "Name,Age,City,Email\n" +
            "Alice,30,\"NYC, NY\",alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            long rows = connection.ImportCsv(TableName, path);
            Assert.Equal(1L, rows);

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT City FROM csv_import_test WHERE Name = 'Alice'";
            Assert.Equal("NYC, NY", cmd.ExecuteScalar() as string);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // AUD-R12: CsvImportOptions.Quote had no validation equivalent to ValidateDelimiter. A
    // caller-supplied Quote = '\\' reached ImportMySql/ImportSqlServer/BuildPostgresCopyExtraOptions
    // as an unescaped single-quoted SQL string literal char; under MySQL's default sql_mode, the
    // backslash escapes the literal's closing quote instead of terminating it, breaking the
    // generated statement. ValidateQuote runs before any dialect dispatch, so an unopened
    // connection is enough to reach it.
    [Fact]
    public void ImportCsv_BackslashQuote_ThrowsArgumentException()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        var options = new CsvImportOptions { Quote = '\\' };

        Assert.Throws<ArgumentException>(() => connection.ImportCsv(TableName, csvPath, options));
    }

    [Fact]
    public async Task ImportCsvAsync_BackslashQuote_ThrowsArgumentException()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        var options = new CsvImportOptions { Quote = '\\' };

        await Assert.ThrowsAsync<ArgumentException>(() => connection.ImportCsvAsync(TableName, csvPath, options).AsTask());
    }

    [Fact]
    public void ImportCsv_DelimiterEqualsQuote_ThrowsArgumentException()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        var options = new CsvImportOptions { Delimiter = ';', Quote = ';' };

        var ex = Assert.Throws<ArgumentException>(() => connection.ImportCsv(TableName, csvPath, options));
        Assert.Contains("must differ", ex.Message);
    }

    [Fact]
    public async Task ImportCsvAsync_DelimiterEqualsQuote_ThrowsArgumentException()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SQLiteConnection("Data Source=:memory:");
        var options = new CsvImportOptions { Delimiter = ';', Quote = ';' };

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => connection.ImportCsvAsync(TableName, csvPath, options).AsTask());
        Assert.Contains("must differ", ex.Message);
    }

    // AUD-R12: ImportViaPreparedStatements (the fallback path for in-memory SQLite connections)
    // read the CSV with StreamReader.ReadLine() and parsed each physical line independently, so a
    // quoted field containing an embedded newline was silently split across two "rows" instead of
    // being read as one field, corrupting the imported data without any error or warning.
    [Fact]
    public void ImportCsv_QuotedFieldWithEmbeddedNewline_ImportsAsSingleRow()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "\"Alice\nSmith\",30,NYC,alice@example.com\n" +
            "Bob,25,LA,bob@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            long rows = connection.ImportCsv(TableName, path);

            // Without the fix, the embedded newline splits Alice's row into two: 3 rows instead of 2.
            Assert.Equal(2L, rows);
            Assert.Equal(2L, GetRowCount(connection, DialectProvider.SystemSqlite));

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Name FROM csv_import_test WHERE City = 'NYC'";
            Assert.Equal("Alice\nSmith", cmd.ExecuteScalar());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportCsv_QuoteInsideAnUnquotedField_DoesNotMergeTheNextRow()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "5\" pipe,30,NYC,a@example.com\n" +
            "Bob,25,LA,bob@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            long rows = connection.ImportCsv(TableName, path);

            Assert.Equal(2L, rows);
            Assert.Equal(2L, GetRowCount(connection, DialectProvider.SystemSqlite));

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Name FROM csv_import_test WHERE City = 'NYC'";
            Assert.Equal("5\" pipe", cmd.ExecuteScalar());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void ImportCsv_QuotedFieldWithEmbeddedCarriageReturn_IsStoredVerbatim(string lineBreak)
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "\"Alice" + lineBreak + "Smith\",30,NYC,alice@example.com\n" +
            "Bob,25,LA,bob@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            long rows = connection.ImportCsv(TableName, path);

            Assert.Equal(2L, rows);

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Name FROM csv_import_test WHERE City = 'NYC'";
            Assert.Equal("Alice" + lineBreak + "Smith", cmd.ExecuteScalar());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportCsv_NoHeader_TreatsFirstRowAsDataNotHeaders()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Alice,30,NYC,alice@example.com\n" +
            "Bob,25,LA,bob@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            var options = new CsvImportOptions { HasHeader = false };
            long rows = connection.ImportCsv(TableName, path, options);

            // Both lines are data; the first must not be swallowed as a header row.
            Assert.Equal(2L, rows);
            Assert.Equal(2L, GetRowCount(connection, DialectProvider.SystemSqlite));

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM csv_import_test WHERE Name = 'Alice'";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // =============================================
    // CsvImportOptions.NullValue / Quote coverage
    // AUD-R11 batch-04: NullValue was silently ignored by every native import path except
    // ImportViaPreparedStatements, and had zero test coverage anywhere. Native paths that can't
    // honor it now throw NotSupportedException instead of silently importing the sentinel as
    // literal text; paths that can honor it (sqlite3 CLI .nullvalue, Postgres COPY NULL/QUOTE,
    // MySQL OPTIONALLY ENCLOSED BY, SQL Server FIELDQUOTE) now do.
    // =============================================

    [Fact]
    public void ImportCsv_SqliteInMemory_NullValue_MapsToNull()
    {
        using var connection = new SQLiteConnection("Data Source=:memory:");
        connection.Open();
        CreateTable(connection, DialectProvider.SystemSqlite);

        var csv =
            "Name,Age,City,Email\n" +
            "Alice,30,N/A,alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            var options = new CsvImportOptions { NullValue = "N/A" };
            long rows = connection.ImportCsv(TableName, path, options);
            Assert.Equal(1L, rows);

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT City FROM csv_import_test WHERE Name = 'Alice'";
            var city = cmd.ExecuteScalar();

            Assert.True(city is null || city == DBNull.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportCsv_SqliteFileBased_NullValueSet_ThrowsNotSupportedException()
    {
        // A file-based (non-":memory:") data source routes through ImportViaSqliteCli rather than
        // ImportViaPreparedStatements. The sqlite3 CLI's ".nullvalue" dot-command only affects
        // output formatting, not ".import" (verified directly against the sqlite3 CLI), so there is
        // no way to honor NullValue on this path - it must fail loudly instead of silently importing
        // the sentinel as literal text.
        var tempDb = Path.Combine(Path.GetTempPath(), $"jaunty_csv_nullval_{Guid.NewGuid():N}.db");
        var csv =
            "Name,Age,City,Email\n" +
            "Alice,30,N/A,alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            using (var setup = new SQLiteConnection($"Data Source={tempDb}"))
            {
                setup.Open();
                CreateTable(setup, DialectProvider.SystemSqlite);
            }

            using var connection = new SQLiteConnection($"Data Source={tempDb}");
            var options = new CsvImportOptions { NullValue = "N/A" };

            Assert.Throws<NotSupportedException>(() => connection.ImportCsv(TableName, path, options));
        }
        finally
        {
            File.Delete(path);
            if (File.Exists(tempDb))
                File.Delete(tempDb);
        }
    }

    [Fact]
    public void ImportViaSqliteCli_QuoteNotDoubleQuote_ThrowsNotSupportedException()
    {
        // sqlite3's CSV mode has no dot-command to override its quote character, unlike the other
        // providers' native import commands. Invoked directly via reflection (same pattern as
        // ImportViaSqliteCli_DbPathWithQuote_IsRejected) since the throw happens before any file
        // or process I/O, so a real dbPath/filePath/table setup isn't needed to reach it.
        var csvPath = ResolveCsvPath();
        MethodInfo method = typeof(CsvImportExtensions).GetMethod(
            "ImportViaSqliteCli", BindingFlags.NonPublic | BindingFlags.Static)!;

        var dbPath = Path.Combine(Path.GetTempPath(), $"jaunty_csv_quote_{Guid.NewGuid():N}.db");
        var options = new CsvImportOptions { Quote = '\'' };

        var ex = Assert.Throws<TargetInvocationException>(() =>
            method.Invoke(null, [dbPath, TableName, csvPath, options, true, CancellationToken.None]));
        Assert.IsType<NotSupportedException>(ex.InnerException);
    }

    [Fact]
    public void ImportCsv_SqlServer_NullValueSet_ThrowsNotSupportedException()
    {
        // SQL Server's BULK INSERT has no clause for substituting an arbitrary string as NULL.
        // ThrowIfNullValueUnsupported is the first statement in ImportSqlServer, before the
        // connection is ever opened, so an unopened connection is enough to reach it.
        var csvPath = ResolveCsvPath();
        using var connection = new SqlConnection(TestConfiguration.SqlServerConnectionString);
        var options = new CsvImportOptions { NullValue = "N/A" };

        Assert.Throws<NotSupportedException>(() => connection.ImportCsv(TableName, csvPath, options));
    }

    [Fact]
    public async Task ImportCsvAsync_SqlServer_NullValueSet_ThrowsNotSupportedException()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new SqlConnection(TestConfiguration.SqlServerConnectionString);
        var options = new CsvImportOptions { NullValue = "N/A" };

        await Assert.ThrowsAsync<NotSupportedException>(() => connection.ImportCsvAsync(TableName, csvPath, options).AsTask());
    }

    [Fact]
    public void ImportCsv_MySql_NullValueSet_ThrowsNotSupportedException()
    {
        // MySQL's LOAD DATA has no clause for substituting an arbitrary string as NULL.
        var csvPath = ResolveCsvPath();
        using var connection = new MySqlConnection(TestConfiguration.MariaDbConnectionString);
        var options = new CsvImportOptions { NullValue = "N/A" };

        Assert.Throws<NotSupportedException>(() => connection.ImportCsv(TableName, csvPath, options));
    }

    [Fact]
    public async Task ImportCsvAsync_MySql_NullValueSet_ThrowsNotSupportedException()
    {
        var csvPath = ResolveCsvPath();
        using var connection = new MySqlConnection(TestConfiguration.MariaDbConnectionString);
        var options = new CsvImportOptions { NullValue = "N/A" };

        await Assert.ThrowsAsync<NotSupportedException>(() => connection.ImportCsvAsync(TableName, csvPath, options).AsTask());
    }

    [Theory]
    [Postgres]
    public void ImportCsv_Postgres_NullValueAndQuote_AppliedNatively(DialectInfo dialect)
    {
        using var connection = new NpgsqlConnection(TestConfiguration.PostgreSqlConnectionString);
        connection.Open();
        CreateTable(connection, DialectProvider.Postgres);

        var csv =
            "Name,Age,City,Email\n" +
            "'Alice',30,N/A,alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            var options = new CsvImportOptions { NullValue = "N/A", Quote = '\'' };
            long rows = connection.ImportCsv(TableName, path, options);
            Assert.Equal(1L, rows);

            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"SELECT ""Name"", ""City"" FROM csv_import_test";
            using var reader = cmd.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("Alice", reader.GetString(0));
            Assert.True(reader.IsDBNull(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [MariaDB]
    public void ImportCsv_MariaDb_CustomQuote_AppliedNatively(DialectInfo dialect)
    {
        var connString = TestConfiguration.MariaDbConnectionString;
        if (connString.IndexOf("AllowLoadLocalInfile", StringComparison.OrdinalIgnoreCase) < 0)
            connString += ";AllowLoadLocalInfile=true";

        using var connection = new MySqlConnection(connString);
        connection.Open();
        CreateTable(connection, DialectProvider.MariaDb);

        var csv =
            "Name,Age,City,Email\n" +
            "'Alice',30,NYC,alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            var options = new CsvImportOptions { Quote = '\'' };
            long rows = connection.ImportCsv(TableName, path, options);
            Assert.Equal(1L, rows);
            Assert.Equal("Alice", GetFirstName(connection, DialectProvider.MariaDb));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // AUD-R38-053: LOAD DATA's default ESCAPED BY backslash read C:\temp as C:<TAB>emp and a bare \N as NULL.
    [Theory]
    [MariaDB]
    public async Task ImportCsv_MariaDb_BackslashesAreLiteral(DialectInfo dialect)
    {
        var connString = TestConfiguration.MariaDbConnectionString;
        if (connString.IndexOf("AllowLoadLocalInfile", StringComparison.OrdinalIgnoreCase) < 0)
            connString += ";AllowLoadLocalInfile=true";

        var path = WriteTempCsv(
            "Name,Age,City,Email\n" +
            "Alice,30,C:\\temp\\new,\\N\n" +
            "\"Bob \"\"B\"\"\",31,\"a\\\",\\\n");
        try
        {
            foreach (bool async in new[] { false, true })
            {
                using var connection = new MySqlConnection(connString);
                connection.Open();
                CreateTable(connection, DialectProvider.MariaDb);

                long rows = async ? await connection.ImportCsvAsync(TableName, path) : connection.ImportCsv(TableName, path);

                Assert.Equal(2L, rows);
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT Name, City, Email FROM csv_import_test ORDER BY Name";
                using var reader = cmd.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(("Alice", @"C:\temp\new", @"\N"), (reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? "<null>" : reader.GetString(2)));
                Assert.True(reader.Read());
                Assert.Equal(("Bob \"B\"", @"a\", @"\"),(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [SqlServer]
    public void ImportCsv_SqlServer_CustomQuote_AppliedNatively(DialectInfo dialect)
    {
        using var connection = new SqlConnection(TestConfiguration.SqlServerConnectionString);
        connection.Open();
        CreateTable(connection, DialectProvider.SqlServer);

        var csv =
            "Name,Age,City,Email\n" +
            "'Alice',30,NYC,alice@example.com\n";
        var path = WriteTempCsv(csv);
        try
        {
            var options = new CsvImportOptions { Quote = '\'' };
            long rows = connection.ImportCsv(TableName, path, options);
            Assert.Equal(1L, rows);
            Assert.Equal("Alice", GetFirstName(connection, DialectProvider.SqlServer));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [SqlServer]
    public void ImportCsv_SqlServer_CrlfLineEndings_TrailingCarriageReturnStripped(DialectInfo dialect)
    {
        using var connection = new SqlConnection(TestConfiguration.SqlServerConnectionString);
        connection.Open();
        CreateTable(connection, DialectProvider.SqlServer);

        var csv =
            "Name,Age,City,Email\r\n" +
            "Alice,30,NYC,alice@example.com\r\n";
        var path = WriteTempCsv(csv);
        try
        {
            long rows = connection.ImportCsv(TableName, path, new CsvImportOptions());
            Assert.Equal(1L, rows);
            Assert.Equal("Alice", GetFirstName(connection, DialectProvider.SqlServer));
            Assert.Equal("alice@example.com", GetFirstEmail(connection, DialectProvider.SqlServer));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParseCsvLine_CharactersAfterClosingQuote_ThrowsAsMalformed()
    {
        var ex = Assert.Throws<FormatException>(() => CsvImportExtensions.ParseCsvLine("\"abc\"def,x", ',', '"'));
        Assert.Contains("closing quote", ex.Message);
    }

    [Fact]
    public void ParseCsvLine_QuotedFieldFollowedByDelimiter_StillParses()
    {
        var fields = CsvImportExtensions.ParseCsvLine("\"abc\",x", ',', '"');
        Assert.Equal(new[] { "abc", "x" }, fields);
    }

    // AUD-R35-010: the other half of the same RFC 4180 violation. An unterminated quoted field
    // used to be accepted in silence, holding everything to the end of the record.
    [Theory]
    [InlineData("\"abc")]
    [InlineData("x,\"abc")]
    [InlineData("x,\"abc,def")]
    [InlineData("\"")]
    [InlineData("\"abc\"\"")]
    public void ParseCsvLine_UnterminatedQuotedField_ThrowsAsMalformed(string line)
    {
        var ex = Assert.Throws<FormatException>(() => CsvImportExtensions.ParseCsvLine(line, ',', '"'));
        Assert.Contains("never closed", ex.Message);
    }

    [Theory]
    [InlineData("\"abc\"", new[] { "abc" })]
    [InlineData("\"abc\"\"def\"", new[] { "abc\"def" })]
    [InlineData("\"\"", new[] { "" })]
    [InlineData("\"a\nb\"", new[] { "a\nb" })]
    [InlineData("\"abc\",", new[] { "abc", "" })]
    public void ParseCsvLine_ProperlyClosedQuotedField_StillParses(string line, string[] expected)
        => Assert.Equal(expected, CsvImportExtensions.ParseCsvLine(line, ',', '"'));
}
