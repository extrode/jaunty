using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Core;
using Extrode.Jaunty.Internals.Read;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty.Fluent;

/// <summary>
/// Async select operations for 2-table joins.
/// </summary>
internal partial class JoinedQueryBuilder<TFrom, TJoin>
{
    public async Task<List<TFrom>> SelectAsync(CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = BuildSelectSql(columns);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialAsync<TFrom>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<List<TFrom>> SelectAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = BuildSelectSql(columns);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialAsync<TFrom>(sql, _parameters.ToParameterObject()!, ToTypedOptions<TFrom>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<List<T>> SelectAsync<T>(CancellationToken cancellationToken = default)
        where T : new()
    {
        if (typeof(T) == typeof(TFrom))
        {
            List<TFrom> result = await SelectAsync(cancellationToken).ConfigureAwait(false);
            return Unsafe.As<List<TFrom>, List<T>>(ref result);
        }

        if (typeof(T) == typeof(TJoin))
        {
            List<TJoin> result = await SelectJoinedAsync(cancellationToken).ConfigureAwait(false);
            return Unsafe.As<List<TJoin>, List<T>>(ref result);
        }

        return await SelectWithMappingAsync<T>(MappingMode.Strict, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<T>> SelectAsync<T>(Func<IDataReader, T> mapper, CancellationToken cancellationToken = default)
    {
        return await SelectWithMapperAsync(mapper, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<(TFrom From, TJoin Joined)>> SelectBothAsync(CancellationToken cancellationToken = default)
        => await SelectBothInternalAsync(cancellationToken).ConfigureAwait(false);

    public async Task<List<(T1, T2)>> SelectAsync<T1, T2>(CancellationToken cancellationToken = default)
        where T1 : new()
        where T2 : new()
    {
        if (typeof(T1) != typeof(TFrom))
            throw new ArgumentException($"T1 must be {typeof(TFrom).Name}, got {typeof(T1).Name}", nameof(T1));

        if (typeof(T2) != typeof(TJoin))
            throw new ArgumentException($"T2 must be {typeof(TJoin).Name}, got {typeof(T2).Name}", nameof(T2));

        List<(TFrom From, TJoin Joined)> result = await SelectBothInternalAsync(cancellationToken).ConfigureAwait(false);
        return Unsafe.As<List<(TFrom, TJoin)>, List<(T1, T2)>>(ref result);
    }

    public async Task<TFrom> SelectFirstAsync(CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 1);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialFirstAsync<TFrom>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<TFrom> SelectFirstAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 1);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialFirstAsync<TFrom>(sql, _parameters.ToParameterObject()!, ToTypedOptions<TFrom>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<TFrom?> SelectFirstOrDefaultAsync(CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 1);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialFirstOrDefaultAsync<TFrom>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<TFrom?> SelectFirstOrDefaultAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 1);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialFirstOrDefaultAsync<TFrom>(sql, _parameters.ToParameterObject()!, ToTypedOptions<TFrom>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<T> SelectFirstAsync<T>(CancellationToken cancellationToken = default)
        where T : new()
    {
        if (typeof(T) == typeof(TFrom))
        {
            TFrom? result = await SelectFirstAsync(cancellationToken).ConfigureAwait(false);
            return Unsafe.As<TFrom, T>(ref result);
        }

        if (typeof(T) == typeof(TJoin))
        {
            TJoin? result = await SelectFirstJoinedAsync(cancellationToken).ConfigureAwait(false);
            return Unsafe.As<TJoin, T>(ref result);
        }

        List<T> results = await SelectWithMappingAsync<T>(MappingMode.Strict, cancellationToken, limit: 1).ConfigureAwait(false);
        return results.Count == 0
            ? throw new InvalidOperationException($"Sequence contains no elements of type '{typeof(T).Name}'.")
            : results[0];
    }

    public async Task<T> SelectFirstAsync<T>(
        Func<IDataReader, T> mapper,
        CancellationToken cancellationToken = default)
    {
        List<T> results = await SelectWithMapperAsync(mapper, cancellationToken, limit: 1).ConfigureAwait(false);
        return results.Count == 0
            ? throw new InvalidOperationException($"Sequence contains no elements of type '{typeof(T).Name}'.")
            : results[0];
    }

    public async Task<T?> SelectFirstOrDefaultAsync<T>(CancellationToken cancellationToken = default)
        where T : new()
    {
        if (typeof(T) == typeof(TFrom))
        {
            TFrom? result = await SelectFirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return Unsafe.As<TFrom?, T?>(ref result);
        }

        if (typeof(T) == typeof(TJoin))
        {
            TJoin? result = await SelectFirstOrDefaultJoinedAsync(cancellationToken).ConfigureAwait(false);
            return Unsafe.As<TJoin?, T?>(ref result);
        }

        List<T> results = await SelectWithMappingAsync<T>(MappingMode.Strict, cancellationToken, limit: 1).ConfigureAwait(false);
        return results.Count > 0 ? results[0] : default;
    }

    public async Task<T?> SelectFirstOrDefaultAsync<T>(
        Func<IDataReader, T> mapper,
        CancellationToken cancellationToken = default)
    {
        List<T> results = await SelectWithMapperAsync(mapper, cancellationToken, limit: 1).ConfigureAwait(false);
        return results.Count > 0 ? results[0] : default;
    }

    public async Task<(TFrom From, TJoin Joined)> SelectFirstBothAsync(CancellationToken cancellationToken = default)
    {
        List<(TFrom From, TJoin Joined)> result = await SelectBothInternalAsync(cancellationToken, limit: 1).ConfigureAwait(false);
        return result.Count == 0
            ? throw new InvalidOperationException($"Sequence contains no elements of type '({typeof(TFrom).Name}, {typeof(TJoin).Name})'.")
            : result[0];
    }

    public async Task<TFrom> SelectSingleAsync(CancellationToken cancellationToken = default)
    {
        // AUD-R26-057: LIMIT 2 - see the sync SelectSingle. QueryPartialSingle throws when a
        // second row exists, so two rows is all it takes to decide; reading the rest only to
        // discard it is waste, and on a large join this read the entire result set to discover it
        // should have thrown.
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 2);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialSingleAsync<TFrom>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<TFrom> SelectSingleAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        // AUD-R26-057: LIMIT 2 - see the sync SelectSingle. QueryPartialSingle throws when a
        // second row exists, so two rows is all it takes to decide; reading the rest only to
        // discard it is waste, and on a large join this read the entire result set to discover it
        // should have thrown.
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 2);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialSingleAsync<TFrom>(sql, _parameters.ToParameterObject()!, ToTypedOptions<TFrom>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<TFrom?> SelectSingleOrDefaultAsync(CancellationToken cancellationToken = default)
    {
        // AUD-R26-057: LIMIT 2 - see the sync SelectSingle. QueryPartialSingle throws when a
        // second row exists, so two rows is all it takes to decide; reading the rest only to
        // discard it is waste, and on a large join this read the entire result set to discover it
        // should have thrown.
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 2);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialSingleOrDefaultAsync<TFrom>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<TFrom?> SelectSingleOrDefaultAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        // AUD-R26-057: LIMIT 2 - see the sync SelectSingle. QueryPartialSingle throws when a
        // second row exists, so two rows is all it takes to decide; reading the rest only to
        // discard it is waste, and on a large join this read the entire result set to discover it
        // should have thrown.
        string[] columns = GetPrefixedColumns<TFrom>(_fromAlias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 2);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialSingleOrDefaultAsync<TFrom>(sql, _parameters.ToParameterObject()!, ToTypedOptions<TFrom>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        string sql = BuildCountSql();

        return _connection is DbConnection dbConn
            ? await dbConn.QueryScalarAsync<int>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<int> CountAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string sql = BuildCountSql();

        return _connection is DbConnection dbConn
            ? await dbConn.QueryScalarAsync<int>(sql, _parameters.ToParameterObject()!, ToTypedOptions<int>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<long> LongCountAsync(CancellationToken cancellationToken = default)
    {
        string sql = BuildCountSql();

        return _connection is DbConnection dbConn
            ? await dbConn.QueryScalarAsync<long>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    public async Task<long> LongCountAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string sql = BuildCountSql();

        return _connection is DbConnection dbConn
            ? await dbConn.QueryScalarAsync<long>(sql, _parameters.ToParameterObject()!, ToTypedOptions<long>(options), cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    private async Task<List<TJoin>> SelectJoinedAsync(CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TJoin>(_joins[0].Alias);
        string sql = BuildSelectSql(columns);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialAsync<TJoin>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    private async Task<TJoin> SelectFirstJoinedAsync(CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TJoin>(_joins[0].Alias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 1);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialFirstAsync<TJoin>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    private async Task<TJoin?> SelectFirstOrDefaultJoinedAsync(CancellationToken cancellationToken = default)
    {
        string[] columns = GetPrefixedColumns<TJoin>(_joins[0].Alias);
        string sql = _dialect.GetPagingSql(BuildSelectSql(columns), 0, 1);

        return _connection is DbConnection dbConn
            ? await dbConn.QueryPartialFirstOrDefaultAsync<TJoin>(sql, _parameters.ToParameterObject()!, cancellationToken).ConfigureAwait(false)
            : throw new InvalidOperationException("Async operations require a DbConnection.");
    }

    /// <remarks>See SelectBothInternal - AUD-R26-057 applies identically here.</remarks>
    private async Task<List<(TFrom From, TJoin Joined)>> SelectBothInternalAsync(CancellationToken cancellationToken = default, int? limit = null)
    {
        string[] fromColumns = GetPrefixedColumns<TFrom>(_fromAlias);
        string[] joinColumns = GetPrefixedColumns<TJoin>(_joins[0].Alias);
        string[] allColumns = fromColumns.Concat(joinColumns).ToArray();

        string sql = BuildSelectSql(allColumns);
        if (limit.HasValue) sql = _dialect.GetPagingSql(sql, 0, limit.Value);

        object describedParameters = DescribeParameters();
        return await CommandObservation.ExecuteAsync(
            sql, describedParameters, _connection, CommandType.Text, Body, cancellationToken).ConfigureAwait(false);

        async ValueTask<List<(TFrom From, TJoin Joined)>> Body()
        {
            var results = new List<(TFrom, TJoin)>();

            if (_connection is not DbConnection dbConn)
                throw new InvalidOperationException("Async operations require a DbConnection.");

    #if NET8_0_OR_GREATER
            DbCommand command = dbConn.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
    #else
            using DbCommand command = dbConn.CreateCommand();
    #endif
            command.CommandText = sql;
            BindParameters(command);

            CommandObservation.Log(sql, describedParameters);

            bool wasClosed = dbConn.State == ConnectionState.Closed;
            if (wasClosed)
                await dbConn.OpenAsync(cancellationToken).ConfigureAwait(false);

            try
            {
    #if NET8_0_OR_GREATER
                DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using var readerDisposer = reader.ConfigureAwait(false);
    #else
                using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
    #endif

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    TFrom? fromObj = MapEntity<TFrom>(_fromMetadata, reader, 0);
                    TJoin? joinObj = MapEntity<TJoin>(_joinMetadata, reader, fromColumns.Length);
                    results.Add((fromObj, joinObj));
                }
            }
            finally
            {
                if (wasClosed)
                {
    #if NET8_0_OR_GREATER
                    await dbConn.CloseAsync().ConfigureAwait(false);
    #else
                    await Task.Run(() => dbConn.Close()).ConfigureAwait(false);
    #endif
                }
            }

            return results;
        }
    }

    private async Task<List<T>> SelectWithMappingAsync<T>(MappingMode mode, CancellationToken cancellationToken = default, int? limit = null) where T : new()
    {
        string sql = BuildSelectPartialSql("*");

        // AUD-R31: page before reporting, so interceptors and the diagnostics listener see the
        // command that actually executes. SelectBothInternal already decides the final text here.
        if (limit.HasValue)
            sql = _dialect.GetPagingSql(sql, 0, limit.Value);

        object describedParameters = DescribeParameters();
        return await CommandObservation.ExecuteAsync(
            sql, describedParameters, _connection, CommandType.Text, Body, cancellationToken).ConfigureAwait(false);

        async ValueTask<List<T>> Body()
        {
            var results = new List<T>();

            if (_connection is not DbConnection dbConn)
                throw new InvalidOperationException("Async operations require a DbConnection.");

    #if NET8_0_OR_GREATER
            DbCommand command = dbConn.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
    #else
            using DbCommand command = dbConn.CreateCommand();
    #endif
            command.CommandText = sql;
            BindParameters(command);

            CommandObservation.Log(sql, describedParameters);

            bool wasClosed = dbConn.State == ConnectionState.Closed;
            if (wasClosed)
                await dbConn.OpenAsync(cancellationToken).ConfigureAwait(false);

            try
            {
    #if NET8_0_OR_GREATER
                DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using var readerDisposer = reader.ConfigureAwait(false);
    #else
                using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
    #endif
                EnsureNoAmbiguousColumns(reader);
                Func<DbDataReader, T> mapper = DrDispatcher.Resolve<T>(reader, default, mode);

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    results.Add(mapper(reader));
            }
            finally
            {
                if (wasClosed)
                {
    #if NET8_0_OR_GREATER
                    await dbConn.CloseAsync().ConfigureAwait(false);
    #else
                    await Task.Run(() => dbConn.Close()).ConfigureAwait(false);
    #endif
                }
            }

            return results;
        }
    }

    private async Task<List<T>> SelectWithMapperAsync<T>(Func<IDataReader, T> mapper, CancellationToken cancellationToken = default, int? limit = null)
    {
        string sql = BuildSelectPartialSql("*");

        // AUD-R31: page before reporting, so interceptors and the diagnostics listener see the
        // command that actually executes. SelectBothInternal already decides the final text here.
        if (limit.HasValue)
            sql = _dialect.GetPagingSql(sql, 0, limit.Value);

        object describedParameters = DescribeParameters();
        return await CommandObservation.ExecuteAsync(
            sql, describedParameters, _connection, CommandType.Text, Body, cancellationToken).ConfigureAwait(false);

        async ValueTask<List<T>> Body()
        {
            var results = new List<T>();

            if (_connection is not DbConnection dbConn)
                throw new InvalidOperationException("Async operations require a DbConnection.");

    #if NET8_0_OR_GREATER
            DbCommand command = dbConn.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
    #else
            using DbCommand command = dbConn.CreateCommand();
    #endif
            command.CommandText = sql;
            BindParameters(command);

            CommandObservation.Log(sql, describedParameters);

            bool wasClosed = dbConn.State == ConnectionState.Closed;
            if (wasClosed)
                await dbConn.OpenAsync(cancellationToken).ConfigureAwait(false);

            try
            {
    #if NET8_0_OR_GREATER
                DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using var readerDisposer = reader.ConfigureAwait(false);
    #else
                using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
    #endif

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    results.Add(mapper(reader));
            }
            finally
            {
                if (wasClosed)
                {
    #if NET8_0_OR_GREATER
                    await dbConn.CloseAsync().ConfigureAwait(false);
    #else
                    await Task.Run(() => dbConn.Close()).ConfigureAwait(false);
    #endif
                }
            }

            return results;
        }
    }
}
