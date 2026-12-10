using System.Linq.Expressions;

namespace Extrode.Jaunty.Fluent.Expressions;

/// <summary>
/// The one place that decides whether a member expression names a column or merely a member of one.
/// </summary>
/// <remarks>
/// AUD-R35-019. AUD-R34-021 closed this hole in <c>WhereExpressionVisitor</c> alone. The check has
/// to exist wherever a member expression is turned into a column name, because the lookup it
/// guards - <c>CachedDialectMetadata.GetColumnName</c> - falls back to
/// <c>EscapeColumnName(propertyName)</c> for anything unmapped, and so quietly invents a column
/// named after the chain's leaf rather than failing.
/// <para>
/// The two sites that never got it: <c>SelectExpressionVisitor.GetEscapedColumnName</c>, so
/// <c>.Select(o =&gt; new { o.OrderDate.Year })</c> projected <c>[Year] AS Year</c> and a window
/// function's <c>PartitionBy(o =&gt; o.OrderDate.Year)</c> emitted <c>PARTITION BY [Year]</c>; and
/// <c>PropertyExtractor.GetMemberInfo</c>, which feeds join keys, ORDER BY and INSERT column lists,
/// so <c>On(p =&gt; p.OrderDate.Year, o =&gt; o.Id)</c> joined on a column called <c>Year</c>.
/// Where the entity happens to map a column named <c>Year</c>, <c>Date</c> or <c>Day</c>, the
/// wrong column was used silently rather than erroring.
/// </para>
/// <para>
/// <c>string.Length</c> and the nullable <c>.Value</c> access are the nested shapes that do have a
/// meaning. Callers unwrap them to the direct inner member before arriving here, so the guard
/// never sees them: <c>.Value</c> through <see cref="UnwrapNullableValue"/> in the WHERE, JOIN and
/// EXISTS predicate visitors and through its own check in <c>PropertyExtractor.GetMemberInfo</c>,
/// <c>string.Length</c> in the WHERE visitor.
/// </para>
/// </remarks>
internal static class ColumnReference
{
    /// <summary>
    /// Returns the receiver of a nullable <c>.Value</c> read (<c>p.CategoryId.Value</c> becomes
    /// <c>p.CategoryId</c>), and <paramref name="member"/> unchanged otherwise.
    /// </summary>
    /// <remarks>
    /// In SQL a nullable column and its value are the same operand, so <c>.Value</c> names the column
    /// it reads. Without the unwrap a predicate rejected the shape as "a member of a column" while
    /// <c>OrderBy</c>, join keys and INSERT lists, which go through <c>PropertyExtractor</c>, accepted it.
    /// </remarks>
    public static MemberExpression UnwrapNullableValue(MemberExpression member) =>
        member.Member.Name == "Value"
        && member.Expression is MemberExpression receiver
        // AOT-SAFE: Nullable.GetUnderlyingType only inspects the generic arguments of a type the expression tree already holds; nothing is created or invoked.
        && Nullable.GetUnderlyingType(receiver.Type) is not null
            ? receiver
            : member;

    /// <summary>
    /// Throws unless <paramref name="member"/> reads a member directly off the lambda parameter.
    /// </summary>
    /// <param name="member">The member expression about to be resolved to a column.</param>
    /// <exception cref="NotSupportedException">The receiver is another expression, so the member
    /// is a member of a column rather than a column.</exception>
    public static void RequireDirect(MemberExpression member)
    {
        if (member.Expression is ParameterExpression)
            return;

        // AUD-R38-101: a static member has no receiver at all, and used to be let through, so
        // OrderBy(p => DateTime.Now) ordered by a column named [Now].
        if (member.Expression is null)
            throw new NotSupportedException(
                $"'{member}' is a static member, not a column of the entity. Compute the value " +
                "before the query, or name a property of the lambda parameter.");

        string leaf = member.Member.Name;
        throw new NotSupportedException(
            $"'{member}' is a member of a column, not a column. Extrode.Jaunty does not translate " +
            $"'{leaf}' into SQL - use the Sql.* helpers for the supported spellings " +
            "(Sql.Year, Sql.Month, Sql.Day, Sql.Length, ...), or compute the value in memory.");
    }

    /// <summary>
    /// Throws unless <paramref name="member"/> reads a member directly off <paramref name="parameter"/>.
    /// </summary>
    /// <remarks>
    /// AUD-R38-038. For selectors that are only ever a column - a GROUP BY key, an aggregate's
    /// operand - a captured local (<c>g.Sum(p =&gt; factor)</c>) is as wrong as a nested member:
    /// both were emitted as a column named after the leaf.
    /// </remarks>
    public static void RequireDirectOf(MemberExpression member, ParameterExpression parameter)
    {
        if (member.Expression == parameter)
            return;

        Expression? root = member;
        while (root is MemberExpression me)
            root = me.Expression;

        if (root == parameter)
            RequireDirect(member);

        throw new NotSupportedException(
            $"'{member}' is not a property of '{parameter.Name}'. Only a property of the lambda " +
            "parameter can be translated to a column here.");
    }
}
