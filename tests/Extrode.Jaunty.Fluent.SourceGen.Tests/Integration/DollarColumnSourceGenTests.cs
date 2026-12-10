using System.Data.Common;
using System.Text.RegularExpressions;

using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Fluent.SourceGen.Tests.Entities;
using Extrode.Jaunty.Internals.Write;

using Microsoft.Data.Sqlite;

namespace Extrode.Jaunty.Fluent.SourceGen.Tests.Integration;

public sealed class DollarColumnSourceGenTests : IDisposable
{
    private static readonly Regex Placeholder = new(@"@([^\s,()=;]+)", RegexOptions.CultureInvariant);

    private readonly RecordingSqliteConnection _connection;

    public DollarColumnSourceGenTests()
    {
        SqlDialectFactory.RegisterDialect<RecordingSqliteConnection>(new PostgreSqlDialect());
        _connection = new RecordingSqliteConnection();
        _connection.Open();
        using SqliteCommand create = _connection.CreateCommand();
        create.CommandText = "CREATE TABLE dollar_column_widgets (\"row$id\" INTEGER PRIMARY KEY, \"price$usd\" INTEGER, price_usd INTEGER)";
        create.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();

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

    private static List<string> PlaceholdersIn(string sql)
    {
        var names = new List<string>();
        foreach (Match match in Placeholder.Matches(sql))
            names.Add(match.Groups[1].Value);
        return names;
    }

    private long Count()
    {
        using SqliteCommand count = _connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM dollar_column_widgets";
        return Convert.ToInt64(count.ExecuteScalar());
    }

    [Fact]
    public void CrudSql_GeneratedEntityWithDollarColumns_HasNoDollarInsideAnyPlaceholder()
    {
        CachedCrudSql sql = CrudSqlCache.GetSql<DollarColumnWidget>(_connection);

        foreach (string statement in new[] { sql.InsertSql, sql.UpdateSql, sql.DeleteSql, sql.DeleteByIdSql, sql.SelectByIdSql, sql.UpsertSql })
        {
            List<string> placeholders = PlaceholdersIn(statement);
            Assert.NotEmpty(placeholders);
            Assert.All(placeholders, p => Assert.DoesNotContain("$", p));
        }

        Assert.Contains("@" + PlaceholderName.For("price$usd"), sql.InsertSql);
        Assert.Contains("\"row$id\" = @" + PlaceholderName.For("row$id"), sql.SelectByIdSql);
    }

    [Fact]
    public async Task SingleRowCrud_GeneratedEntityWithDollarColumns_RoundTripsAndBindsThePlaceholderNames()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var widget = new DollarColumnWidget { RowId = 1, PriceDollar = 10, PriceUnderscore = 11 };

        Assert.Equal(1L, _connection.Insert(widget));
        DollarColumnWidget? read = _connection.Get<DollarColumnWidget>(1L);
        Assert.NotNull(read);
        Assert.Equal(10L, read!.PriceDollar);
        Assert.Equal(11L, read.PriceUnderscore);

        widget.PriceDollar = 20;
        Assert.Equal(1, _connection.Update(widget));
        Assert.Equal(20L, (await _connection.GetAsync<DollarColumnWidget>(1L, ct))!.PriceDollar);

        widget.PriceDollar = 30;
        Assert.Equal(1, await _connection.UpsertAsync(widget, ct));
        Assert.Equal(1, _connection.Upsert(new DollarColumnWidget { RowId = 2, PriceDollar = 40, PriceUnderscore = 41 }));
        Assert.Equal(30L, _connection.Get<DollarColumnWidget>(1L)!.PriceDollar);
        Assert.Equal(40L, _connection.Get<DollarColumnWidget>(2L)!.PriceDollar);

        Assert.Equal(1, await _connection.DeleteAsync(widget, ct));
        Assert.Equal(1, _connection.Delete<DollarColumnWidget>(2L));
        Assert.Equal(0L, Count());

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
}
