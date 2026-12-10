using System.Data;
using System.Data.Common;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Internals;
using Extrode.Jaunty.Internals.Write;

namespace Extrode.Jaunty;

public static partial class Jaunty
{
    /// <summary>
    /// Asynchronously performs an upsert (INSERT or UPDATE) operation on an entity.
    /// </summary>
    /// <typeparam name="T">The entity type to upsert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the upsert against. Must be a <see cref="DbConnection"/>.</param>
    /// <param name="entity">
    /// The entity instance to upsert. The primary key property determines whether to insert or update:
    /// <list type="bullet">
    /// <item><description>If a row with the primary key exists, it is <strong>updated</strong></description></item>
    /// <item><description>If no row with the primary key exists, a new row is <strong>inserted</strong></description></item>
    /// </list>
    /// </param>
    /// <param name="cancellationToken">
    /// A token to cancel the asynchronous operation. Defaults to <see cref="CancellationToken.None"/>.
    /// </param>
    /// <returns>
    /// A task containing the number of affected rows. Typically <c>1</c> for either insert or update
    /// operations, except MySQL/MariaDB, which reports <c>0</c> on a key-only entity's conflict path
    /// (the generated <c>ON DUPLICATE KEY UPDATE key = key</c> is a no-op the driver does not count as
    /// an affected row unless the client requests found-rows).
    /// On MySQL/MariaDB an update that changes the existing row reports <c>2</c>: the server counts
    /// <c>ON DUPLICATE KEY UPDATE</c> as two affected rows (1 for an insert, 2 for a changed row).
    /// </returns>
    /// <remarks>
    /// <para>
    /// An upsert (also known as MERGE or INSERT ... ON CONFLICT) is a database operation that combines 
    /// INSERT and UPDATE. It's useful when you want to ensure a record exists with specific values, 
    /// regardless of whether it already exists.
    /// </para>
    /// <para>
    /// <strong>Requirements:</strong>
    /// </para>
    /// <list type="bullet">
    /// <item><description>The entity must have a primary key defined</description></item>
    /// <item><description>The database dialect must support upsert operations</description></item>
    /// </list>
    /// <para>
    /// <strong>Database-generated keys:</strong> when the key is an identity or otherwise
    /// database-generated column, a key that matches a row updates it, and any other key value
    /// (including an unset <c>0</c>) inserts a new row whose key the database assigns. The new key
    /// is not written back to the entity; use <c>Insert</c> when you need it. A key that matches no
    /// row always inserts, so two calls with an unset key create two rows. On dialects without
    /// MERGE this runs as an UPDATE followed by a guarded INSERT in one command.
    /// </para>
    /// <para>
    /// The pair is always atomic, so a concurrent DELETE of the row cannot slip between the two
    /// statements and bring it back under a new key. SQL Server's MERGE is one statement, and
    /// PostgreSQL runs the command as one implicit transaction. On MySQL/MariaDB, SQLite and DuckDB,
    /// where each statement would commit on its own, Jaunty begins a transaction around the pair
    /// when you pass none, and commits it before returning. Pass a transaction through
    /// <see cref="CommandOptions"/> to make the upsert part of a larger unit of work; Jaunty then
    /// uses yours and neither commits nor rolls it back.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// public class Product
    /// {
    ///     public int Id { get; set; }
    ///     public string Name { get; set; }
    ///     public decimal Price { get; set; }
    /// }
    /// 
    /// // Async upsert a product
    /// var product = new Product { Id = 1, Name = "Widget", Price = 19.99m };
    /// int affected = await connection.UpsertAsync(product);
    /// 
    /// // First call: inserts the product (affected = 1)
    /// // Second call with same Id: updates the product (affected = 1; 2 on MySQL/MariaDB)
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the connection is not a <see cref="DbConnection"/>, if the entity has no primary key, 
    /// if the database dialect doesn't support upsert operations, or if no upsertable columns are found.
    /// </exception>
    /// <seealso cref="UpsertAsync{T}(IDbConnection, T, CommandOptions, CancellationToken)"/>
    /// <seealso cref="Upsert{T}(IDbConnection, T)"/>
    /// <seealso cref="InsertAsync{T}(IDbConnection, T, CancellationToken)"/>
    /// <seealso cref="UpdateAsync{T}(IDbConnection, T, CancellationToken)"/>
    public static ValueTask<int> UpsertAsync<T>(this IDbConnection connection, T entity, CancellationToken cancellationToken = default) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entity);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entity is null) throw new ArgumentNullException(nameof(entity));
