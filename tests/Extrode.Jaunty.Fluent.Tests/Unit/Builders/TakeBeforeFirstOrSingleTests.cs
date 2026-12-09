using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Builders;

/// <summary>
/// The First/Single terminals replaced a smaller caller-set <c>Take</c> with their own 1 or 2,
/// so <c>Take(1).SelectSingle()</c> read two rows and threw, and <c>Take(0)</c> still returned a row.
/// </summary>
public class TakeBeforeFirstOrSingleTests : IDisposable
{
    private readonly InMemoryDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void TakeOneThenSelectSingle_ReturnsTheOneRow()
    {
        var product = _db.Connection.From<Product>().OrderBy(p => p.ProductId).Take(1).SelectSingle();

        Assert.Equal(1, product.ProductId);
    }

    [Fact]
    public async Task TakeOneThenSelectSingleAsync_ReturnsTheOneRow()
    {
        var product = await _db.Connection.From<Product>().OrderBy(p => p.ProductId).Take(1)
            .SelectSingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, product.ProductId);
    }

    [Fact]
    public void TakeZeroThenSelectFirstOrDefault_ReturnsNull()
    {
        Assert.Null(_db.Connection.From<Product>().Take(0).SelectFirstOrDefault());
    }

    [Fact]
    public async Task TakeZeroThenSelectFirstOrDefaultAsync_ReturnsNull()
    {
        Assert.Null(await _db.Connection.From<Product>().Take(0)
            .SelectFirstOrDefaultAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ALargerTakeIsStillClampedToTheTerminal()
    {
        var builder = (QueryBuilder<Product>)_db.Connection.From<Product>().Take(5);

        Assert.Throws<InvalidOperationException>(() => builder.SelectSingle());
        Assert.Contains("LIMIT 5", builder.ToSql());
    }
}
