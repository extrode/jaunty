using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;

using DuckDB.NET.Data;

using Extrode.Jaunty.Attributes;

namespace Extrode.Jaunty.FlatFiles.DuckDB.Internals;

/// <summary>
/// Translates C# lambda expressions to DuckDB SQL WHERE clauses.
/// Uses positional parameters ($1, $2, ...) which are 1-based.
/// </summary>
/// <remarks>
/// <para><b>Supported predicate patterns:</b></para>
/// <list type="bullet">
///   <item>Comparison operators: <c>==</c>, <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c></item>
///   <item>Logical operators: <c>&amp;&amp;</c> (AND), <c>||</c> (OR), <c>!</c> (NOT)</item>
///   <item>Null checks: <c>x.Prop == null</c> → <c>IS NULL</c>, <c>x.Prop != null</c> → <c>IS NOT NULL</c></item>
///   <item>Boolean properties: <c>x.IsActive</c> → <c>"IsActive" = true</c></item>
///   <item>String methods: <c>x.Name.Contains("foo")</c>, <c>StartsWith</c>, <c>EndsWith</c> → <c>LIKE</c></item>
///   <item>IN clauses: <c>list.Contains(x.Id)</c> or <c>Enumerable.Contains(list, x.Id)</c></item>
///   <item>Closure/captured variables: evaluated via compiled expression cache</item>
/// </list>
/// <para><b>Not supported:</b> nested method calls, arithmetic expressions, property-to-property comparisons,
/// custom method translations. Unsupported patterns throw <see cref="NotSupportedException"/>.</para>
/// </remarks>
internal static class ExpressionTranslator
{
    /// <summary>
    /// Translates a predicate expression into a DuckDB WHERE clause with positional parameters.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="predicate">The predicate expression to translate.</param>
    /// <param name="paramOffset">Starting offset for parameter numbering (default: 0).</param>
    /// <returns>The SQL WHERE clause and list of parameters.</returns>
    /// <exception cref="NotSupportedException">Thrown when the expression contains unsupported patterns.</exception>
    public static (string Sql, List<DuckDBParameter> Parameters) Translate<T>(
        Expression<Func<T, bool>> predicate,
        int paramOffset = 0)
    {
        var parameters = new List<DuckDBParameter>();
        var sql = VisitExpression(predicate.Body, parameters, paramOffset);
        return (sql, parameters);
    }

    /// <summary>
    /// Resolves the column name from a property selector expression, respecting [Column] attributes.
    /// </summary>
    /// <remarks>
    /// AUD-R38-024: resolved through <see cref="ResolveColumnFromMember"/>, as predicates are, so a
    /// navigation (<c>r =&gt; r.Child.City</c>) or a captured value (<c>r =&gt; other.Name</c>) is
    /// refused rather than naming the leaf as a root column, and a lifted <c>.Value</c> names the
    /// nullable property itself.
    /// </remarks>
    public static string ResolveColumnName<T>(Expression<Func<T, object>> columnSelector)
    {
        MemberExpression? member = ExtractMemberExpression(columnSelector.Body);
        if (member?.Member is not PropertyInfo)
            throw new ArgumentException("Column selector must be a property access expression.", nameof(columnSelector));

        return ResolveColumnFromMember(member);
    }

    /// <summary>
    /// AUD-R42 F08: the value an <c>Update</c> assigns to <paramref name="columnSelector"/>'s column,
    /// in the same stored form a predicate on that column binds (see <see cref="ToStoredForm"/>), so
    /// an enum or char SET writes what the WHERE clause and the import DDL say the column holds.
    /// </summary>
    public static object? ToStoredSetValue<T>(Expression<Func<T, object>> columnSelector, object? value)
    {
        MemberExpression? member = ExtractMemberExpression(columnSelector.Body);
        return member is null ? value : ToStoredForm(member, value);
    }

