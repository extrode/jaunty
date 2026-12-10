using System.Data;
using System.Data.Common;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Interfaces;
using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals.Parameters;
using Extrode.Jaunty.Internals.Write;

using JauntyConfig = Extrode.Jaunty.Configuration.JauntyConfig;
using Extrode.Jaunty.Interceptors;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty;

public static partial class Jaunty
{
    internal static int DeleteByEntityCore<T>(IDbConnection connection, T entity, CommandOptions options) where T : new()
    {
        Action<IDbCommand, T> binder = WriteParameterCache<T>.DeleteBinder
            ?? throw new InvalidOperationException($"No parameter binder found for type '{typeof(T).Name}'. Ensure source generation or reflection extension is used.");

        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (string.IsNullOrEmpty(cached.DeleteSql))
            throw new InvalidOperationException($"Cannot delete entity of type '{typeof(T).Name}': No primary key found.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs so Delete participates in registered
        // ICommandInterceptor auditing/logging the same way Query/GetAll/etc. do.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return pipeline.ExecuteWithInterception(
                cached.DeleteSql,
                entity,
                connection,
                options.CommandType,
                () => DeleteByEntityCoreDirect(connection, entity, cached, binder, options));
        }

        return DeleteByEntityCoreDirect(connection, entity, cached, binder, options);
    }

    private static int DeleteByEntityCoreDirect<T>(IDbConnection connection, T entity, CachedCrudSql cached, Action<IDbCommand, T> binder, CommandOptions options) where T : new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed) connection.Open();

            using IDbCommand command = connection.CreateCommand();
            command.CommandText = cached.DeleteSql;

            // AUD-R35-129: every entry point reports options.CommandType to the interceptor
            // pipeline, and none of the six *Direct methods ever applied it - so a caller passing
            // CommandOptions.AsStoredProcedure() had interceptors and any DiagnosticListener
            // subscriber told the command ran as StoredProcedure while the generated DELETE text
            // ran as Text. AUD-R27-009 closed exactly this on GetCore's by-id cores; DeleteCore is
            // its structural twin on the write side and was not brought along. Guarded by
            // allow-list, not `!= Text`: a `default` CommandOptions<T> carries CommandType 0, which
            // providers reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
            // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
            // IDbTransaction through it throws an opaque InvalidCastException. Validate via
            // AsyncTransactionValidator first (mirroring GetByIdSimpleCoreDirect) so an incompatible
            // transaction gets Extrode.Jaunty's clear ArgumentException instead.
            if (options.Transaction is not null)
            {
                command.Transaction = connection is DbConnection
                    ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
                    : options.Transaction;
            }

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            binder(command, entity);

            JauntyConfig.Logger?.Invoke(command.CommandText, entity);

            return command.ExecuteNonQuery();
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    internal static async ValueTask<int> DeleteByEntityCoreAsync<T>(DbConnection dbConnection, T entity, CommandOptions options, CancellationToken cancellationToken) where T : new()
    {
        Action<IDbCommand, T> binder = WriteParameterCache<T>.DeleteBinder
            ?? throw new InvalidOperationException($"No parameter binder found for type '{typeof(T).Name}'. Ensure source generation or reflection extension is used.");

        CachedCrudSql cached = CrudSqlCache.GetSql<T>(dbConnection);

        if (string.IsNullOrEmpty(cached.DeleteSql))
            throw new InvalidOperationException($"Cannot delete entity of type '{typeof(T).Name}': No primary key found.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return await pipeline.ExecuteWithInterceptionAsync(
                cached.DeleteSql,
                entity,
                dbConnection,
                options.CommandType,
                () => DeleteByEntityCoreDirectAsync(dbConnection, entity, cached, binder, options, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        return await DeleteByEntityCoreDirectAsync(dbConnection, entity, cached, binder, options, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<int> DeleteByEntityCoreDirectAsync<T>(DbConnection dbConnection, T entity, CachedCrudSql cached, Action<IDbCommand, T> binder, CommandOptions options, CancellationToken cancellationToken) where T : new()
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
            command.CommandText = cached.DeleteSql;

            // AUD-R35-129: every entry point reports options.CommandType to the interceptor
            // pipeline, and none of the six *Direct methods ever applied it - so a caller passing
            // CommandOptions.AsStoredProcedure() had interceptors and any DiagnosticListener
            // subscriber told the command ran as StoredProcedure while the generated DELETE text
            // ran as Text. AUD-R27-009 closed exactly this on GetCore's by-id cores; DeleteCore is
            // its structural twin on the write side and was not brought along. Guarded by
            // allow-list, not `!= Text`: a `default` CommandOptions<T> carries CommandType 0, which
            // providers reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            command.Transaction = AsyncTransactionValidator.RequireDbTransaction(options.Transaction);

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            binder(command, entity);

            JauntyConfig.Logger?.Invoke(command.CommandText, entity);

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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

    internal static int DeleteByIdSimpleCore<T>(IDbConnection connection, object id, CommandOptions options) where T : new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (string.IsNullOrEmpty(cached.DeleteByIdSql))
            throw new InvalidOperationException($"Cannot delete entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return pipeline.ExecuteWithInterception(
                cached.DeleteByIdSql,
                cached.DescribeIdParameter(id),
                connection,
                options.CommandType,
                () => DeleteByIdSimpleCoreDirect<T>(connection, id, cached, options));
        }

        return DeleteByIdSimpleCoreDirect<T>(connection, id, cached, options);
    }

    private static int DeleteByIdSimpleCoreDirect<T>(IDbConnection connection, object id, CachedCrudSql cached, CommandOptions options) where T : new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed) connection.Open();

            using IDbCommand command = connection.CreateCommand();
            command.CommandText = cached.DeleteByIdSql;

            // AUD-R35-129: every entry point reports options.CommandType to the interceptor
            // pipeline, and none of the six *Direct methods ever applied it - so a caller passing
            // CommandOptions.AsStoredProcedure() had interceptors and any DiagnosticListener
            // subscriber told the command ran as StoredProcedure while the generated DELETE text
            // ran as Text. AUD-R27-009 closed exactly this on GetCore's by-id cores; DeleteCore is
            // its structural twin on the write side and was not brought along. Guarded by
            // allow-list, not `!= Text`: a `default` CommandOptions<T> carries CommandType 0, which
            // providers reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
            // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
            // IDbTransaction through it throws an opaque InvalidCastException. Validate via
            // AsyncTransactionValidator first (mirroring GetByIdSimpleCoreDirect) so an incompatible
            // transaction gets Extrode.Jaunty's clear ArgumentException instead.
            if (options.Transaction is not null)
            {
                command.Transaction = connection is DbConnection
                    ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
                    : options.Transaction;
            }

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddPrimaryKeyParameter(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

            return command.ExecuteNonQuery();
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    internal static async ValueTask<int> DeleteByIdSimpleCoreAsync<T>(DbConnection dbConnection, object id, CommandOptions options, CancellationToken cancellationToken) where T : new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(dbConnection);

        if (string.IsNullOrEmpty(cached.DeleteByIdSql))
            throw new InvalidOperationException($"Cannot delete entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return await pipeline.ExecuteWithInterceptionAsync(
                cached.DeleteByIdSql,
                cached.DescribeIdParameter(id),
                dbConnection,
                options.CommandType,
                () => DeleteByIdSimpleCoreDirectAsync<T>(dbConnection, id, cached, options, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        return await DeleteByIdSimpleCoreDirectAsync<T>(dbConnection, id, cached, options, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<int> DeleteByIdSimpleCoreDirectAsync<T>(DbConnection dbConnection, object id, CachedCrudSql cached, CommandOptions options, CancellationToken cancellationToken) where T : new()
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
            command.CommandText = cached.DeleteByIdSql;

            // AUD-R35-129: every entry point reports options.CommandType to the interceptor
            // pipeline, and none of the six *Direct methods ever applied it - so a caller passing
            // CommandOptions.AsStoredProcedure() had interceptors and any DiagnosticListener
            // subscriber told the command ran as StoredProcedure while the generated DELETE text
            // ran as Text. AUD-R27-009 closed exactly this on GetCore's by-id cores; DeleteCore is
            // its structural twin on the write side and was not brought along. Guarded by
            // allow-list, not `!= Text`: a `default` CommandOptions<T> carries CommandType 0, which
            // providers reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            command.Transaction = AsyncTransactionValidator.RequireDbTransaction(options.Transaction);

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddPrimaryKeyParameter(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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

    internal static int DeleteByIdCore<T, TId>(IDbConnection connection, TId id, CommandOptions options) where T : IEntity<TId>, new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (string.IsNullOrEmpty(cached.DeleteByIdSql))
            throw new InvalidOperationException($"Cannot delete entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return pipeline.ExecuteWithInterception(
                cached.DeleteByIdSql,
                cached.DescribeIdParameter(id),
                connection,
                options.CommandType,
                () => DeleteByIdCoreDirect<T, TId>(connection, id, cached, options));
        }

        return DeleteByIdCoreDirect<T, TId>(connection, id, cached, options);
    }

    private static int DeleteByIdCoreDirect<T, TId>(IDbConnection connection, TId id, CachedCrudSql cached, CommandOptions options) where T : IEntity<TId>, new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;

        try
        {
            if (wasClosed) connection.Open();

            using IDbCommand command = connection.CreateCommand();
            command.CommandText = cached.DeleteByIdSql;

            // AUD-R35-129: every entry point reports options.CommandType to the interceptor
            // pipeline, and none of the six *Direct methods ever applied it - so a caller passing
            // CommandOptions.AsStoredProcedure() had interceptors and any DiagnosticListener
            // subscriber told the command ran as StoredProcedure while the generated DELETE text
            // ran as Text. AUD-R27-009 closed exactly this on GetCore's by-id cores; DeleteCore is
            // its structural twin on the write side and was not brought along. Guarded by
            // allow-list, not `!= Text`: a `default` CommandOptions<T> carries CommandType 0, which
            // providers reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
            // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
            // IDbTransaction through it throws an opaque InvalidCastException. Validate via
            // AsyncTransactionValidator first (mirroring GetByIdSimpleCoreDirect) so an incompatible
            // transaction gets Extrode.Jaunty's clear ArgumentException instead.
            if (options.Transaction is not null)
            {
                command.Transaction = connection is DbConnection
                    ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
                    : options.Transaction;
            }

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddPrimaryKeyParameter(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

            return command.ExecuteNonQuery();
        }
        finally
        {
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    internal static async ValueTask<int> DeleteByIdCoreAsync<T, TId>(DbConnection dbConnection, TId id, CommandOptions options, CancellationToken cancellationToken) where T : IEntity<TId>, new()
    {
        CachedCrudSql cached = CrudSqlCache.GetSql<T>(dbConnection);

        if (string.IsNullOrEmpty(cached.DeleteByIdSql))
            throw new InvalidOperationException($"Cannot delete entity of type '{typeof(T).Name}' by ID: Ensure it has exactly one primary key.");

        // Use InterceptorPipeline if registered, otherwise execute directly - mirrors the
        // established pattern in GetAllCore.cs.
        // One resolution, one read: CommandObservation decides whether anything is watching
        // (interceptor, diagnostics subscriber, or both) and hands back what to route through.
        InterceptorPipeline? pipeline = CommandObservation.Observer;

        if (pipeline is not null)
        {
            return await pipeline.ExecuteWithInterceptionAsync(
                cached.DeleteByIdSql,
                cached.DescribeIdParameter(id),
                dbConnection,
                options.CommandType,
                () => DeleteByIdCoreDirectAsync<T, TId>(dbConnection, id, cached, options, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        return await DeleteByIdCoreDirectAsync<T, TId>(dbConnection, id, cached, options, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<int> DeleteByIdCoreDirectAsync<T, TId>(DbConnection dbConnection, TId id, CachedCrudSql cached, CommandOptions options, CancellationToken cancellationToken) where T : IEntity<TId>, new()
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
            command.CommandText = cached.DeleteByIdSql;

            // AUD-R35-129: every entry point reports options.CommandType to the interceptor
            // pipeline, and none of the six *Direct methods ever applied it - so a caller passing
            // CommandOptions.AsStoredProcedure() had interceptors and any DiagnosticListener
            // subscriber told the command ran as StoredProcedure while the generated DELETE text
            // ran as Text. AUD-R27-009 closed exactly this on GetCore's by-id cores; DeleteCore is
            // its structural twin on the write side and was not brought along. Guarded by
            // allow-list, not `!= Text`: a `default` CommandOptions<T> carries CommandType 0, which
            // providers reject outright.
            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            command.Transaction = AsyncTransactionValidator.RequireDbTransaction(options.Transaction);

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            AddPrimaryKeyParameter(command, cached, id!);

            JauntyConfig.Logger?.Invoke(command.CommandText, cached.DescribeIdParameter(id));

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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

    private static void AddPrimaryKeyParameter(IDbCommand command, CachedCrudSql cached, object id)
    {
        ColumnMetadata primaryKey = cached.Metadata.PrimaryKeys[0];
        IDbDataParameter param = command.CreateParameter();
        param.ParameterName = "@" + PlaceholderName.For(primaryKey.ColumnName);
        param.Value = ParameterBinder.ApplyTypeHandlerIfNeeded(id, primaryKey.Property, primaryKey.EnumStorageOverride) ?? DBNull.Value;
        command.Parameters.Add(param);
    }

    private static void AddPrimaryKeyParameter(DbCommand command, CachedCrudSql cached, object id)
    {
        ColumnMetadata primaryKey = cached.Metadata.PrimaryKeys[0];
        DbParameter param = command.CreateParameter();
        param.ParameterName = "@" + PlaceholderName.For(primaryKey.ColumnName);
        param.Value = ParameterBinder.ApplyTypeHandlerIfNeeded(id, primaryKey.Property, primaryKey.EnumStorageOverride) ?? DBNull.Value;
        command.Parameters.Add(param);
    }
}
