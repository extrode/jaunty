using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Builders;

public class SetOperationAfterPagingTests : IClassFixture<FluentDatabaseFixture>
{
    private readonly FluentDatabaseFixture _fixture;

    public SetOperationAfterPagingTests(FluentDatabaseFixture fixture) => _fixture = fixture;

    private ISetOperationClause<Product> Chain() =>
        _fixture.Connection.From<Product>().Where(p => p.CategoryId == 1)
            .Union(_fixture.Connection.From<Product>().Where(p => p.CategoryId == 2));

    private IQueryTerminal<Product> Category3() =>
        _fixture.Connection.From<Product>().Where(p => p.CategoryId == 3);

    [Fact]
    public void UnionAfterTake_Throws()
    {
        ISetOperationClause<Product> paged = Chain().Take(1);

        Assert.Throws<NotSupportedException>(() => paged.Union(Category3()));
    }

    [Fact]
    public void UnionAllAfterSkip_Throws()
    {
        ISetOperationClause<Product> paged = Chain().Skip(1);

        Assert.Throws<NotSupportedException>(() => paged.UnionAll(Category3()));
    }

    [Fact]
    public void ExceptAfterTake_Throws()
    {
        ISetOperationClause<Product> paged = Chain().Take(1);

        Assert.Throws<NotSupportedException>(() => paged.Except(Category3()));
    }

    [Fact]
    public void IntersectAfterTake_Throws()
    {
        ISetOperationClause<Product> paged = Chain().Take(1);

        Assert.Throws<NotSupportedException>(() => paged.Intersect(Category3()));
    }

    [Fact]
    public void TakeAfterLastSetOperation_StillWorks()
    {
        List<Product> rows = Chain().Union(Category3()).Take(1).Select();

        Assert.Single(rows);
    }
}
