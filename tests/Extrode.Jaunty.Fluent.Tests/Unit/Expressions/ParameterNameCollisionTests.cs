using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Expressions;

/// <summary>
/// A repeated parameter name is its base plus a number, which can spell another column's name, and
/// a NULL in a Contains collection was bound into the IN list, where it never matches a NULL row.
/// </summary>
public class ParameterNameCollisionTests : IDisposable
{
    private readonly InMemoryDatabase _db = new();

    public ParameterNameCollisionTests()
    {
        Execute(@"
            CREATE TABLE addresses (
                id INTEGER PRIMARY KEY,
                address TEXT,
                address2 TEXT,
                code TEXT,
                code_0 TEXT);
            INSERT INTO addresses VALUES (1, 'a', 'c', 'x', 'y');
            INSERT INTO addresses VALUES (2, 'b', 'c', 'z', 'y');
            INSERT INTO addresses VALUES (3, 'b', 'd', 'x', 'w');
            INSERT INTO products (product_name, category_id, discontinued) VALUES ('Uncategorised', NULL, 0);");
    }

    public void Dispose() => _db.Dispose();

    private void Execute(string sql)
    {
        using var command = _db.Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Where_RepeatedBaseSpellsAnotherColumn_BindsDistinctNames()
    {
        var rows = _db.Connection.From<AddressRow>()
            .Where(a => (a.Address == "a" || a.Address == "b") && a.Address2 == "c")
            .Select();

        Assert.Equal(new[] { 1, 2 }, rows.Select(r => r.Id).OrderBy(id => id));
    }

    [Fact]
    public async Task WhereOrAnd_RepeatedBaseAcrossCallsAsync_BindsDistinctNames()
    {
        var rows = await _db.Connection.From<AddressRow>()
            .Where(a => a.Address == "a")
            .Or(a => a.Address == "b")
            .And(a => a.Address2 == "d")
            .SelectAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, Assert.Single(rows).Id);
    }

    [Fact]
    public void Where_InNameSpellsAnotherColumn_BindsDistinctNames()
    {
        var codes = new[] { "x", "z" };

        var rows = _db.Connection.From<AddressRow>()
            .Where(a => codes.Contains(a.Code) && a.Code0 == "y")
            .Select();

        Assert.Equal(new[] { 1, 2 }, rows.Select(r => r.Id).OrderBy(id => id));
    }

    [Fact]
    public void Contains_WithANullElement_MatchesNullRows()
    {
        var categories = new short?[] { 2, null };

        var rows = _db.Connection.From<Product>().Where(p => categories.Contains(p.CategoryId)).Select();

        Assert.Equal(new[] { "Aniseed Syrup", "Uncategorised" }, rows.Select(r => r.ProductName).OrderBy(n => n));
    }

    [Fact]
    public async Task Contains_WithOnlyNullAsync_MatchesNullRows()
    {
        var categories = new List<short?> { null };

        var rows = await _db.Connection.From<Product>()
            .Where(p => categories.Contains(p.CategoryId))
            .SelectAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Uncategorised", Assert.Single(rows).ProductName);
    }

    [Fact]
    public void Contains_WithANullElement_StaysGroupedUnderAnd()
    {
        var categories = new short?[] { 1, null };

        var rows = _db.Connection.From<Product>()
            .Where(p => categories.Contains(p.CategoryId) && p.ProductName != "Chai")
            .Select();

        Assert.Equal(new[] { "Chang", "Uncategorised" }, rows.Select(r => r.ProductName).OrderBy(n => n));
    }

    [Table("addresses")]
    public class AddressRow
    {
        [Key]
        [Column("id")]
        public int Id { get; set; }

        [Column("address")]
        public string? Address { get; set; }

        [Column("address2")]
        public string? Address2 { get; set; }

        [Column("code")]
        public string? Code { get; set; }

        [Column("code_0")]
        public string? Code0 { get; set; }
    }
}
