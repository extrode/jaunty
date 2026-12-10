using System.Linq.Expressions;

using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Fluent.Expressions;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Expressions;

public class WhereValueOperandRejectionTests
{
    [Table("value_operand_items")]
    public class Item
    {
        [Key]
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Prefix { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public int Offset { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal Cost { get; set; }
        public List<string> Tags { get; set; } = new();
    }

    private static string Translate(Expression<Func<Item, bool>> predicate) =>
        new WhereExpressionVisitor<Item>(new SQLiteDialect()).Translate(predicate).Sql;

    public static TheoryData<Expression<Func<Item, bool>>> ParameterReferencingValues() => new()
    {
        p => p.UnitPrice > p.Cost * 2,
        p => p.Cost * 2 < p.UnitPrice,
        p => p.Name.StartsWith(p.Prefix),
        p => p.Name.EndsWith(p.Prefix),
        p => p.Name.Contains(p.Prefix),
        p => p.FirstName.Equals(p.LastName),
        p => p.Name.Substring(p.Offset) == "x",
        p => p.Name.Substring(1, p.Offset) == "x",
        p => p.Tags.Contains("a"),
    };

    [Theory]
    [MemberData(nameof(ParameterReferencingValues))]
    public void AValueOperandReferencingTheEntity_IsRejectedAsNotSupported(Expression<Func<Item, bool>> predicate)
    {
        NotSupportedException ex = Assert.Throws<NotSupportedException>(() => Translate(predicate));

        Assert.Contains("refers to the entity", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACapturedValueOperand_StillTranslates()
    {
        string prefix = "Ch";

        string sql = Translate(p => p.Name.StartsWith(prefix));

        Assert.Contains("LIKE", sql, StringComparison.Ordinal);
    }
}
