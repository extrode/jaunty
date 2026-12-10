using System.Diagnostics.CodeAnalysis;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Text;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Fluent.Expressions;
using Extrode.Jaunty.Fluent.Internals;
using Extrode.Jaunty.Internals.Entity;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty.Fluent;

/// <summary>
/// Query builder for grouped queries. Implements IGroupedQuery.
/// </summary>
internal sealed class GroupedQueryBuilder<T, TKey> : IGroupedQuery<T, TKey> where T : new()
{
    private readonly IDbConnection _connection;
    private readonly ISqlDialect _dialect;
    private readonly EntityMetadata _metadata;
    private readonly string? _alias;
    private readonly List<WhereCondition> _whereConditions;
    private readonly ParameterCollection _parameters;
    private readonly string[] _groupByColumns;
    private readonly Dictionary<string, string> _keyMemberColumns = new(StringComparer.Ordinal);
    private readonly List<string> _havingConditions = [];

    internal GroupedQueryBuilder(IDbConnection connection, ISqlDialect dialect, List<WhereCondition> whereConditions,
        ParameterCollection parameters, Expression<Func<T, TKey>> keySelector, string? alias = null)
    {
        _connection = connection;
        _dialect = dialect;
        _metadata = FluentMetadataCache.GetMetadata<T>();
        _alias = alias;
        _whereConditions = whereConditions;
        _parameters = parameters;
        _groupByColumns = ExtractGroupByColumns(keySelector);
    }

    public IGroupedQuery<T, TKey> Having(Expression<Func<IGrouping<TKey, T>, bool>> predicate)
    {
        var havingSql = TranslateHavingPredicate(predicate);
        _havingConditions.Add(havingSql);
        return this;
    }

    public List<TResult> Select<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGrouping<TKey, T>, TResult>> selector)
        => Select(selector, default);

    // AUD-R26-060: this builder creates and executes its own command rather than delegating to
    // core, and until now that meant it silently ignored the caller's transaction and timeout -
    // there was no overload to pass them through at all. See FluentCommandOptions.
    public List<TResult> Select<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGrouping<TKey, T>, TResult>> selector, CommandOptions options)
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
        TResult>(Expression<Func<IGrouping<TKey, T>, TResult>> selector, CancellationToken cancellationToken = default)
        => SelectAsync(selector, default, cancellationToken);

    public async Task<List<TResult>> SelectAsync<
