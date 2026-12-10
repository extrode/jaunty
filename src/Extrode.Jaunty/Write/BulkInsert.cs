using System.Data;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Internals.BulkCopy;
using Extrode.Jaunty.Core;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals.Parameters;
using Extrode.Jaunty.Internals;
using Extrode.Jaunty.Internals.Write;
using Extrode.Jaunty.Internals.Read;

namespace Extrode.Jaunty;

public static partial class Jaunty
{
    /// <summary>
    /// Inserts multiple entities into the database in a single transaction.
    /// </summary>
    /// <typeparam name="T">The entity type to insert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the bulk insert against.</param>
    /// <param name="entities">The collection of entities to insert. Must not contain <see langword="null"/> entries.</param>
    /// <returns>
    /// The number of rows inserted, as reported by the provider. A statement for which the provider
    /// reports <c>-1</c> (for example <c>SqlBulkCopy</c>, or SQL Server under
    /// <c>SET NOCOUNT ON</c>) is counted as the number of rows it carried, on every route.
    /// Returns <c>0</c> for an empty collection.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Identity values are populated back onto entities only when the row count and provider
    /// combination routes through the loop-based insert path (one command per entity). The
    /// multi-row VALUES and native bulk-copy paths - used automatically for larger batches on
    /// providers that support them - do not populate identity values, since there is no
    /// provider-agnostic way to map a single "last inserted id" back to individual rows within a
    /// batched or native bulk statement. Callers that need populated IDs should use single-row
    /// <see cref="Insert{T}(IDbConnection, T)"/> in a loop, or query the inserted rows back afterward.
    /// </para>
    /// <para>
    /// <b>Constraints are enforced.</b> Every route this method can take - the loop, the multi-row
    /// VALUES statement and the native bulk-copy path - validates CHECK and FOREIGN KEY constraints.
    /// That was not always true: on SQL Server above
    /// <c>BulkCopyConfiguration.MinimumRowsForNativeBulkCopy</c> this used to route to
    /// <c>SqlBulkCopy</c> without its <c>CheckConstraints</c> option, which bypasses validation by
    /// documented default, so the same call validated at 50 rows and did not at 50,000 (AUD-R26).
    /// Use <see cref="BulkInsertIgnoreConstraints{T}(IDbConnection, IEnumerable{T})"/> to opt out
    /// deliberately, or set <c>BulkCopyConfiguration.DefaultCheckConstraints</c> to
    /// <see langword="false"/> to opt out globally.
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
    /// var products = new List&lt;Product&gt;
    /// {
    ///     new Product { Name = "Widget", Price = 19.99m },
    ///     new Product { Name = "Gadget", Price = 29.99m }
    /// };
    /// 
    /// int inserted = connection.BulkInsert(products);
    /// Console.WriteLine($"Inserted {inserted} products");
    /// </code>
    /// </example>
    public static int BulkInsert<T>(this IDbConnection connection, IEnumerable<T> entities) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entities);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entities is null) throw new ArgumentNullException(nameof(entities));
#endif
        return BulkInsertCore(connection, entities, default, ignoreConstraints: false);
    }

    /// <summary>
    /// Inserts multiple entities into the database in a single transaction with command options.
    /// </summary>
    /// <typeparam name="T">The entity type to insert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the bulk insert against.</param>
    /// <param name="entities">The collection of entities to insert. Must not contain <see langword="null"/> entries.</param>
    /// <param name="options">
    /// Command options for configuring the bulk insert execution. Use
    /// <see cref="CommandOptions.WithTransaction(IDbTransaction)"/> for transactions or
    /// <see cref="CommandOptions.WithTimeout(int)"/> for command timeout.
    /// </param>
    /// <returns>
    /// The number of rows inserted, as reported by the provider. A statement for which the provider
    /// reports <c>-1</c> (for example <c>SqlBulkCopy</c>, or SQL Server under
    /// <c>SET NOCOUNT ON</c>) is counted as the number of rows it carried, on every route.
    /// Returns <c>0</c> for an empty collection.
    /// </returns>
    /// <remarks>
    /// See <see cref="BulkInsert{T}(IDbConnection, IEnumerable{T})"/> for the identity-population
    /// caveat (only the loop-based insert path populates entity IDs back) and for constraint
    /// enforcement, which applies on every route.
    /// </remarks>
    /// <example>
    /// <code>
    /// // Bulk insert inside a caller-owned transaction
    /// using var tx = connection.BeginTransaction();
    /// var products = new List&lt;Product&gt;
    /// {
    ///     new Product { Name = "Widget", Price = 19.99m },
    ///     new Product { Name = "Gadget", Price = 29.99m }
    /// };
    /// 
    /// int inserted = connection.BulkInsert(products, CommandOptions.WithTransaction(tx));
    /// tx.Commit();
    /// </code>
    /// </example>
    public static int BulkInsert<T>(this IDbConnection connection, IEnumerable<T> entities, CommandOptions options) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entities);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entities is null) throw new ArgumentNullException(nameof(entities));
