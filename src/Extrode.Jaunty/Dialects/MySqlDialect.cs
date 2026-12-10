using Extrode.Jaunty.Configuration;

namespace Extrode.Jaunty.Dialects;

/// <summary>
/// MySQL dialect.
/// Uses `backticks` only for SQL keywords.
/// Default schema: the empty string (MySQL uses databases, not schemas). AUD-R35-159: this
/// said "null" for as long as GetDefaultSchema has returned string.Empty.
/// </summary>
internal sealed class MySqlDialect : ISqlDialect, ISubstringToEndDialect, IFractionalAverageDialect
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ACCESSIBLE", "ADD", "ALL", "ALTER", "ANALYZE", "AND", "AS", "ASC", "ASENSITIVE",
        "BEFORE", "BETWEEN", "BIGINT", "BINARY", "BLOB", "BOTH", "BY", "CALL", "CASCADE",
        "CASE", "CHANGE", "CHAR", "CHARACTER", "CHECK", "COLLATE", "COLUMN", "CONDITION",
        "CONSTRAINT", "CONTINUE", "CONVERT", "CREATE", "CROSS", "CURRENT_DATE", "CURRENT_TIME",
        "CURRENT_TIMESTAMP", "CURRENT_USER", "CURSOR", "DATABASE", "DATABASES", "DAY_HOUR",
        "DAY_MICROSECOND", "DAY_MINUTE", "DAY_SECOND", "DEC", "DECIMAL", "DECLARE", "DEFAULT",
        "DELAYED", "DELETE", "DESC", "DESCRIBE", "DETERMINISTIC", "DISTINCT", "DISTINCTROW",
        "DIV", "DOUBLE", "DROP", "DUAL", "EACH", "ELSE", "ELSEIF", "ENCLOSED", "ESCAPED",
        "EXISTS", "EXIT", "EXPLAIN", "FALSE", "FETCH", "FLOAT", "FLOAT4", "FLOAT8", "FOR",
        "FORCE", "FOREIGN", "FROM", "FULLTEXT", "GRANT", "GROUP", "HAVING", "HIGH_PRIORITY",
        "HOUR_MICROSECOND", "HOUR_MINUTE", "HOUR_SECOND", "IF", "IGNORE", "IN", "INDEX",
        "INFILE", "INNER", "INOUT", "INSENSITIVE", "INSERT", "INT", "INT1", "INT2", "INT3",
        "INT4", "INT8", "INTEGER", "INTERVAL", "INTO", "IS", "ITERATE", "JOIN", "KEY", "KEYS",
        "KILL", "LEADING", "LEAVE", "LEFT", "LIKE", "LIMIT", "LINEAR", "LINES", "LOAD",
        "LOCALTIME", "LOCALTIMESTAMP", "LOCK", "LONG", "LONGBLOB", "LONGTEXT", "LOOP",
        "LOW_PRIORITY", "MASTER_SSL_VERIFY_SERVER_CERT", "MATCH", "MAXVALUE", "MEDIUMBLOB",
        "MEDIUMINT", "MEDIUMTEXT", "MIDDLEINT", "MINUTE_MICROSECOND", "MINUTE_SECOND", "MOD",
        "MODIFIES", "NATURAL", "NOT", "NO_WRITE_TO_BINLOG", "NULL", "NUMERIC", "ON", "OPTIMIZE",
        "OPTION", "OPTIONALLY", "OR", "ORDER", "OUT", "OUTER", "OUTFILE", "PRECISION", "PRIMARY",
        "PROCEDURE", "PURGE", "RANGE", "READ", "READS", "READ_WRITE", "REAL", "REFERENCES",
        "REGEXP", "RELEASE", "RENAME", "REPEAT", "REPLACE", "REQUIRE", "RESIGNAL", "RESTRICT",
        "RETURN", "REVOKE", "RIGHT", "RLIKE", "SCHEMA", "SCHEMAS", "SECOND_MICROSECOND", "SELECT",
        "SENSITIVE", "SEPARATOR", "SET", "SHOW", "SIGNAL", "SMALLINT", "SPATIAL", "SPECIFIC",
        "SQL", "SQLEXCEPTION", "SQLSTATE", "SQLWARNING", "SQL_BIG_RESULT", "SQL_CALC_FOUND_ROWS",
        "SQL_SMALL_RESULT", "SSL", "STARTING", "STRAIGHT_JOIN", "TABLE", "TERMINATED", "THEN",
        "TINYBLOB", "TINYINT", "TINYTEXT", "TO", "TRAILING", "TRIGGER", "TRUE", "UNDO", "UNION",
        "UNIQUE", "UNLOCK", "UNSIGNED", "UPDATE", "USAGE", "USE", "USING", "UTC_DATE", "UTC_TIME",
        "UTC_TIMESTAMP", "VALUES", "VARBINARY", "VARCHAR", "VARCHARACTER", "VARYING", "WHEN",
        "WHERE", "WHILE", "WITH", "WRITE", "XOR", "YEAR_MONTH", "ZEROFILL", "USER",

        // AUD-R35-018. Everything above predates MySQL 8.0; none of the words 8.0 reserved were
        // here. EscapeTableName/EscapeColumnName backtick only what IsKeyword recognises, so an
        // entity mapped to a column called `rank`, `system`, `rows` or `groups` - all perfectly
        // legal names before 8.0, and so present in real schemas being upgraded - was emitted bare
        // and every statement touching it failed to parse on MySQL 8. SqlIdentifierValidator does
        // not compensate: it validates an identifier's shape, not its reservedness.
        "CUME_DIST", "DENSE_RANK", "EMPTY", "EXCEPT", "FIRST_VALUE", "GROUPING", "GROUPS",
        "JSON_TABLE", "LAG", "LAST_VALUE", "LATERAL", "LEAD", "NTH_VALUE", "NTILE", "OF", "OVER",
        "PERCENT_RANK", "RANK", "RECURSIVE", "ROW", "ROWS", "ROW_NUMBER", "SYSTEM", "WINDOW",

        // AUD-R38-052. Diffed against information_schema.KEYWORDS (RESERVED = 1) on MySQL 8.4, plus
        // every word MariaDB 11.8 rejects as a bare column alias, 2026-10-01. Backticking a word
        // that turns out not to be reserved is harmless; leaving a reserved one bare is error 1064.
        "CUBE", "FUNCTION", "GENERATED", "GET", "INTERSECT", "IO_AFTER_GTIDS", "IO_BEFORE_GTIDS",
        "OPTIMIZER_COSTS", "PARTITION", "STORED", "VIRTUAL",
        "CURRENT_ROLE", "DELETE_DOMAIN_ID", "DO_DOMAIN_IDS", "IGNORE_DOMAIN_IDS",
        "MASTER_DEMOTE_TO_REPLICA", "MASTER_DEMOTE_TO_SLAVE", "OFFSET", "PAGE_CHECKSUM",
        "PARSE_VCOL_EXPR", "PORTION", "RETURNING", "REF_SYSTEM_ID", "SQL_AFTER_GTIDS",
        "SQL_BEFORE_GTIDS", "STATS_AUTO_RECALC", "STATS_PERSISTENT", "STATS_SAMPLE_PAGES", "VECTOR",
    };

    public string ParameterPrefix => "@";

    public string GetDefaultSchema() => string.Empty; // MySQL uses databases, not schemas

    public bool IsKeyword(string identifier) => identifier is not null && Keywords.Contains(identifier);

    public string EscapeTableName(string? schemaName, string tableName)
    {
        SqlIdentifierValidator.Validate(tableName, nameof(tableName), SqlIdentifierFlavor.MySql);
        var escapedTable = Quote(tableName);

        if (string.IsNullOrWhiteSpace(schemaName))
            return escapedTable;

        SqlIdentifierValidator.Validate(schemaName!, nameof(schemaName), SqlIdentifierFlavor.MySql);
        var escapedSchema = Quote(schemaName!);
        return $"{escapedSchema}.{escapedTable}";
    }

    public string EscapeColumnName(string columnName)
    {
        SqlIdentifierValidator.Validate(columnName, nameof(columnName), SqlIdentifierFlavor.MySql);
        return Quote(columnName);
    }

    // AUD-R38-120: a keyword, or an identifier with a leading digit. MySQL accepts the second
    // unquoted, but reads 1e3, 0x1F and 0b101 as numeric literals, so [Column("1e3")] selected the
    // constant 1000 for every row. Quoting every leading-digit name covers those without having to
    // enumerate MySQL's literal grammar.
    private string Quote(string identifier) =>
        IsKeyword(identifier) || char.IsDigit(identifier[0]) ? $"`{identifier}`" : identifier;

    public string EscapeStringLiteral(string value)
    {
        // MySQL/MariaDB (without NO_BACKSLASH_ESCAPES) treats backslash as an in-string
        // escape character, so backslashes must be doubled first or a value ending in an
        // odd number of them can escape the closing quote.
        return value.Replace("\\", "\\\\").Replace("'", "''");
    }

    public string GetLastInsertIdSql(params string[] columnNames)
    {
        return "SELECT LAST_INSERT_ID();";
    }

    public string GetPagingSql(string baseSql, int offset, int fetchNext)
    {
        return $"{baseSql} LIMIT {offset}, {fetchNext}";
    }

    public string GenerateCaseSensitiveLike(string columnName, string parameterName, string escapeChar)
    {
        // MySQL's default LIKE is case-insensitive, so a case-sensitive comparison has to be
        // asked for explicitly.
        //
        // AUD-R35-017: this used to say `COLLATE utf8mb4_bin`, and the comment claimed it "works
        // for both utf8 and utf8mb4 character sets". It does not. A collation is only valid for
        // the character set it belongs to, so applied to a latin1 or utf8mb3 column - both still
        // ordinary in existing schemas - MySQL raises error 1253, "COLLATION 'utf8mb4_bin' is not
        // valid for CHARACTER SET 'latin1'", and the query fails outright rather than comparing
        // case-sensitively. Casting to BINARY asks for the same byte-wise comparison without
        // naming a character set, so it holds for every column. CAST(... AS BINARY) rather than
        // the `BINARY expr` operator, which MySQL deprecated in 8.0.27.
        //
        // AUD-R35: the escape char goes through EscapeStringLiteral because it lands inside a
        // string literal like every other value here. The only production caller passes a single
        // backslash, and under MySQL's default sql_mode `ESCAPE '\'` has the backslash escape its
        // own closing quote, so the statement does not parse - MySQL needs `ESCAPE '\\'`.
        return $"CAST({columnName} AS BINARY) LIKE {parameterName} ESCAPE '{EscapeStringLiteral(escapeChar)}'";
    }

    public string GenerateCaseInsensitiveLike(string columnName, string parameterName, string escapeChar)
    {
        // AUD-R42 F24: a bare LIKE compares under the column's own collation, so on a _bin or
        // otherwise case-sensitive column it did not fold case at all. LOWER() on both sides is
        // charset-independent and matches GenerateCaseInsensitiveEquals.
        // AUD-R35: see GenerateCaseSensitiveLike - the escape char must be string-literal escaped.
        return $"LOWER({columnName}) LIKE LOWER({parameterName}) ESCAPE '{EscapeStringLiteral(escapeChar)}'";
    }

    public string GenerateCaseInsensitiveEquals(string columnName, string parameterName)
    {
        // AUD-R35-017: `COLLATE utf8mb4_general_ci` was error 1253 on any column that is not
        // utf8mb4, for the reason spelled out on GenerateCaseSensitiveLike. LOWER() on both sides
        // is charset-independent and is what PostgreSqlDialect and SQLiteDialect already emit for
        // this method, so the three now agree. It is no worse for indexing than the collation
        // form was: a comparison under a collation other than the column's own cannot use an
        // index on that column either.
        return $"LOWER({columnName}) = LOWER({parameterName})";
    }

    public string FormatContainsPattern(string value) => $"%{EscapeLikeWildcards(value)}%";
    public string FormatStartsWithPattern(string value) => $"{EscapeLikeWildcards(value)}%";
    public string FormatEndsWithPattern(string value) => $"%{EscapeLikeWildcards(value)}";

    public string FormatBooleanLiteral(bool value) => value ? "1" : "0";

    // GenerateCaseSensitiveLike/GenerateCaseInsensitiveLike declare ESCAPE '\', so literal
    // occurrences of the escape char and LIKE wildcard chars (%, _) must be escaped in the
    // value or they change query semantics instead of matching literally.
    private static string EscapeLikeWildcards(string value) => value
        .Replace("\\", "\\\\")
        .Replace("%", "\\%")
        .Replace("_", "\\_");

    public string? GetDisableForeignKeyChecksSql() => "SET FOREIGN_KEY_CHECKS = 0";

    public string? GetEnableForeignKeyChecksSql() => "SET FOREIGN_KEY_CHECKS = 1";

    public bool SupportsForeignKeyToggle => true;

    public bool RequiresAutocommitForForeignKeyToggle => false;
    public bool UpsertBatchIsAtomic => false;

    public string GenerateCoalesce(params string[] expressions)
    {
        return $"COALESCE({string.Join(", ", expressions)})";
    }

    public string GenerateIsNull(string expression, string defaultExpression)
    {
        // MySQL uses IFNULL for the IsNull function
        return $"IFNULL({expression}, {defaultExpression})";
    }

    public string GenerateNullIf(string expression, string compareExpression)
    {
        return $"NULLIF({expression}, {compareExpression})";
    }

    // String functions
    // AUD-R38-051: LENGTH counts bytes on MySQL and MariaDB; string.Length counts characters.
    public string GenerateLength(string expression) => $"CHAR_LENGTH({expression})";
    public string GenerateUpper(string expression) => $"UPPER({expression})";
    public string GenerateLower(string expression) => $"LOWER({expression})";
    public string GenerateTrim(string expression) => $"TRIM({expression})";
    public string GenerateSubstring(string expression, string start, string length) => $"SUBSTRING({expression}, {start}, {length})";

    /// <summary>
    /// AUD-R38-121: MySQL and MariaDB do not truncate an integer AVG, but they return DECIMAL with
    /// <c>div_precision_increment</c> (default 4) digits of scale, so AVG over {1, 1, 2} was 1.3333
    /// where every other dialect returned 1.3333333333333333. Adding a floating-point zero makes
    /// the operand DOUBLE, on every MySQL and MariaDB version; CAST AS DOUBLE needs MySQL 8.0.17.
    /// </summary>
    public string GenerateFractionalAverage(string operand) => $"AVG({operand} + 0E0)";

    /// <summary>MySQL's two-argument SUBSTRING returns the remainder, and needs no sentinel length.</summary>
    public string GenerateSubstringToEnd(string expression, string start)
        => $"SUBSTRING({expression}, {start})";

    // Date functions - MySQL uses YEAR(), MONTH(), DAY()
    public string GenerateYear(string expression) => $"YEAR({expression})";
    public string GenerateMonth(string expression) => $"MONTH({expression})";
    public string GenerateDay(string expression) => $"DAY({expression})";

    // Multi-row insert support
    public bool SupportsMultiRowInsert => true;
    public int MaxParametersPerStatement => 65535;

    // Upsert support - MySQL uses ON DUPLICATE KEY UPDATE
    public bool SupportsUpsert => true;

    public string GenerateUpsertSql(
        string tableName,
        string[] insertColumns,
        string[] insertParams,
        string[] updateColumns,
        string[] updateParams,
        string[] keyColumns,
        string[] keyParams)
    {
        if (GeneratedKeyUpsertSql.Applies(insertColumns, keyColumns))
            return GeneratedKeyUpsertSql.Build(tableName, insertColumns, insertParams, updateColumns, updateParams, keyColumns, keyParams, " FROM DUAL");

        // MySQL: INSERT INTO table (...) VALUES (...) ON DUPLICATE KEY UPDATE col = VALUES(col)
        var sb = new System.Text.StringBuilder(256);
        sb.Append("INSERT INTO ");
        sb.Append(tableName);
        sb.Append(" (");

        for (int i = 0; i < insertColumns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(insertColumns[i]);
        }

        sb.Append(") VALUES (");
        for (int i = 0; i < insertParams.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(insertParams[i]);
        }

        sb.Append(") ON DUPLICATE KEY UPDATE ");

        if (updateColumns.Length == 0)
        {
            // MySQL's ON DUPLICATE KEY UPDATE clause requires at least one assignment; unlike
            // Postgres/SQLite's DO NOTHING, there is no no-op syntax here. A key-only entity (no
            // non-key updatable columns) has nothing meaningful to set, so self-assign the first
            // key column - grammar-satisfying, not a true no-op: it still runs as an UPDATE on the
            // conflicting row, so triggers fire where they would not on the other dialects. See
            // ISqlDialect.GenerateUpsertSql's remarks for the full cross-dialect comparison.
            sb.Append(keyColumns[0]);
            sb.Append(" = ");
            sb.Append(keyColumns[0]);
            return sb.ToString();
        }

        for (int i = 0; i < updateColumns.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(updateColumns[i]);
            sb.Append(" = VALUES(");
            sb.Append(updateColumns[i]);
            sb.Append(")");
        }

        return sb.ToString();
    }

    // Window functions - MySQL 8.0+ supports standard SQL:2003 window functions
    public string GenerateRowNumber() => "ROW_NUMBER()";
    public string GenerateRank() => "RANK()";
    public string GenerateDenseRank() => "DENSE_RANK()";
    public string GenerateNTile(int buckets) => $"NTILE({buckets})";

    public string GenerateOverClause(string[]? partitionBy, (string column, bool descending)[]? orderBy)
    {
        var sb = new System.Text.StringBuilder(64);
        sb.Append(" OVER (");

        if (partitionBy is { Length: > 0 })
        {
            sb.Append("PARTITION BY ");
            for (int i = 0; i < partitionBy.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(partitionBy[i]);
            }
        }

        if (orderBy is { Length: > 0 })
        {
            if (partitionBy is { Length: > 0 }) sb.Append(' ');
            sb.Append("ORDER BY ");
            for (int i = 0; i < orderBy.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(orderBy[i].column);
                if (orderBy[i].descending) sb.Append(" DESC");
            }
        }

        sb.Append(')');
        return sb.ToString();
    }

    public string GenerateWindowAggregate(string function, string? expression)
    {
        return expression is null ? $"{function}(*)" : $"{function}({expression})";
    }

    // Bulk copy support - MySQL has LOAD DATA INFILE
    // Implementation moved to Extrode.Jaunty.Extensions.Reflection (optional package)
    public bool SupportsNativeBulkCopy => false;

    // Requires Extrode.Jaunty.Extensions.Reflection package
    public IBulkCopyProvider? CreateBulkCopyProvider() => null;
}