using System.Diagnostics.CodeAnalysis;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Text;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Fluent.Expressions;
using Extrode.Jaunty.Fluent.Internals;
using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty.Fluent;

/// <summary>
/// Query builder for grouped 4-way joined queries. Implements IGroupedJoinedQuery4. Sibling
/// to GroupedJoinedQueryBuilder for the 4-entity case - reuses the parent JoinedQuery4Builder
/// (and, through its parent chain, the root JoinedQueryBuilder's) already-accumulated
/// join/WHERE state.
/// </summary>
internal sealed class GroupedJoinedQueryBuilder4<T1, T2, T3, T4, TKey> : IGroupedJoinedQuery4<T1, T2, T3, T4, TKey>
    where T1 : new()
    where T2 : new()
    where T3 : new()
    where T4 : new()
{
    private readonly JoinedQuery4Builder<T1, T2, T3, T4> _parent;
    private readonly EntityMetadata[] _metadata;
    private readonly JoinedGroupByExpressionVisitor _visitor;
    private readonly List<string> _havingConditions = [];

    internal GroupedJoinedQueryBuilder4(JoinedQuery4Builder<T1, T2, T3, T4> parent, Expression<Func<T1, T2, T3, T4, TKey>> keySelector)
    {
        _parent = parent;
        _metadata =
        [
            FluentMetadataCache.GetMetadata<T1>(),
            FluentMetadataCache.GetMetadata<T2>(),
            FluentMetadataCache.GetMetadata<T3>(),
            FluentMetadataCache.GetMetadata<T4>()
        ];

        JoinedQueryBuilder<T1, T2> root = _parent._parent._parent;
        // AUD-R35-015: see GroupedJoinTablePrefixes.Resolve.
        string[] tablePrefixes =
        [
            GroupedJoinTablePrefixes.Resolve(root.Dialect, root.FromAlias, _metadata[0]),
            GroupedJoinTablePrefixes.Resolve(root.Dialect, root.Joins[0].Alias, _metadata[1]),
            GroupedJoinTablePrefixes.Resolve(root.Dialect, root.Joins[1].Alias, _metadata[2]),
            GroupedJoinTablePrefixes.Resolve(root.Dialect, root.Joins[2].Alias, _metadata[3]),
        ];
        CachedDialectMetadata[] cachedMetadata =
        [
            FluentMetadataCache.GetForDialect<T1>(root.Dialect),
            FluentMetadataCache.GetForDialect<T2>(root.Dialect),
            FluentMetadataCache.GetForDialect<T3>(root.Dialect),
            FluentMetadataCache.GetForDialect<T4>(root.Dialect)
        ];
        _visitor = new JoinedGroupByExpressionVisitor(root.Dialect, cachedMetadata, tablePrefixes, keySelector);
    }

    public IGroupedJoinedQuery4<T1, T2, T3, T4, TKey> Having(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, bool>> predicate)
    {
        // AUD-R35-016: see JoinedGroupByExpressionVisitor.AddHavingParameter.
        _havingConditions.Add(_visitor.TranslateHavingPredicate(predicate, _parent._parent._parent.GetParameters()));
        return this;
    }

    public List<TResult> Select<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, TResult>> selector)
        => Select(selector, default);

    public List<TResult> Select<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, TResult>> selector, CommandOptions options)
    {
        var sql = BuildSelectSql(selector, out string[] aliases);
        return ExecuteQuery<TResult>(sql, aliases, options);
    }

    public Task<List<TResult>> SelectAsync<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, TResult>> selector, CancellationToken cancellationToken = default)
        => SelectAsync(selector, default, cancellationToken);

    public async Task<List<TResult>> SelectAsync<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, TResult>> selector, CommandOptions options, CancellationToken cancellationToken = default)
    {
        var sql = BuildSelectSql(selector, out string[] aliases);
        return await ExecuteQueryAsync<TResult>(sql, aliases, options, cancellationToken).ConfigureAwait(false);
    }

    public string ToSql<TResult>(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, TResult>> selector)
    {
        return BuildSelectSql(selector, out _);
    }

    private string BuildSelectSql<TResult>(Expression<Func<IGroupingJoined4<TKey, T1, T2, T3, T4>, TResult>> selector, out string[] aliases)
    {
        (string[] selectColumns, string[] translatedAliases) = _visitor.TranslateSelect(selector);
        // AUD-R38-094: handed to the execute path, which used to translate the selector again.
        aliases = translatedAliases;

        var sb = new StringBuilder(256);

        sb.Append("SELECT ");
        for (int i = 0; i < selectColumns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(selectColumns[i]);
        }

        sb.Append(" FROM ");
        sb.Append(_parent._parent._parent.BuildFromJoinWhereSql());

        sb.Append(" GROUP BY ");
        string[] groupByColumns = _visitor.GroupByColumns;
        for (int i = 0; i < groupByColumns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(groupByColumns[i]);
        }

        if (_havingConditions.Count > 0)
        {
            sb.Append(" HAVING ");
            for (int i = 0; i < _havingConditions.Count; i++)
            {
                if (i > 0) sb.Append(" AND ");
                sb.Append(_havingConditions[i]);
            }
        }

        return sb.ToString();
    }

    private List<TResult> ExecuteQuery<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(string sql, string[] aliases, CommandOptions options)
    {
        object describedParameters = _parent._parent._parent.DescribeParameters();
        return CommandObservation.Execute(
            sql, describedParameters, _parent._parent._parent.Connection, FluentCommandOptions.Describe(options),
            () => ExecuteQueryDirect<TResult>(sql, aliases, options, describedParameters));
    }

    private List<TResult> ExecuteQueryDirect<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(string sql, string[] aliases, CommandOptions options, object describedParameters)
    {
        GroupedJoinedResultMapper.ResultMapperPlan plan = GroupedJoinedResultMapper.ResultMapperPlan.Resolve<TResult>(aliases);

        var results = new List<TResult>();

        IDbConnection connection = _parent._parent._parent.Connection;
        using IDbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        FluentCommandOptions.Apply(command, connection, options);
        _parent._parent._parent.BindParameters(command);

        CommandObservation.Log(sql, describedParameters);

        var wasClosed = connection.State == ConnectionState.Closed;
        if (wasClosed) connection.Open();
        try
        {
            using IDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                TResult result = GroupedJoinedResultMapper.MapResult<TResult>(reader, aliases, in plan);
                results.Add(result);
            }
        }
        finally
        {
            if (wasClosed) connection.Close();
        }

        return results;
    }

    private async Task<List<TResult>> ExecuteQueryAsync<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(string sql, string[] aliases, CommandOptions options, CancellationToken cancellationToken)
    {
        object describedParameters = _parent._parent._parent.DescribeParameters();
        return await CommandObservation.ExecuteAsync(
            sql, describedParameters, _parent._parent._parent.Connection, FluentCommandOptions.Describe(options),
            () => ExecuteQueryDirectAsync<TResult>(sql, aliases, options, describedParameters, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<List<TResult>> ExecuteQueryDirectAsync<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(string sql, string[] aliases, CommandOptions options, object describedParameters, CancellationToken cancellationToken)
    {
        IDbConnection connection = _parent._parent._parent.Connection;
        if (connection is not DbConnection dbConn)
            throw new InvalidOperationException("Async operations require a DbConnection.");

        GroupedJoinedResultMapper.ResultMapperPlan plan = GroupedJoinedResultMapper.ResultMapperPlan.Resolve<TResult>(aliases);

        var results = new List<TResult>();

#if NET8_0_OR_GREATER
        DbCommand command = dbConn.CreateCommand();
        await using var commandDisposer = command.ConfigureAwait(false);
#else
        using DbCommand command = dbConn.CreateCommand();
#endif
        command.CommandText = sql;
        FluentCommandOptions.Apply(command, connection, options);
        _parent._parent._parent.BindParameters(command);

        CommandObservation.Log(sql, describedParameters);

        bool wasClosed = connection.State == ConnectionState.Closed;
        if (wasClosed) await dbConn.OpenAsync(cancellationToken).ConfigureAwait(false);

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
                TResult result = GroupedJoinedResultMapper.MapResult<TResult>(reader, aliases, in plan);
                results.Add(result);
            }
        }
        finally
        {
            if (wasClosed)
#if NET8_0_OR_GREATER
                await dbConn.CloseAsync().ConfigureAwait(false);
#else
                await Task.Run(() => dbConn.Close()).ConfigureAwait(false);
#endif
        }

        return results;
    }
}
