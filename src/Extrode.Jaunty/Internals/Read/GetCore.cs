using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Internals.Read;
using Extrode.Jaunty.Internals.Write;

using JauntyConfig = Extrode.Jaunty.Configuration.JauntyConfig;
using Extrode.Jaunty.Interfaces;
using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals.Parameters;
using Extrode.Jaunty.Interceptors;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty;

public static partial class Jaunty
{
    internal static T? GetByIdSimpleCore<T>(IDbConnection connection, object id, CommandOptions<T> options, StrongBox<bool>? found = null) where T : new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (string.IsNullOrEmpty(cached.SelectByIdSql))
            throw new InvalidOperationException($"Cannot get entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs so GetById participates in registered
        // ICommandInterceptor auditing/logging the same way GetAll/Query/etc. do.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return pipeline.ExecuteWithInterception(
                cached.SelectByIdSql,
                cached.DescribeIdParameter(id),
                connection,
                options.CommandType,
                () => GetByIdSimpleCoreDirect(connection, id, cached, options, found));
        }

        return GetByIdSimpleCoreDirect(connection, id, cached, options, found);
    }

    private static T? GetByIdSimpleCoreDirect<T>(IDbConnection connection, object id, CachedCrudSql cached, CommandOptions<T> options, StrongBox<bool>? found) where T : new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed) connection.Open();

            using IDbCommand command = connection.CreateCommand();
            command.CommandText = cached.SelectByIdSql;

            // R27 batch 5: previously reported to the interceptor pipeline but never applied
            // (the AUD-R26 GetAllCore fix did not bring the by-id siblings along). Guarded the
            // same way: a `default` CommandOptions<T> carries CommandType 0, which providers
            // reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
            // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
            // IDbTransaction through it throws an opaque InvalidCastException. Validate via
            // AsyncTransactionValidator first (mirroring GetAllCoreDirect/ExecuteReaderDirect) so an
            // incompatible transaction gets Extrode.Jaunty's clear ArgumentException instead.
            if (options.Transaction is not null)
            {
                command.Transaction = connection is DbConnection
                    ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
                    : options.Transaction;
            }

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddGetPrimaryKeyParameter(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

            if (connection is DbConnection)
            {
                return ExecuteReaderForGet(command, options, found);
            }

            return ExecuteReaderForGetNonAsync(command, options, found);
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    internal static T? GetByIdTypedCore<T, TId>(IDbConnection connection, TId id, CommandOptions<T> options, StrongBox<bool>? found = null) where T : IEntity<TId>, new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (string.IsNullOrEmpty(cached.SelectByIdSql))
            throw new InvalidOperationException($"Cannot get entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return pipeline.ExecuteWithInterception(
                cached.SelectByIdSql,
                cached.DescribeIdParameter(id),
                connection,
                options.CommandType,
                () => GetByIdTypedCoreDirect<T, TId>(connection, id, cached, options, found));
        }

        return GetByIdTypedCoreDirect<T, TId>(connection, id, cached, options, found);
    }

    private static T? GetByIdTypedCoreDirect<T, TId>(IDbConnection connection, TId id, CachedCrudSql cached, CommandOptions<T> options, StrongBox<bool>? found) where T : IEntity<TId>, new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed) connection.Open();

            using IDbCommand command = connection.CreateCommand();
            command.CommandText = cached.SelectByIdSql;

            // R27 batch 5: previously reported to the interceptor pipeline but never applied
            // (the AUD-R26 GetAllCore fix did not bring the by-id siblings along). Guarded the
            // same way: a `default` CommandOptions<T> carries CommandType 0, which providers
            // reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
            // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
            // IDbTransaction through it throws an opaque InvalidCastException. Validate via
            // AsyncTransactionValidator first (mirroring GetAllCoreDirect/ExecuteReaderDirect) so an
            // incompatible transaction gets Extrode.Jaunty's clear ArgumentException instead.
            if (options.Transaction is not null)
            {
                command.Transaction = connection is DbConnection
                    ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
                    : options.Transaction;
            }

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddGetPrimaryKeyParameter(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

            if (connection is DbConnection)
            {
                return ExecuteReaderForGet(command, options, found);
            }

            return ExecuteReaderForGetNonAsync(command, options, found);
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    private static T? ExecuteReaderForGet<T>(IDbCommand command, CommandOptions<T> options, StrongBox<bool>? found) where T : new()
    {
        using (DbDataReader reader = ((DbCommand)command).ExecuteReader())
        {
            if (!reader.Read())
                return default;

            if (found is not null) found.Value = true;

            Func<DbDataReader, T> map = DrDispatcher.Resolve(reader, options, MappingMode.Strict);
            return map(reader);
        }
    }

    private static T? ExecuteReaderForGetNonAsync<T>(IDbCommand command, CommandOptions<T> options, StrongBox<bool>? found) where T : new()
    {
        using (IDataReader reader = command.ExecuteReader())
        {
            if (!reader.Read())
                return default;

            if (found is not null) found.Value = true;

            Func<IDataReader, T> map = DrDispatcher.Resolve(reader, options, MappingMode.Strict);
            return map(reader);
        }
    }

    // AUD-R40-001: GetRequired used to test the core's result with `?? throw`, but `T` is
    // constrained only by `new()`, so for a struct entity (supported through IMapped<T>) the
    // not-found sentinel is default(T), which is never null: a missing row came back all-default.
    // The core now reports whether a row was read through `found`, and GetRequired throws after
    // the interceptor pipeline has returned, so a miss is still a completed command, not a failed one.
    internal static InvalidOperationException NotFound<T>(object? id)
        => new($"Entity of type '{typeof(T).Name}' with ID '{id}' not found.");

    private static void AddGetPrimaryKeyParameter(IDbCommand command, CachedCrudSql cached, object id)
    {
        ColumnMetadata primaryKey = cached.Metadata.PrimaryKeys[0];
        IDbDataParameter param = command.CreateParameter();
        param.ParameterName = "@" + PlaceholderName.For(primaryKey.ColumnName);
        param.Value = ParameterBinder.ApplyTypeHandlerIfNeeded(id, primaryKey.Property, primaryKey.EnumStorageOverride) ?? DBNull.Value;
        command.Parameters.Add(param);
    }
    internal static async ValueTask<T?> GetByIdSimpleCoreAsync<T>(DbConnection dbConnection, object id, CommandOptions<T> options, CancellationToken cancellationToken, StrongBox<bool>? found = null) where T : new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(dbConnection);

        if (string.IsNullOrEmpty(cached.SelectByIdSql))
            throw new InvalidOperationException($"Cannot get entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return await pipeline.ExecuteWithInterceptionAsync(
                cached.SelectByIdSql,
                cached.DescribeIdParameter(id),
                dbConnection,
                options.CommandType,
                () => GetByIdSimpleCoreDirectAsync(dbConnection, id, cached, options, cancellationToken, found),
                cancellationToken).ConfigureAwait(false);
        }

        return await GetByIdSimpleCoreDirectAsync(dbConnection, id, cached, options, cancellationToken, found).ConfigureAwait(false);
    }

    private static async ValueTask<T?> GetByIdSimpleCoreDirectAsync<T>(DbConnection dbConnection, object id, CachedCrudSql cached, CommandOptions<T> options, CancellationToken cancellationToken, StrongBox<bool>? found) where T : new()
    {
        bool wasClosed = dbConnection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed)
                await dbConnection.OpenAsync(cancellationToken).ConfigureAwait(false);

