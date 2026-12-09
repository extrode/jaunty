namespace Extrode.Jaunty.Tests.Unit.Write;

public class CsvImportProcessArgumentTests
{
    [Theory]
    [InlineData("abc", "abc")]
    [InlineData(@"C:\data\db.sqlite", @"C:\data\db.sqlite")]
    [InlineData("", "\"\"")]
    [InlineData("a b", "\"a b\"")]
    [InlineData("a\tb", "\"a\tb\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData(@"a\ b", "\"a\\ b\"")]
    [InlineData(@"a b\", "\"a b\\\\\"")]
    [InlineData(@"a b\\", "\"a b\\\\\\\\\"")]
    [InlineData("a\\\"b", "\"a\\\\\\\"b\"")]
    [InlineData(".import --skip 1 \"C:/x y/f.csv\" \"GROUP\"", "\".import --skip 1 \\\"C:/x y/f.csv\\\" \\\"GROUP\\\"\"")]
    public void QuoteProcessArgument_FollowsTheArgvQuotingRules(string argument, string expected)
        => Assert.Equal(expected, CsvImportExtensions.QuoteProcessArgument(argument));
}
