using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Fluent.Internals;
using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Internals;

/// <summary>
/// An enum constant reached the IFormattable arm of FormatLiteral and came out as its member name,
/// a bare identifier in the SQL.
/// </summary>
public class EnumLiteralTests : IDisposable
{
    private readonly InMemoryDatabase _db = new();

    public void Dispose() => _db.Dispose();

    public enum OrderKind
    {
        Wholesale = 1,
        Retail = 2
    }

    public enum WideKind : long
    {
        Big = 5_000_000_000
    }

    [Flags]
    public enum Shelf
    {
        Top = 1,
        Bottom = 4
    }

    [Theory]
    [InlineData(OrderKind.Retail, "2")]
    [InlineData((OrderKind)7, "7")]
    [InlineData(WideKind.Big, "5000000000")]
    [InlineData(Shelf.Top | Shelf.Bottom, "5")]
    public void FormatLiteral_Enum_IsTheUnderlyingNumber(object value, string expected)
    {
        Assert.Equal(expected, HavingExpressionHelpers.FormatLiteral(value, new SQLiteDialect()));
    }

    [Fact]
    public void GroupedProjection_EnumConstant_IsANumber()
    {
        string sql = _db.Connection.From<Product>()
            .GroupBy(p => p.CategoryId)
            .ToSql(g => new { g.Key, Kind = OrderKind.Retail });

        Assert.DoesNotContain("Retail", sql);
        Assert.Contains("2", sql);
    }

    [Fact]
    public void Projection_EnumConstant_IsANumber()
    {
        string sql = _db.Connection.From<Product>().ToSql(p => new { p.ProductId, Kind = OrderKind.Wholesale });

        Assert.DoesNotContain("Wholesale", sql);
    }
}
