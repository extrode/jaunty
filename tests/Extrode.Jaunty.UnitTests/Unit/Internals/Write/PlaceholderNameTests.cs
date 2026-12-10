using System.Text.RegularExpressions;

using Extrode.Jaunty.Internals.Write;

namespace Extrode.Jaunty.Tests.Unit.Internals.Write;

public class PlaceholderNameTests
{
    private static readonly Regex PlaceholderShape = new("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    [Theory]
    [InlineData("id")]
    [InlineData("Name")]
    [InlineData("price_usd")]
    [InlineData("_leading")]
    [InlineData("Größe")]
    public void For_NameOfLettersDigitsAndUnderscores_IsReturnedUnchanged(string columnName)
    {
        Assert.Same(columnName, PlaceholderName.For(columnName));
    }

    [Theory]
    [InlineData("price$usd", "price_usd_f39b6b7a")]
    [InlineData("#code", "_code_19ae56ff")]
    [InlineData("row$id", "row_id_badd0418")]
    [InlineData("$type", "_type_159f840b")]
    public void For_NameWithANonPlaceholderCharacter_IsTheStemPlusAStableHash(string columnName, string expected)
    {
        string placeholder = PlaceholderName.For(columnName);

        Assert.Equal(expected, placeholder);
        Assert.Matches(PlaceholderShape, placeholder);
    }

    [Fact]
    public void For_IsDeterministic()
    {
        Assert.Equal(PlaceholderName.For("price$usd"), PlaceholderName.For("price" + "$" + "usd"));
    }

    [Fact]
    public void For_NamesDifferingOnlyInDollarVersusUnderscore_GetDifferentPlaceholders()
    {
        Assert.NotEqual(
            PlaceholderName.For("price$usd"),
            PlaceholderName.For("price_usd"),
            StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(
            PlaceholderName.For("price$usd"),
            PlaceholderName.For("price#usd"),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Fnv1a_MatchesTheReferenceVector()
    {
        Assert.Equal(0xe40c292cu, PlaceholderName.Fnv1a("a"));
        Assert.Equal(0x811c9dc5u, PlaceholderName.Fnv1a(string.Empty));
    }
}
