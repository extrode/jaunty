using System.Linq.Expressions;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.FlatFiles.DuckDB.Internals;
using Extrode.Jaunty.FlatFiles.Interfaces;

namespace Extrode.Jaunty.FlatFiles.DuckDB;

public sealed partial class DuckDb
{
    /// <inheritdoc />
    public async ValueTask<int> DeleteAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class, new()
    {
        return await DeleteCoreAsync(predicate, default, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<int> DeleteAsync<T>(Expression<Func<T, bool>> predicate, CommandOptions options, CancellationToken cancellationToken = default) where T : class, new()
    {
        return await DeleteCoreAsync(predicate, options, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<int> DeleteCoreAsync<T>(Expression<Func<T, bool>> predicate, CommandOptions options, CancellationToken cancellationToken) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(predicate);

        IFileSource source = GetSourceOrThrow<T>();
        (string whereSql, List<global::DuckDB.NET.Data.DuckDBParameter> whereParams) = ExpressionTranslator.Translate<T>(predicate);

        // AUD-R41 F15: promoted only once the predicate has translated, so a rejected Delete
        // leaves the source a live view rather than a committed in-memory snapshot.
        await TablePromoter.EnsurePromotedToTableAsync(_connection, source, _dialect, cancellationToken, options.Transaction).ConfigureAwait(false);

        var sql = $"DELETE FROM {_dialect.EscapeTableName(null, source.TableName)} WHERE {whereSql}";
        var result = await NonQueryExecutor.ExecuteAsync(_connection, sql, whereParams, options, cancellationToken).ConfigureAwait(false);

        if (result > 0) _modified.TryAdd(typeof(T), true);
        return result;
    }
}