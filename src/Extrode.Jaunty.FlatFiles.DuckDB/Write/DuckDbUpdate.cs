using System.Linq.Expressions;

using DuckDB.NET.Data;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.FlatFiles.DuckDB.Internals;
using Extrode.Jaunty.FlatFiles.Interfaces;

namespace Extrode.Jaunty.FlatFiles.DuckDB;

public sealed partial class DuckDb
{
    /// <inheritdoc />
    public int Update<T>(Expression<Func<T, bool>> predicate, Expression<Func<T, object>> column, object value) where T : class, new()
    {
        return UpdateCore(predicate, column, value, default);
    }

    /// <inheritdoc />
    public int Update<T>(Expression<Func<T, bool>> predicate, Expression<Func<T, object>> column, object value, CommandOptions options) where T : class, new()
    {
        return UpdateCore(predicate, column, value, options);
    }

    private int UpdateCore<T>(Expression<Func<T, bool>> predicate, Expression<Func<T, object>> column, object value, CommandOptions options) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(column);

        IFileSource source = GetSourceOrThrow<T>();

        var columnName = ExpressionTranslator.ResolveColumnName(column);

        var setParam = new DuckDBParameter { Value = ExpressionTranslator.ToStoredSetValue(column, value) ?? DBNull.Value };
        (string whereSql, List<DuckDBParameter> whereParams) = ExpressionTranslator.Translate<T>(predicate, paramOffset: 1);

        // AUD-R41 F15: promoted only once the column and predicate have translated, so a rejected
        // Update leaves the source a live view rather than a committed in-memory snapshot.
        TablePromoter.EnsurePromotedToTable(_connection, source, _dialect, options.Transaction);

        var allParams = new List<DuckDBParameter>(whereParams.Count + 1) { setParam };
        allParams.AddRange(whereParams);

        var sql = $"UPDATE {_dialect.EscapeTableName(null, source.TableName)} SET {_dialect.EscapeColumnName(columnName)} = $1 WHERE {whereSql}";
        var result = NonQueryExecutor.Execute(_connection, sql, allParams, options);

        if (result > 0) _modified.TryAdd(typeof(T), true);
        return result;
    }
}