    /// <summary>
    /// AUD-R26-067: the fourth copy of the "[Column] name or property name" rule, now shared with
    /// <see cref="ColumnMappingCache"/> and <see cref="Import.TargetDdlGenerator"/> via
    /// <see cref="MappedPropertyFilter"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is deliberately <em>not</em> guarded by <see cref="MappedPropertyFilter.IsMapped"/>, even
    /// though the finding asked for that and a first attempt added it. Measured: the guard is a
    /// behavioural regression. The registered view exposes every column in the <em>file</em> -
    /// <c>DuckDb.GenerateViewSqlWithDateTimeCasts</c> builds its select list from the reader's own
    /// field names, not from the entity's mapping - so a property marked <c>[Ignore]</c> ("do not
    /// materialise this") whose column is nevertheless present in the CSV is legitimately usable in
    /// an <c>Update</c>/<c>Delete</c> predicate today. Measured before and after: an
    /// <c>[Ignore]</c>d <c>Audited</c> property over a CSV with an <c>Audited</c> column gives
    /// <c>Delete&lt;Row&gt;(r =&gt; r.Audited == "yes")</c> → 1 row deleted without the guard, and
    /// <c>InvalidOperationException</c> with it.
    /// </para>
    /// <para>
    /// The finding's own measurement used a property with no corresponding file column, where the
    /// provider does reject the SQL - so its complaint (an opaque
    /// <c>Binder Error: Referenced column "Secret" not found in FROM clause!</c> naming neither the
    /// entity nor the reason) is real but narrower than the guard. Closing it properly means
    /// deciding whether the entity's mapping or the file's columns define the queryable surface
    /// here, which is a design decision rather than a fix; carried to round 27.
    /// </para>
    /// </remarks>
    private static string GetColumnName(PropertyInfo prop) => MappedPropertyFilter.GetColumnName(prop);

    // AUD-R12-127: mirrors DuckDbDialect's private QuoteIdentifier escaping. Callers of
    // ResolveColumnName/ResolveColumnFromMember outside this file (e.g. DuckDbUpdate.cs) escape
    // the raw name themselves via _dialect.EscapeColumnName, so this helper is applied only at
    // this file's own SQL-interpolation sites rather than folded into GetColumnName - doing the
    // latter would double-escape those external callers.
    private static string EscapeColumnName(string columnName) => columnName.Replace("\"", "\"\"");

    private static MemberExpression? ExtractMemberExpression(Expression expression)
    {
        return expression switch
        {
            MemberExpression member => member,
            UnaryExpression { NodeType: ExpressionType.Convert } unary => ExtractMemberExpression(unary.Operand),
            _ => null
        };
    }

    private static string VisitExpression(Expression expression, List<DuckDBParameter> parameters, int paramOffset)
    {
        return expression switch
        {
            BinaryExpression binary => VisitBinary(binary, parameters, paramOffset),
            MethodCallExpression method => VisitMethodCall(method, parameters, paramOffset),
            UnaryExpression { NodeType: ExpressionType.Not } unary => $"NOT ({VisitExpression(unary.Operand, parameters, paramOffset)})",
            MemberExpression member when member.Type == typeof(bool) => VisitBoolMember(member),
            _ => throw new NotSupportedException($"Expression type '{expression.NodeType}' is not supported in flat file predicates.")
        };
    }

    private static string VisitBoolMember(MemberExpression member)
    {
        var columnName = ResolveColumnFromMember(member);
        return $"\"{EscapeColumnName(columnName)}\" = true";
    }