#endif
        return BulkInsertCore(connection, entities, options, ignoreConstraints: false);
    }

    /// <summary>
    /// Inserts multiple entities into the database, bypassing foreign key constraint checks.
    /// </summary>
    /// <typeparam name="T">The entity type to insert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the bulk insert against.</param>
    /// <param name="entities">The collection of entities to insert. Must not contain <see langword="null"/> entries.</param>
    /// <returns>
    /// The number of rows inserted, as reported by the provider. A statement for which the provider
    /// reports <c>-1</c> (for example <c>SqlBulkCopy</c>, or SQL Server under
    /// <c>SET NOCOUNT ON</c>) is counted as the number of rows it carried, on every route.
    /// Returns <c>0</c> for an empty collection.
    /// </returns>
    /// <remarks>
    /// <para>
    /// See <see cref="BulkInsert{T}(IDbConnection, IEnumerable{T})"/> for the identity-population
    /// caveat: only the loop-based insert path populates entity IDs back.
    /// </para>
    /// <para>
    /// On a provider that supports session-level foreign key toggling (PostgreSQL, MySQL, SQLite),
    /// constraints are always bypassed with that toggle and the native bulk-copy path is not used,
    /// whatever the row count. On a provider without it (SQL Server), datasets at or above the
    /// native bulk-copy threshold bypass constraints via the provider's bulk-copy
    /// <c>CheckConstraints</c> option instead; the two mechanisms are not guaranteed to be
    /// equivalent across constraint types. The <see cref="NotSupportedException"/> below only
    /// applies to datasets below that threshold.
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
    /// var products = new List&lt;Product&gt;
    /// {
    ///     new Product { Name = "Widget", Price = 19.99m },
    ///     new Product { Name = "Gadget", Price = 29.99m }
    /// };
    /// 
    /// int inserted = connection.BulkInsertIgnoreConstraints(products);
    /// Console.WriteLine($"Inserted {inserted} products");
    /// </code>
    /// </example>
    /// <exception cref="NotSupportedException">
    /// Thrown if the database provider doesn't support session-level foreign key toggling
    /// (e.g., SQL Server) and the dataset is below the native bulk-copy threshold.
    /// </exception>
    public static int BulkInsertIgnoreConstraints<T>(this IDbConnection connection, IEnumerable<T> entities) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entities);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entities is null) throw new ArgumentNullException(nameof(entities));
