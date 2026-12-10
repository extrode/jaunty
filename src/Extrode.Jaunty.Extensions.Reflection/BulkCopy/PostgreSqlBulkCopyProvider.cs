using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Extrode.Jaunty.Configuration;

namespace Extrode.Jaunty.Extensions.Reflection.BulkCopy;

/// <summary>
/// PostgreSQL bulk copy provider using NpgsqlBinaryImporter via reflection.
/// Uses reflection to avoid hard dependency on Npgsql.
/// </summary>
internal sealed class PostgreSqlBulkCopyProvider : IBulkCopyProvider
{
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly Type? NpgsqlConnectionType = Type.GetType("Npgsql.NpgsqlConnection, Npgsql")
        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
        ?? Type.GetType("Npgsql.NpgsqlConnection, Npgsql.NetStandard");

    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly Type? NpgsqlBinaryImporterType = Type.GetType("Npgsql.NpgsqlBinaryImporter, Npgsql")
        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
        ?? Type.GetType("Npgsql.NpgsqlBinaryImporter, Npgsql.NetStandard");

    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? BeginBinaryImportMethod = NpgsqlConnectionType?.GetMethod("BeginBinaryImport", new[] { typeof(string) });
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? StartRowMethod = NpgsqlBinaryImporterType?.GetMethod("StartRow");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? WriteNullMethod = NpgsqlBinaryImporterType?.GetMethod("WriteNull");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? CompleteMethod = NpgsqlBinaryImporterType?.GetMethod("Complete", Type.EmptyTypes);
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? DisposeMethod = NpgsqlBinaryImporterType?.GetMethod("Dispose");

    // NpgsqlBinaryImporter.Write<T>(T value) is generic — we need to use MakeGenericMethod per type
    private static readonly MethodInfo? WriteGenericMethod = FindWriteGenericMethod();

    // NpgsqlBinaryImporter.WriteAsync<T>(T value, CancellationToken) — the async counterpart to
    // WriteGenericMethod above, required for the async copy path (see CopyToServerAsync).
    private static readonly MethodInfo? WriteAsyncGenericMethod = FindWriteAsyncGenericMethod();

    // Per-type Write<T>/WriteAsync<T> MethodInfo cache — MakeGenericMethod is expensive
    // (comparable to a dictionary lookup plus JIT bookkeeping) and was previously called once
    // per non-null cell in every row, which works against the entire point of using the native
    // binary COPY path for bulk-insert performance. Built once per column/type combination.
    private static readonly ConcurrentDictionary<Type, MethodInfo> WriteMethodCache = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo> WriteAsyncMethodCache = new();

    // Async methods available in Npgsql 6+
    private static readonly MethodInfo? BeginBinaryImportAsyncMethod = FindAsyncMethod("BeginBinaryImportAsync");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? StartRowAsyncMethod = NpgsqlBinaryImporterType?.GetMethod("StartRowAsync", new[] { typeof(CancellationToken) });
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? WriteNullAsyncMethod = NpgsqlBinaryImporterType?.GetMethod("WriteNullAsync", new[] { typeof(CancellationToken) });
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? CompleteAsyncMethod = NpgsqlBinaryImporterType?.GetMethod("CompleteAsync", new[] { typeof(CancellationToken) });
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
    private static readonly MethodInfo? DisposeAsyncMethod = NpgsqlBinaryImporterType?.GetMethod("DisposeAsync");

    /// <inheritdoc/>
    /// <remarks>
    /// AUD-R38-070: the two types alone are not enough. BulkInsert chooses the native path on this
    /// answer and does not fall back afterwards, so an Npgsql build missing any member the sync
    /// guard in <see cref="CopyToServer"/> names would throw on every call instead of using the
    /// loop path. The async path falls back to the sync members, so they are the ones required.
    /// </remarks>
    public bool IsSupported =>
        AreMembersResolved(NpgsqlConnectionType, NpgsqlBinaryImporterType, BeginBinaryImportMethod, StartRowMethod, WriteGenericMethod, CompleteMethod, WriteNullMethod);