#endif
        return connection is not DbConnection dbConnection
            ? throw new InvalidOperationException("Async connection requires a DbConnection or its subclass")
            : UpsertCoreAsync(dbConnection, entity, default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously performs an upsert (INSERT or UPDATE) operation on an entity with command options.
    /// </summary>
    /// <typeparam name="T">The entity type to upsert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the upsert against. Must be a <see cref="DbConnection"/>.</param>
    /// <param name="entity">The entity instance to upsert.</param>
    /// <param name="options">
    /// Command options for configuring the upsert execution. Use 
    /// <see cref="CommandOptions{T}.WithTransaction(IDbTransaction)"/> for transactions or
    /// <see cref="CommandOptions{T}.WithTimeout(int)"/> for command timeout.
    /// </param>
    /// <param name="cancellationToken">
    /// A token to cancel the asynchronous operation. Defaults to <see cref="CancellationToken.None"/>.
    /// </param>
    /// <returns>
    /// A task containing the number of affected rows. Typically <c>1</c> for either insert or update
    /// operations, except MySQL/MariaDB, which reports <c>0</c> on a key-only entity's conflict path
    /// (the generated <c>ON DUPLICATE KEY UPDATE key = key</c> is a no-op the driver does not count as
    /// an affected row unless the client requests found-rows).
    /// On MySQL/MariaDB an update that changes the existing row reports <c>2</c>: the server counts
    /// <c>ON DUPLICATE KEY UPDATE</c> as two affected rows (1 for an insert, 2 for a changed row).
    /// </returns>
    /// <remarks>
    /// <para>
    /// Use this overload when you need to execute the upsert within a transaction or with a specific timeout.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// // Async upsert with transaction
    /// using var tx = connection.BeginTransaction();
    /// var product = new Product { Id = 1, Name = "Widget", Price = 19.99m };
    /// int affected = await connection.UpsertAsync(product, CommandOptions.WithTransaction(tx));
    /// tx.Commit();
    /// 
    /// // Async upsert with timeout
    /// var product = new Product { Id = 1, Name = "Widget", Price = 19.99m };
    /// int affected = await connection.UpsertAsync(
    ///     product, 
    ///     CommandOptions.WithTimeout(30));
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the connection is not a <see cref="DbConnection"/>, if the entity has no primary key, 
    /// if the database dialect doesn't support upsert operations, or if no upsertable columns are found.
    /// </exception>
    /// <seealso cref="CommandOptions{T}"/>
    /// <seealso cref="UpsertAsync{T}(IDbConnection, T, CancellationToken)"/>
    /// <seealso cref="Upsert{T}(IDbConnection, T, CommandOptions)"/>
    public static ValueTask<int> UpsertAsync<T>(this IDbConnection connection, T entity, CommandOptions options, CancellationToken cancellationToken = default) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entity);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entity is null) throw new ArgumentNullException(nameof(entity));
#endif
        return connection is not DbConnection dbConnection
            ? throw new InvalidOperationException("Async connection requires a DbConnection or its subclass")
            : UpsertCoreAsync(dbConnection, entity, options, cancellationToken);
    }

    private static ValueTask<int> UpsertCoreAsync<T>(DbConnection connection, T entity, CommandOptions options, CancellationToken cancellationToken) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entity);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entity is null) throw new ArgumentNullException(nameof(entity));
#endif

        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (!cached.SupportsUpsert)
            throw new InvalidOperationException($"The database dialect does not support upsert operations.");

        if (string.IsNullOrEmpty(cached.UpsertSql))
            throw new InvalidOperationException($"Cannot upsert entity of type '{typeof(T).Name}': No primary key found or no upsertable columns.");

        // AUD-R26 - see the comment on the synchronous UpsertCore.
        return CommandObservation.ExecuteAsync(
            cached.UpsertSql,
            entity,
            connection,
            options.CommandType,
            () => UpsertCoreDirectAsync(connection, entity, cached, options, cancellationToken),
            cancellationToken);
    }

    private static async ValueTask<int> UpsertCoreDirectAsync<T>(DbConnection connection, T entity, CachedCrudSql cached, CommandOptions options, CancellationToken cancellationToken) where T : new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;
        DbTransaction? ownTransaction = null;

        try
        {
            if (wasClosed)
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            if (options.Transaction is null && cached.UpsertNeedsOwnTransaction)
                ownTransaction = await UpsertOwnTransaction.TryBeginAsync(connection, cancellationToken).ConfigureAwait(false);

#if NET8_0_OR_GREATER
            DbCommand command = connection.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
#else
            using DbCommand command = connection.CreateCommand();
#endif

            command.CommandText = cached.UpsertSql;

            if (options.CommandType is CommandType.StoredProcedure or CommandType.TableDirect)
                command.CommandType = options.CommandType;

            command.Transaction = AsyncTransactionValidator.RequireDbTransaction(options.Transaction) ?? ownTransaction;

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            // Bind parameters from entity properties
            BindUpsertParameters(command, entity, cached.Metadata);

            CommandObservation.Log(command.CommandText, entity);

            int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // AUD-R42 F32: the statement has run, so the write is done. Committing with the caller's
            // token let a cancellation that arrived after it throw OperationCanceledException, and the
            // catch below then committed anyway - a finished write reported as cancelled, which invites
            // a retry that inserts a second row for a database-generated key. Same rule as
            // BulkUpdateAsync's post-commit step.
            if (ownTransaction is not null)
                await UpsertOwnTransaction.CommitAsync(ownTransaction, CancellationToken.None).ConfigureAwait(false);
            return affected;
        }
        catch
        {
            await UpsertOwnTransaction.CommitAfterFailureAsync(ownTransaction).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (ownTransaction is not null)
            {
#if NET8_0_OR_GREATER
                await ownTransaction.DisposeAsync().ConfigureAwait(false);
#else
                ownTransaction.Dispose();
#endif
            }

            if (wasClosed && connection.State != ConnectionState.Closed)
            {
#if NET8_0_OR_GREATER
                await connection.CloseAsync().ConfigureAwait(false);
#else
                await Task.Run(() => connection.Close()).ConfigureAwait(false);
#endif
            }
        }
    }
}