#if NET5_0_OR_GREATER
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicConstructors)]
#endif
        TResult>(Expression<Func<IGrouping<TKey, T>, TResult>> selector, CommandOptions options, CancellationToken cancellationToken = default)
    {
        var sql = BuildSelectSql(selector, out string[] aliases);
        return await ExecuteQueryAsync<TResult>(sql, aliases, options, cancellationToken).ConfigureAwait(false);
    }

    public string ToSql<TResult>(Expression<Func<IGrouping<TKey, T>, TResult>> selector)
    {
        return BuildSelectSql(selector, out _);
    }

    /// <summary>
    /// Folds WHERE conditions left-to-right, wrapping each step in parentheses so the
    /// generated SQL evaluates in the same order the fluent Where/And/Or chain was built,
    /// instead of relying on SQL's AND-before-OR operator precedence.
    /// </summary>
    private static string BuildWhereExpression(List<WhereCondition> conditions)
    {
        if (conditions.Count == 1)
            return conditions[0].Sql;

        var expr = conditions[0].FoldOperand;

        for (var i = 1; i < conditions.Count; i++)
        {
            var condition = conditions[i];
            var op = condition.Operator == LogicalOperator.Or ? "OR" : "AND";
            expr = $"({expr} {op} {condition.FoldOperand})";
        }

        return expr;
    }

    private string BuildSelectSql<TResult>(Expression<Func<IGrouping<TKey, T>, TResult>> selector, out string[] aliases)
    {
        var visitor = new GroupByExpressionVisitor<T, TKey>(_dialect, _groupByColumns, _keyMemberColumns);
        (string[]? selectColumns, string[] translatedAliases) = visitor.TranslateSelect(selector);
        // AUD-R38-094: handed to the execute path, which used to translate the selector again.
        aliases = translatedAliases;

        var sb = new StringBuilder(256);

        // SELECT
        sb.Append("SELECT ");
        for (int i = 0; i < selectColumns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(selectColumns[i]);
        }

        // FROM
        sb.Append(" FROM ");
        sb.Append(_dialect.EscapeTableName(_metadata.SchemaName, _metadata.TableName));

        // A correlated EXISTS from From<T>(alias) qualifies outer columns with the alias, so the
        // grouped FROM has to declare it as QueryBuilder.AppendAliasedTable does.
        if (_alias is not null)
        {
            sb.Append(' ');
            sb.Append(_alias);
        }

        // WHERE
        if (_whereConditions.Count > 0)
        {
            sb.Append(" WHERE ");
            sb.Append(BuildWhereExpression(_whereConditions));
        }

        // GROUP BY
        sb.Append(" GROUP BY ");
        for (int i = 0; i < _groupByColumns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(_groupByColumns[i]);
        }

        // HAVING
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
        object describedParameters = _parameters.ToParameterObject();
        return CommandObservation.Execute(
            sql, describedParameters, _connection, FluentCommandOptions.Describe(options),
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

        using IDbCommand command = _connection.CreateCommand();
        command.CommandText = sql;
        FluentCommandOptions.Apply(command, _connection, options);
        BindParameters(command);

        CommandObservation.Log(sql, describedParameters);

        var wasClosed = _connection.State == ConnectionState.Closed;
        if (wasClosed) _connection.Open();
        try
        {
            using IDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                TResult? result = GroupedJoinedResultMapper.MapResult<TResult>(reader, aliases, in plan);
                results.Add(result);
            }
        }
        finally
        {
            if (wasClosed) _connection.Close();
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
        object describedParameters = _parameters.ToParameterObject();
        return await CommandObservation.ExecuteAsync(
            sql, describedParameters, _connection, FluentCommandOptions.Describe(options),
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
        if (_connection is not DbConnection dbConn)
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
        FluentCommandOptions.Apply(command, dbConn, options);
        BindParameters(command);

        CommandObservation.Log(sql, describedParameters);

        bool wasClosed = _connection.State == ConnectionState.Closed;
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
                TResult? result = GroupedJoinedResultMapper.MapResult<TResult>(reader, aliases, in plan);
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

    // AUD-R25: ResultMapperPlan, ResolveResultMapperPlan and MapResult used to live here as a
    // byte-for-byte private copy of GroupedJoinedResultMapper's, right down to the per-row
    // GetOrdinal call. ConvertColumnValue was already shared with that type "so they can't drift
    // out of sync with each other"; the rest now is too, so the ordinal caching added there
    // benefits this builder as well instead of leaving the two halves divergent.

    private string[] ExtractGroupByColumns(Expression<Func<T, TKey>> keySelector)
    {
        Expression body = keySelector.Body;

        // Handle Convert expressions (boxing)
        if (body is UnaryExpression unary && unary.NodeType == ExpressionType.Convert)
            body = unary.Operand;

        // Single property: p => p.CategoryId
        // AUD-R38: neither shape checked the member was a direct property of the entity, so
        // GroupBy(p => p.OrderDate.Year) grouped by a column named [Year].
        if (body is MemberExpression member)
        {
            ColumnReference.RequireDirectOf(member, keySelector.Parameters[0]);
            string columnName = GetColumnName(member.Member.Name);
            return [_dialect.EscapeColumnName(columnName)];
        }

        // Composite key: p => new { p.CategoryId, p.SupplierId }
        if (body is NewExpression newExpr)
        {
            string[] columns = new string[newExpr.Arguments.Count];

            for (int i = 0; i < newExpr.Arguments.Count; i++)
            {
                Expression arg = newExpr.Arguments[i];

                if (arg is MemberExpression memberArg)
                {
                    ColumnReference.RequireDirectOf(memberArg, keySelector.Parameters[0]);
                    string columnName = GetColumnName(memberArg.Member.Name);
                    columns[i] = _dialect.EscapeColumnName(columnName);

                    if (newExpr.Members?[i] is { } keyMember)
                        _keyMemberColumns[keyMember.Name] = columns[i];
                }
                else
                {
                    throw new NotSupportedException("GROUP BY key must be property expressions.");
                }
            }
            return columns;
        }

        throw new NotSupportedException($"Cannot extract GROUP BY columns from expression type '{body.NodeType}'.");
    }

    private IReadOnlyCollection<ParameterExpression> _havingLambdaParameters = Array.Empty<ParameterExpression>();

    private string TranslateHavingPredicate(Expression<Func<IGrouping<TKey, T>, bool>> predicate)
    {
        _havingLambdaParameters = predicate.Parameters;
        return TranslateHavingExpression(predicate.Body);
    }

    /// <summary>
    /// Recursively translates a HAVING predicate. Top-level and nested AndAlso/OrElse
    /// combinators (e.g. <c>g => g.Count() > 5 &amp;&amp; g.Sum(x => x.Foo) > 10</c>) are handled
    /// by translating both operands and joining them with the mapped SQL operator; comparison
    /// operators bottom out in <see cref="TranslateHavingOperand"/> for each side.
    /// </summary>
    private string TranslateHavingExpression(Expression expr)
    {
        if (expr is UnaryExpression convert && convert.NodeType == ExpressionType.Convert)
            expr = convert.Operand;

        if (expr is BinaryExpression binary)
        {
            string op = GetSqlOperator(binary.NodeType);

            if (binary.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse)
            {
                string left = TranslateHavingExpression(binary.Left);
                string right = TranslateHavingExpression(binary.Right);
                return $"({left} {op} {right})";
            }

            // Each side is named after the aggregate on the other side, so `g.Count() > 3` and
            // `3 < g.Count()` both bind @count. Mirrors the joined twin.
            string leftOperand = TranslateHavingOperand(binary.Left, AggregateStem(binary.Right));
            string rightOperand = TranslateHavingOperand(binary.Right, AggregateStem(binary.Left));
            return $"{leftOperand} {op} {rightOperand}";
        }

        return TranslateHavingOperand(expr, null);
    }

    /// <summary>
    /// The parameter-name stem for a value compared against <paramref name="expr"/>, or null when
    /// that side is not an aggregate. Built from the expression tree rather than the rendered SQL,
    /// for the reason given on <c>JoinedGroupByExpressionVisitor.AggregateStem</c>.
    /// </summary>
    private string? AggregateStem(Expression expr)
    {
        if (expr is UnaryExpression convert && convert.NodeType == ExpressionType.Convert)
            expr = convert.Operand;

        if (expr is not MethodCallExpression call)
            return null;

        string? function = call.Method.Name switch
        {
            "Count" => "count",
            "Sum" => "sum",
            "Avg" or "Average" => "avg",
            "Min" => "min",
            "Max" => "max",
            _ => null
        };

        if (function is null)
            return null;

        if (call.Arguments.Count == 0)
            return function;

        Expression? selector = call.Arguments[0];

        while (selector is UnaryExpression unary &&
               (unary.NodeType == ExpressionType.Convert || unary.NodeType == ExpressionType.Quote))
        {
            selector = unary.Operand;
        }

        if (selector is not LambdaExpression lambda)
            return function;

        Expression body = lambda.Body;

        if (body is UnaryExpression unaryBody &&
            (unaryBody.NodeType == ExpressionType.Convert || unaryBody.NodeType == ExpressionType.Quote))
        {
            body = unaryBody.Operand;
        }

        if (body is not MemberExpression member)
            return function;

        ColumnReference.RequireDirectOf(member, lambda.Parameters[0]);
        string column = JoinParameterNaming.Sanitize(GetColumnName(member.Member.Name));

        return column.Length == 0 ? function : function + "_" + column;
    }

    /// <summary>
    /// Translates one side of a HAVING comparison: an aggregate method call (COUNT/SUM/...), or
    /// a value (literal constant, captured local, or method parameter) which is bound as a
    /// query parameter rather than being inlined into the SQL text, matching how every WHERE
    /// value in this codebase is parameterized.
    /// </summary>
    private string TranslateHavingOperand(Expression expr, string? stem)
    {
        if (expr is UnaryExpression unary && unary.NodeType == ExpressionType.Convert)
            expr = unary.Operand;

        // g.Count() > 5
        if (expr is MethodCallExpression methodCall)
        {
            string methodName = methodCall.Method.Name;

            return methodName switch
            {
                "Count" when methodCall.Arguments.Count == 0 => "COUNT(*)",
                "Count" => BuildHavingAggregate("COUNT", methodCall.Arguments[0]),
                "Sum" => BuildHavingAggregate("SUM", methodCall.Arguments[0]),
                "Avg" => BuildHavingAggregate("AVG", methodCall.Arguments[0]),
                "Min" => BuildHavingAggregate("MIN", methodCall.Arguments[0]),
                "Max" => BuildHavingAggregate("MAX", methodCall.Arguments[0]),
                _ => throw new NotSupportedException($"Method '{methodName}' is not supported in HAVING.")
            };
        }

        // Constants
        if (expr is ConstantExpression constant)
            return AddHavingParameter(constant.Value, stem);

        // Captured local variables, method parameters, and other closed-over values
        // (e.g. `.Having(g => g.Count() > minFilms)`) compile to a MemberExpression
        // over a compiler-generated closure class, not a ConstantExpression. Evaluate
        // it the same way WhereExpressionVisitor/JoinExpressionVisitor/etc. already do.
        if (expr is MemberExpression or UnaryExpression)
            return AddHavingParameter(HavingExpressionHelpers.EvaluateOperand(expr, _havingLambdaParameters), stem);

        throw new NotSupportedException($"HAVING expression type '{expr.NodeType}' is not supported.");
    }

    /// <summary>
    /// Adds a HAVING operand value as a bound query parameter and returns its placeholder name,
    /// instead of inlining it into the SQL text (which previously quote-doubled strings and
    /// left the value vulnerable to injection/culture-formatting bugs).
    /// </summary>
    /// <remarks>
    /// AUD-R35-016. The name used to be <c>{prefix}hp{_havingParamSeq++}</c> from an instance field
    /// starting at 0, while <c>_parameters</c> is the <em>parent</em> <c>QueryBuilder</c>'s
    /// collection, handed over by reference rather than cloned (<c>QueryBuilder.GroupBy</c>). Two
    /// groupings off one query - each perfectly valid and independent - therefore both minted
    /// <c>@hp0</c> into the same collection and the second threw
    /// <c>ArgumentException: A parameter named '@hp0' has already been added</c>, on a name the
    /// caller never chose. Deriving the name from the collection it is added to cannot collide by
    /// construction; the counter could only ever be right for one builder at a time.
    /// </remarks>
    private string AddHavingParameter(object? value, string? stem)
    {
        string name = stem is null
            ? _parameters.CreateUniqueName(_dialect.ParameterPrefix, "hp")
            : _parameters.CreateDerivedName(_dialect.ParameterPrefix, stem);

        _parameters.Add(name, value);
        return name;
    }

    private string BuildHavingAggregate(string aggregate, Expression selectorExpr)
    {
        // Only Convert/Quote are transparent; Negate, Not, ArrayLength etc. change the value
        // being aggregated and must reach the throw below rather than be dropped.
        if (selectorExpr is UnaryExpression unary &&
            (unary.NodeType == ExpressionType.Convert || unary.NodeType == ExpressionType.Quote))
        {
            selectorExpr = unary.Operand;
        }

        if (selectorExpr is LambdaExpression lambda)
        {
            Expression body = lambda.Body;

            if (body is UnaryExpression unaryBody &&
                (unaryBody.NodeType == ExpressionType.Convert || unaryBody.NodeType == ExpressionType.Quote))
            {
                body = unaryBody.Operand;
            }

            if (body is MemberExpression memberExpr)
            {
                ColumnReference.RequireDirectOf(memberExpr, lambda.Parameters[0]);
                string columnName = GetColumnName(memberExpr.Member.Name);
                string operand = _dialect.EscapeColumnName(columnName);

                // AUD-R35-066: a truncated AVG changes which groups a HAVING keeps, not just the
                // value reported - HAVING AVG(qty) > 12.5 is false for a group averaging 12.6 once
                // the engine has floored it to 12.
                return aggregate == "AVG"
                    ? FractionalAverage.Generate(_dialect, operand)
                    : $"{aggregate}({operand})";
            }
        }

        throw new NotSupportedException("Cannot extract column from HAVING aggregate expression.");
    }

        // AUD-R26-058: the raw-name half of the same AUD-R25 conversion. This one never
        // re-escaped, so it was only the linear scan - but CachedDialectMetadata already holds a
        // property-name to raw-column-name dictionary for exactly this (RawColumns exists because a
        // column reference feeds both the SQL text, which must be escaped, and the parameter name,
        // which must not be), and the fallback to the property name is the same.
    private string GetColumnName(string propertyName) =>
        FluentMetadataCache.GetForDialect<T>(_dialect).GetRawColumnName(propertyName);

    private static string GetSqlOperator(ExpressionType nodeType) => nodeType switch
    {
        ExpressionType.Equal => "=",
        ExpressionType.NotEqual => "<>",
        ExpressionType.GreaterThan => ">",
        ExpressionType.GreaterThanOrEqual => ">=",
        ExpressionType.LessThan => "<",
        ExpressionType.LessThanOrEqual => "<=",
        ExpressionType.AndAlso => "AND",
        ExpressionType.OrElse => "OR",
        _ => throw new NotSupportedException($"Operator '{nodeType}' is not supported.")
    };

    /// <summary>
    /// Binds all accumulated parameters directly to the command via raw ADO.NET. Unlike
    /// QueryBuilder/CteBuilder/SetOperationBuilder, which execute through Extrode.Jaunty's core
    /// Query&lt;T&gt;/ParameterBinder, this builder binds directly to support arbitrary projected
    /// shapes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// AUD-R26 (batch 5, medium/bug). This used to route every value through a local
    /// <c>NormalizeForBinding</c> that coerced any <see cref="decimal"/> to <see cref="double"/> -
    /// <c>value is decimal d ? (double)d : value</c> - unconditionally and on every dialect, on the
    /// strength of one provider's behaviour. It now asks the dialect, via
    /// <see cref="DecimalParameterBinding"/>: SQLite still gets the conversion, and SQL Server,
    /// PostgreSQL and MySQL no longer have a <c>DECIMAL(19,4)</c> or <c>NUMERIC</c> comparison
    /// downgraded to binary floating point on another engine's behalf.
    /// </para>
    /// <para>
    /// This builder is where the conversion earns its place, and it is why removing it outright did
    /// not survive. Every parameter it binds for a HAVING clause is compared against an
    /// <em>aggregate expression</em>, which is exactly the case both SQLite providers get wrong:
    /// they bind a <see cref="decimal"/> as TEXT, SQLite has no column affinity to apply to an
    /// expression operand, and TEXT sorts above every number - so
    /// <c>HAVING SUM(price) &gt; @p</c> matches no group and <c>&lt; @p</c> matches every group,
    /// whatever the values are. Four <c>GroupBy</c>/<c>Having</c> integration tests turn red without
    /// it. See <see cref="IDecimalBindingDialect"/> for the measurements.
    /// </para>
    /// </remarks>
    private void BindParameters(IDbCommand command)
    {
        foreach ((string name, object? value) in _parameters.GetAll())
        {
            IDbDataParameter p = command.CreateParameter();
            p.ParameterName = name;
            p.Value = DecimalParameterBinding.Normalize(_dialect, value) ?? DBNull.Value;
            command.Parameters.Add(p);
        }
    }

}