    /// <summary>
    /// The predicate behind <see cref="IsSupported"/>, taking its inputs as parameters so the
    /// unresolved cases can be tested.
    /// </summary>
    internal static bool AreMembersResolved(Type? connectionType, Type? importerType, MethodInfo? beginBinaryImport, MethodInfo? startRow, MethodInfo? writeGeneric, MethodInfo? complete, MethodInfo? writeNull)
        => connectionType != null
            && importerType != null
            && beginBinaryImport != null
            && startRow != null
            && writeGeneric != null
            && complete != null
            && writeNull != null;

    /// <inheritdoc/>
    public int CopyToServer(IDbConnection connection, string? schemaName, string tableName, IDataReader data, BulkCopyOptions options)
        => ReflectedCall.Unwrapped(() => CopyToServerCore(connection, schemaName, tableName, data, options));

    private static int CopyToServerCore(IDbConnection connection, string? schemaName, string tableName, IDataReader data, BulkCopyOptions options)
    {
        if (NpgsqlConnectionType == null || NpgsqlBinaryImporterType == null)
            throw new InvalidOperationException("NpgsqlBinaryImporter is not available. Ensure Npgsql is installed.");

        // AUD-R41 F05: a decorated NpgsqlConnection (MiniProfiler and the like) resolves to this
        // provider through the dialect factory's look-through, so the copy looks through it too.
        if (global::Extrode.Jaunty.Dialects.SqlDialectFactory.FindProviderConnection(connection, NpgsqlConnectionType) is not { } npgsqlConnection)
            throw new ArgumentException("Connection must be an NpgsqlConnection.", nameof(connection));

        // AUD-R35-218: BeginBinaryImportMethod belongs in this guard with the other four. It used
        // to be invoked null-conditionally further down, so an unresolvable BeginBinaryImport(string)
        // - the exact Npgsql signature drift this reflection layer exists to survive - surfaced as
        // "Failed to begin binary import.", which reads as a server or connection-state failure.
        if (BeginBinaryImportMethod == null || StartRowMethod == null || WriteGenericMethod == null || CompleteMethod == null || WriteNullMethod == null)
            throw new InvalidOperationException("NpgsqlBinaryImporter members could not be resolved via reflection.");

        ValidateTransaction(connection, npgsqlConnection, options.Transaction);

        MethodInfo writeGenericMethod = WriteGenericMethod;

        // NpgsqlBinaryImporter has no per-import timeout/batch-size/check-constraints/table-lock
        // controls, and NpgsqlConnection.CommandTimeout has no public setter (it's derived from
        // the connection string), so unlike SqlServerBulkCopyProvider/MySqlBulkCopyProvider there
        // is no reflection-accessible way to honor any of those BulkCopyOptions for Postgres.
        //
        // options.EnableStreaming is likewise not applicable rather than merely unimplemented: the
        // binary COPY protocol has no buffered mode, so this import always streams and false cannot
        // be honored. Documented on BulkCopyOptions.EnableStreaming (AUD-R25).
        //
        // AUD-R26-061: options.IdentityMode, options.CheckConstraints and options.TableLock are
        // not read here either, and the reasons differ from the ones above. CheckConstraints and
        // TableLock are not expressible: this provider has no per-import constraint control or
        // table-lock hint, and approximating the latter with a separate LOCK statement would carry
        // different transactional semantics than the flag implies. IdentityMode is inert on every
        // provider, not just this one - EntityDataReader streams EntityMetadata.InsertColumns,
        // which excludes identity columns, so the identity value never reaches any bulk copy at
        // all. Documented per provider on BulkCopyOptions; pinned by BulkCopyIdentityModeTests.

        // Build COPY command
        var copyCommand = BuildCopyCommand(schemaName, tableName, data);
        Type?[] columnTypes = ReadColumnTypes(npgsqlConnection, BuildColumnTypeProbe(schemaName, tableName, data));

        // Begin binary import — must be called on the actual NpgsqlConnection
        var importer = BeginBinaryImportMethod.Invoke(npgsqlConnection, new object[] { copyCommand });

        if (importer == null)
            throw new InvalidOperationException("Failed to begin binary import.");

        try
        {
            int rowCount = 0;
            int columnCount = data.FieldCount;

            while (data.Read())
            {
                StartRowMethod.Invoke(importer, null);

                for (int i = 0; i < columnCount; i++)
                {
                    var value = data.GetValue(i);
                    if (value is DBNull)
                    {
                        WriteNullMethod.Invoke(importer, null);
                    }
                    else
                    {
                        value = ConvertToColumnType(value, columnTypes[i]);

                        // Use Write<T> with the actual runtime type to avoid boxing/type issues
                        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
                        MethodInfo writeMethod = WriteMethodCache.GetOrAdd(value.GetType(), t => writeGenericMethod.MakeGenericMethod(t));
                        writeMethod.Invoke(importer, new[] { value });
                    }
                }

                rowCount++;
            }

            CompleteMethod.Invoke(importer, null);

            return rowCount;
        }
        finally
        {
            // Always dispose the importer (rolls back on error, cleans up on success)
            DisposeMethod?.Invoke(importer, null);
        }
    }

