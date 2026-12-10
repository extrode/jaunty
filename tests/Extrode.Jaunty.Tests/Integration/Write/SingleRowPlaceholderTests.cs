using System.Data.Common;
using System.Text.RegularExpressions;

using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Internals.Write;

using Microsoft.Data.Sqlite;

using Xunit;

namespace Extrode.Jaunty.Tests.Integration.Write;

[Collection("Dialect Factory State")]
public class SingleRowPlaceholderTests : IDisposable
{
    private static readonly Regex Placeholder = new(@"@([^\s,()=;]+)", RegexOptions.CultureInvariant);

    private readonly RecordingSqliteConnection _connection;

    public SingleRowPlaceholderTests()
    {
        SqlDialectFactory.RegisterDialect<RecordingSqliteConnection>(new PostgreSqlDialect());
        _connection = new RecordingSqliteConnection();
        _connection.Open();
        using SqliteCommand create = _connection.CreateCommand();
        create.CommandText = "CREATE TABLE placeholder_items (\"row$id\" INTEGER PRIMARY KEY, \"price$usd\" INTEGER, price_usd INTEGER)";
        create.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _connection.Dispose();
        SqlDialectFactory.ResetRegistrations();
        GC.SuppressFinalize(this);
    }

    private sealed class RecordingSqliteConnection() : SqliteConnection("Data Source=:memory:")
    {
        public List<DbCommand> Commands { get; } = [];

        protected override DbCommand CreateDbCommand()
        {
            DbCommand command = base.CreateDbCommand();
            Commands.Add(command);
            return command;
        }
    }

    [Table("placeholder_items")]
    public class PlaceholderItem
    {
        [Key]
        [Column("row$id")]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public long RowId { get; set; }

        [Column("price$usd")]
        public long PriceDollar { get; set; }

        [Column("price_usd")]
        public long PriceUnderscore { get; set; }
    }

    private static List<string> PlaceholdersIn(string sql)
    {
        var names = new List<string>();
        foreach (Match match in Placeholder.Matches(sql))
            names.Add(match.Groups[1].Value);
        return names;
    }

    private static void AssertNoDollarInAnyPlaceholder(string sql)
    {
        List<string> placeholders = PlaceholdersIn(sql);
        Assert.NotEmpty(placeholders);
        Assert.All(placeholders, p => Assert.DoesNotContain("$", p));
    }

    private void AssertEveryBoundNameIsAPlaceholderInItsSql()
    {
        Assert.NotEmpty(_connection.Commands);
        foreach (DbCommand command in _connection.Commands)
        {
            List<string> placeholders = PlaceholdersIn(command.CommandText);
            Assert.All(placeholders, p => Assert.DoesNotContain("$", p));
            foreach (DbParameter parameter in command.Parameters)
            {
                string name = parameter.ParameterName.TrimStart('@');
                Assert.DoesNotContain("$", name);
                Assert.Contains(name, placeholders);
            }
        }
    }

    private long Count()
    {
        using SqliteCommand count = _connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM placeholder_items";
        return Convert.ToInt64(count.ExecuteScalar());
    }

    [Fact]
    public void CrudSql_ColumnNamesWithDollar_HaveNoDollarInsideAnyPlaceholder()
    {
        CachedCrudSql sql = CrudSqlCache.GetSql<PlaceholderItem>(_connection);

        AssertNoDollarInAnyPlaceholder(sql.InsertSql);
        AssertNoDollarInAnyPlaceholder(sql.UpdateSql);
        AssertNoDollarInAnyPlaceholder(sql.DeleteSql);
        AssertNoDollarInAnyPlaceholder(sql.DeleteByIdSql);
        AssertNoDollarInAnyPlaceholder(sql.SelectByIdSql);
        AssertNoDollarInAnyPlaceholder(sql.UpsertSql);
    }

