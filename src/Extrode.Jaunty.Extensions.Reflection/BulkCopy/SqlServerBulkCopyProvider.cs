using System;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Extrode.Jaunty.Configuration;

namespace Extrode.Jaunty.Extensions.Reflection.BulkCopy;

/// <summary>
/// SQL Server bulk copy provider using SqlBulkCopy via reflection.
/// Uses reflection to avoid hard dependency on Microsoft.Data.SqlClient or System.Data.SqlClient.
/// </summary>
internal sealed class SqlServerBulkCopyProvider : IBulkCopyProvider
{
    /// <summary>
    /// Where each SqlClient type is looked for, in order. System.Data.SqlClient lives in its own
    /// assembly on .NET Core (the NuGet package) but in the in-box System.Data on .NET Framework,
    /// so both names are tried.
    /// </summary>
    internal static readonly (string Namespace, string Assembly)[] Candidates =
    [
        ("Microsoft.Data.SqlClient", "Microsoft.Data.SqlClient"),
        ("System.Data.SqlClient", "System.Data.SqlClient"),
        ("System.Data.SqlClient", "System.Data"),
    ];

    private static readonly Type? SqlBulkCopyType = ResolveSqlClientType("SqlBulkCopy");

    private static readonly Type? SqlBulkCopyOptionsType = ResolveSqlClientType("SqlBulkCopyOptions");

    private static readonly Type? SqlConnectionType = ResolveSqlClientType("SqlConnection");

    private static readonly Type? SqlTransactionType = ResolveSqlClientType("SqlTransaction");

    private static Type? ResolveSqlClientType(string name)
    {
        foreach ((string ns, string assembly) in Candidates)
        {
            // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
            if (Type.GetType(ns + "." + name + ", " + assembly) is { } type)
                return type;
        }
        return null;
    }

    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly PropertyInfo? RowsCopiedProperty = SqlBulkCopyType?.GetProperty("RowsCopied");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly PropertyInfo? BatchSizeProperty = SqlBulkCopyType?.GetProperty("BatchSize");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly PropertyInfo? BulkCopyTimeoutProperty = SqlBulkCopyType?.GetProperty("BulkCopyTimeout");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly PropertyInfo? DestinationTableNameProperty = SqlBulkCopyType?.GetProperty("DestinationTableName");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly PropertyInfo? ColumnMappingsProperty = SqlBulkCopyType?.GetProperty("ColumnMappings");

    // AUD-R25: BulkCopyOptions.EnableStreaming is public, defaults to true and is documented as
    // "rows are streamed to the database without buffering", but no provider read it - setting it
    // to false changed nothing. On SQL Server it maps directly onto SqlBulkCopy.EnableStreaming,
    // which this provider never set despite reflecting over five other SqlBulkCopy properties.
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly PropertyInfo? EnableStreamingProperty = SqlBulkCopyType?.GetProperty("EnableStreaming");
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly MethodInfo? ColumnMappingsAddMethod = ColumnMappingsProperty?.PropertyType.GetMethod("Add", [typeof(string), typeof(string)]);
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly MethodInfo? WriteToServerMethod = SqlBulkCopyType?.GetMethod("WriteToServer", [typeof(IDataReader)]);
    // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
    private static readonly MethodInfo? WriteToServerAsyncMethod = SqlBulkCopyType?.GetMethod("WriteToServerAsync", [typeof(IDataReader), typeof(CancellationToken)]);

    /// <summary>
    /// True when every reflected member both copy paths require resolved.
    /// </summary>
    /// <remarks>
    /// AUD-R35-219. This used to test <c>SqlBulkCopyType</c> alone, while the copy methods go on to
    /// demand <c>SqlConnectionType</c>, a <c>WriteToServer</c>/<c>WriteToServerAsync</c> method and -
    /// via <c>MapBulkCopyOptions</c> - <c>SqlBulkCopyOptionsType</c>. So the property could answer
    /// true and the copy still throw, which is the one thing it exists to let callers avoid:
    /// <c>BulkInsert</c> gates on it before committing to the native path and does not fall back to
    /// the loop path afterwards. <c>PostgreSqlBulkCopyProvider.IsSupported</c> already conjoins both
    /// types it needs. The two <c>WriteToServer</c> forms are OR-ed rather than AND-ed because
    /// <c>CopyToServerAsync</c> deliberately falls back to the synchronous one; the residual case -
    /// only the async form resolving, which no shipped SqlClient does - would still throw from the
    /// synchronous <c>CopyToServer</c>, and requiring both here would instead report unsupported on
    /// a client where copying works.
    /// </remarks>
    public bool IsSupported =>
        AreMembersResolved(SqlBulkCopyType, SqlBulkCopyOptionsType, SqlConnectionType, WriteToServerMethod, WriteToServerAsyncMethod);