    /// <inheritdoc/>
    public ValueTask<int> CopyToServerAsync(
        DbConnection connection,
        string? schemaName,
        string tableName,
        IDataReader data,
        BulkCopyOptions options,
        CancellationToken cancellationToken)
        => ReflectedCall.UnwrappedAsync(() => CopyToServerAsyncCore(connection, schemaName, tableName, data, options, cancellationToken));

    private static async ValueTask<int> CopyToServerAsyncCore(
        DbConnection connection,
        string? schemaName,
        string tableName,
        IDataReader data,
        BulkCopyOptions options,
        CancellationToken cancellationToken)
    {
        if (NpgsqlConnectionType == null || NpgsqlBinaryImporterType == null)
            throw new InvalidOperationException("NpgsqlBinaryImporter is not available. Ensure Npgsql is installed.");

        // AUD-R41 F05: see CopyToServerCore.
        if (global::Extrode.Jaunty.Dialects.SqlDialectFactory.FindProviderConnection(connection, NpgsqlConnectionType) is not { } npgsqlConnection)
            throw new ArgumentException("Connection must be an NpgsqlConnection.", nameof(connection));

        // If native async methods are not available, fall back to sync
        if (BeginBinaryImportAsyncMethod == null || StartRowAsyncMethod == null || WriteAsyncGenericMethod == null)
            return CopyToServerCore(connection, schemaName, tableName, data, options);

        MethodInfo writeAsyncGenericMethod = WriteAsyncGenericMethod;

        if (WriteNullAsyncMethod == null)
            throw new InvalidOperationException("NpgsqlBinaryImporter.WriteNullAsync could not be resolved via reflection.");

        if (CompleteAsyncMethod == null && CompleteMethod == null)
            throw new InvalidOperationException("NpgsqlBinaryImporter.Complete/CompleteAsync could not be resolved via reflection.");

        ValidateTransaction(connection, npgsqlConnection, options.Transaction);

        // NpgsqlBinaryImporter has no per-import timeout/batch-size/check-constraints/table-lock
        // controls, and NpgsqlConnection.CommandTimeout has no public setter (it's derived from
        // the connection string), so unlike SqlServerBulkCopyProvider/MySqlBulkCopyProvider there
        // is no reflection-accessible way to honor any of those BulkCopyOptions for Postgres.
        //
        // options.EnableStreaming is likewise not applicable rather than merely unimplemented: the
        // binary COPY protocol has no buffered mode, so this import always streams and false cannot
        // be honored. Documented on BulkCopyOptions.EnableStreaming (AUD-R25).
        //
        // AUD-R26-061: options.IdentityMode, options.CheckConstraints and options.TableLock are
        // not read here either, and the reasons differ from the ones above. CheckConstraints and
        // TableLock are not expressible: this provider has no per-import constraint control or
        // table-lock hint, and approximating the latter with a separate LOCK statement would carry
        // different transactional semantics than the flag implies. IdentityMode is inert on every
        // provider, not just this one - EntityDataReader streams EntityMetadata.InsertColumns,
        // which excludes identity columns, so the identity value never reaches any bulk copy at
        // all. Documented per provider on BulkCopyOptions; pinned by BulkCopyIdentityModeTests.

        var copyCommand = BuildCopyCommand(schemaName, tableName, data);
        Type?[] columnTypes = await ReadColumnTypesAsync(npgsqlConnection, BuildColumnTypeProbe(schemaName, tableName, data), cancellationToken).ConfigureAwait(false);

        // BeginBinaryImportAsync returns Task<NpgsqlBinaryImporter>
        if (BeginBinaryImportAsyncMethod.Invoke(npgsqlConnection, new object[] { copyCommand, cancellationToken }) is not Task importerTask)
            throw new InvalidOperationException("Failed to begin async binary import.");

        await importerTask.ConfigureAwait(false);

        // Get the result from the completed Task<T>

        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
        PropertyInfo? resultProperty = importerTask.GetType().GetProperty("Result");
        var importer = resultProperty?.GetValue(importerTask);

        if (importer == null)
            throw new InvalidOperationException("Failed to get binary importer from async result.");

        try
        {
            int rowCount = 0;
            int columnCount = data.FieldCount;

            while (data.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (StartRowAsyncMethod.Invoke(importer, new object[] { cancellationToken }) is Task startTask) await startTask.ConfigureAwait(false);

                for (int i = 0; i < columnCount; i++)
                {
                    var value = data.GetValue(i);
                    if (value is DBNull)
                    {
                        if (WriteNullAsyncMethod.Invoke(importer, new object[] { cancellationToken }) is Task nullTask) await nullTask.ConfigureAwait(false);
                    }
                    else
                    {
                        value = ConvertToColumnType(value, columnTypes[i]);

                        // Use WriteAsync<T> with the actual runtime type. Calling the
                        // synchronous Write<T> here (as opposed to WriteAsync<T>) corrupts
                        // NpgsqlBinaryImporter's internal state machine when mixed with the
                        // async StartRowAsync/WriteNullAsync/CompleteAsync calls around it,
                        // and hangs indefinitely against a real server instead of throwing
                        // (AUD-R11 batch-06: caught via coverage testing - this path had no
                        // test at all before, sync or async, so the deadlock was undetected).
                        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
                        MethodInfo writeMethod = WriteAsyncMethodCache.GetOrAdd(value.GetType(), t => writeAsyncGenericMethod.MakeGenericMethod(t));
                        if (writeMethod.Invoke(importer, new[] { value, cancellationToken }) is Task writeTask)
                            await writeTask.ConfigureAwait(false);
                    }
                }

                rowCount++;
            }

            if (CompleteAsyncMethod != null)
            {
                // CompleteAsync returns ValueTask<ulong> (a struct), not Task - awaiting only on
                // an "is Task" match silently dropped this await entirely, invoking Complete but
                // never waiting for it to finish before the importer got disposed below (AUD-R11
                // batch-06: this fire-and-forget completion was the actual cause of the hang
                // caught by coverage testing, on top of the separate sync-Write-in-async-path bug).
                object? completeResult = CompleteAsyncMethod.Invoke(importer, new object[] { cancellationToken });
                if (completeResult is ValueTask<ulong> completeValueTask)
                    await completeValueTask.ConfigureAwait(false);
                else if (completeResult is Task completeTask)
                    await completeTask.ConfigureAwait(false);
            }
            else
            {
                CompleteMethod!.Invoke(importer, null);
            }

            return rowCount;
        }
        finally
        {
            if (DisposeAsyncMethod != null)
            {
                var disposeResult = DisposeAsyncMethod.Invoke(importer, null);
                if (disposeResult is ValueTask valueTask)
                    await valueTask.ConfigureAwait(false);
            }
            else
            {
                DisposeMethod?.Invoke(importer, null);
            }
        }
    }