    [Fact]
    public void CrudSql_ColumnNamesWithDollar_KeepTheirColumnNamesAndUseThePlaceholderName()
    {
        CachedCrudSql sql = CrudSqlCache.GetSql<PlaceholderItem>(_connection);
        string price = "@" + PlaceholderName.For("price$usd");
        string key = "@" + PlaceholderName.For("row$id");

        Assert.Contains("\"price$usd\"", sql.InsertSql);
        Assert.Contains(price, sql.InsertSql);
        Assert.Contains("@price_usd", sql.InsertSql);
        Assert.Contains("\"price$usd\" = " + price, sql.UpdateSql);
        Assert.Contains("\"row$id\" = " + key, sql.UpdateSql);
        Assert.Contains("\"row$id\" = " + key, sql.DeleteSql);
        Assert.Contains("\"row$id\" = " + key, sql.DeleteByIdSql);
        Assert.Contains("\"row$id\" = " + key, sql.SelectByIdSql);
        Assert.Contains(price, sql.UpsertSql);
        Assert.Contains(key, sql.UpsertSql);
    }

    [Fact]
    public void DescribeIdParameter_NamesThePlaceholderTheStatementUses()
    {
        CachedCrudSql sql = CrudSqlCache.GetSql<PlaceholderItem>(_connection);

        Dictionary<string, object?> described = sql.DescribeIdParameter(5L);

        string name = Assert.Single(described.Keys);
        Assert.Equal(PlaceholderName.For("row$id"), name);
        Assert.Contains("@" + name, sql.SelectByIdSql);
    }

    [Fact]
    public void SingleRowCrud_ColumnNamesWithDollar_RoundTripAndBindThePlaceholderNames()
    {
        var item = new PlaceholderItem { RowId = 1, PriceDollar = 10, PriceUnderscore = 11 };

        Assert.Equal(1L, _connection.Insert(item));
        PlaceholderItem? read = _connection.Get<PlaceholderItem>(1L);
        Assert.NotNull(read);
        Assert.Equal(10L, read!.PriceDollar);
        Assert.Equal(11L, read.PriceUnderscore);

        item.PriceDollar = 20;
        item.PriceUnderscore = 21;
        Assert.Equal(1, _connection.Update(item));
        read = _connection.Get<PlaceholderItem>(1L);
        Assert.Equal(20L, read!.PriceDollar);
        Assert.Equal(21L, read.PriceUnderscore);

        item.PriceDollar = 30;
        Assert.Equal(1, _connection.Upsert(item));
        Assert.Equal(1, _connection.Upsert(new PlaceholderItem { RowId = 2, PriceDollar = 40, PriceUnderscore = 41 }));
        Assert.Equal(30L, _connection.Get<PlaceholderItem>(1L)!.PriceDollar);
        Assert.Equal(40L, _connection.Get<PlaceholderItem>(2L)!.PriceDollar);

        Assert.Equal(1, _connection.Delete(item));
        Assert.Equal(1, _connection.Delete<PlaceholderItem>(2L));
        Assert.Equal(0L, Count());

        AssertEveryBoundNameIsAPlaceholderInItsSql();
    }

    [Fact]
    public async Task SingleRowCrudAsync_ColumnNamesWithDollar_RoundTripAndBindThePlaceholderNames()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var item = new PlaceholderItem { RowId = 1, PriceDollar = 10, PriceUnderscore = 11 };

        Assert.Equal(1L, await _connection.InsertAsync(item, ct));
        PlaceholderItem? read = await _connection.GetAsync<PlaceholderItem>(1L, ct);
        Assert.NotNull(read);
        Assert.Equal(10L, read!.PriceDollar);
        Assert.Equal(11L, read.PriceUnderscore);

        item.PriceDollar = 20;
        item.PriceUnderscore = 21;
        Assert.Equal(1, await _connection.UpdateAsync(item, ct));
        read = await _connection.GetAsync<PlaceholderItem>(1L, ct);
        Assert.Equal(20L, read!.PriceDollar);
        Assert.Equal(21L, read.PriceUnderscore);

        item.PriceDollar = 30;
        Assert.Equal(1, await _connection.UpsertAsync(item, ct));
        Assert.Equal(1, await _connection.UpsertAsync(new PlaceholderItem { RowId = 2, PriceDollar = 40, PriceUnderscore = 41 }, ct));
        Assert.Equal(30L, (await _connection.GetAsync<PlaceholderItem>(1L, ct))!.PriceDollar);
        Assert.Equal(40L, (await _connection.GetAsync<PlaceholderItem>(2L, ct))!.PriceDollar);

        Assert.Equal(1, await _connection.DeleteAsync(item, ct));
        Assert.Equal(1, await _connection.DeleteAsync<PlaceholderItem>(2L, ct));
        Assert.Equal(0L, Count());

        AssertEveryBoundNameIsAPlaceholderInItsSql();
    }
}
