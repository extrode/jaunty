using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Expressions;

/// <summary>
/// A nullable <c>.Value</c> read names its column in OrderBy, join keys and INSERT lists, but the
/// WHERE, JOIN and EXISTS predicate visitors rejected it as "a member of a column".
/// </summary>
public class NullableValueColumnTests : IDisposable
{
    private readonly InMemoryDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Where_NullableValueComparison_FiltersOnTheColumn()
    {
        var query = _db.Connection.From<Product>().Where(p => p.CategoryId!.Value == 2);

        Assert.Contains("category_id", query.ToSql());
        Assert.Equal("Aniseed Syrup", Assert.Single(query.Select()).ProductName);
    }

    [Fact]
    public async Task Where_NullableValueRangeAsync_FiltersOnTheColumn()
    {
        var rows = await _db.Connection.From<Product>()
            .Where(p => p.UnitPrice!.Value > 15m)
            .SelectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void JoinOn_NullableValueComparison_JoinsOnTheColumn()
    {
        var rows = _db.Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId!.Value == c.CategoryId)
            .SelectBoth();

        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(r.Item1.CategoryId, (short)r.Item2.CategoryId));
    }

    [Fact]
    public void WhereExists_NullableValueCorrelation_CorrelatesOnTheColumn()
    {
        int count = _db.Connection.From<Category>()
            .WhereExists<Product>((c, p) => p.CategoryId!.Value == c.CategoryId && p.UnitPrice!.Value < 15m)
            .Count();

        Assert.Equal(1, count);
    }

    [Fact]
    public void Where_MemberOfANullableValue_StillThrows()
    {
        Assert.Throws<NotSupportedException>(() =>
            _db.Connection.From<Product>().Where(p => p.UnitPrice!.Value.Scale == 2).ToSql());
    }
}