#if NET8_0_OR_GREATER
            DbCommand command = dbConnection.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
#else
            using DbCommand command = dbConnection.CreateCommand();
#endif
            command.CommandText = cached.SelectByIdSql;

            // R27 batch 5: see the sync sites - applied, not merely announced, with the same
            // guard against the struct default's CommandType 0.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            command.Transaction = AsyncTransactionValidator.RequireDbTransaction(options.Transaction);

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddGetPrimaryKeyParameterAsync(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

#if NET8_0_OR_GREATER
            DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var readerDisposer = reader.ConfigureAwait(false);
#else
            using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
#endif
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return default;

            if (found is not null) found.Value = true;

            Func<DbDataReader, T> map = DrDispatcher.Resolve(reader, options, MappingMode.Strict);
            return map(reader);
        }
        finally
        {
            if (wasClosed && dbConnection.State != ConnectionState.Closed)
            {
#if NET8_0_OR_GREATER
                await dbConnection.CloseAsync().ConfigureAwait(false);
#else
                await Task.Run(() => dbConnection.Close()).ConfigureAwait(false);
#endif
            }
        }
    }

    internal static async ValueTask<T?> GetByIdTypedCoreAsync<T, TId>(DbConnection dbConnection, TId id, CommandOptions<T> options, CancellationToken cancellationToken, StrongBox<bool>? found = null) where T : IEntity<TId>, new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(dbConnection);

        if (string.IsNullOrEmpty(cached.SelectByIdSql))
            throw new InvalidOperationException($"Cannot get entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return await pipeline.ExecuteWithInterceptionAsync(
                cached.SelectByIdSql,
                cached.DescribeIdParameter(id),
                dbConnection,
                options.CommandType,
                () => GetByIdTypedCoreDirectAsync<T, TId>(dbConnection, id, cached, options, cancellationToken, found),
                cancellationToken).ConfigureAwait(false);
        }

        return await GetByIdTypedCoreDirectAsync<T, TId>(dbConnection, id, cached, options, cancellationToken, found).ConfigureAwait(false);
    }

    private static async ValueTask<T?> GetByIdTypedCoreDirectAsync<T, TId>(DbConnection dbConnection, TId id, CachedCrudSql cached, CommandOptions<T> options, CancellationToken cancellationToken, StrongBox<bool>? found) where T : IEntity<TId>, new()
    {
        bool wasClosed = dbConnection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed)
                await dbConnection.OpenAsync(cancellationToken).ConfigureAwait(false);

