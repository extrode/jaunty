using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Builders;

/// <summary>
/// The set-operation First/Single terminals replaced a smaller caller-set <c>Take</c> with their own
/// 1 or 2, so <c>Take(1).SelectSingle()</c> read two rows and threw, and <c>Take(0)</c> still returned a row.
/// </summary>
public class SetOperationTakeBeforeFirstOrSingleTests : IDisposable
{
    private readonly InMemoryDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private ISetOperationClause<Product> Union() =>
        _db.Connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(_db.Connection.From<Product>().Where(p => p.CategoryId == 2));

    [Fact]
    public void TakeOneThenSelectSingle_ReturnsTheOneRow()
    {
        Assert.Equal(3, Union().Select().Count);

        Product product = Union().Take(1).SelectSingle();

        Assert.NotNull(product.ProductName);
    }

    [Fact]
    public async Task TakeOneThenSelectSingleAsync_ReturnsTheOneRow()
    {
        Product product = await Union().Take(1).SelectSingleAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(product.ProductName);
    }

    [Fact]
    public void TakeZeroThenSelectFirstOrDefault_ReturnsNull()
    {
        Assert.Null(Union().Take(0).SelectFirstOrDefault());
    }

    [Fact]
    public async Task TakeZeroThenSelectFirstOrDefaultAsync_ReturnsNull()
    {
        Assert.Null(await Union().Take(0).SelectFirstOrDefaultAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ALargerTakeIsStillClampedToTheTerminal()
    {
        var union = Union().Take(5);

        Assert.Throws<InvalidOperationException>(() => union.SelectSingle());
        Assert.Contains("LIMIT 5", union.ToSql());
    }
}
