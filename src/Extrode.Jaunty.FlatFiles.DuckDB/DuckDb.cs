using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Data.Common;
using System.Text;

using DuckDB.NET.Data;

using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.FlatFiles.Core;
using Extrode.Jaunty.FlatFiles.DuckDB.Dialects;
using Extrode.Jaunty.FlatFiles.DuckDB.Internals;
using Extrode.Jaunty.FlatFiles.DuckDB.Internals.Import;
using Extrode.Jaunty.FlatFiles.Import;
using Extrode.Jaunty.FlatFiles.Interfaces;

namespace Extrode.Jaunty.FlatFiles.DuckDB;

/// <summary>
/// A flat file database backed by DuckDB. Creates an in-memory (or file-backed) DuckDB instance
/// and registers flat file sources as queryable views.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DuckDb"/> is the core implementation of <see cref="IFlatFile"/> that uses DuckDB as the embedded query engine.
/// It provides fast, memory-efficient querying of flat files (CSV, TSV, Parquet, JSON, Excel, Delta Lake, Iceberg)
/// using DuckDB's native read functions.
/// </para>
/// <para>
/// Files are registered as DuckDB views by default (lazy, read-only). On the first mutation operation
/// (INSERT, UPDATE, DELETE), views are automatically promoted to tables. This is transparent to the caller.
/// </para>
/// <para>
/// <b>Thread Safety:</b> DuckDB allows multiple concurrent readers but only one writer. Do not perform
/// concurrent write operations on the same <see cref="DuckDb"/> instance.
/// </para>
/// </remarks>
public sealed partial class DuckDb : IFlatFile
{
    private readonly DuckDBConnection _connection;
    private readonly DuckDbDialect _dialect;
    private readonly FlatFileOptions _options;
    private readonly ConcurrentDictionary<Type, IFileSource> _sources = new();
    private readonly ConcurrentDictionary<Type, bool> _modified = new();
    // ConcurrentDictionary-as-set rather than HashSet: RegisterSource/RegisterSourceAsync are
    // callable concurrently (the sibling _sources/_modified caches are concurrent for exactly
    // that reason), and they reach EnsureExtensionsLoaded, whose unsynchronized HashSet.Add
    // could corrupt internal state or throw. TryAdd keeps the same "first caller wins, install
    // the extension once" semantics HashSet.Add's bool return provided.
    private readonly ConcurrentDictionary<string, bool> _loadedExtensions = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <inheritdoc />
    public IDbConnection Connection => _connection;

    /// <summary>
    /// Creates a new DuckDB flat file database with default options (in-memory).
    /// </summary>
    public DuckDb()
        : this(new FlatFileOptions())
    {
    }

