using System.ComponentModel;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
#if NET5_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
#endif
using System.Text;
using System.Text.RegularExpressions;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Import;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty;

/// <summary>
/// Extension methods for importing CSV files using native database engine bulk import commands.
/// Each database uses its fastest native import mechanism:
/// - SQLite: sqlite3 CLI .import command
/// - PostgreSQL: COPY FROM STDIN
/// - MySQL/MariaDB: LOAD DATA LOCAL INFILE
/// - SQL Server: BULK INSERT
/// </summary>
public static class CsvImportExtensions
{
    /// <summary>
    /// Imports a CSV file into the specified table using the database engine's native bulk import.
    /// This is the fastest possible import method as it bypasses ORM overhead entirely.
    /// </summary>
    /// <param name="connection">The database connection.</param>
    /// <param name="tableName">The target table name.</param>
    /// <param name="filePath">The absolute path to the CSV file.</param>
    /// <param name="options">Optional import configuration.</param>
    /// <returns>The number of rows imported (approximate for some engines).</returns>
    /// <remarks>
    /// <para>
    /// <b>Which machine reads the file depends on the engine.</b> <paramref name="filePath"/> is
    /// not resolved in one place, and the difference decides whether a path on the calling machine
    /// is the right thing to pass:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <b>SQLite</b> - read <b>here</b>, by the sqlite3 CLI for a file-backed database or by
    /// Extrode.Jaunty's own prepared-statement fallback for an in-memory one.
    /// </description></item>
    /// <item><description>
    /// <b>MySQL/MariaDB</b> - read <b>here</b>. <c>LOAD DATA LOCAL INFILE</c> streams the file from
    /// the client driver, which requires the server to permit <c>local_infile</c>.
    /// </description></item>
    /// <item><description>
    /// <b>PostgreSQL</b> - read <b>here</b> when a client-side copy provider is registered, which
    /// streams <c>COPY ... FROM STDIN</c>. Install <c>Extrode.Jaunty.Extensions.Npgsql</c> and call
    /// <c>UseNpgsqlCopy()</c> inside <c>JauntyConfig.Configure</c> to register one. Without a provider the import does not quietly
    /// change machines: an Npgsql connection is rejected with an error naming the missing package,
    /// because the server-side <c>COPY ... FROM '&lt;path&gt;'</c> fallback resolves the path on the
    /// <b>server</b>, and silently switching which machine opens the file is a security and
    /// correctness difference, not an implementation detail.
    /// </description></item>
    /// <item><description>
    /// <b>SQL Server</b> - read <b>on the database server</b>, always. <c>BULK INSERT ... FROM</c>
    /// resolves the path on the server host, under the account SQL Server runs as, and the caller
    /// additionally needs <c>ADMINISTER BULK OPERATIONS</c> (or <c>bulkadmin</c>). A path from the
    /// calling machine is meaningful only when the two are the same host. To import a file that
    /// lives here, use <c>BulkInsert&lt;T&gt;</c> instead.
    /// </description></item>
    /// </list>
    /// <para>
    /// AUD-R26 (batch 4, medium/consistency). None of this was documented, and the file-existence
    /// precondition was applied to all four engines before dispatch - so against a remote server it
    /// passed and gave false assurance, while a file that existed <em>on the server</em> and not
    /// here was rejected outright, making the server-side capability unreachable. The check now runs
    /// only on the paths that read the file here, and a server-side failure reports which machine
    /// resolved the path.
    /// </para>
    /// </remarks>
    public static long ImportCsv(this IDbConnection connection, string tableName, string filePath, CsvImportOptions? options = null)
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (string.IsNullOrWhiteSpace(tableName)) throw new ArgumentException("Table name is required.", nameof(tableName));
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
#endif

        ValidateIdentifier(tableName, nameof(tableName));

        options ??= new CsvImportOptions();

        ValidateDelimiter(options.Delimiter);
        ValidateQuote(options.Quote);
        ValidateDelimiterQuoteDistinct(options.Delimiter, options.Quote);
        ValidateEncoding(options.Encoding);