    /// <summary>
    /// The predicate behind <see cref="IsSupported"/>, taking its inputs as parameters so the
    /// unresolved cases can be tested - the static fields resolve or not once per process, and on a
    /// machine with SqlClient installed they always resolve.
    /// </summary>
    internal static bool AreMembersResolved(Type? bulkCopyType, Type? bulkCopyOptionsType, Type? connectionType, MethodInfo? writeToServer, MethodInfo? writeToServerAsync)
        => bulkCopyType != null
            && bulkCopyOptionsType != null
            && connectionType != null
            && (writeToServer != null || writeToServerAsync != null);

    /// <inheritdoc/>
    public int CopyToServer(IDbConnection connection, string? schemaName, string tableName, IDataReader data, BulkCopyOptions options)
        => ReflectedCall.Unwrapped(() => CopyToServerCore(connection, schemaName, tableName, data, options));

    private static int CopyToServerCore(IDbConnection connection, string? schemaName, string tableName, IDataReader data, BulkCopyOptions options)
    {
        if (SqlBulkCopyType == null)
            throw new InvalidOperationException("SqlBulkCopy is not available. Ensure Microsoft.Data.SqlClient or System.Data.SqlClient is installed.");

        // AUD-R41 F04: a decorated SqlConnection (MiniProfiler and the like) resolves to this
        // provider through the dialect factory's look-through, so the copy looks through it too.
        if (SqlConnectionType == null || global::Extrode.Jaunty.Dialects.SqlDialectFactory.FindProviderConnection(connection, SqlConnectionType) is not DbConnection sqlConnection)
            throw new ArgumentException("Connection must be a SqlConnection.", nameof(connection));

        if (WriteToServerMethod == null)
            throw new InvalidOperationException("SqlBulkCopy.WriteToServer could not be resolved via reflection.");

        IDbTransaction? sqlTransaction = ValidateTransaction(options.Transaction);

        // Create SqlBulkCopy — constructor is always (SqlConnection, SqlBulkCopyOptions, SqlTransaction?)
        object? bulkCopyOptions = MapBulkCopyOptions(options);
        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
        object? bulkCopy = Activator.CreateInstance(SqlBulkCopyType, sqlConnection, bulkCopyOptions, sqlTransaction) ?? throw new InvalidOperationException("Failed to create SqlBulkCopy instance.");

        try
        {
            BatchSizeProperty?.SetValue(bulkCopy, options.BatchSize);
            BulkCopyTimeoutProperty?.SetValue(bulkCopy, options.Timeout);
            EnableStreamingProperty?.SetValue(bulkCopy, options.EnableStreaming);
            DestinationTableNameProperty?.SetValue(bulkCopy, QualifyTableName(schemaName, tableName));
            ApplyColumnMappings(bulkCopy, data);

            WriteToServerMethod.Invoke(bulkCopy, new object[] { data });

            return RowsCopiedProperty != null ? (int)RowsCopiedProperty.GetValue(bulkCopy)! : -1;
        }
        finally
        {
            (bulkCopy as IDisposable)?.Dispose();
        }
    }

    /// <inheritdoc/>
    public ValueTask<int> CopyToServerAsync(DbConnection connection, string? schemaName, string tableName, IDataReader data, BulkCopyOptions options, CancellationToken cancellationToken)
        => ReflectedCall.UnwrappedAsync(() => CopyToServerAsyncCore(connection, schemaName, tableName, data, options, cancellationToken));