#endif
        return BulkInsertIgnoreConstraints(connection, entities, default);
    }

    /// <summary>
    /// Inserts multiple entities into the database, bypassing foreign key constraint checks, with command options.
    /// </summary>
    /// <typeparam name="T">The entity type to insert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the bulk insert against.</param>
    /// <param name="entities">The collection of entities to insert. Must not contain <see langword="null"/> entries.</param>
    /// <param name="options">
    /// Command options for configuring the bulk insert execution. Use
    /// <see cref="CommandOptions.WithTransaction(IDbTransaction)"/> for transactions or
    /// <see cref="CommandOptions.WithTimeout(int)"/> for command timeout.
    /// </param>
    /// <returns>
    /// The number of rows inserted, as reported by the provider. A statement for which the provider
    /// reports <c>-1</c> (for example <c>SqlBulkCopy</c>, or SQL Server under
    /// <c>SET NOCOUNT ON</c>) is counted as the number of rows it carried, on every route.
    /// Returns <c>0</c> for an empty collection.
    /// </returns>
    /// <remarks>
    /// <para>
    /// See <see cref="BulkInsert{T}(IDbConnection, IEnumerable{T})"/> for the identity-population
    /// caveat: only the loop-based insert path populates entity IDs back.
    /// </para>
    /// <para>
    /// On a provider that supports session-level foreign key toggling (PostgreSQL, MySQL, SQLite),
    /// constraints are always bypassed with that toggle and the native bulk-copy path is not used,
    /// whatever the row count. On a provider without it (SQL Server), datasets at or above the
    /// native bulk-copy threshold bypass constraints via the provider's bulk-copy
    /// <c>CheckConstraints</c> option instead; the two mechanisms are not guaranteed to be
    /// equivalent across constraint types. The <see cref="NotSupportedException"/> below only
    /// applies to datasets below that threshold.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// // Bulk insert inside a caller-owned transaction
    /// using var tx = connection.BeginTransaction();
    /// var products = new List&lt;Product&gt;
    /// {
    ///     new Product { Name = "Widget", Price = 19.99m },
    ///     new Product { Name = "Gadget", Price = 29.99m }
    /// };
    /// 
    /// int inserted = connection.BulkInsertIgnoreConstraints(products, CommandOptions.WithTransaction(tx));
    /// tx.Commit();
    /// </code>
    /// </example>
    /// <exception cref="NotSupportedException">
    /// Thrown if the database provider doesn't support session-level foreign key toggling
    /// and the dataset is below the native bulk-copy threshold.
    /// </exception>
    public static int BulkInsertIgnoreConstraints<T>(this IDbConnection connection, IEnumerable<T> entities, CommandOptions options) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entities);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entities is null) throw new ArgumentNullException(nameof(entities));
#endif
        return BulkInsertCore(connection, entities, options, ignoreConstraints: true);
    }

    private static int BulkInsertCore<T>(IDbConnection connection, IEnumerable<T> entities, CommandOptions options, bool ignoreConstraints) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entities);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entities is null) throw new ArgumentNullException(nameof(entities));