#if NET8_0_OR_GREATER
            DbCommand command = dbConnection.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
#else
            using DbCommand command = dbConnection.CreateCommand();
#endif
            command.CommandText = cached.SelectByIdSql;

            // R27 batch 5: see the sync sites - applied, not merely announced, with the same
            // guard against the struct default's CommandType 0.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            command.Transaction = AsyncTransactionValidator.RequireDbTransaction(options.Transaction);

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddGetPrimaryKeyParameterAsync(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

#if NET8_0_OR_GREATER
            DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var readerDisposer = reader.ConfigureAwait(false);
#else
            using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
#endif
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return default;

            if (found is not null) found.Value = true;

            Func<DbDataReader, T> map = DrDispatcher.Resolve(reader, options, MappingMode.Strict);
            return map(reader);
        }
        finally
        {
            if (wasClosed && dbConnection.State != ConnectionState.Closed)
            {
#if NET8_0_OR_GREATER
                await dbConnection.CloseAsync().ConfigureAwait(false);
#else
                await Task.Run(() => dbConnection.Close()).ConfigureAwait(false);
#endif
            }
        }
    }

    private static void AddGetPrimaryKeyParameterAsync(DbCommand command, CachedCrudSql cached, object id)
    {
        ColumnMetadata primaryKey = cached.Metadata.PrimaryKeys[0];
        DbParameter param = command.CreateParameter();
        param.ParameterName = "@" + PlaceholderName.For(primaryKey.ColumnName);
        param.Value = ParameterBinder.ApplyTypeHandlerIfNeeded(id, primaryKey.Property, primaryKey.EnumStorageOverride) ?? DBNull.Value;
        command.Parameters.Add(param);
    }
}