    private static async ValueTask<int> CopyToServerAsyncCore(DbConnection connection, string? schemaName, string tableName, IDataReader data, BulkCopyOptions options, CancellationToken cancellationToken)
    {
        if (SqlBulkCopyType == null)
            throw new InvalidOperationException("SqlBulkCopy is not available. Ensure Microsoft.Data.SqlClient or System.Data.SqlClient is installed.");

        // AUD-R41 F04: see CopyToServerCore.
        if (SqlConnectionType == null || global::Extrode.Jaunty.Dialects.SqlDialectFactory.FindProviderConnection(connection, SqlConnectionType) is not DbConnection sqlConnection)
            throw new ArgumentException("Connection must be a SqlConnection.", nameof(connection));

        if (WriteToServerAsyncMethod == null && WriteToServerMethod == null)
            throw new InvalidOperationException("SqlBulkCopy.WriteToServer/WriteToServerAsync could not be resolved via reflection.");

        IDbTransaction? sqlTransaction = ValidateTransaction(options.Transaction);

        // Create SqlBulkCopy — constructor is always (SqlConnection, SqlBulkCopyOptions, SqlTransaction?)
        object? bulkCopyOptions = MapBulkCopyOptions(options);
        // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
        object? bulkCopy = Activator.CreateInstance(SqlBulkCopyType, sqlConnection, bulkCopyOptions, sqlTransaction) ?? throw new InvalidOperationException("Failed to create SqlBulkCopy instance.");

        try
        {
            BatchSizeProperty?.SetValue(bulkCopy, options.BatchSize);
            BulkCopyTimeoutProperty?.SetValue(bulkCopy, options.Timeout);
            EnableStreamingProperty?.SetValue(bulkCopy, options.EnableStreaming);
            DestinationTableNameProperty?.SetValue(bulkCopy, QualifyTableName(schemaName, tableName));
            ApplyColumnMappings(bulkCopy, data);

            if (WriteToServerAsyncMethod != null)
                await ((Task)WriteToServerAsyncMethod.Invoke(bulkCopy, new object[] { data, cancellationToken })!).ConfigureAwait(false);
            else
                WriteToServerMethod!.Invoke(bulkCopy, [data]);

            return RowsCopiedProperty != null ? (int)RowsCopiedProperty.GetValue(bulkCopy)! : -1;
        }
        finally
        {
            (bulkCopy as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Validates that an external transaction is a SqlTransaction before it reaches
    /// <see cref="Activator.CreateInstance(Type, object[])"/>. Without this a transaction from a
    /// different provider surfaces as an opaque reflection MissingMethodException/
    /// TargetInvocationException instead of naming the actual problem, unlike the
    /// connection-type mismatch a few lines above.
    /// </summary>
    /// <remarks>
    /// AUD-R42 F03: returns the <c>SqlTransaction</c> to hand to SqlBulkCopy. On a decorated
    /// connection (MiniProfiler and the like) <c>BulkInsert</c> always passes the decorator's
    /// transaction, so the copy looks through it the way it looks through the connection.
    /// </remarks>
    private static IDbTransaction? ValidateTransaction(IDbTransaction? transaction)
    {
        if (transaction is null)
            return null;

        // If the SqlTransaction type itself can't be resolved, SqlBulkCopyType would have been
        // null too and the caller has already thrown - but stay silent rather than reject a
        // legitimate transaction on a type we simply couldn't look up.
        if (SqlTransactionType == null)
            return transaction;

        IDbTransaction current = transaction;
        for (int depth = 0; depth < MaxTransactionDecoratorDepth; depth++)
        {
            if (SqlTransactionType.IsInstanceOfType(current))
                return current;

            if (FindInnerTransaction(current) is not { } inner || ReferenceEquals(inner, current))
                break;

            current = inner;
        }

        throw new ArgumentException(
            $"BulkCopyOptions.Transaction must be a SqlTransaction, but was {transaction.GetType().FullName}.",
            nameof(transaction));
    }

    private const int MaxTransactionDecoratorDepth = 8;

    /// <summary>Property names transaction decorators conventionally expose their inner transaction under.</summary>
    private static readonly string[] InnerTransactionPropertyNames =
    [
        "WrappedTransaction",   // MiniProfiler ProfiledDbTransaction
        "InnerTransaction",
        "UnderlyingTransaction",
        "BaseTransaction",
        "Inner",
    ];

    private static IDbTransaction? FindInnerTransaction(IDbTransaction transaction)
    {
        foreach (string name in InnerTransactionPropertyNames)
        {
            // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); best-effort probe on a caller-supplied transaction decorator, a missing property just ends the look-through.
            PropertyInfo? property = transaction.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property is null || !property.CanRead || property.GetIndexParameters().Length > 0
                || !typeof(IDbTransaction).IsAssignableFrom(property.PropertyType))
                continue;

            return property.GetValue(transaction) as IDbTransaction;
        }

        return null;
    }

    /// <summary>
    /// Combines schema and table into the "schema.table" form SqlBulkCopy.DestinationTableName
    /// accepts natively. Validated (not escaped) the same way MySqlBulkCopyProvider and
    /// PostgreSqlBulkCopyProvider validate their table/schema names, so a malformed or malicious
    /// name is rejected up front rather than passed through to SqlBulkCopy's own resolution.
    /// </summary>
    private static string QualifyTableName(string? schemaName, string tableName)
    {
        global::Extrode.Jaunty.Dialects.SqlIdentifierValidator.Validate(tableName, nameof(tableName), global::Extrode.Jaunty.Dialects.SqlIdentifierFlavor.SqlServer);
        if (schemaName is null || schemaName.Length == 0)
            return tableName;

        global::Extrode.Jaunty.Dialects.SqlIdentifierValidator.Validate(schemaName, nameof(schemaName), global::Extrode.Jaunty.Dialects.SqlIdentifierFlavor.SqlServer);
        return $"{schemaName}.{tableName}";
    }

    /// <summary>
    /// Maps each source column to the same-named destination column.
    /// SqlBulkCopy maps by ordinal when no mappings are set, which breaks when the
    /// destination table has columns absent from the source (e.g. an IDENTITY key).
    /// </summary>
    private static void ApplyColumnMappings(object bulkCopy, IDataReader data)
    {
        if (ColumnMappingsProperty == null || ColumnMappingsAddMethod == null)
            return;

        object? mappings = ColumnMappingsProperty.GetValue(bulkCopy);
        if (mappings == null)
            return;

        for (int i = 0; i < data.FieldCount; i++)
        {
            string name = data.GetName(i);
            ColumnMappingsAddMethod.Invoke(mappings, [name, name]);
        }
    }

    /// <summary>
    /// Maps BulkCopyOptions to SqlBulkCopyOptions using reflection.
    /// </summary>
    private static object MapBulkCopyOptions(BulkCopyOptions options)
    {
        if (SqlBulkCopyOptionsType == null)
            throw new InvalidOperationException("SqlBulkCopyOptions could not be resolved via reflection.");

        int result = 0;

        // Map TableLock option
        if (options.TableLock == TableLockOption.BulkLock)
        {
            // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
            object? tableLockValue = SqlBulkCopyOptionsType.GetField("TableLock")?.GetValue(null);
            if (tableLockValue != null)
                result |= (int)tableLockValue;
        }

        // Map IdentityMode option
        if (options.IdentityMode == BulkCopyIdentityMode.KeepIdentity)
        {
            // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
            object? keepIdentityValue = SqlBulkCopyOptionsType.GetField("KeepIdentity")?.GetValue(null);
            if (keepIdentityValue != null)
                result |= (int)keepIdentityValue;
        }

        // Map CheckConstraints option
        if (options.CheckConstraints)
        {
            // AOT-SAFE: Extensions.Reflection is never published NativeAOT (consumers opt out by referencing it); late-bound SqlClient bulk-copy API, null and unused when SqlClient is absent.
            object? checkConstraintsValue = SqlBulkCopyOptionsType.GetField("CheckConstraints")?.GetValue(null);
            if (checkConstraintsValue != null)
                result |= (int)checkConstraintsValue;
        }

        // A boxed Int32 does not bind to the SqlBulkCopyOptions constructor parameter
        // (Activator throws MissingMethodException); box the actual enum value instead.
        return Enum.ToObject(SqlBulkCopyOptionsType, result);
    }

}