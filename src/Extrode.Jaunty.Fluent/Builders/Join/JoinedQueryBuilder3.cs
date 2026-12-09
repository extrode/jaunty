using System.Data;
using System.Data.Common;
using System.Linq.Expressions;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Fluent.Expressions;
using Extrode.Jaunty.Fluent.Internals;
using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty.Fluent;

/// <summary>
/// Builder for the third JOIN clause in a 3-table join.
/// </summary>
internal sealed class JoinClause3Builder<T1, T2, T3> : IJoinClause<T1, T2, T3>
    where T1 : new()
    where T2 : new()
    where T3 : new()
{
    private readonly JoinedQueryBuilder<T1, T2> _parent;
    private readonly JoinType _joinType;
    private readonly string? _alias;
    private readonly EntityMetadata _metadata;

    // AUD-R35-179. The join this clause builder has already contributed to the shared root. A second
    // On(...) on the same instance redefines it rather than appending a duplicate.
    private JoinInfo? _addedJoin;
    private List<string>? _boundParameters;

    public JoinClause3Builder(JoinedQueryBuilder<T1, T2> parent, JoinType joinType, string? alias)
    {
        _parent = parent;
        _joinType = joinType;
        // The alias is written into the JOIN, column prefixes and ORDER BY verbatim, so it is
        // validated here exactly as the FROM alias is.
        if (alias is not null)
            SqlIdentifierValidator.Validate(alias, nameof(alias));

        _alias = alias;
        _metadata = FluentMetadataCache.GetMetadata<T3>();
    }

    public IJoinedQuery3<T1, T2, T3> On<TLeftKey, TRightKey>(Expression<Func<T1, TLeftKey>> leftKey, Expression<Func<T3, TRightKey>> rightKey)
    {
        string leftProp = PropertyExtractor.ExtractPropertyName(leftKey);
        string rightProp = PropertyExtractor.ExtractPropertyName(rightKey);

        string leftColumn = GetColumnName<T1>(leftProp, _parent.FromAlias);
        string? alias = Infer(rightKey.Parameters[0].Name);
        string rightColumn = GetColumnName<T3>(rightProp, alias);

        string condition = $"{leftColumn} = {rightColumn}";
        return CreateJoinedQuery3(condition, alias);
    }

    public IJoinedQuery3<T1, T2, T3> OnFromSecond<TLeftKey, TRightKey>(Expression<Func<T2, TLeftKey>> leftKey, Expression<Func<T3, TRightKey>> rightKey)
    {
        string leftProp = PropertyExtractor.ExtractPropertyName(leftKey);
        string rightProp = PropertyExtractor.ExtractPropertyName(rightKey);

        string leftColumn = GetColumnName<T2>(leftProp, _parent.Joins[0].Alias);
        string? alias = Infer(rightKey.Parameters[0].Name);
        string rightColumn = GetColumnName<T3>(rightProp, alias);

        string condition = $"{leftColumn} = {rightColumn}";
        return CreateJoinedQuery3(condition, alias);
    }

    public IJoinedQuery3<T1, T2, T3> On(Expression<Func<T1, T2, T3, bool>> predicate)
    {
        string? alias = Infer(predicate.Parameters[2].Name);

        var visitor = new JoinExpressionVisitor3<T1, T2, T3>(
            _parent.Dialect,
            _parent.FromAlias,
            _parent.Joins[0].Alias,
            alias);

        (string condition, List<(string Name, object? Value)> parameters) = visitor.Translate(predicate);

        // The visitor sees only this predicate, so a column-derived name it mints may already be
        // bound by an earlier join or WHERE; RegisterExpressionParameters suffixes a colliding one.
        ReleaseBoundParameters();
        int start = _parent.ParameterCount;
        JoinedQuery3Builder<T1, T2, T3> joinedQuery = CreateJoinedQuery3(_parent.RegisterExpressionParameters(condition, parameters), alias);
        _boundParameters = _parent.ParameterNamesFrom(start);
        return joinedQuery;
    }

    /// <inheritdoc cref="JoinClauseBuilder{TFrom, TJoin}.On(string, string)"/>
    public IJoinedQuery3<T1, T2, T3> On(string leftColumn, string rightColumn)
    {
        // AUD-R34-022.
        JoinColumnReference.Require(leftColumn, nameof(leftColumn));
        JoinColumnReference.Require(rightColumn, nameof(rightColumn));

        return CreateJoinedQuery3($"{leftColumn} = {rightColumn}");
    }

    public IJoinedQuery3<T1, T2, T3> On(string condition)
        => CreateJoinedQuery3(condition);

    public IJoinedQuery3<T1, T2, T3> On<TValue>(string condition, TValue value)
        => On(condition, JoinParameterName.Default, value);

    public IJoinedQuery3<T1, T2, T3> On<TValue>(string condition, string parameterName, TValue value)
    {
        string qualified = JoinParameterName.Qualify(_parent.Dialect.ParameterPrefix, parameterName, nameof(parameterName));

        if (_parent.HasParameter(qualified) && _boundParameters?.Exists(n => string.Equals(n, qualified, StringComparison.OrdinalIgnoreCase)) != true)
            throw JoinParameterName.DuplicateError(qualified, nameof(parameterName));

        JoinedQuery3Builder<T1, T2, T3> joinedQuery = CreateJoinedQuery3(condition);
        _parent.AddParameter(qualified, value);
        _boundParameters = [qualified];
        return joinedQuery;
    }

    /// <summary>
    /// AUD-R38-086: a second <c>On</c> redefines this join (AUD-R35-179), so the parameters the
    /// previous condition bound are dropped with it. Left in place, they made a parameterised
    /// redefinition throw as a duplicate and kept orphaned values bound to every later command.
    /// </summary>
    private void ReleaseBoundParameters()
    {
        _parent.RemoveParameters(_boundParameters);
        _boundParameters = null;
    }

    /// <summary>
    /// The alias for T3, inferred from the lambda parameter naming it when the caller supplied none.
    /// </summary>
    /// <remarks>
    /// Only this join's own table is at stake: T1's and T2's aliases were settled by the two-table
    /// <c>On</c>, whose condition is already a rendered string, so they are read here as constraints
    /// rather than revised.
    /// </remarks>
    private string? Infer(string? name)
        => _alias ?? AliasInference.ForAddedJoin(
            _parent.Dialect,
            new[] { _parent.FromAlias, _parent.Joins[0].Alias },
            new[] { _parent.FromTable, _parent.Joins[0].TableName },
            _metadata.TableName,
            name,
            2);

    private JoinedQuery3Builder<T1, T2, T3> CreateJoinedQuery3(string onCondition)
        => CreateJoinedQuery3(onCondition, _alias);

    private JoinedQuery3Builder<T1, T2, T3> CreateJoinedQuery3(string onCondition, string? alias)
    {
        ReleaseBoundParameters();

        var joinInfo = new JoinInfo(
            _joinType,
            _metadata.TableName,
            _metadata.SchemaName,
            alias,
            onCondition);

        if (_addedJoin is JoinInfo previous)
            _parent.ReplaceJoin(previous, joinInfo);
        else
            _parent.AddJoin(joinInfo);

        _addedJoin = joinInfo;

        return new JoinedQuery3Builder<T1, T2, T3>(_parent);
    }

    private string GetColumnName<T>(string propertyName, string? alias) where T : new()
    {
        // R29: was a linear scan of metadata.Columns plus a fresh EscapeColumnName per call; the
        // arity-2 helpers were converted to the pre-escaped CachedDialectMetadata lookup under
        // AUD-R26-058 and these string-overload helpers were left on the old shape.
        EntityMetadata metadata = FluentMetadataCache.GetMetadata<T>();
        CachedDialectMetadata cached = FluentMetadataCache.GetForDialect<T>(_parent.Dialect);

        string escaped = cached.GetColumnName(propertyName);
        string prefix = alias ?? _parent.Dialect.EscapeTableName(metadata.SchemaName, metadata.TableName);
        return $"{prefix}.{escaped}";
    }
}

