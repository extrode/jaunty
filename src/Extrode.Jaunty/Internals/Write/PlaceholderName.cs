namespace Extrode.Jaunty.Internals.Write;

/// <summary>
/// The parameter name, without its <c>@</c> prefix, that the single-row CRUD statements use for a
/// column. Every site that writes a placeholder into the SQL or binds a parameter against it goes
/// through <see cref="For"/>, so the two always agree.
/// </summary>
/// <remarks>
/// AUD-R42 F29. The single-row statements used <c>"@" + ColumnName</c>. A column name is a valid
/// identifier, not a valid parameter name: <c>SqlIdentifierValidator</c> lets <c>$</c> through for
/// PostgreSQL and MySQL, and <c>#</c>/<c>$</c> for SQL Server. Npgsql's SQL parser stops a
/// placeholder at <c>$</c>, so <c>@price$usd</c> was left unrewritten, or bound as <c>@price</c>
/// followed by a literal <c>$usd</c>. A name made only of letters, digits and underscores is
/// returned unchanged, so the SQL for ordinary columns is what it always was. Any other name gets
/// <see cref="MultiRowInsertCache.ParameterStem"/> plus a hash of the original name, so
/// <c>price$usd</c> and <c>price_usd</c> in one entity cannot collide. The result depends on the
/// column name alone; no site needs the rest of the column list to agree with the others.
/// <c>MultiRowInsertCache</c> keeps its own per-row scheme for the bulk statements.
/// </remarks>
internal static class PlaceholderName
{
    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;

    /// <summary>The placeholder name for <paramref name="columnName"/>, without a prefix.</summary>
    public static string For(string columnName)
    {
        for (int i = 0; i < columnName.Length; i++)
        {
            if (!MultiRowInsertCache.IsPlaceholderChar(columnName[i]))
                return MultiRowInsertCache.ParameterStem(columnName) + "_" + Fnv1a(columnName).ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        }

        return columnName;
    }

    /// <summary>32-bit FNV-1a over the UTF-16 code units of <paramref name="value"/>: stable across processes and runtimes.</summary>
    internal static uint Fnv1a(string value)
    {
        uint hash = FnvOffsetBasis;
        for (int i = 0; i < value.Length; i++)
        {
            hash ^= value[i];
            hash = unchecked(hash * FnvPrime);
        }
        return hash;
    }
}