    /// <summary>
    /// Creates a new DuckDB flat file database with the specified options.
    /// </summary>
    /// <param name="options">Configuration options for the database.</param>
    public DuckDb(FlatFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options;
        _dialect = DuckDbDialect.Instance;

        // AUD-R38-076: built rather than interpolated, so a legal path holding ';' is quoted instead
        // of failing to parse or being read as further configuration keys.
        string connectionString = new DuckDBConnectionStringBuilder { DataSource = options.DatabasePath }.ConnectionString;

        _connection = new DuckDBConnection(connectionString);

        if (options.RegisterDialect)
            SqlDialectFactory.RegisterDialect("DuckDBConnection", _dialect);

        try
        {
            // AUD-R32-004: Open() used to sit outside this try. A throwing Open (locked file,
            // a path that is a directory, a corrupt database) left _connection undisposed, and
            // the constructor never returns an instance the caller could Dispose - so the
            // native handle leaked. Same reason the source loop is guarded.
            if (options.AutoOpen)
                _connection.Open();

            // AUD-R35-072: FlatFileOptions.AddUnique only guards the AddXxx APIs; Sources is a
            // public mutable list, so options.Sources.Add(duplicate) reached the last-wins
            // _sources dictionary and CREATE OR REPLACE VIEW with the guard never consulted.
            options.EnsureSourceTableNamesAreUnique();

            foreach (IFileSource source in options.Sources)
                RegisterSource(source);
        }
        catch
        {
            // A source registration can fail partway through; without this, _connection would
            // leak because the constructor never returns an instance the caller could Dispose.
            _connection.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void RegisterSource(IFileSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureTableNameNotTaken(source);
        EnsureExtensionsLoaded(source.FilePaths);

        // AUD-R35-026: seeded once, from the caller's own opt-in, and never written back to the
        // source - see PreloadRegistry.
        if (_options.PreloadIntoMemory || source.IsPreloaded)
            PreloadRegistry.Mark(_connection, source);

        // A file-backed catalog can already hold this object as a table: a previous instance's
        // mutation promoted the registration view, and the promotion persisted. Re-running the
        // unconditional CREATE OR REPLACE VIEW would be rejected by DuckDB ("Existing object is
        // of type Table, trying to replace with type View"), so the table - which holds the
        // mutated data - is left alone. Preloaded sources are exempt: their CREATE OR REPLACE
        // TABLE deliberately reloads from the file every time.
        IFileSource? replacing = null;
        DuckDBTransaction? transaction = null;
        if (!PreloadRegistry.IsPreloaded(_connection, source) && ExistsAsTable(source.TableName))
        {
            if (!IsReRegistration(source, out IFileSource? previous))
            {
                if (_options.ValidateSchema && source.EntityType != typeof(object))
                    ValidateSchema(source);

                _sources[source.EntityType] = source;
                return;
            }

            // A failed CREATE must not lose the previous table or its unsaved edits, so the DROP
            // and the CREATE share one transaction and the mutation state is forgotten only after.
            replacing = previous;
            transaction = TablePromoter.TryBeginOwnTransaction(_connection);
            using DuckDBCommand drop = _connection.CreateCommand();
            drop.CommandText = DropTableSql(source);
            drop.ExecuteNonQuery();
        }

        try
        {
            string sql = GenerateRegistrationSql(source);

            using DuckDBCommand cmd = _connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
            transaction?.Commit();
        }
        catch
        {
            transaction?.Rollback();
            throw;
        }
        finally
        {
            transaction?.Dispose();
        }

        if (replacing is not null)
            ForgetMutations(replacing, source);

        if (_options.ValidateSchema && source.EntityType != typeof(object))
            ValidateSchema(source);

        _sources[source.EntityType] = source;
    }

    /// <inheritdoc />
    public async ValueTask RegisterSourceAsync(IFileSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureTableNameNotTaken(source);
        await EnsureExtensionsLoadedAsync(source.FilePaths, cancellationToken).ConfigureAwait(false);

        // Same seeding as RegisterSource; see the comment there.
        if (_options.PreloadIntoMemory || source.IsPreloaded)
            PreloadRegistry.Mark(_connection, source);

        // Same promoted-table guard as RegisterSource; see the comment there.
        IFileSource? replacing = null;
        DuckDBTransaction? transaction = null;
        if (!PreloadRegistry.IsPreloaded(_connection, source) && await ExistsAsTableAsync(source.TableName, cancellationToken).ConfigureAwait(false))
        {
            if (!IsReRegistration(source, out IFileSource? previous))
            {
                if (_options.ValidateSchema && source.EntityType != typeof(object))
                    await ValidateSchemaAsync(source, cancellationToken).ConfigureAwait(false);

                _sources[source.EntityType] = source;
                return;
            }

            // Same single transaction as RegisterSource; see the comment there.
            replacing = previous;
            transaction = TablePromoter.TryBeginOwnTransaction(_connection);
            DuckDBCommand drop = _connection.CreateCommand();
            await using (drop.ConfigureAwait(false))
            {
                drop.CommandText = DropTableSql(source);
                await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        try
        {
            string sql = await GenerateRegistrationSqlAsync(source, cancellationToken).ConfigureAwait(false);

            DuckDBCommand cmd = _connection.CreateCommand();
            await using (cmd.ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            transaction?.Commit();
        }
        catch
        {
            transaction?.Rollback();
            throw;
        }
        finally
        {
            transaction?.Dispose();
        }

        if (replacing is not null)
            ForgetMutations(replacing, source);

        if (_options.ValidateSchema && source.EntityType != typeof(object))
            await ValidateSchemaAsync(source, cancellationToken).ConfigureAwait(false);

        _sources[source.EntityType] = source;
    }

    /// <summary>
    /// AUD-R38-018: the constructor checks its sources with
    /// <see cref="FlatFileOptions.EnsureSourceTableNamesAreUnique"/>, but a source registered later
    /// went straight to <c>CREATE OR REPLACE VIEW</c> and silently replaced another entity's view.
    /// Re-registering the same entity type is still a replacement by design.
    /// </summary>
    private void EnsureTableNameNotTaken(IFileSource source)
    {
        foreach (IFileSource existing in _sources.Values)
        {
            if (existing.EntityType != source.EntityType)
                FlatFileOptions.ThrowIfSameTableName(existing, source);
        }
    }

    /// <summary>
    /// Whether <paramref name="source"/> replaces a registration this instance already holds for
    /// the same entity under the same table name.
    /// </summary>
    /// <remarks>
    /// AUD-R42 F06: the "already a table, leave it alone" branch exists for a file-backed catalog
    /// reopened after an earlier instance's promotion persisted. On the instance that registered
    /// the entity, a base table under that name is its own promotion (or preload) of the previous
    /// file, so keeping it ignored the new file while <see cref="GetSource{T}"/> reported it.
    /// Re-registration replaces, as <see cref="EnsureTableNameNotTaken"/> documents.
    /// </remarks>
    private bool IsReRegistration(IFileSource source, out IFileSource? previous) =>
        _sources.TryGetValue(source.EntityType, out previous)
        && string.Equals(previous.TableName, source.TableName, StringComparison.OrdinalIgnoreCase);

    private string DropTableSql(IFileSource source) =>
        $"DROP TABLE IF EXISTS {_dialect.EscapeTableName(null, source.TableName)}";

    /// <summary>The replaced table's mutations went with it; the new view starts unmodified.</summary>
    private void ForgetMutations(IFileSource previous, IFileSource source)
    {
        _modified.TryRemove(source.EntityType, out _);
        TablePromoter.Forget(_connection, previous);
        TablePromoter.Forget(_connection, source);
    }

    /// <summary>
    /// Installs and loads the DuckDB extension required for each of <paramref name="paths"/>'
    /// remote URI schemes (e.g. <c>httpfs</c> for S3/HTTP(S), <c>azure</c> for az/abfss), if any.
    /// DuckDB's implicit extension autoload is unreliable for the azure extension and can be
    /// disabled entirely in locked-down deployments, so this is done explicitly up front rather
    /// than left to fail opaquely at query time. AUD-R42 F09: the write-back paths pass their
    /// remote output path through here too.
    /// </summary>
    private void EnsureExtensionsLoaded(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (!FlatFile.IsRemoteUri(path, out string scheme))
                continue;

            string? extension = GetDuckDbExtensionForScheme(scheme);
            if (extension is null || !_loadedExtensions.TryAdd(extension, true))
                continue;

            try
            {
                using DuckDBCommand cmd = _connection.CreateCommand();
                cmd.CommandText = $"INSTALL {extension}; LOAD {extension};";
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // R27 batch 13: the TryAdd above wins the right to run INSTALL/LOAD, but a
                // failure (offline machine, blocked extension repository) must not leave the
                // extension marked loaded - a later registration would skip the install and die
                // much later with DuckDB's opaque "extension not loaded" error.
                _loadedExtensions.TryRemove(extension, out _);
                throw;
            }
        }
    }

    /// <inheritdoc cref="EnsureExtensionsLoaded"/>
    private async ValueTask EnsureExtensionsLoadedAsync(IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        foreach (string path in paths)
        {
            if (!FlatFile.IsRemoteUri(path, out string scheme))
                continue;

            string? extension = GetDuckDbExtensionForScheme(scheme);
            if (extension is null || !_loadedExtensions.TryAdd(extension, true))
                continue;

            try
            {
                DuckDBCommand cmd = _connection.CreateCommand();
                await using var cmdDisposer = cmd.ConfigureAwait(false);
                cmd.CommandText = $"INSTALL {extension}; LOAD {extension};";
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // R27 batch 13: see the sync path - do not leave a failed install marked loaded.
                _loadedExtensions.TryRemove(extension, out _);
                throw;
            }
        }
    }

    private static string? GetDuckDbExtensionForScheme(string scheme) => scheme.ToLowerInvariant() switch
    {
        "az" or "abfss" => "azure",
        "http" or "https" or "s3" or "s3a" or "s3n" or "r2" or "gs" or "hf" => "httpfs",
        _ => null
    };

    /// <inheritdoc />
    public IFileSource? GetSource<T>() where T : class, new()
    {
        return _sources.TryGetValue(typeof(T), out IFileSource? source) ? source : null;
    }

    /// <inheritdoc />
    public bool IsModified<T>() where T : class, new()
    {
        return _modified.TryGetValue(typeof(T), out bool modified) && modified;
    }

    /// <summary>
    /// Gets the DuckDB dialect instance used by this database.
    /// </summary>
    internal DuckDbDialect Dialect => _dialect;

    private IFileSource GetSourceOrThrow<T>() where T : class, new()
    {
        return !_sources.TryGetValue(typeof(T), out IFileSource? source)
            ? throw new InvalidOperationException(
                $"No file source registered for entity type '{typeof(T).Name}'. " +
                $"Register it via AddCsv<{typeof(T).Name}>(), AddParquet<{typeof(T).Name}>(), etc.")
            : source;
    }

    /// <summary>The parameter <see cref="ExistsAsTableSql"/> takes the table name in.</summary>
    internal const string ExistsAsTableNameParameter = "name";

    /// <summary>
    /// Counts base tables named <c>$name</c> <b>in the schema this connection's unqualified names
    /// resolve to</b>.
    /// </summary>
    /// <remarks>
    /// AUD-R35-244: the schema and catalog predicates used to be absent, so the query matched a
    /// base table of that name anywhere in <c>information_schema.tables</c> - in <c>temp</c>, or in
    /// any attached catalog - while every object this class creates is unqualified. An unrelated
    /// same-named table elsewhere therefore sent <c>RegisterSource</c> down the "already promoted,
    /// leave it alone" branch, the view was never created, and queries for that entity silently
    /// read whatever the unqualified name resolved to instead of the registered file.
    /// <c>current_schema()</c>/<c>current_database()</c> rather than the literal <c>main</c>,
    /// because a caller is free to <c>USE</c> another schema before handing the connection over.
    /// </remarks>
    internal const string ExistsAsTableSql =
        "SELECT COUNT(*) FROM information_schema.tables " +
        "WHERE table_name = $" + ExistsAsTableNameParameter + " AND table_type = 'BASE TABLE' " +
        "AND table_schema = current_schema() AND table_catalog = current_database()";

    private bool ExistsAsTable(string tableName)
    {
        using DuckDBCommand cmd = _connection.CreateCommand();
        cmd.CommandText = ExistsAsTableSql;
        cmd.Parameters.Add(new DuckDBParameter(ExistsAsTableNameParameter, tableName));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private async ValueTask<bool> ExistsAsTableAsync(string tableName, CancellationToken cancellationToken)
    {
        DuckDBCommand cmd = _connection.CreateCommand();
        await using var cmdDisposer = cmd.ConfigureAwait(false);
        cmd.CommandText = ExistsAsTableSql;
        cmd.Parameters.Add(new DuckDBParameter(ExistsAsTableNameParameter, tableName));
        object? count = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(count, CultureInfo.InvariantCulture) > 0;
    }

    private string GenerateRegistrationSql(IFileSource source)
    {
        if (source.EntityType != typeof(object))
        {
            IReadOnlyDictionary<string, ColumnMapping> mappings = ColumnMappingCache.Get(source.EntityType);

            if (HasDateTimeColumns(mappings))
                return GenerateViewSqlWithDateTimeCasts(source, mappings);
        }

        return PreloadRegistry.IsPreloaded(_connection, source)
            ? _dialect.GenerateCreateTableAsSql(source)
            : _dialect.GenerateCreateViewSql(source);
    }

    private async ValueTask<string> GenerateRegistrationSqlAsync(IFileSource source, CancellationToken cancellationToken)
    {
        if (source.EntityType != typeof(object))
        {
            IReadOnlyDictionary<string, ColumnMapping> mappings = ColumnMappingCache.Get(source.EntityType);

            if (HasDateTimeColumns(mappings))
                return await GenerateViewSqlWithDateTimeCastsAsync(source, mappings, cancellationToken).ConfigureAwait(false);
        }

        return PreloadRegistry.IsPreloaded(_connection, source)
            ? _dialect.GenerateCreateTableAsSql(source)
            : _dialect.GenerateCreateViewSql(source);
    }

    private static bool HasDateTimeColumns(IReadOnlyDictionary<string, ColumnMapping> mappings)
    {
        foreach (ColumnMapping mapping in mappings.Values)
            if (mapping.IsDateTime)
                return true;

        return false;
    }

    private string GenerateViewSqlWithDateTimeCasts(IFileSource source, IReadOnlyDictionary<string, ColumnMapping> mappings)
    {
        string readFunction = DuckDbDialect.GenerateReadFunction(source);
        HashSet<string> dateTimeColumns = GetDateTimeColumnNamesFromMappings(mappings);
        List<string> fileColumns;

        using (DuckDBCommand cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"SELECT * FROM {readFunction} LIMIT 0";
            using DuckDBDataReader reader = cmd.ExecuteReader();
            fileColumns = new List<string>(reader.FieldCount);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                fileColumns.Add(reader.GetName(i));
            }
        }

        var sb = new StringBuilder();

        for (int i = 0; i < fileColumns.Count; i++)
        {
            if (i > 0) sb.Append(", ");

            string col = fileColumns[i];

            if (dateTimeColumns.Contains(col))
                sb.Append($"CAST({_dialect.EscapeColumnName(col)} AS TIMESTAMP) AS {_dialect.EscapeColumnName(col)}");
            else
                sb.Append(_dialect.EscapeColumnName(col));
        }

        string keyword = PreloadRegistry.IsPreloaded(_connection, source) ? "TABLE" : "VIEW";

        return $"CREATE OR REPLACE {keyword} {_dialect.EscapeTableName(null, source.TableName)} AS SELECT {sb} FROM {readFunction}";
    }

    private async ValueTask<string> GenerateViewSqlWithDateTimeCastsAsync(IFileSource source, IReadOnlyDictionary<string, ColumnMapping> mappings, CancellationToken cancellationToken)
    {
        string readFunction = DuckDbDialect.GenerateReadFunction(source);
        HashSet<string> dateTimeColumns = GetDateTimeColumnNamesFromMappings(mappings);
        List<string> fileColumns;

        DuckDBCommand cmd = _connection.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = $"SELECT * FROM {readFunction} LIMIT 0";
            DbDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                fileColumns = new List<string>(reader.FieldCount);
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    fileColumns.Add(reader.GetName(i));
                }
            }
        }

        var sb = new StringBuilder();

        for (int i = 0; i < fileColumns.Count; i++)
        {
            if (i > 0) sb.Append(", ");

            string col = fileColumns[i];

            if (dateTimeColumns.Contains(col))
                sb.Append($"CAST({_dialect.EscapeColumnName(col)} AS TIMESTAMP) AS {_dialect.EscapeColumnName(col)}");
            else
                sb.Append(_dialect.EscapeColumnName(col));
        }

        string keyword = PreloadRegistry.IsPreloaded(_connection, source) ? "TABLE" : "VIEW";

        return $"CREATE OR REPLACE {keyword} {_dialect.EscapeTableName(null, source.TableName)} AS SELECT {sb} FROM {readFunction}";
    }

    private static HashSet<string> GetDateTimeColumnNamesFromMappings(IReadOnlyDictionary<string, ColumnMapping> mappings)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ColumnMapping mapping in mappings.Values)
            if (mapping.IsDateTime)
                result.Add(mapping.ColumnName);

