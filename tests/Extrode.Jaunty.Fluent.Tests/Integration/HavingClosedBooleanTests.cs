using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Integration;

public class HavingClosedBooleanTests : IClassFixture<FluentDatabaseFixture>
{
    private readonly FluentDatabaseFixture _fixture;

    public HavingClosedBooleanTests(FluentDatabaseFixture fixture) => _fixture = fixture;

    private IJoinedQuery<Product, Category> Joined() =>
        _fixture.Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId);

    [Fact]
    public void Joined_CapturedTrueFlagInAndAlso_RendersAsTautology()
    {
        bool includeSmall = true;

        string sql = Joined()
            .GroupBy((p, c) => p.CategoryId)
            .Having(g => g.Count() > 1 && includeSmall)
            .ToSql(g => new { g.Key, Count = g.Count() });

        Assert.EndsWith("HAVING (COUNT(*) > @count AND 1 = 1)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Joined_CapturedFalseFlagInOrElse_RendersAsContradiction()
    {
        bool includeSmall = false;

        string sql = Joined()
            .GroupBy((p, c) => p.CategoryId)
            .Having(g => includeSmall || g.Count() > 1)
            .ToSql(g => new { g.Key, Count = g.Count() });

        Assert.EndsWith("HAVING (1 = 0 OR COUNT(*) > @count)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_CapturedTrueFlagInAndAlso_RendersAsTautology()
    {
        bool includeSmall = true;

        string sql = _fixture.Connection.From<Product>()
            .GroupBy(p => p.CategoryId)
            .Having(g => g.Count() > 1 && includeSmall)
            .ToSql(g => new { CategoryId = g.Key, Count = g.Count() });

        Assert.Contains(" AND 1 = 1)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_NegatedCapturedFlag_RendersAsContradiction()
    {
        bool includeSmall = true;

        string sql = _fixture.Connection.From<Product>()
            .GroupBy(p => p.CategoryId)
            .Having(g => g.Count() > 1 && !includeSmall)
            .ToSql(g => new { CategoryId = g.Key, Count = g.Count() });

        Assert.Contains(" AND 1 = 0)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_CapturedFalseFlag_FiltersEveryGroup()
    {
        bool includeSmall = false;

        var rows = _fixture.Connection.From<Product>()
            .GroupBy(p => p.CategoryId)
            .Having(g => g.Count() > 0 && includeSmall)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() });

        Assert.Empty(rows);
    }
}