    /// <summary>
    /// AUD-R32-008. This provider cannot enlist a transaction explicitly: Npgsql's binary COPY
    /// always runs on whatever transaction is already ambient on the connection, and
    /// <c>BeginBinaryImport</c> takes no transaction argument. That makes silence the dangerous
    /// option - <see cref="IBulkCopyProvider"/> documents that a supplied transaction is enlisted,
    /// and a caller passing one belonging to a different connection would have been ignored
    /// without a word, copying outside the transaction they thought they were in. SqlServer's
    /// provider rejects a mismatched transaction rather than proceeding; this does the same for
    /// the one mismatch that is detectable here.
    /// </summary>
    /// <remarks>
    /// AUD-R41 F05: with a decorated connection the transaction may report either the decorator or
    /// the NpgsqlConnection underneath it, and both are the connection the copy runs on.
    /// </remarks>
    private static void ValidateTransaction(IDbConnection connection, IDbConnection npgsqlConnection, IDbTransaction? transaction)
    {
        if (transaction is null)
            return;

        if (!ReferenceEquals(transaction.Connection, connection) && !ReferenceEquals(transaction.Connection, npgsqlConnection))
            throw new ArgumentException(
                "BulkCopyOptions.Transaction must belong to the connection the copy runs on. " +
                "PostgreSQL's binary COPY joins the connection's ambient transaction and cannot " +
                "enlist a different one, so a mismatch would silently copy outside it.",
                nameof(transaction));
    }