        return result;
    }

    private void ValidateSchema(IFileSource source)
    {
        using DuckDBCommand cmd = _connection.CreateCommand();
        cmd.CommandText = $"DESCRIBE {_dialect.EscapeTableName(null, source.TableName)}";

        using DuckDBDataReader reader = cmd.ExecuteReader();
        var fileColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        while (reader.Read())
        {
            string colName = reader.GetString(0);
            string colType = reader.GetString(1);
            fileColumns[colName] = colType;
        }

        foreach (ColumnMapping mapping in ColumnMappingCache.Get(source.EntityType).Values)
        {
            if (!fileColumns.ContainsKey(mapping.ColumnName))
            {
                throw new InvalidOperationException(
                    $"Schema validation failed for '{source.TableName}': Entity property '{mapping.Property.Name}' " +
                    $"maps to column '{mapping.ColumnName}' which does not exist in the file. " +
                    $"Available columns: {string.Join(", ", fileColumns.Keys)}");
            }
        }
    }

    private async ValueTask ValidateSchemaAsync(IFileSource source, CancellationToken cancellationToken)
    {
        DuckDBCommand cmd = _connection.CreateCommand();
        await using var cmdDisposer = cmd.ConfigureAwait(false);
        cmd.CommandText = $"DESCRIBE {_dialect.EscapeTableName(null, source.TableName)}";

        DbDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposer = reader.ConfigureAwait(false);

        var fileColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string colName = reader.GetString(0);
            string colType = reader.GetString(1);
            fileColumns[colName] = colType;
        }

        foreach (ColumnMapping mapping in ColumnMappingCache.Get(source.EntityType).Values)
        {
            if (!fileColumns.ContainsKey(mapping.ColumnName))
            {
                throw new InvalidOperationException(
                    $"Schema validation failed for '{source.TableName}': Entity property '{mapping.Property.Name}' " +
                    $"maps to column '{mapping.ColumnName}' which does not exist in the file. " +
                    $"Available columns: {string.Join(", ", fileColumns.Keys)}");
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<long> ImportIntoAsync<T>(DbConnection targetConnection, ImportOptions options = default, CancellationToken cancellationToken = default) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(targetConnection);
        IFileSource source = GetSourceOrThrow<T>();

        return await ImportExecutor.ExecuteAsync<T>(_connection, source, targetConnection, options, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection.Dispose();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
