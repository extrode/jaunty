namespace Extrode.Jaunty.FlatFiles.DuckDB.Tests.WriteBack;

public class RemoteWriteBackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"jaunty_remote_writeback_{Guid.NewGuid():N}");
    private readonly string _csv;

    public class Row
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public RemoteWriteBackTests()
    {
        Directory.CreateDirectory(_dir);
        _csv = Path.Combine(_dir, "rows.csv");
        File.WriteAllText(_csv, "Id,Name\n1,a\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("s3://bucket/rows.csv")]
    [InlineData("https://example.com/rows.csv")]
    public void AnInPlaceSaveOfARemoteCsvSource_IsRefused(string url)
    {
        var source = new CsvFileSource("rows", url, typeof(Row));

        var ex = Assert.Throws<InvalidOperationException>(() => DuckDb.RequireInPlaceWriteBackIsLossless(source));

        Assert.Contains("remote sources", ex.Message, StringComparison.Ordinal);
        Assert.Contains(url, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInPlaceSaveOfARemoteWorkbook_IsRefusedAsRemote()
    {
        var source = new ExcelFileSource("rows", "s3://bucket/book.xlsx", typeof(Row));

        var ex = Assert.Throws<InvalidOperationException>(() => DuckDb.RequireInPlaceWriteBackIsLossless(source));

        Assert.Contains("remote sources", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARemoteOutputUrl_ReachesCopyToUnchanged()
    {
        var options = new FlatFileOptions();
        options.AddCsv<Row>(_csv);
        using var db = new DuckDb(options);

        string sql = db.BuildCopyToSql(options.Sources[0], "s3://bucket/out.parquet");

        Assert.Contains("'s3://bucket/out.parquet'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ALocalOutputPath_IsStillResolvedToAFullPath()
    {
        var options = new FlatFileOptions();
        options.AddCsv<Row>(_csv);
        using var db = new DuckDb(options);

        string sql = db.BuildCopyToSql(options.Sources[0], "out.parquet");

        Assert.Contains(Path.GetFullPath("out.parquet"), sql, StringComparison.Ordinal);
    }
}
