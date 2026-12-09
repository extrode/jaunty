using System.Data;

using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Builders;

/// <summary>
/// A paged set operation with no ORDER BY sent <c>A UNION B ORDER BY (SELECT NULL) OFFSET ...</c>
/// to SQL Server, which rejects an ORDER BY item outside the select list of a compound statement.
/// </summary>
public class SetOperationUnorderedPagingTests : IClassFixture<FluentDatabaseFixture>
{
    private readonly FluentDatabaseFixture _fixture;

    public SetOperationUnorderedPagingTests(FluentDatabaseFixture fixture)
    {
        _fixture = fixture;
        SqlDialectFactory.RegisterDialect(nameof(SetOpSqlServerConnection), new SqlServerDialect());
    }

    private static ISetOperationClause<Product> SqlServerUnion()
    {
        var connection = new SetOpSqlServerConnection();
        return connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(connection.From<Product>().Where(p => p.CategoryId == 2));
    }

    [Fact]
    public void UnorderedPaging_OnSqlServer_PagesADerivedTable()
    {
        string sql = SqlServerUnion().Take(1).ToSql();

        Assert.Matches(@"^SELECT \* FROM \(SELECT .+ UNION SELECT .+\) jaunty_set ORDER BY \(SELECT NULL\) OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY$", sql);
    }

    [Fact]
    public void OrderedPaging_OnSqlServer_IsNotWrapped()
    {
        string sql = SqlServerUnion().OrderBy(p => p.ProductName).Skip(1).Take(1).ToSql();

        Assert.DoesNotContain("jaunty_set", sql);
        Assert.DoesNotContain("(SELECT NULL)", sql);
        Assert.EndsWith("ORDER BY product_name OFFSET 1 ROWS FETCH NEXT 1 ROWS ONLY", sql);
    }

    [Fact]
    public void UnorderedPaging_OnSQLite_KeepsTheFlatStatement()
    {
        string sql = _fixture.Connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(_fixture.Connection.From<Product>().Where(p => p.CategoryId == 2))
            .Take(1)
            .ToSql();

        Assert.DoesNotContain("jaunty_set", sql);
        Assert.DoesNotContain("SELECT * FROM (", sql);
    }

    [Fact]
    public void UnorderedSelectFirst_RunsOverTheCombinedRows()
    {
        Product product = _fixture.Connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(_fixture.Connection.From<Product>().Where(p => p.CategoryId == 2))
            .SelectFirst();

        Assert.True(product.CategoryId is 1 or 2);
    }

    [Fact]
    public async Task UnorderedSkipTakeAsync_ReturnsThePage()
    {
        List<Product> all = _fixture.Connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(_fixture.Connection.From<Product>().Where(p => p.CategoryId == 2))
            .Select();

        List<Product> page = await _fixture.Connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(_fixture.Connection.From<Product>().Where(p => p.CategoryId == 2))
            .Skip(1)
            .Take(2)
            .SelectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Math.Min(2, all.Count - 1), page.Count);
    }

    private sealed class SetOpSqlServerConnection : IDbConnection
    {
        #pragma warning disable CS8767
        public string ConnectionString { get => ""; set { } }
        #pragma warning restore CS8767
        public int ConnectionTimeout => 0;
        public string Database => "";
        public ConnectionState State => ConnectionState.Closed;
        public IDbTransaction BeginTransaction() => throw new NotSupportedException();
        public IDbTransaction BeginTransaction(IsolationLevel il) => throw new NotSupportedException();
        public void ChangeDatabase(string databaseName) { }
        public void Close() { }
        public IDbCommand CreateCommand() => throw new NotSupportedException();
        public void Open() { }
        public void Dispose() { }
    }
}