#endif

        IList<T> entityList = entities as IList<T> ?? entities.ToList();
        if (entityList.Count == 0)
            return 0;

        BulkEntityValidator.ThrowIfAnyNull(entityList, nameof(entities));
        BulkCommandTypeValidator.ThrowIfNotText(options, "BulkInsert");

        CachedCrudSql cached = CrudSqlCache.GetSql<T>(connection);

        if (string.IsNullOrEmpty(cached.InsertSql))
            throw new InvalidOperationException($"Cannot insert entity of type '{typeof(T).Name}': No insertable columns found.");

        var bulkParameters = new BulkOperationParameters("BulkInsert", typeof(T), entityList.Count);

        // AUD-R26: the whole operation is reported once, not once per statement - a 100,000-row
        // BulkInsert is one logical write, and firing the pipeline per row would both swamp an
        // auditor and cost more than the bulk path saves. The body below is unchanged; it lives in
        // a local function so the transaction, FK-toggle and rollback logic is captured rather than
        // re-threaded through a new signature.

        return CommandObservation.Execute(
            cached.InsertSql,
            bulkParameters,
            connection,
            options.CommandType,
            Body);

        int Body()
        {
            CommandObservation.Log(cached.InsertSql, bulkParameters);

            ISqlDialect dialect = SqlDialectFactory.GetDialect(connection);

            // Check if native bulk copy should be used. This must run before the SupportsForeignKeyToggle
            // guard below: a dialect that supports native bulk copy but not session-level toggling
            // (e.g. SQL Server) bypasses constraints through BulkCopyOptions.CheckConstraints and must
            // still be able to reach the native path.
            //
            // AUD-R42 F30: a dialect that does support session-level toggling (PostgreSQL, MySQL) takes
            // the toggle path for ignoreConstraints at every row count. Their bulk-copy providers do not
            // read CheckConstraints, so routing them native at or above the threshold left foreign keys
            // enforced there while the same call below the threshold bypassed them.
            if (BulkCopyConfiguration.EnableNativeBulkCopy &&
                dialect.SupportsNativeBulkCopy &&
                !(ignoreConstraints && dialect.SupportsForeignKeyToggle) &&
                entityList.Count >= BulkCopyConfiguration.MinimumRowsForNativeBulkCopy)
            {
                IBulkCopyProvider? bulkProvider = dialect.CreateBulkCopyProvider();
                if (bulkProvider != null && bulkProvider.IsSupported)
                {
                    return BulkInsertNativeCore(connection, entityList, cached, bulkProvider, options, ignoreConstraints);
                }
            }

            if (ignoreConstraints && !dialect.SupportsForeignKeyToggle)
                throw new NotSupportedException(
                    $"The database provider ({connection.GetType().Name}) does not support session-level foreign key toggling. " +
                    "Use BulkInsert instead, or disable constraints manually before calling this method.");

            ForeignKeyToggleCoordinator.ValidateTransactionCompatibility(ignoreConstraints, dialect, options.Transaction, connection.GetType().Name);
            bool requiresAutocommit = ForeignKeyToggleCoordinator.RequiresPreTransactionToggle(ignoreConstraints, dialect);

            bool wasClosed = connection.State == ConnectionState.Closed;

            // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
            // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
            // IDbTransaction through it throws an opaque InvalidCastException. Validate via
            // AsyncTransactionValidator first (mirroring InsertCoreDirect) so an incompatible
            // transaction gets Extrode.Jaunty's clear ArgumentException instead.
            IDbTransaction? transaction = connection is System.Data.Common.DbConnection
                ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
                : options.Transaction;
            bool ownTransaction = transaction is null;

            try
            {
                if (wasClosed) connection.Open();

                int totalInserted = 0;

                try
                {
                    // AUD-R34-008: this block used to sit outside this try, so a throw from
                    // BeginTransaction - or from the second disable - skipped the catch below and
                    // left foreign key enforcement off. The outer finally only disposes and closes,
                    // and the connection then goes back to the pool disabled.
                    if (ignoreConstraints && requiresAutocommit)
                        ForeignKeyToggleCoordinator.DisableSync(connection, dialect, null, options.CommandTimeout);

                    if (ownTransaction) transaction = connection.BeginTransaction();

                    if (ignoreConstraints && !requiresAutocommit)
                        ForeignKeyToggleCoordinator.DisableSync(connection, dialect, transaction, options.CommandTimeout);

                    Action<IDataParameterCollection, T>? valueSetter = WriteParameterCache<T>.InsertValueSetter;
                    if (valueSetter == null)
                        throw new InvalidOperationException($"No parameter binder found for type '{typeof(T).Name}'. Ensure source generation or reflection extension is used.");

                    // Multi-row INSERT reduces round-trips for network databases, but hurts
                    // in-process providers like SQLite where parameter object overhead exceeds savings.
                    // SQLite (incl. the Extensions.Reflection wrapper dialect) must take the
                    // prepared-loop path: multi-row VALUES suffers from quadratic parameter
                    // binding in Microsoft.Data.Sqlite, measured ~16x slower (PROD-120).
                    if (dialect.SupportsMultiRowInsert && entityList.Count > 1 && !IsSqliteDialect(dialect))
                    {
                        totalInserted = BulkInsertMultiRow(connection, entityList, cached, dialect, transaction, options);
                    }
                    else
                    {
                        totalInserted = BulkInsertLoop(connection, entityList, cached, transaction, options, valueSetter);
                    }

                    if (ignoreConstraints && !requiresAutocommit)
                        ForeignKeyToggleCoordinator.EnableSync(connection, dialect, transaction, options.CommandTimeout);

                    if (ownTransaction) transaction!.Commit();

                    if (ignoreConstraints && requiresAutocommit)
                        ForeignKeyToggleCoordinator.EnableSync(connection, dialect, null, options.CommandTimeout);

                    return totalInserted;
                }
                catch
                {
                    if (ignoreConstraints && !requiresAutocommit)
                    {
                        try { ForeignKeyToggleCoordinator.EnableSync(connection, dialect, transaction, options.CommandTimeout); }
                        catch { }
                    }

                    if (ownTransaction)
                    {
                        try { transaction?.Rollback(); }
                        catch { /* Best effort - do not mask the original exception */ }
                    }

                    if (ignoreConstraints && requiresAutocommit)
                    {
                        try { ForeignKeyToggleCoordinator.EnableSync(connection, dialect, null, options.CommandTimeout); }
                        catch { }
                    }
                    throw;
                }
            }
            finally
            {
                if (ownTransaction) transaction?.Dispose();
                if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
            }
        }
    }

    /// <summary>
    /// Native bulk copy path: uses database-specific bulk copy APIs (e.g., SqlBulkCopy, NpgsqlBinaryImporter).
    /// Provides 10-100x performance improvement for large datasets (100+ rows).
    /// </summary>
    private static int BulkInsertNativeCore<T>(IDbConnection connection, IList<T> entityList, CachedCrudSql cached, IBulkCopyProvider bulkProvider, CommandOptions options, bool ignoreConstraints) where T : new()
    {
        bool wasClosed = connection.State == ConnectionState.Closed;

        // A DbConnection's IDbCommand.Transaction setter is DbCommand's explicit interface
        // implementation, which casts to DbTransaction internally - assigning a non-DbTransaction
        // IDbTransaction through it throws an opaque InvalidCastException. Validate via
        // AsyncTransactionValidator first (mirroring InsertCoreDirect) so an incompatible
        // transaction gets Extrode.Jaunty's clear ArgumentException instead.
        IDbTransaction? transaction = connection is System.Data.Common.DbConnection
            ? AsyncTransactionValidator.RequireDbTransaction(options.Transaction)
            : options.Transaction;
        bool ownTransaction = transaction is null;

        try
        {
            if (wasClosed) connection.Open();
            if (ownTransaction) transaction = connection.BeginTransaction();

            // Build bulk copy options from CommandOptions
            var bulkOptions = new BulkCopyOptions
            {
                BatchSize = BulkCopyConfiguration.DefaultBatchSize,
                Timeout = options.CommandTimeout ?? BulkCopyConfiguration.DefaultTimeout,
                Transaction = transaction,
                IdentityMode = BulkCopyConfiguration.DefaultIdentityMode,
                CheckConstraints = !ignoreConstraints && BulkCopyConfiguration.DefaultCheckConstraints,
                TableLock = TableLockOption.Default
            };

            int totalInserted = 0;

            try
            {
                // Create EntityDataReader for streaming entity-to-datareader conversion
                using var reader = new EntityDataReader<T>(entityList, cached.Metadata);

                // Execute native bulk copy
                int providerResult = bulkProvider.CopyToServer(connection, cached.Metadata.SchemaName, cached.Metadata.TableName, reader, bulkOptions);

                // Some providers (e.g. SqlBulkCopy) return -1; use entityList.Count as fallback
                totalInserted = providerResult >= 0 ? providerResult : entityList.Count;

                if (ownTransaction) transaction!.Commit();

                return totalInserted;
            }
            catch
            {
                if (ownTransaction)
                {
                    try { transaction?.Rollback(); }
                    catch { /* Best effort - do not mask the original exception */ }
                }
                throw;
            }
        }
        finally
        {
            if (ownTransaction) transaction?.Dispose();
            if (wasClosed && connection.State != ConnectionState.Closed) connection.Close();
        }
    }

    /// <summary>
    /// Multi-row INSERT path: batches entities into INSERT ... VALUES (...), (...), ... statements.
    /// Dramatically reduces round-trips compared to individual INSERTs.
    /// </summary>
    private static int BulkInsertMultiRow<T>(IDbConnection connection, IList<T> entityList, CachedCrudSql cached, ISqlDialect dialect, IDbTransaction? transaction, CommandOptions options) where T : new()
    {
        IReadOnlyList<ColumnMetadata> insertableColumns = cached.Metadata.InsertColumns;
        int colCount = insertableColumns.Count;
        if (colCount == 0) return 0;

        // Compute optimal batch size respecting provider parameter limits
        int maxBatchSize = Math.Min((dialect.MaxParametersPerStatement - 1) / colCount, 1000);
        if (maxBatchSize < 1) maxBatchSize = 1;

        // Use cached compiled property getters for multi-row binding
        Func<T, object?>[] getters = MultiRowInsertCache.GetOrBuildGetters<T>(cached.Metadata);

        string[] parameterStems = MultiRowInsertCache.ParameterStems(insertableColumns);

        int totalInserted = 0;
        int entityCount = entityList.Count;
        int offset = 0;

        while (offset < entityCount)
        {
            int batchSize = Math.Min(maxBatchSize, entityCount - offset);

            string sql = MultiRowInsertCache.GetOrBuild(
                typeof(T), connection.GetType(), batchSize, cached.Metadata, dialect);

            using IDbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;

            if (options.CommandTimeout.HasValue)
                command.CommandTimeout = options.CommandTimeout.Value;

            // Create parameters for all rows in this batch
            for (int row = 0; row < batchSize; row++)
            {
                T entity = entityList[offset + row];
                for (int c = 0; c < colCount; c++)
                {
                    IDbDataParameter p = command.CreateParameter();
                    // Parameter name matches SQL generated in MultiRowInsertCache.Build()
                    p.ParameterName = parameterStems[c] + "_" + row;
                    p.Value = ParameterBinder.ApplyTypeHandlerIfNeeded(getters[c](entity), insertableColumns[c].Property, insertableColumns[c].EnumStorageOverride) ?? DBNull.Value;
                    command.Parameters.Add(p);
                }
            }

            // AUD-R43 F60-3/F60-4: a provider returns -1 under SET NOCOUNT ON. A statement that did
            // not throw inserted every row it carried, so count those - the native path's rule.
            int inserted = command.ExecuteNonQuery();
            totalInserted += inserted >= 0 ? inserted : batchSize;
            offset += batchSize;
        }

        return totalInserted;
    }

    /// <summary>
    /// Loop-based INSERT fallback: executes individual INSERT statements.
    /// Used when multi-row INSERT is not supported or for single entities.
    /// </summary>
    private static int BulkInsertLoop<T>(IDbConnection connection, IList<T> entityList, CachedCrudSql cached, IDbTransaction? transaction, CommandOptions options, Action<IDataParameterCollection, T> valueSetter) where T : new()
    {
        // One command per entity, so - unlike the MultiRow/Native paths - per-row identity
        // retrieval is feasible here: use InsertCommandText (INSERT + identity-retrieval SQL)
        // and ExecuteScalar when the entity has an identity key, mirroring InsertCore's behavior,
        // so BulkInsert populates entity IDs the same way single-row Insert does.
        Action<T, long>? idSetter = cached.HasIdentityKey ? WriteParameterCache<T>.IdSetter : null;

        using IDbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = idSetter is not null ? cached.InsertCommandText : cached.InsertSql;

        if (options.CommandTimeout.HasValue)
            command.CommandTimeout = options.CommandTimeout.Value;

        PrepareInsertParameters(command, cached.Metadata);

        // Set first entity values before Prepare() so providers can infer parameter types.
        // Prepare() is a best-effort optimization; some providers (e.g. SQL Server on .NET Framework)
        // require explicit DbType on all parameters, which we can't guarantee here.
        IDataParameterCollection pCollection = command.Parameters;
        valueSetter(pCollection, entityList[0]);
        try { command.Prepare(); } catch { /* Best effort — not all providers support this */ }

        int totalInserted = ExecuteInsertAndSetId(command, entityList[0], idSetter);

        for (int i = 1; i < entityList.Count; i++)
        {
            valueSetter(pCollection, entityList[i]);
            totalInserted += ExecuteInsertAndSetId(command, entityList[i], idSetter);
        }

        return totalInserted;
    }

    internal static int ExecuteInsertAndSetId<T>(IDbCommand command, T entity, Action<T, long>? idSetter)
    {
        if (idSetter is null)
        {
            // AUD-R43 F60-3/F60-4: -1 under SET NOCOUNT ON. The statement did not throw, so its one
            // row was inserted - the native path's rule.
            int inserted = command.ExecuteNonQuery();
            return inserted >= 0 ? inserted : 1;
        }

        object? result = command.ExecuteScalar();

        // AUD-R26: ScalarConverter pins InvariantCulture; Convert.ToInt64 did not, so a provider
        // that returns the generated key as a string parsed under the host locale. Restructured
        // rather than suppressed with `!` - the compiler cannot see non-nullness through a bool
        // local, and `!` is how the two null-guard defects in this round were introduced.
        if (result is null or DBNull)
            return 0;

        idSetter(entity, ScalarConverter<long>.Convert(result));
        return 1;
    }
    // The name-contains fallback this used to carry was a workaround for the bulk-copy wrapper
    // (SQLiteDialectWithBulkCopy) not deriving from SQLiteDialect. SqlDialectFactory.Unwrap now
    // exposes the decorated dialect directly, so the engine test is exact rather than by-name -
    // which also stops a third-party dialect merely *named* "...SQLite..." from being routed here.
    private static bool IsSqliteDialect(ISqlDialect dialect)
        => SqlDialectFactory.Unwrap(dialect) is SQLiteDialect;
}