    private static string VisitBinary(BinaryExpression binary, List<DuckDBParameter> parameters, int paramOffset)
    {
        if (binary.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse)
        {
            var left = VisitExpression(binary.Left, parameters, paramOffset);
            var right = VisitExpression(binary.Right, parameters, paramOffset);
            var op = binary.NodeType == ExpressionType.AndAlso ? "AND" : "OR";
            return $"({left} {op} {right})";
        }

        (string? columnName, object? value, bool swapped) = ExtractColumnAndValue(binary);
        ExpressionType nodeType = swapped ? Mirror(binary.NodeType) : binary.NodeType;

        if (value is null)
        {
            // A relational comparison (<, <=, >, >=) against NULL is UNKNOWN in SQL and false
            // for C#'s lifted operators - never true either way - so it becomes a match-nothing
            // predicate; only ==/!= translate to the IS NULL forms.
            if (nodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
                return "1 = 0";

            var nullOp = nodeType == ExpressionType.Equal ? "IS NULL" : "IS NOT NULL";
            return $"\"{EscapeColumnName(columnName!)}\" {nullOp}";
        }

        var sqlOp = nodeType switch
        {
            ExpressionType.Equal => "=",
            ExpressionType.NotEqual => "!=",
            ExpressionType.LessThan => "<",
            ExpressionType.LessThanOrEqual => "<=",
            ExpressionType.GreaterThan => ">",
            ExpressionType.GreaterThanOrEqual => ">=",
            _ => throw new NotSupportedException($"Binary operator '{binary.NodeType}' is not supported.")
        };

        var paramIndex = paramOffset + parameters.Count + 1;
        parameters.Add(new DuckDBParameter { Value = value });
        return $"\"{EscapeColumnName(columnName!)}\" {sqlOp} ${paramIndex}";
    }

    private static string VisitMethodCall(MethodCallExpression method, List<DuckDBParameter> parameters, int paramOffset)
    {
        if (method.Object is MemberExpression member && method.Method.DeclaringType == typeof(string))
        {
            var columnName = ResolveColumnFromMember(member);
            // string.Contains/StartsWith/EndsWith(null) throw in C#; an empty pattern would match every
            // non-null row, which turns a Delete or Update into a whole-table write (AUD-R38-001).
            var value = EvaluateExpression(method.Arguments[0])
                ?? throw new ArgumentNullException("value", $"'{method.Method.Name}' was given a null search value, which string.{method.Method.Name} rejects.");
            var caseInsensitive = IsCaseInsensitiveComparison(method);

            return method.Method.Name switch
            {
                "Contains" => HandleStringContains(columnName, value, parameters, paramOffset, caseInsensitive),
                "StartsWith" => HandleStringStartsWith(columnName, value, parameters, paramOffset, caseInsensitive),
                "EndsWith" => HandleStringEndsWith(columnName, value, parameters, paramOffset, caseInsensitive),
                _ => throw new NotSupportedException($"String method '{method.Method.Name}' is not supported.")
            };
        }

        if (method.Method.Name == "Contains" && method.Method.DeclaringType != null &&
            (method.Method.DeclaringType == typeof(Enumerable) ||
             method.Method.DeclaringType == typeof(MemoryExtensions) ||
             method.Method.DeclaringType.IsGenericType && method.Method.DeclaringType.GetGenericTypeDefinition() == typeof(List<>)))
        {
            return HandleInClause(method, parameters, paramOffset);
        }

        throw new NotSupportedException($"Method '{method.Method.Name}' is not supported in flat file predicates.");
    }

    private static string HandleStringContains(string columnName, object value, List<DuckDBParameter> parameters, int paramOffset, bool caseInsensitive)
    {
        var paramIndex = paramOffset + parameters.Count + 1;
        parameters.Add(new DuckDBParameter { Value = $"%{EscapeLikeValue(value)}%" });
        return $"\"{EscapeColumnName(columnName)}\" {LikeOperator(caseInsensitive)} ${paramIndex} ESCAPE '\\'";
    }

    private static string HandleStringStartsWith(string columnName, object value, List<DuckDBParameter> parameters, int paramOffset, bool caseInsensitive)
    {
        var paramIndex = paramOffset + parameters.Count + 1;
        parameters.Add(new DuckDBParameter { Value = $"{EscapeLikeValue(value)}%" });
        return $"\"{EscapeColumnName(columnName)}\" {LikeOperator(caseInsensitive)} ${paramIndex} ESCAPE '\\'";
    }

    private static string HandleStringEndsWith(string columnName, object value, List<DuckDBParameter> parameters, int paramOffset, bool caseInsensitive)
    {
        var paramIndex = paramOffset + parameters.Count + 1;
        parameters.Add(new DuckDBParameter { Value = $"%{EscapeLikeValue(value)}" });
        return $"\"{EscapeColumnName(columnName)}\" {LikeOperator(caseInsensitive)} ${paramIndex} ESCAPE '\\'";
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="method"/> is one of the
    /// <c>(string, StringComparison)</c> overloads and the comparison requested is case-insensitive.
    /// </summary>
    /// <remarks>
    /// AUD-R25: the three string handlers read <c>Arguments[0]</c> and emitted a bare LIKE, silently
    /// discarding the comparison argument - so
    /// <c>Where(p =&gt; p.Name.Contains("abc", StringComparison.OrdinalIgnoreCase))</c> compiled, ran,
    /// and filtered case-sensitively, because DuckDB's LIKE is case-sensitive like PostgreSQL's.
    /// Extrode.Jaunty.Fluent's WhereExpressionVisitor had the identical omission and is fixed alongside this.
    ///
    /// <para>
    /// The culture distinction between Ordinal, CurrentCulture and InvariantCulture is not
    /// expressible here and is deliberately not attempted; case sensitivity is the part that changes
    /// which rows come back.
    /// </para>
    /// </remarks>
    private static bool IsCaseInsensitiveComparison(MethodCallExpression method)
    {
        if (method.Arguments.Count < 2) return false;

        return EvaluateExpression(method.Arguments[1]) is StringComparison comparison
            && comparison is StringComparison.OrdinalIgnoreCase
                or StringComparison.CurrentCultureIgnoreCase
                or StringComparison.InvariantCultureIgnoreCase;
    }

    // DuckDB follows PostgreSQL: LIKE is case-sensitive, ILIKE is not. Same pairing DuckDbDialect
    // exposes as GenerateCaseSensitiveLike/GenerateCaseInsensitiveLike.
    private static string LikeOperator(bool caseInsensitive) => caseInsensitive ? "ILIKE" : "LIKE";

    /// <summary>
    /// Escapes LIKE wildcard characters (<c>%</c>, <c>_</c>) and the escape character itself
    /// (<c>\</c>) in a value so it matches literally rather than as a wildcard pattern, when
    /// combined with an <c>ESCAPE '\'</c> clause.
    /// </summary>
    /// <remarks>
    /// <paramref name="value"/> is the string or char search term, already refused when null
    /// (AUD-R38-001), so <c>ToString</c> cannot return null here.
    /// </remarks>
    private static string EscapeLikeValue(object value)
    {
        string text = value.ToString()!;
        return text
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
    }

    private static string HandleInClause(MethodCallExpression method, List<DuckDBParameter> parameters, int paramOffset)
    {
        Expression collectionExpr;
        Expression itemExpr;
        bool caseInsensitive = false;

        if (method.Method.DeclaringType == typeof(Enumerable) || method.Method.DeclaringType == typeof(MemoryExtensions))
        {
            // For an array, `array.Contains(x)` resolves to the span-based
            // MemoryExtensions.Contains(ReadOnlySpan<T>, T) overload (preferred over
            // Enumerable.Contains since C# started favoring first-class Span conversions), and
            // the compiler wraps the array argument in an implicit `T[] -> ReadOnlySpan<T>`
            // conversion call. ReadOnlySpan<T> is a ref struct and can't be evaluated/boxed by
            // EvaluateExpression, so unwrap back to the original array expression first.
            collectionExpr = UnwrapSpanConversion(method.Arguments[0]);
            itemExpr = method.Arguments[1];
            caseInsensitive = method.Arguments.Count > 2 && IsCaseInsensitiveComparer(method.Arguments[2]);
        }
        else
        {
            collectionExpr = method.Object!;
            itemExpr = method.Arguments[0];
        }

        MemberExpression? memberExpr = ExtractMemberExpression(itemExpr);
        if (memberExpr is null)
            throw new NotSupportedException("IN clause requires a property access on the entity.");

        var columnName = ResolveColumnFromMember(memberExpr);
        IEnumerable collection = EvaluateExpression(collectionExpr) as System.Collections.IEnumerable
            ?? throw new NotSupportedException("IN clause requires an enumerable collection.");

        var sb = new StringBuilder();
        var first = true;
        var matchesNull = false;
        foreach (var item in collection)
        {
            // AUD-R41 F12: `"col" IN (..., NULL)` never matches a null column, but C#'s
            // Contains does, so a null element becomes an IS NULL arm instead of a parameter.
            if (item is null)
            {
                matchesNull = true;
                continue;
            }

            if (first)
            {
                sb.Append(caseInsensitive
                    ? $"lower(\"{EscapeColumnName(columnName)}\") IN ("
                    : $"\"{EscapeColumnName(columnName)}\" IN (");
                first = false;
            }
            else
            {
                sb.Append(", ");
            }

            var paramIndex = paramOffset + parameters.Count + 1;
            parameters.Add(new DuckDBParameter { Value = ToStoredForm(memberExpr, item) });
            sb.Append(caseInsensitive ? $"lower(${paramIndex})" : $"${paramIndex}");
        }

        string isNull = $"\"{EscapeColumnName(columnName)}\" IS NULL";

        if (first)
        {
            // Empty collection: no value can ever match, so the clause must always be false
            // rather than emitting the invalid SQL `"col" IN ()`.
            return matchesNull ? isNull : "1 = 0";
        }

        sb.Append(')');
        return matchesNull ? $"({sb} OR {isNull})" : sb.ToString();
    }

    /// <summary>
    /// AUD-R38-020: the comparer argument of <c>Contains(source, value, comparer)</c> used to be
    /// dropped, so <c>StringComparer.OrdinalIgnoreCase</c> produced a case-sensitive IN. The
    /// default string and ordinal comparers mean what IN already does and the ignore-case string comparers
    /// map to <c>lower()</c> on both sides; any other comparer has no SQL equivalent and is rejected.
    /// </summary>
    private static bool IsCaseInsensitiveComparer(Expression comparerExpr)
    {
        object? comparer = EvaluateExpression(comparerExpr);

        if (comparer is null || StringComparer.Ordinal.Equals(comparer) || ReferenceEquals(comparer, EqualityComparer<string>.Default))
            return false;

        // AUD-R42 F07: EqualityComparer<T>.Default for a non-string T (an int id list, say) is
        // also what IN already does, so it translates like a null comparer instead of throwing.
        if (IsDefaultEqualityComparer(comparer))
            return false;

        // Equals rather than reference identity: the culture-aware properties hand out a new
        // comparer on each read.
        if (StringComparer.OrdinalIgnoreCase.Equals(comparer)
            || StringComparer.InvariantCultureIgnoreCase.Equals(comparer)
            || StringComparer.CurrentCultureIgnoreCase.Equals(comparer))
            return true;

        throw new NotSupportedException(
            $"Contains with the comparer '{comparer.GetType().Name}' has no SQL equivalent in flat file predicates. " +
            "Use the default or an ordinal comparer, or one of StringComparer's ignore-case comparers.");
    }

    /// <summary>
    /// Whether <paramref name="comparer"/> is the <c>EqualityComparer&lt;T&gt;.Default</c> of the
    /// <c>EqualityComparer&lt;T&gt;</c> it derives from. Walks the comparer's own (already closed)
    /// base types rather than constructing one, so no dynamic code is needed.
    /// </summary>
    private static bool IsDefaultEqualityComparer(object comparer)
    {
        for (Type? type = comparer.GetType().BaseType; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EqualityComparer<>))
                // AOT-SAFE: FlatFiles.DuckDB is reflection-based by design and on no AOT publish path; reads the public static Default of a closed type the comparer already derives from.
                return ReferenceEquals(comparer, GetDefaultProperty(type)?.GetValue(null));
        }

        return false;
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070",
        Justification = "EqualityComparer<T>.Default is public and referenced by every EqualityComparer<T> user; a trimmed property yields null and the comparer is rejected as before.")]
    private static PropertyInfo? GetDefaultProperty(Type equalityComparerType) =>
        // AOT-SAFE: FlatFiles.DuckDB is reflection-based by design and on no AOT publish path; see IsDefaultEqualityComparer.
        equalityComparerType.GetProperty(nameof(EqualityComparer<object>.Default), BindingFlags.Public | BindingFlags.Static);

    /// <summary>
    /// AUD-R38-019: C# promotes a char or enum operand to int, so <c>x.Grade == 'A'</c> arrives as
    /// <c>Convert(x.Grade) == 65</c> and the integer was bound against a column that holds the
    /// one-character string or the enum as the configured storage writes it. Bind the stored form:
    /// a char as its one-character string, an enum as its name or underlying number per
    /// <see cref="EnumStorageAttribute"/>/<c>JauntyConfig.DefaultEnumStorage</c>, the same rule
    /// import DDL uses.
    /// </summary>
    private static object? ToStoredForm(MemberExpression member, object? value)
    {
        if (value is null || member.Member is not PropertyInfo property)
            return value;

        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

        if (type == typeof(char))
        {
            return value switch
            {
                char c => c.ToString(),
                string => value,
                IConvertible => ((char)Convert.ToInt32(value, CultureInfo.InvariantCulture)).ToString(),
                _ => value
            };
        }

        if (type.IsEnum)
        {
            object enumValue = value.GetType() == type ? value : Enum.ToObject(type, value);

            return Import.ImportTypeMapping.Normalize(type, property) == typeof(string)
                ? enumValue.ToString()
                : Convert.ChangeType(enumValue, Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture);
        }

        return value;
    }

    private static Expression UnwrapSpanConversion(Expression expr)
    {
        if (expr is MethodCallExpression { Method.Name: "op_Implicit" } call &&
            call.Method.DeclaringType is { IsGenericType: true } declaringType &&
            (declaringType.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) ||
             declaringType.GetGenericTypeDefinition() == typeof(Span<>)))
        {
            return call.Arguments[0];
        }

        return expr;
    }

    /// <summary>
    /// AUD-R33-001: also reports whether the operands were swapped. The caller emits
    /// <c>"column" op $n</c>, so when the entity member is on the right - <c>1000 &lt; x.Revenue</c> -
    /// the column and the value change places and the operator has to be mirrored with them.
    /// <c>=</c> and <c>!=</c> are symmetric and unaffected; <c>&lt;</c> <c>&lt;=</c> <c>&gt;</c>
    /// <c>&gt;=</c> all produced the exact inverse of the predicate before this.
    /// </summary>
    private static (string ColumnName, object? Value, bool Swapped) ExtractColumnAndValue(BinaryExpression binary)
    {
        MemberExpression? leftMember = ExtractMemberExpression(binary.Left);
        MemberExpression? rightMember = ExtractMemberExpression(binary.Right);

        if (leftMember != null && IsEntityMember(leftMember))
        {
            var columnName = ResolveColumnFromMember(leftMember);
            var value = ToStoredForm(leftMember, EvaluateExpression(binary.Right));
            return (columnName, value, false);
        }

        if (rightMember != null && IsEntityMember(rightMember))
        {
            var columnName = ResolveColumnFromMember(rightMember);
            var value = ToStoredForm(rightMember, EvaluateExpression(binary.Left));
            return (columnName, value, true);
        }

        throw new NotSupportedException("Binary comparison must have at least one property access on the entity.");
    }

    /// <summary>Mirrors a relational comparison so it reads correctly with the operands reversed.</summary>
    private static ExpressionType Mirror(ExpressionType nodeType) => nodeType switch
    {
        ExpressionType.LessThan => ExpressionType.GreaterThan,
        ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
        ExpressionType.GreaterThan => ExpressionType.LessThan,
        ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
        _ => nodeType
    };

    private static bool IsEntityMember(MemberExpression member)
    {
        Expression? current = member.Expression;
        while (current is MemberExpression nested)
            current = nested.Expression;
        return current is ParameterExpression;
    }

    /// <remarks>
    /// AUD-R35-025. Only <see cref="ExtractColumnAndValue"/> checked <see cref="IsEntityMember"/>
    /// before treating a member expression as a column; the three other sites that resolve one did
    /// not, so a property read with nothing to do with the entity was emitted as a column
    /// reference. <c>VisitBoolMember</c> turned <c>x =&gt; captured.Flag</c> or
    /// <c>x =&gt; Settings.DebugMode</c> into <c>"Flag" = true</c>; <c>VisitMethodCall</c>'s string
    /// branch turned <c>x =&gt; caption.StartsWith(x.Name)</c> into a LIKE over a column
    /// <c>"caption"</c>; and <c>HandleInClause</c> took any member it could extract, so
    /// <c>x =&gt; ids.Contains(threshold)</c> became <c>"threshold" IN (...)</c>. The registered
    /// DuckDB view exposes every column in the file, so a name collision with a real column meant
    /// the predicate silently filtered on file data instead of the caller's value; without one it
    /// degraded into an opaque binder error. A captured <em>field</em> was caught incidentally by
    /// the not-a-property throw below - it is properties, static or captured, that slipped through.
    /// <para>
    /// The check lives here rather than at each call site because every site resolving a column
    /// goes through this method, and <see cref="ExtractColumnAndValue"/> reaches it only after
    /// asking the same question itself, so its two-sided fall-through is unaffected.
    /// </para>
    /// </remarks>
    private static string ResolveColumnFromMember(MemberExpression member)
    {
        if (!IsEntityMember(member))
            throw new NotSupportedException(
                $"'{member}' does not read a property of the entity, so it is not a column. " +
                "Evaluate it before the query and compare against the value.");

        // AUD-R35-248. IsEntityMember walks the whole chain to the ParameterExpression and accepts
        // it, but only the leaf member was ever resolved - so `x => x.Score!.Value > 5` (Score is
        // int?) emitted a column "Value", and `x => x.Child.Name == "a"` emitted "Name". Neither is
        // translated correctly nor rejected: both reach the provider naming a column the caller
        // never wrote. A lifted `.Value` is the one chain with an obvious meaning - it is the same
        // column, asserted non-null - so it is unwrapped; everything else is a navigation this
        // translator has no join to follow and is now refused by name.
        MemberExpression resolved = UnwrapLiftedValue(member);

        if (resolved.Expression is not ParameterExpression)
        {
            string hint = member.Member.Name == "HasValue"
                ? " Write 'x => x.Prop != null' instead, which translates to IS NOT NULL."
                : " Flat file predicates translate to a single view, so there is no join to follow.";

            throw new NotSupportedException(
                $"'{member}' reads through '{resolved.Expression}' rather than directly off the entity, " +
                $"so it is not a column.{hint}");
        }

        if (resolved.Member is not PropertyInfo prop)
            throw new NotSupportedException($"Member '{resolved.Member.Name}' is not a property.");
        return GetColumnName(prop);
    }

    /// <summary>
    /// Unwraps <c>x.Prop.Value</c> on a <see cref="Nullable{T}"/> property to <c>x.Prop</c>.
    /// </summary>
    /// <remarks>
    /// AUD-R35-248. Reading <c>.Value</c> off a nullable column means "this column, and it is not
    /// null" - the same column either way, since a SQL comparison against NULL is already false.
    /// Only the one level is unwrapped: <c>Nullable&lt;T&gt;</c> does not nest.
    /// </remarks>
    private static MemberExpression UnwrapLiftedValue(MemberExpression member)
        => member.Member.Name == "Value"
            && member.Expression is MemberExpression inner
            && Nullable.GetUnderlyingType(inner.Type) is not null
                ? inner
                : member;

    private static object? EvaluateExpression(Expression expression)
    {
        // Unwrapped before the fast path, exactly as before: the compile fallback below would
        // otherwise apply the conversion that this deliberately discards.
        if (expression is UnaryExpression { NodeType: ExpressionType.Convert } unary)
            return EvaluateExpression(unary.Operand);

        if (TryEvaluateWithoutCompiling(expression, out object? value))
            return value;

        // AUD-R38-080: an operand that reads the entity (x => x.A == x.B) is not a value. Compiling
        // it failed with an InvalidOperationException about an undefined variable; the class doc
        // promises NotSupportedException for this shape.
        if (EntityParameterFinder.ReadsEntity(expression))
            throw new NotSupportedException(
                $"'{expression}' reads the entity, so it cannot be used as a value. Property-to-property comparisons are not supported in flat file predicates.");

        // Not cached by expression.ToString(): closure-captured variables (e.g. `x => x.Age > someLocalVar`)
        // produce a new Expression instance per call but stringify identically across calls, so a
        // string-keyed cache would return a stale compiled delegate bound to an earlier call's captured value.
        var lambda = System.Linq.Expressions.Expression.Lambda<Func<object?>>(System.Linq.Expressions.Expression.Convert(expression, typeof(object)));
        // AOT-SAFE: FlatFiles.DuckDB is reflection-based by design and on no AOT publish path; see MappedPropertyFilter.
        return lambda.Compile()();
    }

    /// <summary>
    /// Finds a parameter the operand does not declare itself, which can only be the predicate's
    /// entity parameter. A nested lambda's own parameters (<c>list.Any(v =&gt; v &gt; 1)</c>) are
    /// bound inside the operand and do not count.
    /// </summary>
    private sealed class EntityParameterFinder : ExpressionVisitor
    {
        private readonly HashSet<ParameterExpression> _declared = [];
        private bool _found;

        public static bool ReadsEntity(Expression expression)
        {
            var finder = new EntityParameterFinder();
            finder.Visit(expression);
            return finder._found;
        }

        protected override Expression VisitLambda<TDelegate>(Expression<TDelegate> node)
        {
            _declared.UnionWith(node.Parameters);
            return base.VisitLambda(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!_declared.Contains(node))
                _found = true;
            return node;
        }
    }

    /// <summary>
    /// Reads the operand's value directly where that is possible, so the compile fallback above
    /// only fires for genuinely computed operands - AUD-R25.
    /// </summary>
    /// <remarks>
    /// A closure-captured local (<c>x =&gt; x.Age &gt; minAge</c>) is not a
    /// <see cref="ConstantExpression"/>: the compiler lifts it onto a generated closure class, so
    /// it arrives as a <see cref="MemberExpression"/> - a field read - over a constant holding the
    /// closure instance, and used to miss the fast path entirely. Each such value then cost a full
    /// expression compile: a <c>DynamicMethod</c> emit of tens to hundreds of microseconds plus
    /// code heap that is never reclaimed, where reading the field is a handful of nanoseconds. A
    /// predicate capturing five values paid it five times, per Delete/Update call.
    ///
    /// <para>
    /// Extrode.Jaunty.Fluent's <c>ExpressionEvaluator</c> carries the same logic for the seven copies that
    /// lived in that assembly. This one is duplicated rather than shared because the two assemblies
    /// are independent - Extrode.Jaunty.FlatFiles.DuckDB does not reference Extrode.Jaunty.Fluent.
    /// </para>
    /// </remarks>
    private static bool TryEvaluateWithoutCompiling(Expression expression, out object? value)
    {
        value = null;

        switch (expression)
        {
            case ConstantExpression constant:
                value = constant.Value;
                return true;

            // Only reachable in a nested position (the declaring object of a member read); the
            // top-level case is unwrapped by EvaluateExpression before this is called.
            case UnaryExpression { NodeType: ExpressionType.Convert } unary:
                return TryEvaluateWithoutCompiling(unary.Operand, out value);

            case MemberExpression member:
                object? instance = null;

                // A null Expression means a static member. Otherwise the declaring object must
                // itself be readable without compiling, or there is nothing to be gained.
                if (member.Expression is not null && !TryEvaluateWithoutCompiling(member.Expression, out instance))
                    return false;

                switch (member.Member)
                {
                    case FieldInfo field:
                        // A null instance on an instance member would throw TargetException here
                        // but NullReferenceException from compiled code; leave those to the
                        // compiled path so the failure does not depend on the route taken.
                        if (instance is null && !field.IsStatic)
                            return false;

                        value = field.GetValue(instance);
                        return true;

                    case PropertyInfo property:
                        // AOT-SAFE: FlatFiles.DuckDB is reflection-based by design and on no AOT publish path; see MappedPropertyFilter.
                        MethodInfo? getter = property.GetGetMethod(nonPublic: true);

                        // AOT-SAFE: FlatFiles.DuckDB is reflection-based by design and on no AOT publish path; see MappedPropertyFilter.
                        if (getter is null || property.GetIndexParameters().Length != 0)
                            return false;

                        if (instance is null && !getter.IsStatic)
                            return false;

                        // AUD-R38-104: unwrapped, as the compiled path throws what the getter threw.
                        try
                        {
                            value = property.GetValue(instance);
                        }
                        catch (TargetInvocationException ex) when (ex.InnerException is not null)
                        {
                            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                            throw;
                        }

                        return true;

                    default:
                        // Stryker disable once Boolean : Expression.MakeMemberAccess only builds a MemberExpression over a field or a property (ExpressionTranslatorFastPathTests pins this), so no other member kind reaches here
                        return false;
                }

            default:
                return false;
        }
    }
}