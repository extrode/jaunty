using System.Data;

using Extrode.Jaunty.Core;

using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Integration;

/// <summary>
/// The three- and four-table queries lacked the typed and mapper terminals the two-table query
/// has, so adding a third join broke code that compiled at two tables.
/// </summary>
public class FluentJoin3And4TypedTerminalTests : IClassFixture<FluentDatabaseFixture>
{
    private readonly FluentDatabaseFixture _fixture;

    public FluentJoin3And4TypedTerminalTests(FluentDatabaseFixture fixture) => _fixture = fixture;

    private IJoinedQuery3<Product, Category, Supplier> ThreeTable() =>
        _fixture.Connection.From<Product>("p")
            .InnerJoin<Category>("c")
            .On("p.category_id", "c.category_id")
            .InnerJoin<Supplier>("s")
            .On("p.supplier_id", "s.supplier_id");

    private IJoinedQuery4<Product, Category, Supplier, Order> FourTable() =>
        _fixture.Connection.From<Product>("p")
            .InnerJoin<Category>("c")
            .On("p.category_id", "c.category_id")
            .InnerJoin<Supplier>("s")
            .On("p.supplier_id", "s.supplier_id")
            .LeftJoin<Product, Category, Supplier, Order>("o")
            .On("o.order_id = 0");

    private static readonly CommandOptions Options = new(commandTimeout: 30);

    private static string Name(IDataReader reader) => reader.GetString(reader.GetOrdinal("product_name"));

    [Fact]
    public void ThreeTable_TypedAndMapperSelects_ReturnEveryRow()
    {
        int rows = ThreeTable().SelectAll().Count;

        Assert.Equal(rows, ThreeTable().Select<Product>().Count);
        Assert.Equal(rows, ThreeTable().Select<Category>().Count);
        Assert.Equal(rows, ThreeTable().Select(Name).Count);
        Assert.NotNull(ThreeTable().SelectFirst<Category>().CategoryName);
        Assert.False(string.IsNullOrEmpty(ThreeTable().SelectFirst(Name)));
        Assert.NotNull(ThreeTable().SelectFirstOrDefault<Product>());
        Assert.NotNull(ThreeTable().SelectFirstOrDefault(Name));
    }

    [Fact]
    public async Task ThreeTable_TypedAndMapperSelectsAsync_ReturnEveryRow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int rows = (await ThreeTable().SelectAllAsync(ct)).Count;

        Assert.Equal(rows, (await ThreeTable().SelectAsync<Product>(ct)).Count);
        Assert.Equal(rows, (await ThreeTable().SelectAsync(Name, ct)).Count);
        Assert.NotNull((await ThreeTable().SelectFirstAsync<Category>(ct)).CategoryName);
        Assert.False(string.IsNullOrEmpty(await ThreeTable().SelectFirstAsync(Name, ct)));
        Assert.NotNull(await ThreeTable().SelectFirstOrDefaultAsync<Product>(ct));
        Assert.NotNull(await ThreeTable().SelectFirstOrDefaultAsync(Name, ct));
    }

    [Fact]
    public void ThreeTable_PartialMapperSelects_MapTheNamedColumns()
    {
        int rows = ThreeTable().SelectAll().Count;
        var single = ThreeTable().Where((p, c, s) => p.ProductId == 1);

        Assert.Equal(rows, ThreeTable().SelectPartial("p.product_name", Name).Count);
        Assert.Equal(rows, ThreeTable().SelectPartial("p.product_name", Name, Options).Count);
        Assert.False(string.IsNullOrEmpty(ThreeTable().SelectPartialFirst("p.product_name", Name)));
        Assert.NotNull(ThreeTable().SelectPartialFirstOrDefault("p.product_name", Name, Options));
        Assert.Equal(single.SelectFirst().ProductName, single.SelectPartialSingle("p.product_name", Name));
        Assert.Equal(single.SelectFirst().ProductName, single.SelectPartialSingleOrDefault("p.product_name", Name, Options));
    }

    [Fact]
    public async Task ThreeTable_PartialMapperSelectsAsync_MapTheNamedColumns()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int rows = ThreeTable().SelectAll().Count;
        var single = ThreeTable().Where((p, c, s) => p.ProductId == 1);

        Assert.Equal(rows, (await ThreeTable().SelectPartialAsync("p.product_name", Name, ct)).Count);
        Assert.False(string.IsNullOrEmpty(await ThreeTable().SelectPartialFirstAsync("p.product_name", Name, Options, ct)));
        Assert.NotNull(await ThreeTable().SelectPartialFirstOrDefaultAsync("p.product_name", Name, ct));
        Assert.Equal(single.SelectFirst().ProductName, await single.SelectPartialSingleAsync("p.product_name", Name, ct));
        Assert.Equal(single.SelectFirst().ProductName, await single.SelectPartialSingleOrDefaultAsync("p.product_name", Name, Options, ct));
    }

    [Fact]
    public void FourTable_TypedMapperAndPartialSelects_ReturnEveryRow()
    {
        int rows = FourTable().SelectAll().Count;

        Assert.Equal(rows, FourTable().Select<Product>().Count);
        Assert.Equal(rows, FourTable().Select(Name).Count);
        Assert.NotNull(FourTable().SelectFirst<Category>().CategoryName);
        Assert.NotNull(FourTable().SelectFirstOrDefault(Name));
        Assert.Equal(rows, FourTable().SelectPartial("p.product_name", Name, Options).Count);
        Assert.False(string.IsNullOrEmpty(FourTable().SelectPartialFirst("p.product_name", Name)));
        Assert.NotNull(FourTable().Where((p, c, s, o) => p.ProductId == 1).SelectPartialSingleOrDefault("p.product_name", Name));
    }

    [Fact]
    public async Task FourTable_TypedMapperAndPartialSelectsAsync_ReturnEveryRow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int rows = (await FourTable().SelectAllAsync(ct)).Count;

        Assert.Equal(rows, (await FourTable().SelectAsync<Product>(ct)).Count);
        Assert.Equal(rows, (await FourTable().SelectAsync(Name, ct)).Count);
        Assert.NotNull(await FourTable().SelectFirstOrDefaultAsync<Category>(ct));
        Assert.False(string.IsNullOrEmpty(await FourTable().SelectFirstAsync(Name, ct)));
        Assert.Equal(rows, (await FourTable().SelectPartialAsync("p.product_name", Name, Options, ct)).Count);
        Assert.NotNull(await FourTable().Where((p, c, s, o) => p.ProductId == 1).SelectPartialSingleAsync("p.product_name", Name, ct));
    }
}
