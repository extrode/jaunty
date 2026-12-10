using System.Data;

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

    private DuckDb OpenRows()
    {
        var options = new FlatFileOptions();
        options.AddCsv<Row>(_csv);
        return new DuckDb(options);
    }

    [Fact]
    public void ExportAndSave_ToASchemeOutsideTheAllowlist_AreRejected()
    {
        using DuckDb db = OpenRows();

        Assert.Equal("outputPath", Assert.Throws<ArgumentException>(() => db.Export<Row>("ftp://host/out.csv")).ParamName);
        Assert.Equal("outputPath", Assert.Throws<ArgumentException>(() => db.Save<Row>("ftp://host/out.csv")).ParamName);
    }

    [Fact]
    public async Task ExportAsyncAndSaveAsync_ToASchemeOutsideTheAllowlist_AreRejected()
    {
        using DuckDb db = OpenRows();

        Assert.Equal("outputPath", (await Assert.ThrowsAsync<ArgumentException>(async () => await db.ExportAsync<Row>("ftp://host/out.csv"))).ParamName);
        Assert.Equal("outputPath", (await Assert.ThrowsAsync<ArgumentException>(async () => await db.SaveAsync<Row>("ftp://host/out.csv"))).ParamName);
    }

    private DuckDb OpenRowsWithUnreachableExtensionRepository()
    {
        DuckDb db = OpenRows();
        string extensions = Path.Combine(_dir, "extensions").Replace("\\", "/");
        using IDbCommand cmd = db.Connection.CreateCommand();
        cmd.CommandText =
            $"SET extension_directory = '{extensions}'; " +
            "SET custom_extension_repository = 'http://127.0.0.1:9'; " +
            "SET autoinstall_known_extensions = false; " +
            "SET autoload_known_extensions = false;";
        cmd.ExecuteNonQuery();
        return db;
    }

    [Fact]
    public void Export_ToARemoteUrl_InstallsTheExtensionExplicitly()
    {
        using DuckDb db = OpenRowsWithUnreachableExtensionRepository();

        Exception ex = Assert.ThrowsAny<Exception>(() => db.Export<Row>("s3://bucket/out.csv"));

        Assert.Contains("127.0.0.1:9", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportAsync_ToARemoteUrl_InstallsTheExtensionExplicitly()
    {
        using DuckDb db = OpenRowsWithUnreachableExtensionRepository();

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(async () => await db.ExportAsync<Row>("s3://bucket/out.csv"));

        Assert.Contains("127.0.0.1:9", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_ToARemoteUrl_InstallsTheExtensionExplicitly()
    {
        using DuckDb db = OpenRowsWithUnreachableExtensionRepository();

        Exception ex = Assert.ThrowsAny<Exception>(() => db.Save<Row>("s3://bucket/out.csv"));

        Assert.Contains("127.0.0.1:9", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAsync_ToARemoteUrl_InstallsTheExtensionExplicitly()
    {
        using DuckDb db = OpenRowsWithUnreachableExtensionRepository();

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(async () => await db.SaveAsync<Row>("s3://bucket/out.csv"));

        Assert.Contains("127.0.0.1:9", ex.Message, StringComparison.Ordinal);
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