        // Unwrap before the type test: SqlDialectFactory.GetDialect runs every dialect through the
        // bulk-copy enhancement step, which after UseNativeBulkCopy() substitutes a wrapper that
        // implements ISqlDialect rather than deriving from the engine dialect - so a direct type
        // test would fall through to the NotSupportedException arm for *every* supported engine.
        ISqlDialect dialect = SqlDialectFactory.Unwrap(SqlDialectFactory.GetDialect(connection));
        return dialect switch
        {
            SQLiteDialect => ImportSqlite(connection, tableName, filePath, options),
            PostgreSqlDialect => ImportPostgreSql(connection, tableName, filePath, options),
            MySqlDialect => ImportMySql(connection, tableName, filePath, options),
            SqlServerDialect => ImportSqlServer(connection, tableName, filePath, options),
            _ => throw new NotSupportedException($"CSV import is not supported for connection type: {connection.GetType().Name}")
        };
    }

    /// <summary>
    /// Imports a CSV file into the specified table using the database engine's native bulk import (async).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Which machine reads the file depends on the engine.</b> <paramref name="filePath"/> is
    /// not resolved in one place, and the difference decides whether a path on the calling machine
    /// is the right thing to pass:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <b>SQLite</b> - read <b>here</b>, by the sqlite3 CLI for a file-backed database or by
    /// Extrode.Jaunty's own prepared-statement fallback for an in-memory one.
    /// </description></item>
    /// <item><description>
    /// <b>MySQL/MariaDB</b> - read <b>here</b>. <c>LOAD DATA LOCAL INFILE</c> streams the file from
    /// the client driver, which requires the server to permit <c>local_infile</c>.
    /// </description></item>
    /// <item><description>
    /// <b>PostgreSQL</b> - read <b>here</b> when a client-side copy provider is registered, which
    /// streams <c>COPY ... FROM STDIN</c>. Install <c>Extrode.Jaunty.Extensions.Npgsql</c> and call
    /// <c>UseNpgsqlCopy()</c> inside <c>JauntyConfig.Configure</c> to register one. Without a provider the import does not quietly
    /// change machines: an Npgsql connection is rejected with an error naming the missing package,
    /// because the server-side <c>COPY ... FROM '&lt;path&gt;'</c> fallback resolves the path on the
    /// <b>server</b>, and silently switching which machine opens the file is a security and
    /// correctness difference, not an implementation detail.
    /// </description></item>
    /// <item><description>
    /// <b>SQL Server</b> - read <b>on the database server</b>, always. <c>BULK INSERT ... FROM</c>
    /// resolves the path on the server host, under the account SQL Server runs as, and the caller
    /// additionally needs <c>ADMINISTER BULK OPERATIONS</c> (or <c>bulkadmin</c>). A path from the
    /// calling machine is meaningful only when the two are the same host. To import a file that
    /// lives here, use <c>BulkInsert&lt;T&gt;</c> instead.
    /// </description></item>
    /// </list>
    /// <para>
    /// AUD-R26 (batch 4, medium/consistency). None of this was documented, and the file-existence
    /// precondition was applied to all four engines before dispatch - so against a remote server it
    /// passed and gave false assurance, while a file that existed <em>on the server</em> and not
    /// here was rejected outright, making the server-side capability unreachable. The check now runs
    /// only on the paths that read the file here, and a server-side failure reports which machine
    /// resolved the path.
    /// </para>
    /// </remarks>
    public static async ValueTask<long> ImportCsvAsync(this DbConnection connection, string tableName, string filePath, CsvImportOptions? options = null, CancellationToken cancellationToken = default)
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (string.IsNullOrWhiteSpace(tableName)) throw new ArgumentException("Table name is required.", nameof(tableName));
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is required.", nameof(filePath));
#endif

        ValidateIdentifier(tableName, nameof(tableName));

        options ??= new CsvImportOptions();

        ValidateDelimiter(options.Delimiter);
        ValidateQuote(options.Quote);
        ValidateDelimiterQuoteDistinct(options.Delimiter, options.Quote);
        ValidateEncoding(options.Encoding);

        // See the sync overload: unwrap before the type test so the bulk-copy wrapper doesn't
        // make every supported engine fall through to NotSupportedException.
        ISqlDialect dialect = SqlDialectFactory.Unwrap(SqlDialectFactory.GetDialect(connection));
        return dialect switch
        {
            SQLiteDialect => await ImportSqliteAsync(connection, tableName, filePath, options, cancellationToken).ConfigureAwait(false),
            PostgreSqlDialect => await ImportPostgreSqlAsync(connection, tableName, filePath, options, cancellationToken).ConfigureAwait(false),
            MySqlDialect => await ImportMySqlAsync(connection, tableName, filePath, options, cancellationToken).ConfigureAwait(false),
            SqlServerDialect => await ImportSqlServerAsync(connection, tableName, filePath, options, cancellationToken).ConfigureAwait(false),
            _ => throw new NotSupportedException($"CSV import is not supported for connection type: {connection.GetType().Name}")
        };
    }

    // =============================================
    // SQLite: Use sqlite3 CLI .import command
    // =============================================

    private static long ImportSqlite(IDbConnection connection, string tableName, string filePath, CsvImportOptions options, CancellationToken cancellationToken = default)
    {
        RequireFileOnThisMachine(filePath);

        // The schema checks below read the connection's own schema set, and so does the
        // prepared-statement path they can route to. Both have to see one connection: the pool is
        // FIFO, so a probe that opens and closes hands its handle to the back of the queue and the
        // next Open takes a different one (measured: two handles, temp table on the first, the
        // second open sees it and the one after does not). Probing on one handle and importing on
        // another puts the rows in whatever that second handle calls the table.
        bool wasClosed = connection.State == ConnectionState.Closed;
        if (wasClosed)
            connection.Open();

        string? dbPath;
        bool tableExists;
        try
        {
            // AUD-R38-009: the file used to be read out of the connection string by splitting on ';'
            // and taking whatever followed a literal "Data Source=". That ignored Mode=Memory, the
            // DataSource/Filename aliases and quoting, so "Data Source=Sharable;Mode=Memory" handed
            // the CLI "Sharable" - it created that file in the working directory, imported there,
            // exited 0, and the caller's database got nothing. The connection itself knows which
            // file its main schema is; an in-memory database reports none.
            dbPath = SqliteMainFile(connection);
            if (dbPath is null)
                return ImportViaPreparedStatements(connection, tableName, filePath, options);

            // The sqlite3 CLI is a separate process: it opens dbPath as its own "main" and has
            // attached nothing, so the caller's ATTACH aliases and temp tables do not exist for it.
            // Targeting one of those through the CLI fails two ways, and the quiet one is the
            // reason for this check: an unknown alias exits 1 ("unknown database"), but
            // "--schema temp" exits 0, imports into the CLI's own throwaway temp database, and
            // leaves the caller's connection seeing nothing while CountCsvRows still reports the
            // file's row count.
            int schemaDot = tableName.IndexOf('.');
            if (schemaDot >= 0)
            {
                if (!SqliteCliCanReach(connection, tableName.Substring(0, schemaDot), dbPath))
                    return ImportViaPreparedStatements(connection, tableName, filePath, options);

                // Read here, while this connection is open, because the CLI's .import treats a
                // missing table differently: it creates it from the first line it reads (see
                // ImportViaSqliteCli).
                tableExists = SqliteSchemaHasObjectNamed(connection, tableName.Substring(0, schemaDot), tableName.Substring(schemaDot + 1));

                // Reachable means the schema names the file the CLI was handed, and the CLI knows
                // that file by its own name for it: main. A caller's second alias for the same file
                // ("ATTACH 'app.db' AS alias2" where app.db is already main) does not exist in the
                // CLI process, so the alias is rewritten rather than passed through.
                tableName = "main." + tableName.Substring(schemaDot + 1);
            }
            else if (!SqliteUnqualifiedNameResolvesToMain(connection, tableName))
            {
                return ImportViaPreparedStatements(connection, tableName, filePath, options);
            }
            else
            {
                tableExists = SqliteSchemaHasObjectNamed(connection, "main", tableName);
            }
        }
        finally
        {
            // Closed before the CLI is spawned, not after it returns: the subprocess writes the
            // file, and holding a handle the caller had closed across that is a lock the caller
            // never asked for.
            if (wasClosed)
                connection.Close();
        }

        // Use sqlite3 CLI for file-based databases
        return ImportViaSqliteCli(dbPath, tableName, filePath, options, tableExists, cancellationToken);
    }

    /// <summary>
    /// Whether the sqlite3 CLI, launched against <paramref name="dbPath"/>, can reach the schema
    /// <paramref name="schema"/> as it is named on <paramref name="connection"/>.
    /// </summary>
    /// <remarks>
    /// The comparison is by file, not by name. "main" is not the only reachable schema: the same
    /// file can be attached again under another alias (PRAGMA database_list then reports two rows
    /// with one path), and that alias is reachable too because the CLI has the file open. temp
    /// reports an empty file and is per-connection, so it is never reachable.
    ///
    /// The connection must already be open, and must be the one the import will use: a closed
    /// connection does not mean nothing is attached, and a pooled probe that opens and closes gets
    /// a different handle from the import that follows it. ImportSqlite owns the single open.
    /// </remarks>
    private static bool SqliteCliCanReach(IDbConnection connection, string schema, string dbPath)
    {
        using IDbCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA database_list";

        using IDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!string.Equals(reader.GetString(1), schema, StringComparison.OrdinalIgnoreCase))
                continue;

            if (reader.IsDBNull(2))
                return false;

            string file = reader.GetString(2);
            return file.Length > 0 && SamePath(file, dbPath);
        }

        return false;
    }

    private static bool SamePath(string left, string right)
    {
        try
        {
            return string.Equals(ResolveRealPath(left), ResolveRealPath(right), SqlitePathComparison);
        }
        catch (ArgumentException)
        {
            // A path GetFullPath rejects cannot be shown to be the CLI's own file, so treat it as
            // unreachable and let the prepared-statement path handle the import.
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// <see cref="Path.GetFullPath(string)"/> only normalizes lexically - it does not resolve
    /// symlinks. On macOS, <see cref="Path.GetTempPath"/> returns a path under
    /// <c>/var/folders/...</c>, itself a symlink to <c>/private/var/folders/...</c>; the sqlite3
    /// CLI and SQLite's own <c>PRAGMA database_list</c> report the resolved <c>/private/...</c>
    /// form, so comparing lexical full paths never matches for a temp-directory database and
    /// <see cref="SqliteCliCanReach"/> always reports false there. Resolving each path segment
    /// that is itself a symlink (<c>FileSystemInfo.ResolveLinkTarget</c>, .NET 6+ only) fixes
    /// that; netstandard2.0 targets .NET Framework, which has no such macOS temp-dir
    /// indirection, so the lexical form is left as-is there.
    /// </summary>
    private static string ResolveRealPath(string path)
    {
#if NET6_0_OR_GREATER
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
            return full;

        string[] segments = full.Substring(root.Length)
            .Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

        string current = root;
        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);

            FileSystemInfo? entry = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : File.Exists(current) ? new FileInfo(current) : null;

            FileSystemInfo? target = entry?.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
                current = target.FullName;
        }

        return current;
#else
        return Path.GetFullPath(path);
#endif
    }

    /// <summary>
    /// Whether an unqualified <paramref name="tableName"/> names a table in main on
    /// <paramref name="connection"/>, and so means the same table to the sqlite3 CLI.
    /// </summary>
    /// <remarks>
    /// SQLite resolves an unqualified name against the connection's own schema set - temp first,
    /// then main, then each attached database in slot order - while the CLI resolves it against
    /// its own main, where a caller's temp table and attached tables do not exist. Finding nothing
    /// there, .import creates the table from the CSV's first line and exits 0, so the caller is
    /// told the file's row count while its own connection still sees the table it meant, untouched.
    /// A name that resolves nowhere on the connection is left to the CLI: creating the table is
    /// what an import into a table that does not exist yet already does, and there is no other
    /// table for it to be confused with.
    ///
    /// As with SqliteCliCanReach, the connection must already be open and must be the one the
    /// import will use.
    /// </remarks>
    private static bool SqliteUnqualifiedNameResolvesToMain(IDbConnection connection, string tableName)
    {
        List<string> schemas = new List<string>();
        using (IDbCommand command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA database_list";

            using IDataReader reader = command.ExecuteReader();
            while (reader.Read())
                schemas.Add(reader.GetString(1));
        }

        // database_list reports main at seq 0 and temp at seq 1, which is not the order names are
        // resolved in, so the list is reordered to temp, main, then the rest as reported. The rest
        // is slot order rather than ATTACH order - a DETACH frees a slot and the next ATTACH reuses
        // it - and slot order is what SQLite itself searches.
        List<string> resolutionOrder = new List<string>(schemas.Count);
        AddSqliteSchemasNamed(resolutionOrder, schemas, "temp");
        AddSqliteSchemasNamed(resolutionOrder, schemas, "main");
        for (int i = 0; i < schemas.Count; i++)
        {
            if (!string.Equals(schemas[i], "temp", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(schemas[i], "main", StringComparison.OrdinalIgnoreCase))
            {
                resolutionOrder.Add(schemas[i]);
            }
        }

        for (int i = 0; i < resolutionOrder.Count; i++)
        {
            if (!SqliteSchemaHasObjectNamed(connection, resolutionOrder[i], tableName))
                continue;

            return string.Equals(resolutionOrder[i], "main", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static void AddSqliteSchemasNamed(List<string> target, List<string> schemas, string name)
    {
        for (int i = 0; i < schemas.Count; i++)
        {
            if (string.Equals(schemas[i], name, StringComparison.OrdinalIgnoreCase))
                target.Add(schemas[i]);
        }
    }

    /// <summary>
    /// Whether <paramref name="schema"/> on <paramref name="connection"/> holds a table or view
    /// named <paramref name="name"/>. A view counts: it shadows the same unqualified name, and an
    /// import the prepared-statement path rejects out loud beats one the CLI redirects in silence.
    /// </summary>
    private static bool SqliteSchemaHasObjectNamed(IDbConnection connection, string schema, string name)
    {
        using IDbCommand command = connection.CreateCommand();

        // sqlite_master rather than sqlite_schema: the newer name arrived in SQLite 3.33, and the
        // bundled provider versions are not the only ones this runs against. COLLATE NOCASE
        // because sqlite_master.name has no declared collation and so compares as BINARY, while
        // SQLite resolves identifiers case-insensitively: without it, ImportCsv("People") against
        // a temp table named "people" finds nothing, hands the name to the CLI, and lands back in
        // the silent wrong target this check exists to close. NOCASE folds ASCII only, which is
        // the same fold SQLite applies to identifiers.
        command.CommandText = "SELECT 1 FROM \"" + schema.Replace("\"", "\"\"")
            + "\".sqlite_master WHERE type IN ('table', 'view')"
            + " AND name = @jauntyImportName COLLATE NOCASE LIMIT 1";

        IDbDataParameter parameter = command.CreateParameter();
        parameter.ParameterName = "@jauntyImportName";
        parameter.DbType = DbType.String;
        parameter.Value = name;
        command.Parameters.Add(parameter);

        return command.ExecuteScalar() is not null;
    }

    private static async ValueTask<long> ImportSqliteAsync(DbConnection connection, string tableName, string filePath, CsvImportOptions options, CancellationToken cancellationToken)
    {
        // sqlite3 CLI is process-based; offload the blocking call to a thread-pool thread so the
        // calling async thread isn't blocked for the duration of the CLI process. The token goes
        // into the import as well, but only the sqlite3 CLI route honours it, by killing the CLI
        // process; the prepared-statement fallbacks run to completion once started.
        return await Task.Run(() => ImportSqlite(connection, tableName, filePath, options, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    // Runs inside the caller's CancellationTokenSource.Cancel(), so nothing may escape it: Kill
    // throws InvalidOperationException once the process has exited, Win32Exception (.NET Framework)
    // when it exits between Kill's own check and TerminateProcess, NotSupportedException for a
    // process it cannot kill, and AggregateException when part of the tree could not be killed.
    internal static void KillIgnoringExit(Action kill)
    {
        try
        {
            kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // Already exited, or exiting.
        }
    }

    // A package-manager shim (Chocolatey's ShimGen, Scoop) runs the real sqlite3 as a child that
    // inherits the redirected pipes, so killing only the shim leaves the reads below waiting for
    // the child to finish. netstandard2.0 has no tree kill and kills the shim alone.
    internal static void KillProcessTree(Process process)
    {
#if NET
        process.Kill(entireProcessTree: true);
#else
        process.Kill();
#endif
    }

    private static long ImportViaSqliteCli(string dbPath, string tableName, string filePath, CsvImportOptions options, bool tableExists, CancellationToken cancellationToken)
    {
        // dbPath is the file PRAGMA database_list reports for main - a real path now, but still
        // unvalidated, since SQLite accepts quote characters in file names - and is interpolated directly into the sqlite3 CLI process's command-line arguments; a quote
        // would let it break out of the quoted argument and inject additional CLI switches.
        if (dbPath.IndexOfAny(SqliteCliUnsafeChars) >= 0)
            throw new ArgumentException($"Database path contains characters that are not supported by the sqlite3 CLI: {dbPath}", nameof(dbPath));

        // tableName is already validated by ValidateIdentifier in the public entry point, but still
        // needs dialect escaping/quoting here to match ImportViaPreparedStatements' behavior for
        // keyword-collision table names (e.g. "GROUP") - the sqlite3 CLI's dot-command tokenizer
        // accepts double-quoted arguments the same way ImportViaPreparedStatements' SQL does.
        //
        // A schema-qualified name cannot be passed to ".import" as one argument. The dot-command's
        // TABLE parameter is a bare table name: given "main.people" the CLI creates and fills a
        // table literally called `main.people` and exits 0, leaving the real target empty - the
        // silent wrong-target case. Its own "--schema S" option is the mechanism, so the two
        // segments are escaped separately and the schema travels as that option.
        var sqliteDialect = new SQLiteDialect();
        int schemaDot = tableName.IndexOf('.');
        string escapedTableName = sqliteDialect.EscapeTableName(
            null, schemaDot >= 0 ? tableName.Substring(schemaDot + 1) : tableName);
        string schemaOption = schemaDot >= 0
            ? $"--schema {sqliteDialect.EscapeTableName(null, tableName.Substring(0, schemaDot))} "
            : string.Empty;

        // filePath comes from the caller and is embedded verbatim in a sqlite3 CLI dot-command; a
        // quote or newline would let it break out of the quoted argument and inject arbitrary
        // dot-commands (e.g. ".system") into the sqlite3 CLI process.
        if (filePath.IndexOfAny(SqliteCliUnsafeChars) >= 0)
            throw new ArgumentException($"File path contains characters that are not supported by the sqlite3 CLI import command: {filePath}", nameof(filePath));

        // The sqlite3 CLI's csv mode always quotes with double-quote; there's no dot-command to
        // override it, unlike the other providers' native import commands.
        if (options.Quote != '"')
            throw new NotSupportedException("CsvImportOptions.Quote is not supported by the sqlite3 CLI import path; the CLI's CSV mode always uses '\"' as the quote character.");

        // The sqlite3 CLI's ".nullvalue STRING" dot-command only affects output formatting
        // (e.g. how NULL is rendered by SELECT/.mode); ".import" does not consult it at all, so a
        // matching field is imported as literal text rather than converted to NULL (verified against
        // the sqlite3 CLI directly - see AUD-R11 batch-04). Fail loudly instead of silently
        // importing the sentinel as literal text.
        ThrowIfNullValueUnsupported(options, "sqlite3 CLI import");
        ThrowIfEncodingUnsupported(options, "sqlite3 CLI import");

        // When the table does not exist, .import creates it and takes its column names from the
        // first line it reads. "--skip 1" skips the header before that, so the first data row
        // became the column names and was never imported, while CountCsvRows still counted it.
        // Without a header there is no line to name the columns from at all.
        if (!tableExists && !options.HasHeader)
            throw new InvalidOperationException(
                $"Table '{tableName}' does not exist, and the sqlite3 CLI import path can only create a table from a CSV header row. Create the table first, or set HasHeader.");

        // The CLI drops surplus fields and exits 0, where ImportViaPreparedStatements throws, so
        // the same file must be rejected here before the CLI sees it.
        ThrowIfAnyRecordHasSurplusFields(filePath, options, cancellationToken);

        var commands = new List<string> { ".mode csv" };

        if (options.Delimiter != ',')
            commands.Add($".separator \"{options.Delimiter}\"");

        if (options.HasHeader && tableExists)
            commands.Add($".import --skip 1 {schemaOption}\"{filePath.Replace("\\", "/")}\" {escapedTableName}");
        else
            commands.Add($".import {schemaOption}\"{filePath.Replace("\\", "/")}\" {escapedTableName}");

        // The dot-commands travel as command-line arguments, not over stdin. On .NET Framework the
        // redirected stdin writer uses Console.InputEncoding and writes its preamble as soon as the
        // process starts, so under a UTF-8 console code page sqlite3 read a BOM before ".mode csv",
        // took the line for SQL and failed with 'Parse error near line 1: near "."'.
        var arguments = new StringBuilder(QuoteProcessArgument(dbPath));
        foreach (string command in commands)
            arguments.Append(' ').Append(QuoteProcessArgument(command));

        var psi = new ProcessStartInfo
        {
            FileName = "sqlite3",
            Arguments = arguments.ToString(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi);
        if (process == null)
            throw new InvalidOperationException("Failed to start sqlite3 CLI. Ensure sqlite3 is installed and on PATH.");

        // Killing the process ends both reads and the wait below, so a cancelled import stops
        // here instead of running until sqlite3 exits by itself.
        using CancellationTokenRegistration killOnCancel = cancellationToken.Register(() => KillIgnoringExit(() => KillProcessTree(process)));

        // stdout is drained concurrently with stderr: nothing reads it otherwise, and a CLI that
        // writes enough to fill the pipe buffer blocks before it exits.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // sqlite3 never reads stdin (the commands are arguments), so a pipe broken by an early
            // exit or a kill loses nothing; cancellation and the exit code are reported below.
        }

        string stderr = process.StandardError.ReadToEnd();
        stdout.GetAwaiter().GetResult();
        process.WaitForExit();

        cancellationToken.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"sqlite3 import failed (exit code {process.ExitCode}): {stderr}");

        ThrowIfCliRejectedImport(stderr);

        // sqlite3 doesn't report row count; count lines in file minus header
        return CountCsvRows(filePath, options.HasHeader, options.Delimiter, options.Quote, options.Encoding);
    }

    /// <summary>
    /// Throws when the sqlite3 CLI answered a dot-command with its usage text. A CLI older than
    /// 3.32.0 has no <c>.import --skip</c>, and older than 3.38.0 no <c>.import --schema</c>; before
    /// 3.32.0 it prints "Usage: .import FILE TABLE", imports nothing and still exits 0, so the
    /// exit code alone reported every row of the file as imported.
    /// </summary>
    internal static void ThrowIfCliRejectedImport(string stderr)
    {
        if (stderr.IndexOf("Usage:", StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException(
                $"sqlite3 rejected the import command, so nothing was imported. The sqlite3 CLI import path needs sqlite3 3.32.0 or later (3.38.0 or later for a schema-qualified table): {stderr.Trim()}");
    }

    /// <summary>
    /// Quotes <paramref name="argument"/> for <see cref="ProcessStartInfo.Arguments"/> so the child
    /// receives it as one argv entry, by the rules the MSVC runtime and .NET's own Unix splitter
    /// share: backslashes are literal except before a quote, where each is doubled and the quote is
    /// escaped.
    /// </summary>
    internal static string QuoteProcessArgument(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(ProcessArgumentSpecialChars) < 0)
            return argument;

        var quoted = new StringBuilder(argument.Length + 2).Append('"');
        for (int i = 0; i < argument.Length; i++)
        {
            int backslashes = 0;
            while (i < argument.Length && argument[i] == '\\')
            {
                backslashes++;
                i++;
            }

            if (i == argument.Length)
            {
                quoted.Append('\\', backslashes * 2);
                break;
            }

            if (argument[i] == '"')
                quoted.Append('\\', backslashes * 2 + 1).Append('"');
            else
                quoted.Append('\\', backslashes).Append(argument[i]);
        }

        return quoted.Append('"').ToString();
    }

    private static readonly char[] ProcessArgumentSpecialChars = { ' ', '\t', '\n', '\v', '"' };

    /// <summary>
    /// Applies ImportViaPreparedStatements' field-count rule to the whole file: a record with more
    /// fields than the first record (the header, when there is one) throws, and a shorter one is
    /// allowed, since both paths import its missing fields as NULL.
    /// </summary>
    private static void ThrowIfAnyRecordHasSurplusFields(string filePath, CsvImportOptions options, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(filePath, options.Encoding);

        string? firstLine = ReadCsvRecord(reader, options.Delimiter, options.Quote);
        if (firstLine == null)
            return;

        int columnCount = ParseCsvLine(firstLine, options.Delimiter, options.Quote).Length;
        long recordNumber = 1;
        string? line;
        while ((line = ReadCsvRecord(reader, options.Delimiter, options.Quote)) != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            recordNumber++;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            int fieldCount = ParseCsvLine(line, options.Delimiter, options.Quote).Length;
            if (fieldCount > columnCount)
                throw new InvalidDataException(
                    $"CSV record {recordNumber} in '{filePath}' has {fieldCount} fields but the " +
                    $"{(options.HasHeader ? "header" : "first record")} defines {columnCount}. " +
                    "Extra fields would be discarded - fix the record, or quote values that contain the delimiter.");
        }
    }

    private static long ImportViaPreparedStatements(IDbConnection connection, string tableName, string filePath, CsvImportOptions options)
    {
        ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);

        // Read the first physical line to determine the column layout. When the CSV has a header row
        // its fields are the column names. When it does not, the first line is a data row: we insert
        // positionally (no column list) so the first row is not consumed as SQL identifiers, and it is
        // still imported as an ordinary data row by the streaming loop below (which only skips the
        // first line when HasHeader is true).
        string[]? headers;
        int columnCount;
        using (var reader = new StreamReader(filePath, options.Encoding))
        {
            string? firstLine = ReadCsvRecord(reader, options.Delimiter, options.Quote);
            if (firstLine == null)
                return 0;

            string[] firstFields = ParseCsvLine(firstLine, options.Delimiter, options.Quote);
            columnCount = firstFields.Length;
            headers = options.HasHeader ? firstFields : null;
        }

        // Build INSERT statement. Table and column identifiers are escaped through the dialect, which
        // validates them and quotes any that collide with a SQL keyword; anything that is not a bare
        // identifier is rejected before it can reach the command text.
        var sb = new StringBuilder();
        sb.Append("INSERT INTO ");
        sb.Append(EscapeQualifiedTableName(dialect, tableName));
        if (headers != null)
        {
            sb.Append(" (");
            for (int i = 0; i < headers.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(dialect.EscapeColumnName(headers[i]));
            }
            sb.Append(')');
        }
        sb.Append(" VALUES (");
        for (int i = 0; i < columnCount; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append($"@p{i}");
        }
        sb.Append(')');
        string insertSql = sb.ToString();

        bool wasClosed = connection.State == ConnectionState.Closed;
        long rowCount = 0;

        try
        {
            if (wasClosed) connection.Open();

            using IDbTransaction transaction = connection.BeginTransaction();
            using IDbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = insertSql;

            // Create parameters
            var parameters = new IDbDataParameter[columnCount];
            for (int i = 0; i < columnCount; i++)
            {
                IDbDataParameter param = command.CreateParameter();
                param.ParameterName = $"@p{i}";
                command.Parameters.Add(param);
                parameters[i] = param;
            }

            // Stream rows
            using var streamReader = new StreamReader(filePath, options.Encoding);

            // Skip header
            if (options.HasHeader)
                ReadCsvRecord(streamReader, options.Delimiter, options.Quote);

            string? line;
            long recordNumber = options.HasHeader ? 1 : 0;
            while ((line = ReadCsvRecord(streamReader, options.Delimiter, options.Quote)) != null)
            {
                recordNumber++;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] values = ParseCsvLine(line, options.Delimiter, options.Quote);

                // A row with *more* fields than the layout row would otherwise be truncated to
                // parameters.Length and the surplus dropped without a word - the opposite of the
                // deliberately-safe DBNull handling for short rows below. Malformed input (an
                // unescaped delimiter inside an unquoted value, say) must not import as a
                // silently-partial row. The enclosing transaction is rolled back on the way out.
                if (values.Length > parameters.Length)
                    throw new InvalidDataException(
                        $"CSV record {recordNumber} in '{filePath}' has {values.Length} fields but the " +
                        $"{(options.HasHeader ? "header" : "first record")} defines {parameters.Length}. " +
                        "Extra fields would be discarded - fix the record, or quote values that contain the delimiter.");

                for (int i = 0; i < parameters.Length; i++)
                {
                    if (i >= values.Length)
                    {
                        // Row has fewer fields than the header; without this, a parameter would keep
                        // whatever value the previous row left in it instead of representing a missing field.
                        parameters[i].Value = DBNull.Value;
                        continue;
                    }

                    string val = values[i];
                    if (options.NullValue != null && val == options.NullValue)
                        parameters[i].Value = DBNull.Value;
                    else
                        parameters[i].Value = val;
                }

                command.ExecuteNonQuery();
                rowCount++;
            }

            transaction.Commit();
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }

        return rowCount;
    }

    // =============================================
    // PostgreSQL: COPY FROM STDIN
    // =============================================

    private static long ImportPostgreSql(IDbConnection connection, string tableName, string filePath, CsvImportOptions options)
    {
        bool wasClosed = connection.State == ConnectionState.Closed;
        try
        {
            if (wasClosed) connection.Open();

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);
            string escapedTable = EscapeQualifiedTableName(dialect, tableName);

            // Use COPY ... FROM STDIN via raw SQL (works with all Npgsql versions)
            string copyCommand = $"COPY {escapedTable} FROM STDIN WITH (FORMAT csv, HEADER {(options.HasHeader ? "true" : "false")}, DELIMITER '{options.Delimiter}'{BuildPostgresCopyExtraOptions(options)})";

            // The client-side COPY ... FROM STDIN path, supplied by a driver-specific package
            // rather than found by reflection on the connection. See RequireCopyImportProvider.
            ICopyImportWriter? copy = JauntyConfig.CopyImportFactory?.Invoke(connection, copyCommand);
            if (copy is not null)
            {
                TextWriter textWriter = copy.Writer;

                try
                {
                    // This branch streams the file from here, so its absence here is an error
                    // Extrode.Jaunty can diagnose. The server-side fallback below is not gated on
                    // it - see RequireFileOnThisMachine. Checked inside the try (rather than
                    // before it, as this used to) so a missing file cancels and disposes `copy`
                    // like any other failure below, instead of leaving the connection stuck in
                    // Npgsql's CopyIn mode with nothing to clean it up.
                    RequireFileOnThisMachine(filePath);

                    // AUD-R34-010: this was a ReadLine/WriteLine loop, which re-terminates every
                    // line with the writer's NewLine - Environment.NewLine by default. A newline
                    // inside a quoted field (RFC 4180, and handled deliberately by ReadCsvRecord
                    // below) was therefore rewritten to the host's newline on the way to the
                    // server: an embedded LF arrived as CRLF on Windows, an embedded CRLF arrived
                    // as LF on Linux. Same class of defect as AUD-R26's ROWTERMINATOR finding.
                    // Copying characters through verbatim leaves the file's own bytes intact and
                    // lets COPY apply its own rules.
                    using var fileReader = new StreamReader(filePath, options.Encoding);
                    char[] buffer = new char[CopyBufferChars];
                    int read;
                    while ((read = fileReader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        textWriter.Write(buffer, 0, read);
                    }

                    copy.Dispose();
                }
                catch
                {
                    // AUD-R34-011: the copy writer *completes* the COPY when disposed and
                    // aborts it only on an explicit Cancel(). Without this, a failure part-way
                    // through the file - a decoding error under a strict Encoding, an I/O error -
                    // unwound through `using`, committed the rows written so far, and left the
                    // caller with an exception and a silently partial import.
                    //
                    // This used to reach Cancel by reflection, so a trimmed build found no
                    // method, cancelled nothing and committed the partial import anyway - the
                    // defect this catch block exists to prevent, reintroduced by the mechanism
                    // meant to fix it. ICopyImportWriter.Cancel is a compile-time call.
                    //
                    // A cancel that itself fails must not replace the original failure: the
                    // caller needs to know why the import stopped, not why the abort did. This
                    // used to be `using (copy)` around the whole block, which called Dispose() a
                    // second time as its implicit finally after a successful Cancel() had already
                    // ended the underlying stream - Npgsql's writer then throws
                    // ObjectDisposedException out of that finally, which replaces the real decode
                    // failure being propagated rather than joining it. Disposing explicitly here,
                    // wrapped in its own try/catch, keeps the original exception the one the
                    // caller sees.
                    try { copy.Cancel(); } catch { }
                    try { copy.Dispose(); } catch { }
                    throw;
                }

                return CountCsvRows(filePath, options.HasHeader, options.Delimiter, options.Quote, options.Encoding);
            }

            RequireCopyImportProvider(connection);

            // Fallback: Use COPY FROM with file path (requires server access to file).
            // Deliberately not preceded by RequireFileOnThisMachine: the server opens this one, so
            // the caller's filesystem says nothing about whether it will work.
            // AUD-R30: unlike the STDIN branch above, the server opens the file here, so a
            // non-default Encoding cannot be honoured and must fail loudly like the other
            // engine-opens-the-file paths - it was silently discarded before.
            ThrowIfEncodingUnsupported(options, "PostgreSQL server-side COPY FROM");
            using IDbCommand cmd = connection.CreateCommand();
            cmd.CommandText = $"COPY {escapedTable} FROM '{filePath.Replace("'", "''")}' WITH (FORMAT csv, HEADER {(options.HasHeader ? "true" : "false")}, DELIMITER '{options.Delimiter}'{BuildPostgresCopyExtraOptions(options)})";
            try
            {
                return cmd.ExecuteNonQuery();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw PostgresServerSideImportFailure(filePath, ex);
            }
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    private static async ValueTask<long> ImportPostgreSqlAsync(DbConnection connection, string tableName, string filePath, CsvImportOptions options, CancellationToken cancellationToken)
    {
        bool wasClosed = connection.State == ConnectionState.Closed;
        try
        {
            if (wasClosed) await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);
            string escapedTable = EscapeQualifiedTableName(dialect, tableName);

            string copyCommand = $"COPY {escapedTable} FROM STDIN WITH (FORMAT csv, HEADER {(options.HasHeader ? "true" : "false")}, DELIMITER '{options.Delimiter}'{BuildPostgresCopyExtraOptions(options)})";

            // See the sync sibling: a driver-specific package supplies this, so core needs no
            // reflection on the connection and no dependency on the driver.
            // AUD-R42 F02: opening the copy waits on the server, so the async factory is preferred
            // to keep that wait off the thread and under the token. A null from it falls back to
            // the sync factory, as a null from any factory means "not my connection".
            CopyImportFactoryAsync? openAsync = JauntyConfig.CopyImportFactoryAsync;
            ICopyImportWriter? copy = openAsync is not null
                ? await openAsync(connection, copyCommand, cancellationToken).ConfigureAwait(false)
                : null;
            copy ??= JauntyConfig.CopyImportFactory?.Invoke(connection, copyCommand);
            if (copy is not null)
            {
                TextWriter textWriter = copy.Writer;

                try
                {
                    // This branch streams the file from here, so its absence here is an error
                    // Extrode.Jaunty can diagnose. See the sync sibling for why this check moved
                    // inside the try.
                    RequireFileOnThisMachine(filePath);

                    // AUD-R34-010: see the sync sibling - a ReadLine/WriteLine loop rewrote every
                    // newline, including the ones inside quoted fields, to the host's newline.
                    using var fileReader = new StreamReader(filePath, options.Encoding);
                    char[] buffer = new char[CopyBufferChars];
                    int read;
                    // AUD-R41 F37: the token used to be honoured only by OpenAsync, so cancelling a
                    // large import had no effect until the whole file was sent and committed.
                    // Checked once per buffer; the catch below then cancels the COPY.
                    cancellationToken.ThrowIfCancellationRequested();
                    while ((read = await fileReader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        await textWriter.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    // AUD-R38-012: completing the copy flushes the tail, sends CopyDone and waits
                    // for the server to commit - a blocking wait inside an async import when it
                    // goes through Dispose().
                    if (copy is IAsyncDisposable asyncCopy)
                        await asyncCopy.DisposeAsync().ConfigureAwait(false);
                    else
                        copy.Dispose();
                }
                catch
                {
                    // AUD-R34-011: see the sync sibling - disposing the copy writer completes the
                    // COPY, so a mid-file failure has to cancel it explicitly or the rows written
                    // so far are committed behind the caller's back. Disposing explicitly here
                    // (rather than via an enclosing `using (copy)`) keeps a post-Cancel
                    // ObjectDisposedException from Dispose() from replacing the real failure that
                    // triggered the cancel - see the sync sibling for the full explanation.
                    try { await copy.CancelAsync().ConfigureAwait(false); } catch { }
                    try { copy.Dispose(); } catch { }
                    throw;
                }

                return CountCsvRows(filePath, options.HasHeader, options.Delimiter, options.Quote, options.Encoding);
            }

            RequireCopyImportProvider(connection, asyncPath: true);

            // AUD-R30: see the sync sibling - the server opens the file on this branch, so a
            // non-default Encoding must be rejected rather than silently discarded.
            ThrowIfEncodingUnsupported(options, "PostgreSQL server-side COPY FROM");
            using DbCommand cmd = connection.CreateCommand();
            cmd.CommandText = $"COPY {escapedTable} FROM '{filePath.Replace("'", "''")}' WITH (FORMAT csv, HEADER {(options.HasHeader ? "true" : "false")}, DELIMITER '{options.Delimiter}'{BuildPostgresCopyExtraOptions(options)})";
            try
            {
                return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw PostgresServerSideImportFailure(filePath, ex);
            }
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed)
            {
#if NET8_0_OR_GREATER
                await connection.CloseAsync().ConfigureAwait(false);
#else
                connection.Close();
#endif
            }
        }
    }

    /// <summary>
    /// Characters copied per read on the PostgreSQL STDIN path. Sized to match
    /// <see cref="FileStream"/>'s own default buffer so a read rarely spans two of them.
    /// </summary>
    private const int CopyBufferChars = 4096;

    /// <summary>
    /// PostgreSQL only: fail loudly when the connection can stream a client-side COPY but no
    /// provider is registered to do it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Core has no dependency on a database driver, so it cannot open a client-side
    /// <c>COPY ... FROM STDIN</c> itself. It used to find Npgsql's by reflection, which meant that
    /// merely having Npgsql on the path enabled the streaming path - and that a trimmed build
    /// silently lost it, falling through to the server-side branch where the <em>database server</em>
    /// opens the file. On any deployment where the server is not the client machine that fails, and
    /// where it does not, it reads a file the caller did not mean to expose.
    /// </para>
    /// <para>
    /// Falling back silently is the wrong answer either way, so this says what is missing. The type
    /// name is compared as a string: it is not reflection over members, carries no trimming
    /// exposure, and is the same check the driver's own connection string parsing would make.
    /// </para>
    /// </remarks>
    // internal, not private, so the tests can reach the guard without a reachable server.
    internal static void RequireCopyImportProvider(IDbConnection connection, bool asyncPath = false)
    {
        // The async import tries CopyImportFactoryAsync first, so either factory counts there.
        if (JauntyConfig.CopyImportFactory is not null
            || (asyncPath && JauntyConfig.CopyImportFactoryAsync is not null))
            return;

        string typeName = connection.GetType().FullName ?? string.Empty;

        if (!typeName.StartsWith("Npgsql.", StringComparison.Ordinal))
            return;

        throw new InvalidOperationException(
            "CSV import over a PostgreSQL connection needs a client-side COPY provider, and none is " +
            "registered. Install the Extrode.Jaunty.Extensions.Npgsql package and call " +
            "UseNpgsqlCopy() inside JauntyConfig.Configure at startup. " +
            "Extrode.Jaunty core declares no dependency on a database driver, so it cannot open " +
            "COPY ... FROM STDIN itself; earlier versions reached Npgsql by reflection, which broke " +
            "silently when trimmed. To use the server-side path instead - where the database server " +
            "opens the file, not this process - set JauntyConfig.CopyImportFactory, and " +
            "CopyImportFactoryAsync for ImportCsvAsync, to factories that return null.");
    }

    // =============================================
    // MySQL/MariaDB: LOAD DATA LOCAL INFILE
    // =============================================

    private static long ImportMySql(IDbConnection connection, string tableName, string filePath, CsvImportOptions options)
    {
        ThrowIfNullValueUnsupported(options, "MySQL/MariaDB LOAD DATA");
        ThrowIfEncodingUnsupported(options, "MySQL/MariaDB LOAD DATA");
        RequireFileOnThisMachine(filePath);

        bool wasClosed = connection.State == ConnectionState.Closed;
        try
        {
            if (wasClosed) connection.Open();

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);
            string escapedTable = EscapeQualifiedTableName(dialect, tableName);

            using IDbCommand cmd = connection.CreateCommand();
            var sb = new StringBuilder();
            // MySQL string literals treat backslash as an escape introducer unless the server's
            // sql_mode includes NO_BACKSLASH_ESCAPES, and which mode is active isn't known here.
            // Converting to forward slashes sidesteps the ambiguity entirely (matches ImportViaSqliteCli's
            // filePath handling above): LOCAL INFILE reads the file client-side via the .NET file APIs,
            // which accept '/' as a path separator on Windows too, so no OS-level meaning is lost. The
            // remaining quote-doubling is SQL-standard escaping, safe under any sql_mode.
            sb.Append($"LOAD DATA LOCAL INFILE '{filePath.Replace("\\", "/").Replace("'", "''")}' ");
            sb.Append($"INTO TABLE {escapedTable} ");
            sb.Append($"FIELDS TERMINATED BY '{options.Delimiter}' ");
            sb.Append($"OPTIONALLY ENCLOSED BY '{EscapeSqlCharLiteral(options.Quote)}' ");
            // AUD-R38-053: the default ESCAPED BY '\\' reads backslashes in the data as escapes and
            // a bare \N as NULL. CSV has neither.
            sb.Append("ESCAPED BY '' ");
            sb.Append($"LINES TERMINATED BY '{MySqlLineTerminator(filePath)}' ");
            if (options.HasHeader)
                sb.Append("IGNORE 1 LINES");

            cmd.CommandText = sb.ToString();
            return cmd.ExecuteNonQuery();
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    private static async ValueTask<long> ImportMySqlAsync(DbConnection connection, string tableName, string filePath, CsvImportOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNullValueUnsupported(options, "MySQL/MariaDB LOAD DATA");
        ThrowIfEncodingUnsupported(options, "MySQL/MariaDB LOAD DATA");
        RequireFileOnThisMachine(filePath);

        bool wasClosed = connection.State == ConnectionState.Closed;
        try
        {
            if (wasClosed) await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);
            string escapedTable = EscapeQualifiedTableName(dialect, tableName);

            using DbCommand cmd = connection.CreateCommand();
            var sb = new StringBuilder();
            // MySQL string literals treat backslash as an escape introducer unless the server's
            // sql_mode includes NO_BACKSLASH_ESCAPES, and which mode is active isn't known here.
            // Converting to forward slashes sidesteps the ambiguity entirely (matches ImportViaSqliteCli's
            // filePath handling above): LOCAL INFILE reads the file client-side via the .NET file APIs,
            // which accept '/' as a path separator on Windows too, so no OS-level meaning is lost. The
            // remaining quote-doubling is SQL-standard escaping, safe under any sql_mode.
            sb.Append($"LOAD DATA LOCAL INFILE '{filePath.Replace("\\", "/").Replace("'", "''")}' ");
            sb.Append($"INTO TABLE {escapedTable} ");
            sb.Append($"FIELDS TERMINATED BY '{options.Delimiter}' ");
            sb.Append($"OPTIONALLY ENCLOSED BY '{EscapeSqlCharLiteral(options.Quote)}' ");
            // AUD-R38-053: the default ESCAPED BY '\\' reads backslashes in the data as escapes and
            // a bare \N as NULL. CSV has neither.
            sb.Append("ESCAPED BY '' ");
            sb.Append($"LINES TERMINATED BY '{MySqlLineTerminator(filePath)}' ");
            if (options.HasHeader)
                sb.Append("IGNORE 1 LINES");

            cmd.CommandText = sb.ToString();
            return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed)
            {
#if NET8_0_OR_GREATER
                await connection.CloseAsync().ConfigureAwait(false);
#else
                connection.Close();
#endif
            }
        }
    }

    // =============================================
    // SQL Server: BULK INSERT
    // =============================================

    private static long ImportSqlServer(IDbConnection connection, string tableName, string filePath, CsvImportOptions options)
    {
        ThrowIfNullValueUnsupported(options, "SQL Server BULK INSERT");
        ThrowIfEncodingUnsupported(options, "SQL Server BULK INSERT");

        bool wasClosed = connection.State == ConnectionState.Closed;
        try
        {
            if (wasClosed) connection.Open();

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);
            string escapedTable = EscapeQualifiedTableName(dialect, tableName);

            using IDbCommand cmd = connection.CreateCommand();
            var sb = new StringBuilder();
            sb.Append($"BULK INSERT {escapedTable} FROM '{filePath.Replace("'", "''")}' ");
            sb.Append("WITH (");
            sb.Append($"FIELDTERMINATOR = '{options.Delimiter}', ");
            sb.Append($"ROWTERMINATOR = '{SqlServerRowTerminator(filePath)}', ");
            sb.Append("TABLOCK, ");
            if (options.HasHeader)
                sb.Append("FIRSTROW = 2, ");
            sb.Append("FORMAT = 'CSV'");
            if (options.Quote != '"')
                sb.Append($", FIELDQUOTE = '{EscapeSqlCharLiteral(options.Quote)}'");
            sb.Append(')');

            cmd.CommandText = sb.ToString();
            try
            {
                return cmd.ExecuteNonQuery();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw SqlServerServerSideImportFailure(filePath, ex);
            }
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    private static async ValueTask<long> ImportSqlServerAsync(DbConnection connection, string tableName, string filePath, CsvImportOptions options, CancellationToken cancellationToken)
    {
        ThrowIfNullValueUnsupported(options, "SQL Server BULK INSERT");
        ThrowIfEncodingUnsupported(options, "SQL Server BULK INSERT");

        bool wasClosed = connection.State == ConnectionState.Closed;
        try
        {
            if (wasClosed) await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);
            string escapedTable = EscapeQualifiedTableName(dialect, tableName);

            using DbCommand cmd = connection.CreateCommand();
            var sb = new StringBuilder();
            sb.Append($"BULK INSERT {escapedTable} FROM '{filePath.Replace("'", "''")}' ");
            sb.Append("WITH (");
            sb.Append($"FIELDTERMINATOR = '{options.Delimiter}', ");
            sb.Append($"ROWTERMINATOR = '{SqlServerRowTerminator(filePath)}', ");
            sb.Append("TABLOCK, ");
            if (options.HasHeader)
                sb.Append("FIRSTROW = 2, ");
            sb.Append("FORMAT = 'CSV'");
            if (options.Quote != '"')
                sb.Append($", FIELDQUOTE = '{EscapeSqlCharLiteral(options.Quote)}'");
            sb.Append(')');

            cmd.CommandText = sb.ToString();
            try
            {
                return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw SqlServerServerSideImportFailure(filePath, ex);
            }
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed)
            {
#if NET8_0_OR_GREATER
                await connection.CloseAsync().ConfigureAwait(false);
#else
                connection.Close();
#endif
            }
        }
    }

    // =============================================
    // Helpers
    // =============================================
    // Only letters, digits, and underscore, optionally schema-qualified (schema.table). This is
    // intentionally strict: tableName and CSV header column names are interpolated directly into
    // raw SQL (COPY/LOAD DATA/BULK INSERT/INSERT) or into the sqlite3 CLI's dot-command script, and
    // none of those contexts support parameterizing identifiers.
    // \z, not $: $ matches before a trailing \n as well as at the true end of the string, so
    // "users\n" would otherwise pass this check and reach raw SQL/CLI interpolation below.
    private static readonly Regex ValidIdentifierPattern =
        new(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)?\z", RegexOptions.Compiled);

    private static readonly char[] SqliteCliUnsafeChars = { '"', '\r', '\n' };

    // Windows and macOS resolve paths case-insensitively, Linux does not, and SqliteCliCanReach
    // compares a PRAGMA database_list file against the connection string's own path. Determined
    // with RuntimeInformation rather than an #if: netstandard2.0 runs on Linux too, and hardcoding
    // OrdinalIgnoreCase there would call /data/Archive.db and /data/archive.db - two files on ext4 -
    // the same, which is the silent wrong-target case this check exists to prevent.
    private static readonly StringComparison SqlitePathComparison =
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux)
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

    private static void ValidateIdentifier(string identifier, string paramName)
    {
        if (string.IsNullOrWhiteSpace(identifier) || !ValidIdentifierPattern.IsMatch(identifier))
            throw new ArgumentException($"'{identifier}' is not a valid SQL identifier.", paramName);
    }

    // Escapes a possibly schema-qualified table name through the dialect. The dialect validates each
    // segment and quotes any that collide with a SQL keyword, so a keyword table name stays usable
    // while an injection-shaped name is rejected instead of being interpolated raw.
    private static string EscapeQualifiedTableName(ISqlDialect dialect, string tableName)
    {
        int dot = tableName.IndexOf('.');
        if (dot >= 0)
            return dialect.EscapeTableName(tableName.Substring(0, dot), tableName.Substring(dot + 1));

        return dialect.EscapeTableName(null, tableName);
    }

    // R35 (batch 03a, low/consistency): Encoding is non-nullable with an unguarded public setter,
    // and ThrowIfEncodingUnsupported already tests it for null - so null is reachable. Left to
    // itself it surfaces from new StreamReader(filePath, encoding) as an ArgumentNullException
    // naming "encoding", with nothing tying it back to CsvImportOptions. Every other option on that
    // type is validated at the entry point; this one now is too.
    private static void ValidateEncoding(Encoding encoding)
    {
        if (encoding is null)
            throw new ArgumentNullException(nameof(encoding),
                "CsvImportOptions.Encoding must not be null; leave it at its default of Encoding.UTF8 if you have no preference.");
    }

    private static void ValidateDelimiter(char delimiter)
    {
        if (delimiter is '\'' or '"' or '\\' or '\r' or '\n')
            throw new ArgumentException($"Delimiter '{delimiter}' is not supported; it conflicts with SQL/CLI quoting.", nameof(delimiter));
    }

    // R29: the two validators above check each character in isolation, so Delimiter == Quote
    // (both individually legal, e.g. ';') passed validation and produced silently corrupted
    // parsing - every field boundary is also a quote toggle.
    private static void ValidateDelimiterQuoteDistinct(char delimiter, char quote)
    {
        if (delimiter == quote)
            throw new ArgumentException($"Delimiter and Quote must differ; both are '{delimiter}'.", nameof(quote));
    }

    // Unlike Delimiter, Quote legitimately needs to allow '\'' (EscapeSqlCharLiteral doubles it)
    // and '"' (the default). A backslash reaches ImportMySql/ImportSqlServer/BuildPostgresCopyExtraOptions
    // as an unescaped single-quoted SQL string literal char; under MySQL's default sql_mode
    // (backslash escaping active unless NO_BACKSLASH_ESCAPES is set), the backslash escapes the
    // literal's closing quote instead of terminating it, breaking the generated statement. \r/\n
    // would break the single-quoted literal outright.
    private static void ValidateQuote(char quote)
    {
        if (quote is '\\' or '\r' or '\n')
            throw new ArgumentException($"Quote character '{quote}' is not supported; it conflicts with SQL quoting.", nameof(quote));
    }

    // Doubles a single-quote so a single character can be embedded in a single-quoted SQL string
    // literal (e.g. QUOTE '''' for a literal apostrophe quote character); any other character is
    // already safe to embed as-is.
    private static string EscapeSqlCharLiteral(char c) => c == '\'' ? "''" : c.ToString();

    // Both branches return a HEX terminator rather than the '\n' escape, because the escape is
    // interpreted differently depending on the OS SQL Server runs on. Measured 2026-07-29 with the
    // same two files against a local Windows instance and an Ubuntu container, reading DATALENGTH
    // of the last column back (17 = clean, 18 = a CR survived):
    //
    //   file  | '\n'                             | 0x0a          | 0x0d0a
    //   ------+----------------------------------+---------------+----------------
    //   CRLF  | Windows clean / Linux TRAILING CR | TRAILING CR   | clean on both
    //   LF    | Windows ERROR / Linux clean       | clean on both | ERROR on both
    //
    // Windows expands '\n' to \r\n; Linux takes it literally as 0x0a. Only the hex pair is right on
    // both, and hex is subject to no escape interpretation at all, so each file shape gets the
    // terminator it actually has regardless of where the server runs.
    //
    // AUD-R26: an earlier version emitted '\n' for CRLF, which is correct on Windows only. That is
    // why it passed the whole CsvImportTests suite against a local instance and failed exactly one
    // test in CI - ImportCsv_SqlServer_CrlfLineEndings_TrailingCarriageReturnStripped, where the row
    // round-tripped as "alice@example.com\r". The LF-only case fails outright rather than quietly,
    // with "Cannot obtain the required interface (IID_IColumnsInfo)".
    //
    // BULK INSERT reads the file server-side, so the path need not be readable from here at all;
    // when it is not, fall back to CRLF, which is what a file staged for a Windows SQL Server is
    // overwhelmingly likely to use.
    private const string SqlServerCrLfTerminator = "0x0d0a";
    private const string SqlServerLfTerminator = "0x0a";

    private static string SqlServerRowTerminator(string filePath) =>
        DetectCrLf(filePath) == false ? SqlServerLfTerminator : SqlServerCrLfTerminator;

    // R27 batch 03 (medium): MySQL LOAD DATA hardcoded LINES TERMINATED BY '\n', so a CRLF file -
    // the default output of Excel and most Windows tooling - imported every last field with a
    // trailing \r, silently. The same sniffing that picks SQL Server's ROWTERMINATOR now picks the
    // MySQL terminator. LOCAL INFILE reads the file client-side and RequireFileOnThisMachine has
    // already run, so the file is readable here; the unreadable fallback keeps the old '\n'.
    private static string MySqlLineTerminator(string filePath) =>
        DetectCrLf(filePath) == true ? "\\r\\n" : "\\n";

    private static bool? DetectCrLf(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[8192];
            int previous = -1;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] == 0x0A)
                        return previous == 0x0D;
                    previous = buffer[i];
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (NotSupportedException)
        {
        }

        return null;
    }

    // Postgres COPY's WITH (...) clause natively supports NULL '<value>' and QUOTE '<char>', unlike
    // the other providers' native import commands, so these can be applied directly instead of
    // silently ignored.
    private static string BuildPostgresCopyExtraOptions(CsvImportOptions options)
    {
        var extra = new StringBuilder();
        if (options.NullValue != null)
            extra.Append($", NULL '{options.NullValue.Replace("'", "''")}'");
        if (options.Quote != '"')
            extra.Append($", QUOTE '{EscapeSqlCharLiteral(options.Quote)}'");

        return extra.ToString();
    }

    // MySQL's LOAD DATA and SQL Server's BULK INSERT have no clause for substituting an arbitrary
    // string as NULL (unlike Postgres COPY's NULL option or the sqlite3 CLI's .nullvalue), so rather
    // than silently importing the sentinel as literal text, fail loudly if a caller configured one.
    /// <summary>
    /// Requires the CSV file to exist on the machine running this code. Only for import paths that
    /// read it here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// AUD-R26 (batch 4, medium/consistency). This check used to sit in <c>ImportCsv</c> and
    /// <c>ImportCsvAsync</c>, ahead of dialect dispatch, and so applied to all four engines. Only
    /// some of them read the file here. SQLite (both the CLI and the prepared-statement fallback)
    /// and MySQL's <c>LOAD DATA LOCAL INFILE</c> do; PostgreSQL does when Npgsql's
    /// <c>BeginTextImport</c> is available and does not when it falls back to server-side
    /// <c>COPY ... FROM</c>; SQL Server's <c>BULK INSERT ... FROM</c> never does.
    /// </para>
    /// <para>
    /// The finding described the consequence as false assurance - against a remote server the check
    /// passes and the statement then fails there, or worse reads a <em>different</em> file that
    /// happens to exist at that path on the server host. It is also worse than that: because the
    /// check ran unconditionally and before dispatch, a file that exists on the database server and
    /// not on the calling machine - which is precisely what <c>BULK INSERT</c> is for - was rejected
    /// with <see cref="FileNotFoundException"/> before anything was sent. The capability was
    /// unreachable, not merely undocumented.
    /// </para>
    /// </remarks>
    private static void RequireFileOnThisMachine(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"CSV file not found: {filePath}", filePath);
    }

    /// <summary>
    /// Reports a failure from a server-side import in terms of <em>which machine</em> resolves the
    /// path, which is the thing a caller looking at their own filesystem cannot see.
    /// </summary>
    /// <remarks>
    /// The provider's own message is accurate but describes the server's filesystem
    /// ("Cannot bulk load. The file ... does not exist or you don't have file access rights") while
    /// the caller is looking at theirs. Stating whether the path exists here is the whole diagnosis:
    /// present here and absent there means the two machines are different, and absent in both means
    /// an ordinary typo. The provider exception is kept as the inner exception - it carries the
    /// error number and the server's own wording, and nothing here is a substitute for that.
    /// </remarks>
    // AUD-R38-122: the permission and the client-side alternative are per engine. Both used to read
    // SQL Server's, so a PostgreSQL permission failure named ADMINISTER BULK OPERATIONS.
    internal static InvalidOperationException SqlServerServerSideImportFailure(string filePath, Exception inner) =>
        ServerSideImportFailure(
            filePath,
            "SQL Server BULK INSERT",
            "bulk-load permission (ADMINISTER BULK OPERATIONS, or membership of bulkadmin)",
            "SQL Server's BulkInsert<T>, or one of the engines whose import streams from here",
            inner);

    internal static InvalidOperationException PostgresServerSideImportFailure(string filePath, Exception inner) =>
        ServerSideImportFailure(
            filePath,
            "PostgreSQL server-side COPY FROM",
            "permission to read server files (superuser, or membership of pg_read_server_files)",
            "COPY ... FROM STDIN, which Extrode.Jaunty.Extensions.Npgsql provides once UseNpgsqlCopy() is called inside JauntyConfig.Configure",
            inner);

    private static InvalidOperationException ServerSideImportFailure(
        string filePath, string importMethodName, string permission, string clientSideRoute, Exception inner)
    {
        string clientSide = File.Exists(filePath)
            ? "That path exists on the calling machine, which means the database server is a different machine (or the account it runs as cannot read the path)."
            : "That path does not exist on the calling machine either.";

        return new InvalidOperationException(
            $"{importMethodName} failed for '{filePath}'. This import path is resolved by the database server, " +
            $"not by the process calling Extrode.Jaunty, so the file must be readable by the server. {clientSide} " +
            $"The account also needs the server's {permission}. To import a file that lives on the calling " +
            $"machine, use a client-side route instead - {clientSideRoute}.",
            inner);
    }

    /// <summary>
    /// Rejects a non-default <see cref="CsvImportOptions.Encoding"/> on an import path that cannot
    /// honour it.
    /// </summary>
    /// <remarks>
    /// AUD-R26 (batch 4, low/consistency). <c>Encoding</c> is read only where .NET opens the file -
    /// the SQLite prepared-statement fallback and PostgreSQL's <c>COPY FROM STDIN</c>. On the
    /// sqlite3 CLI, <c>LOAD DATA LOCAL INFILE</c>, <c>BULK INSERT</c> and (AUD-R30) PostgreSQL's
    /// server-side <c>COPY FROM</c> fallback, something else opens it and
    /// the setting was discarded in silence, so a caller who set Latin-1 for a Latin-1 file got
    /// UTF-8 behaviour and mojibake with nothing to indicate why. <c>NullValue</c> already failed
    /// loudly on these paths; this makes the type's two unhonourable options behave alike. The
    /// default is not rejected, because UTF-8 is what these paths produce anyway.
    /// </remarks>
    private static void ThrowIfEncodingUnsupported(CsvImportOptions options, string importMethodName)
    {
        if (options.Encoding is not null && options.Encoding.CodePage != Encoding.UTF8.CodePage)
            throw new NotSupportedException(
                $"CsvImportOptions.Encoding is not supported by the {importMethodName} import path - " +
                "the file is opened by the database engine rather than by Extrode.Jaunty, so the encoding is the " +
                $"engine's to determine and '{options.Encoding.WebName}' cannot be applied. Leave Encoding at its " +
                "default (UTF-8), or import into an in-memory SQLite database or PostgreSQL via Npgsql's COPY FROM " +
                "STDIN, whose paths read the file here and honour it.");
    }

    private static void ThrowIfNullValueUnsupported(CsvImportOptions options, string importMethodName)
    {
        if (options.NullValue != null)
            throw new NotSupportedException(
                $"CsvImportOptions.NullValue is not supported by the {importMethodName} import path. " +
                "Leave NullValue unset, or import into an in-memory SQLite database (which uses the prepared-statement fallback and honors NullValue).");
    }

    /// <summary>
    /// The file behind <paramref name="connection"/>'s main schema, or null when it has none - an
    /// in-memory database, shared-cache or not. The connection must be open.
    /// </summary>
    private static string? SqliteMainFile(IDbConnection connection)
    {
        using IDbCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA database_list";

        using IDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!string.Equals(reader.GetString(1), "main", StringComparison.OrdinalIgnoreCase))
                continue;

            return reader.IsDBNull(2) || reader.GetString(2).Length == 0 ? null : reader.GetString(2);
        }

        return null;
    }

    // RFC 4180 allows a quoted field to contain embedded newlines. Reading physical lines with
    // StreamReader.ReadLine() and parsing each independently (as ImportViaPreparedStatements used
    // to) silently splits such a field across two "rows" instead of one, corrupting the imported
    // data. This reads one logical record, ending it at a line break only outside a quoted field.
    //
    // AUD-R41 F37: this used to join ReadLine() pieces while the running quote count was odd. That
    // counted a quote inside an unquoted field (5" pipe), which ParseCsvLine treats as a literal,
    // so the next row was merged into this one and the import returned too few rows. It also
    // rejoined the pieces with "\n", so a CRLF or bare CR inside a quoted field was stored as LF,
    // unlike the PostgreSQL STDIN path, which copies the file verbatim (AUD-R34-010). A quote now
    // opens a quoted field only at the start of a field, as in ParseCsvLine, and characters inside
    // a quoted field, line breaks included, are kept as they are.
    private static string? ReadCsvRecord(StreamReader reader, char delimiter, char quote)
    {
        int c = reader.Read();
        if (c < 0)
            return null;

        var record = new StringBuilder();
        bool inQuotes = false;
        bool atFieldStart = true;

        for (; c >= 0; c = reader.Read())
        {
            char ch = (char)c;

            if (inQuotes)
            {
                record.Append(ch);
                if (ch == quote)
                {
                    if (reader.Peek() == quote)
                        record.Append((char)reader.Read());
                    else
                        inQuotes = false;
                }

                continue;
            }

            if (ch == '\n')
                break;

            if (ch == '\r')
            {
                if (reader.Peek() == '\n')
                    reader.Read();
                break;
            }

            if (ch == quote && atFieldStart)
                inQuotes = true;

            atFieldStart = ch == delimiter;
            record.Append(ch);
        }

        return record.ToString();
    }

    private static long CountCsvRows(string filePath, bool hasHeader, char delimiter, char quote, Encoding encoding)
    {
        long count = 0;
        using var reader = new StreamReader(filePath, encoding);
        while (ReadCsvRecord(reader, delimiter, quote) != null)
            count++;

        if (hasHeader && count > 0)
            count--;

        return count;
    }

    internal static string[] ParseCsvLine(string line, char delimiter, char quote)
    {
        var fields = new List<string>(JauntyConfig.CsvFieldCapacity);
        int i = 0;
        int len = line.Length;

        if (len == 0)
        {
            fields.Add(string.Empty);
            return fields.ToArray();
        }

        while (i < len)
        {
            if (line[i] == quote)
            {
                // Quoted field
                var sb = new StringBuilder();
                bool closed = false;
                int quoteStart = i;
                i++; // skip opening quote
                while (i < len)
                {
                    if (line[i] == quote)
                    {
                        if (i + 1 < len && line[i + 1] == quote)
                        {
                            sb.Append(quote);
                            i += 2;
                        }
                        else
                        {
                            i++; // skip closing quote
                            closed = true;
                            break;
                        }
                    }
                    else
                    {
                        sb.Append(line[i]);
                        i++;
                    }
                }

                // AUD-R35-010: the other half of the AUD-R30 violation. The loop above can also
                // exit on i == len, having never seen a closing quote, and the field was then
                // returned holding everything to the end of the record - the same RFC 4180 breach
                // as characters-after-a-closing-quote, accepted in silence instead of thrown on.
                // It compounds with ReadCsvRecord, which keeps reading lines while a quoted field
                // is open: one unclosed quote absorbs the rest of the file into a single
                // record, and the caller then sees either a record number that corresponds to no
                // line in the file or a silently merged row.
                if (!closed)
                    throw new FormatException(
                        $"Malformed CSV: a quoted field opened at position {quoteStart} is never closed. " +
                        "A quoted field must end with a closing quote before the end of the record.");

                fields.Add(sb.ToString());

                // AUD-R30: anything between a closing quote and the next delimiter (e.g.
                // "abc"def,x) is malformed CSV per RFC 4180. It used to be parsed as the start of
                // a new unquoted field, silently inflating the field count.
                if (i < len && line[i] != delimiter)
                    throw new FormatException(
                        $"Malformed CSV: unexpected character '{line[i]}' after a closing quote at position {i}. " +
                        "A quoted field must be followed by the delimiter or the end of the line.");

                // Skip delimiter after quoted field
                if (i < len && line[i] == delimiter)
                {
                    i++;
                    // Trailing delimiter means one more empty field
                    if (i == len)
                        fields.Add(string.Empty);
                }
            }
            else
            {
                // Unquoted field
                int start = i;
                while (i < len && line[i] != delimiter)
                    i++;
                fields.Add(line.Substring(start, i - start));
                if (i < len)
                {
                    i++; // skip delimiter
                    // Trailing delimiter means one more empty field
                    if (i == len)
                        fields.Add(string.Empty);
                }
            }
        }

        return fields.ToArray();
    }
}