    private static readonly global::Extrode.Jaunty.Dialects.PostgreSqlDialect Dialect = new();

    /// <summary>
    /// Builds the COPY command for PostgreSQL.
    /// </summary>
    /// <remarks>
    /// AUD-R38-013: names are escaped the way the dialect escapes them for every other statement -
    /// quoted only when they are keywords. Quoting every name made them case-sensitive here alone,
    /// so <c>Products</c>/<c>ProductName</c> resolved to <c>products</c>/<c>productname</c> for
    /// Insert and to a missing <c>"Products"</c> for the native bulk copy.
    /// </remarks>
    internal static string BuildCopyCommand(string? schemaName, string tableName, IDataReader data)
    {
        string qualifiedTableName = Dialect.EscapeTableName(schemaName, tableName);

        var columnNames = new List<string>();
        for (int i = 0; i < data.FieldCount; i++)
            columnNames.Add(Dialect.EscapeColumnName(data.GetName(i)));

        var columns = string.Join(", ", columnNames);
        return $"COPY {qualifiedTableName} ({columns}) FROM STDIN BINARY";
    }

    /// <summary>
    /// Builds the query that reads the destination columns' types: the COPY's column list, no rows.
    /// </summary>
    /// <remarks>
    /// AUD-R43 F03-1: the binary COPY format takes each value in exactly its column's encoding, and
    /// <c>Write&lt;T&gt;</c> encodes in the default PostgreSQL type for <c>T</c>. An <c>int</c>
    /// property mapped to a <c>BIGINT</c> column went out as a 4-byte int4 and the server rejected
    /// the row, though <c>Insert</c> and the loop <c>BulkInsert</c> path work for the same entity
    /// because the server casts their parameters. The column types read here let
    /// <see cref="ConvertToColumnType"/> close that gap before the value is written.
    /// </remarks>
    internal static string BuildColumnTypeProbe(string? schemaName, string tableName, IDataReader data)
    {
        string qualifiedTableName = Dialect.EscapeTableName(schemaName, tableName);

        var columnNames = new List<string>();
        for (int i = 0; i < data.FieldCount; i++)
            columnNames.Add(Dialect.EscapeColumnName(data.GetName(i)));

        return $"SELECT {string.Join(", ", columnNames)} FROM {qualifiedTableName} LIMIT 0";
    }

    private static Type?[] ReadColumnTypes(IDbConnection npgsqlConnection, string probe)
    {
        using IDbCommand command = npgsqlConnection.CreateCommand();
        command.CommandText = probe;

        using IDataReader reader = command.ExecuteReader();
        return FieldTypes(reader);
    }

