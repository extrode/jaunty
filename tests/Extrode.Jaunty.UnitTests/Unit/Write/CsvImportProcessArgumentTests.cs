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

    [Theory]
    [InlineData("Usage: .import FILE TABLE\n")]
    [InlineData("ERROR: unknown option: \"-schema\".  Usage:\n.import FILE TABLE       Import data from FILE into TABLE\n")]
    public void AnOldCliUsageReply_FailsTheImport(string stderr)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => CsvImportExtensions.ThrowIfCliRejectedImport(stderr));
        Assert.Contains("3.32.0", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("t.csv:3: expected 2 columns but found 1 - filling the rest with NULL\n")]
    public void OtherCliStderr_DoesNotFailTheImport(string stderr)
        => CsvImportExtensions.ThrowIfCliRejectedImport(stderr);
}