/// <summary>
/// Query builder for 3-table joins.
/// </summary>
internal sealed partial class JoinedQuery3Builder<T1, T2, T3> : IJoinedQuery3<T1, T2, T3>
    where T1 : new()
    where T2 : new()
    where T3 : new()
{
    internal readonly JoinedQueryBuilder<T1, T2> _parent;

    public JoinedQuery3Builder(JoinedQueryBuilder<T1, T2> parent) => _parent = parent;

    // ==================== WHERE ====================

    public IJoinedQuery3<T1, T2, T3> Where(Expression<Func<T1, T2, T3, bool>> predicate)
    {
        var visitor = new JoinExpressionVisitor3<T1, T2, T3>(
            _parent.Dialect,
            _parent.FromAlias,
            _parent.Joins[0].Alias,
            _parent.Joins[1].Alias);

        (string sql, List<(string Name, object? Value)> parameters) = visitor.Translate(predicate);
        _parent.AddWhereExpression(sql, parameters, LogicalOperator.None);
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> Where(string condition)
    {
        _parent.AddWhereCondition(WhereCondition.Raw(condition, LogicalOperator.None));
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> Where(string column, object? value)
    {
        // AUD-R35-014: see ParameterCollection.CreateUniqueName.
        string paramName = _parent.GetParameters().CreateUniqueName(_parent.Dialect.ParameterPrefix, column);
        string escapedColumn = EscapeQualifiedColumn(column);

        // AUD-R35-184: a null is IS NULL. See JoinedQueryBuilderWhere.Where(string, object?).
        if (value is null)
        {
            _parent.AddWhereCondition(WhereCondition.Column($"{escapedColumn} IS NULL", LogicalOperator.None));
            return this;
        }

        _parent.AddWhereCondition(WhereCondition.Column($"{escapedColumn} = {paramName}", LogicalOperator.None));
        _parent.GetParameters().Add(paramName, value);
        return this;
    }

    // The alias prefix (if any) is validated as a plain identifier - not dialect-escaped, since
    // aliases are library-controlled bare names in the generated SQL, not user data - so a caller
    // can't smuggle arbitrary SQL text through the alias segment while the column name is escaped.
    private string EscapeQualifiedColumn(string column)
    {
        int dotIndex = column.IndexOf('.');
        if (dotIndex < 0)
            return _parent.Dialect.EscapeColumnName(column);

        string alias = column.Substring(0, dotIndex);
        string columnName = column.Substring(dotIndex + 1);
        SqlIdentifierValidator.Validate(alias, nameof(column));
        return $"{alias}.{_parent.Dialect.EscapeColumnName(columnName)}";
    }

    public IJoinedQuery3<T1, T2, T3> And(Expression<Func<T1, T2, T3, bool>> predicate)
    {
        var visitor = new JoinExpressionVisitor3<T1, T2, T3>(
            _parent.Dialect,
            _parent.FromAlias,
            _parent.Joins[0].Alias,
            _parent.Joins[1].Alias);

        (string sql, List<(string Name, object? Value)> parameters) = visitor.Translate(predicate);
        _parent.AddWhereExpression(sql, parameters, LogicalOperator.And);
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> Or(Expression<Func<T1, T2, T3, bool>> predicate)
    {
        var visitor = new JoinExpressionVisitor3<T1, T2, T3>(
            _parent.Dialect,
            _parent.FromAlias,
            _parent.Joins[0].Alias,
            _parent.Joins[1].Alias);

        (string sql, List<(string Name, object? Value)> parameters) = visitor.Translate(predicate);
        _parent.AddWhereExpression(sql, parameters, LogicalOperator.Or);
        return this;
    }

    // ==================== ORDER BY ====================

    public IJoinedQuery3<T1, T2, T3> OrderBy<TKey>(Expression<Func<T1, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T1>(propertyName, _parent.FromAlias);
        _parent.AddOrderByColumn(columnName, "ASC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> OrderByDescending<TKey>(Expression<Func<T1, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T1>(propertyName, _parent.FromAlias);
        _parent.AddOrderByColumn(columnName, "DESC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> OrderByJoined<TKey>(Expression<Func<T2, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T2>(propertyName, _parent.Joins[0].Alias);
        _parent.AddOrderByColumn(columnName, "ASC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> OrderByJoinedDescending<TKey>(Expression<Func<T2, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T2>(propertyName, _parent.Joins[0].Alias);
        _parent.AddOrderByColumn(columnName, "DESC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> OrderByJoined<TKey>(Expression<Func<T3, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T3>(propertyName, _parent.Joins[1].Alias);
        _parent.AddOrderByColumn(columnName, "ASC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> OrderByJoinedDescending<TKey>(Expression<Func<T3, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T3>(propertyName, _parent.Joins[1].Alias);
        _parent.AddOrderByColumn(columnName, "DESC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> ThenBy<TKey>(Expression<Func<T1, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T1>(propertyName, _parent.FromAlias);
        _parent.AddOrderByColumn(columnName, "ASC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> ThenByDescending<TKey>(Expression<Func<T1, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T1>(propertyName, _parent.FromAlias);
        _parent.AddOrderByColumn(columnName, "DESC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> ThenByJoined<TKey>(Expression<Func<T2, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T2>(propertyName, _parent.Joins[0].Alias);
        _parent.AddOrderByColumn(columnName, "ASC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> ThenByJoinedDescending<TKey>(Expression<Func<T2, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T2>(propertyName, _parent.Joins[0].Alias);
        _parent.AddOrderByColumn(columnName, "DESC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> ThenByJoined<TKey>(Expression<Func<T3, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T3>(propertyName, _parent.Joins[1].Alias);
        _parent.AddOrderByColumn(columnName, "ASC");
        return this;
    }

    public IJoinedQuery3<T1, T2, T3> ThenByJoinedDescending<TKey>(Expression<Func<T3, TKey>> keySelector)
    {
        string propertyName = PropertyExtractor.ExtractPropertyName(keySelector);
        string columnName = GetColumnNameForOrderBy<T3>(propertyName, _parent.Joins[1].Alias);
        _parent.AddOrderByColumn(columnName, "DESC");
        return this;
    }

    // AUD-R38-040: position-keyed ordering, unambiguous when two joined entities share a type.
    public IJoinedQuery3<T1, T2, T3> OrderBy<TKey>(Expression<Func<T1, T2, T3, TKey>> keySelector) => AddPositionalOrderBy(keySelector, "ASC");

    public IJoinedQuery3<T1, T2, T3> OrderByDescending<TKey>(Expression<Func<T1, T2, T3, TKey>> keySelector) => AddPositionalOrderBy(keySelector, "DESC");

    public IJoinedQuery3<T1, T2, T3> ThenBy<TKey>(Expression<Func<T1, T2, T3, TKey>> keySelector) => AddPositionalOrderBy(keySelector, "ASC");

    public IJoinedQuery3<T1, T2, T3> ThenByDescending<TKey>(Expression<Func<T1, T2, T3, TKey>> keySelector) => AddPositionalOrderBy(keySelector, "DESC");

    private IJoinedQuery3<T1, T2, T3> AddPositionalOrderBy(LambdaExpression keySelector, string direction)
    {
        (int index, string propertyName) = PropertyExtractor.ExtractParameterMember(keySelector);
        string columnName = index switch
        {
            0 => GetColumnNameForOrderBy<T1>(propertyName, _parent.FromAlias),
            1 => GetColumnNameForOrderBy<T2>(propertyName, _parent.Joins[0].Alias),
            _ => GetColumnNameForOrderBy<T3>(propertyName, _parent.Joins[1].Alias),
        };
        _parent.AddOrderByColumn(columnName, direction);
        return this;
    }

    // ==================== GROUP BY ====================

    public IGroupedJoinedQuery3<T1, T2, T3, TKey> GroupBy<TKey>(Expression<Func<T1, T2, T3, TKey>> keySelector)
    {
        return new GroupedJoinedQueryBuilder3<T1, T2, T3, TKey>(this, keySelector);
    }

    // ==================== SELECT ====================

    public List<T1> Select() => _parent.Select();

    public List<T1> Select(CommandOptions options) => _parent.Select(options);

    public List<(T1, T2, T3)> SelectAll() => SelectAll(default);

    /// <summary>
    /// AUD-R34-016. <c>SelectAll</c> builds and executes its own command, and had no
    /// <c>CommandOptions</c> overload to take a transaction or timeout from - so on a provider
    /// that validates the pairing (SqlClient, Microsoft.Data.Sqlite) the whole tuple-returning
    /// surface of a 3-way join threw inside a caller's transaction rather than joining it.
    /// </summary>
    public List<(T1, T2, T3)> SelectAll(CommandOptions options)
    {
        EntityMetadata t1Metadata = FluentMetadataCache.GetMetadata<T1>();
        EntityMetadata t2Metadata = FluentMetadataCache.GetMetadata<T2>();
        EntityMetadata t3Metadata = FluentMetadataCache.GetMetadata<T3>();

        string[] t1Columns = _parent.GetPrefixedColumns<T1>(_parent.FromAlias);
        string[] t2Columns = _parent.GetPrefixedColumns<T2>(_parent.Joins[0].Alias);
        string[] t3Columns = _parent.GetPrefixedColumns<T3>(_parent.Joins[1].Alias);
        string[] allColumns = t1Columns.Concat(t2Columns).Concat(t3Columns).ToArray();

        string sql = _parent.BuildSelectSql(allColumns);
        object describedParameters = _parent.DescribeParameters();

        return CommandObservation.Execute(
            sql, describedParameters, _parent.Connection, CommandType.Text, Body);

        List<(T1, T2, T3)> Body()
        {
            var results = new List<(T1, T2, T3)>();

            using IDbCommand command = _parent.Connection.CreateCommand();
            command.CommandText = sql;
            _parent.BindParameters(command);
            FluentCommandOptions.Apply(command, _parent.Connection, options);

            CommandObservation.Log(sql, describedParameters);

            bool wasClosed = _parent.Connection.State == ConnectionState.Closed;
            if (wasClosed)
                _parent.Connection.Open();

            try
            {
                using IDataReader reader = command.ExecuteReader();

                while (reader.Read())
                {
                    T1? t1 = JoinedQueryBuilder<T1, T2>.MapEntity<T1>(t1Metadata, reader, 0);
                    T2? t2 = JoinedQueryBuilder<T1, T2>.MapEntity<T2>(t2Metadata, reader, t1Columns.Length);
                    T3? t3 = JoinedQueryBuilder<T1, T2>.MapEntity<T3>(t3Metadata, reader, t1Columns.Length + t2Columns.Length);
                    results.Add((t1, t2, t3));
                }
            }
            finally
            {
                if (wasClosed)
                    _parent.Connection.Close();
            }

            return results;
        }
    }

    // AUD-R12: these previously fetched the entire result set via Select() and took the
    // first/only element in C#, instead of using SQL-level LIMIT/paging. _parent (the 2-way
    // JoinedQueryBuilder<T1,T2> that carries this query's T1 metadata/alias and every registered
    // join, including T3's) already implements these efficiently via _dialect.GetPagingSql, so
    // delegate to it directly - mirroring how Select() above already delegates to _parent.Select().
    public T1 SelectFirst() => _parent.SelectFirst();

    public T1 SelectFirst(CommandOptions options) => _parent.SelectFirst(options);

    public T1? SelectFirstOrDefault() => _parent.SelectFirstOrDefault();

    public T1? SelectFirstOrDefault(CommandOptions options) => _parent.SelectFirstOrDefault(options);

    public T1 SelectSingle() => _parent.SelectSingle();

    public T1 SelectSingle(CommandOptions options) => _parent.SelectSingle(options);

    public T1? SelectSingleOrDefault() => _parent.SelectSingleOrDefault();

    public T1? SelectSingleOrDefault(CommandOptions options) => _parent.SelectSingleOrDefault(options);

    public int Count()
    {
        string sql = _parent.BuildCountSql();
        return _parent.Connection.QueryScalar<int>(sql, _parent.GetParameters().ToParameterObject()!);
    }

    public int Count(CommandOptions options)
    {
        string sql = _parent.BuildCountSql();
        return _parent.Connection.QueryScalar<int>(sql, _parent.GetParameters().ToParameterObject()!, ToTypedOptions<int>(options));
    }

    public long LongCount()
    {
        string sql = _parent.BuildCountSql();
        return _parent.Connection.QueryScalar<long>(sql, _parent.GetParameters().ToParameterObject()!);
    }

    public long LongCount(CommandOptions options)
    {
        string sql = _parent.BuildCountSql();
        return _parent.Connection.QueryScalar<long>(sql, _parent.GetParameters().ToParameterObject()!, ToTypedOptions<long>(options));
    }

    public string ToSql() => _parent.ToSql();

    // ==================== SELECT PARTIAL ====================

    // AUD-R35-063: this used to build the SQL here and run it through the core
    // Connection.QueryPartialList, whose row builder is an OrdinalIgnoreCase dictionary filled by
    // assignment - a duplicate column name resolved silently last-wins, and lookups were
    // case-insensitive. Every other member of the family delegates to _parent, whose
    // MapToDictionary is case-sensitive and throws on a duplicate. Selecting a caller-written
    // column list over a three-table join is exactly where a duplicate name arises, and this is the
    // overload callers reach first. Delegating also puts both halves on the same parameter binder.
    public List<IDictionary<string, object?>> SelectPartial(string columns) => _parent.SelectPartial(columns);

    public List<IDictionary<string, object?>> SelectPartial(string columns, CommandOptions options) => _parent.SelectPartial(columns, options);

    // AUD-R12: same fetch-all-then-take-first/single issue as the SelectFirst/SelectSingle
    // family above - delegate to _parent, which already applies GetPagingSql(0, 1)/(0, 2).
    public IDictionary<string, object?> SelectPartialFirst(string columns) => _parent.SelectPartialFirst(columns);

    public IDictionary<string, object?> SelectPartialFirst(string columns, CommandOptions options) => _parent.SelectPartialFirst(columns, options);

    public IDictionary<string, object?>? SelectPartialFirstOrDefault(string columns) => _parent.SelectPartialFirstOrDefault(columns);

    public IDictionary<string, object?>? SelectPartialFirstOrDefault(string columns, CommandOptions options) => _parent.SelectPartialFirstOrDefault(columns, options);

    public IDictionary<string, object?> SelectPartialSingle(string columns) => _parent.SelectPartialSingle(columns);

    public IDictionary<string, object?> SelectPartialSingle(string columns, CommandOptions options) => _parent.SelectPartialSingle(columns, options);

    public IDictionary<string, object?>? SelectPartialSingleOrDefault(string columns) => _parent.SelectPartialSingleOrDefault(columns);

    public IDictionary<string, object?>? SelectPartialSingleOrDefault(string columns, CommandOptions options) => _parent.SelectPartialSingleOrDefault(columns, options);

    public async Task<List<T1>> SelectAsync(CancellationToken cancellationToken = default)
    {
        string sql = _parent.BuildSelectSql(_parent.GetSelectColumns<T1>());
        return await _parent.Connection.QueryPartialAsync<T1>(sql, _parent.GetParameters().ToParameterObject()!, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<T1>> SelectAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string sql = _parent.BuildSelectSql(_parent.GetSelectColumns<T1>());
        return await _parent.Connection.QueryPartialAsync<T1>(sql, _parent.GetParameters().ToParameterObject()!, ToTypedOptions<T1>(options), cancellationToken).ConfigureAwait(false);
    }

    public Task<List<(T1, T2, T3)>> SelectAllAsync(CancellationToken cancellationToken = default)
        => SelectAllAsync(default, cancellationToken);

    /// <summary>AUD-R34-016: see the synchronous <see cref="SelectAll(CommandOptions)"/>.</summary>
    public async Task<List<(T1, T2, T3)>> SelectAllAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        if (_parent.Connection is not DbConnection dbConnection)
            throw new InvalidOperationException("Async operations require a DbConnection.");

        EntityMetadata t1Metadata = FluentMetadataCache.GetMetadata<T1>();
        EntityMetadata t2Metadata = FluentMetadataCache.GetMetadata<T2>();
        EntityMetadata t3Metadata = FluentMetadataCache.GetMetadata<T3>();

        string[] t1Columns = _parent.GetPrefixedColumns<T1>(_parent.FromAlias);
        string[] t2Columns = _parent.GetPrefixedColumns<T2>(_parent.Joins[0].Alias);
        string[] t3Columns = _parent.GetPrefixedColumns<T3>(_parent.Joins[1].Alias);
        string[] allColumns = t1Columns.Concat(t2Columns).Concat(t3Columns).ToArray();

        string sql = _parent.BuildSelectSql(allColumns);

        object describedParameters = _parent.DescribeParameters();
        return await CommandObservation.ExecuteAsync(
            sql, describedParameters, _parent.Connection, CommandType.Text, Body, cancellationToken).ConfigureAwait(false);

        async ValueTask<List<(T1, T2, T3)>> Body()
        {
            var results = new List<(T1, T2, T3)>();

#if NET8_0_OR_GREATER
            DbCommand command = dbConnection.CreateCommand();
            await using var commandDisposer = command.ConfigureAwait(false);
#else
            using DbCommand command = dbConnection.CreateCommand();
#endif
            command.CommandText = sql;
            _parent.BindParameters(command);
            FluentCommandOptions.Apply(command, _parent.Connection, options);

            CommandObservation.Log(sql, describedParameters);

            bool wasClosed = _parent.Connection.State == ConnectionState.Closed;
            if (wasClosed)
                await dbConnection.OpenAsync(cancellationToken).ConfigureAwait(false);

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
                    T1? t1 = JoinedQueryBuilder<T1, T2>.MapEntity<T1>(t1Metadata, reader, 0);
                    T2? t2 = JoinedQueryBuilder<T1, T2>.MapEntity<T2>(t2Metadata, reader, t1Columns.Length);
                    T3? t3 = JoinedQueryBuilder<T1, T2>.MapEntity<T3>(t3Metadata, reader, t1Columns.Length + t2Columns.Length);
                    results.Add((t1, t2, t3));
                }
            }
            finally
            {
                // AUD-R35-178. Was a blocking Close() at the end of a fully async read, on a
                // connection this method opened asynchronously three lines above. dbConnection is
                // already the DbConnection the async open went through, so CloseAsync is available
                // without a cast; on a provider whose close does network I/O the old call blocked
                // the calling thread.
                if (wasClosed)
#if NET8_0_OR_GREATER
                    await dbConnection.CloseAsync().ConfigureAwait(false);
#else
                    await Task.Run(() => dbConnection.Close()).ConfigureAwait(false);
#endif
            }

            return results;
        }
    }

    // AUD-R12: same fetch-all-then-take-first issue as the sync members above - delegate to
    // _parent, which already applies GetPagingSql(0, 1).
    public Task<T1> SelectFirstAsync(CancellationToken cancellationToken = default) => _parent.SelectFirstAsync(cancellationToken);

    public Task<T1> SelectFirstAsync(CommandOptions options, CancellationToken cancellationToken = default) => _parent.SelectFirstAsync(options, cancellationToken);

    public Task<T1?> SelectFirstOrDefaultAsync(CancellationToken cancellationToken = default) => _parent.SelectFirstOrDefaultAsync(cancellationToken);

    public Task<T1?> SelectFirstOrDefaultAsync(CommandOptions options, CancellationToken cancellationToken = default) => _parent.SelectFirstOrDefaultAsync(options, cancellationToken);

    public Task<T1> SelectSingleAsync(CancellationToken cancellationToken = default) => _parent.SelectSingleAsync(cancellationToken);

    public Task<T1> SelectSingleAsync(CommandOptions options, CancellationToken cancellationToken = default) => _parent.SelectSingleAsync(options, cancellationToken);

    public Task<T1?> SelectSingleOrDefaultAsync(CancellationToken cancellationToken = default) => _parent.SelectSingleOrDefaultAsync(cancellationToken);

    public Task<T1?> SelectSingleOrDefaultAsync(CommandOptions options, CancellationToken cancellationToken = default) => _parent.SelectSingleOrDefaultAsync(options, cancellationToken);

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        string sql = _parent.BuildCountSql();
        return await _parent.Connection.QueryScalarAsync<int>(sql, _parent.GetParameters().ToParameterObject()!, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string sql = _parent.BuildCountSql();
        return await _parent.Connection.QueryScalarAsync<int>(sql, _parent.GetParameters().ToParameterObject()!, ToTypedOptions<int>(options), cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> LongCountAsync(CancellationToken cancellationToken = default)
    {
        string sql = _parent.BuildCountSql();
        return await _parent.Connection.QueryScalarAsync<long>(sql, _parent.GetParameters().ToParameterObject()!, cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> LongCountAsync(CommandOptions options, CancellationToken cancellationToken = default)
    {
        string sql = _parent.BuildCountSql();
        return await _parent.Connection.QueryScalarAsync<long>(sql, _parent.GetParameters().ToParameterObject()!, ToTypedOptions<long>(options), cancellationToken).ConfigureAwait(false);
    }

    // AUD-R35-063: the async twin of the same split; see SelectPartial above.
    public Task<List<IDictionary<string, object?>>> SelectPartialAsync(string columns, CancellationToken cancellationToken = default)
        => _parent.SelectPartialAsync(columns, cancellationToken);

    public Task<List<IDictionary<string, object?>>> SelectPartialAsync(string columns, CommandOptions options, CancellationToken cancellationToken = default)
        => _parent.SelectPartialAsync(columns, options, cancellationToken);

    // AUD-R12: same fetch-all-then-take-first issue - delegate to _parent, which already
    // applies GetPagingSql(0, 1).
    public Task<IDictionary<string, object?>> SelectPartialFirstAsync(string columns, CancellationToken cancellationToken = default)
        => _parent.SelectPartialFirstAsync(columns, cancellationToken);

    public Task<IDictionary<string, object?>> SelectPartialFirstAsync(string columns, CommandOptions options, CancellationToken cancellationToken = default)
        => _parent.SelectPartialFirstAsync(columns, options, cancellationToken);

    public Task<IDictionary<string, object?>?> SelectPartialFirstOrDefaultAsync(string columns, CancellationToken cancellationToken = default)
        => _parent.SelectPartialFirstOrDefaultAsync(columns, cancellationToken);

    public Task<IDictionary<string, object?>?> SelectPartialFirstOrDefaultAsync(string columns, CommandOptions options, CancellationToken cancellationToken = default)
        => _parent.SelectPartialFirstOrDefaultAsync(columns, options, cancellationToken);

    public Task<IDictionary<string, object?>> SelectPartialSingleAsync(string columns, CancellationToken cancellationToken = default)
        => _parent.SelectPartialSingleAsync(columns, cancellationToken);

    public Task<IDictionary<string, object?>> SelectPartialSingleAsync(string columns, CommandOptions options, CancellationToken cancellationToken = default)
        => _parent.SelectPartialSingleAsync(columns, options, cancellationToken);

    public Task<IDictionary<string, object?>?> SelectPartialSingleOrDefaultAsync(string columns, CancellationToken cancellationToken = default)
        => _parent.SelectPartialSingleOrDefaultAsync(columns, cancellationToken);

    public Task<IDictionary<string, object?>?> SelectPartialSingleOrDefaultAsync(string columns, CommandOptions options, CancellationToken cancellationToken = default)
        => _parent.SelectPartialSingleOrDefaultAsync(columns, options, cancellationToken);

    // ==================== HELPERS ====================

    private string GetColumnNameForOrderBy<T>(string propertyName, string? alias) where T : new()
    {
        // R29: was a linear scan of metadata.Columns plus a fresh EscapeColumnName per call; the
        // arity-2 helpers were converted to the pre-escaped CachedDialectMetadata lookup under
        // AUD-R26-058 and these string-overload helpers were left on the old shape.
        EntityMetadata metadata = FluentMetadataCache.GetMetadata<T>();
        CachedDialectMetadata cached = FluentMetadataCache.GetForDialect<T>(_parent.Dialect);

        string escaped = cached.GetColumnName(propertyName);
        string prefix = alias ?? _parent.Dialect.EscapeTableName(metadata.SchemaName, metadata.TableName);
        return $"{prefix}.{escaped}";
    }

    private static CommandOptions<TResult> ToTypedOptions<TResult>(CommandOptions options) =>
        new(transaction: options.Transaction, commandTimeout: options.CommandTimeout, commandType: options.CommandType);
}