    private static async ValueTask<Type?[]> ReadColumnTypesAsync(IDbConnection npgsqlConnection, string probe, CancellationToken cancellationToken)
    {
        if (npgsqlConnection is not DbConnection dbConnection)
            return ReadColumnTypes(npgsqlConnection, probe);

        using DbCommand command = dbConnection.CreateCommand();
        command.CommandText = probe;

        using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return FieldTypes(reader);
    }

    private static Type?[] FieldTypes(IDataReader reader)
    {
        var types = new Type?[reader.FieldCount];
        for (int i = 0; i < types.Length; i++)
            types[i] = reader.GetFieldType(i);

        return types;
    }

    /// <summary>
    /// Converts a numeric or enum cell to its destination column's numeric CLR type, so
    /// <c>Write&lt;T&gt;</c> encodes it in the column's PostgreSQL type. Any other value, or a
    /// value already of the column's type, is returned unchanged.
    /// </summary>
    /// <remarks>
    /// AUD-R43 F03-1; see <see cref="BuildColumnTypeProbe"/>. A value that does not fit the column
    /// throws <see cref="OverflowException"/> here, where the server would have rejected it too.
    /// </remarks>
    internal static object ConvertToColumnType(object value, Type? columnType)
    {
        if (columnType is null || value.GetType() == columnType || !IsNumeric(columnType))
            return value;

        if (value is not Enum && !IsNumeric(value.GetType()))
            return value;

        // A fractional value bound for an integer column is left for the server to reject, as it
        // did before: Convert.ChangeType would round 2.5m to 2 and store a different number.
        if (IsFractional(value.GetType()) && !IsFractional(columnType))
            return value;

        return Convert.ChangeType(value, columnType, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool IsFractional(Type type) =>
        type == typeof(float) || type == typeof(double) || type == typeof(decimal);

    private static bool IsNumeric(Type type) =>
        type == typeof(short) || type == typeof(int) || type == typeof(long)
        || type == typeof(byte) || type == typeof(sbyte) || type == typeof(ushort)
        || type == typeof(uint) || type == typeof(ulong)
        || type == typeof(float) || type == typeof(double) || type == typeof(decimal);

    /// <summary>
    /// Finds the generic Write&lt;T&gt;(T value) method on NpgsqlBinaryImporter.
    /// </summary>
    private static MethodInfo? FindWriteGenericMethod()
    {
        if (NpgsqlBinaryImporterType == null) return null;

        // Look for Write<T>(T value) — a generic method with exactly one parameter

        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
        foreach (MethodInfo? method in NpgsqlBinaryImporterType.GetMethods())
        {
            if (method.Name == "Write" && method.IsGenericMethodDefinition)
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 1)
                    return method;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the generic WriteAsync&lt;T&gt;(T value, CancellationToken) method on NpgsqlBinaryImporter.
    /// </summary>
    private static MethodInfo? FindWriteAsyncGenericMethod()
    {
        if (NpgsqlBinaryImporterType == null) return null;

        // Look for WriteAsync<T>(T value, CancellationToken cancellationToken) specifically —
        // NpgsqlBinaryImporter also has WriteAsync<T>(T, NpgsqlDbType, CancellationToken) and
        // WriteAsync<T>(T, string, CancellationToken) overloads with 3 parameters, so the
        // 2-parameter check below is what disambiguates the plain overload from those.

        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
        foreach (MethodInfo? method in NpgsqlBinaryImporterType.GetMethods())
        {
            if (method.Name == "WriteAsync" && method.IsGenericMethodDefinition)
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 2 && parameters[1].ParameterType == typeof(CancellationToken))
                    return method;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds an async method on NpgsqlConnection by name.
    /// </summary>
    private static MethodInfo? FindAsyncMethod(string methodName)
    {
        if (NpgsqlConnectionType == null) return null;

        // Look for the async overload that takes (string, CancellationToken)
        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound Npgsql bulk-copy API, null and unused when Npgsql is absent.
        return NpgsqlConnectionType.GetMethod(methodName, new[] { typeof(string), typeof(CancellationToken) });
    }
}