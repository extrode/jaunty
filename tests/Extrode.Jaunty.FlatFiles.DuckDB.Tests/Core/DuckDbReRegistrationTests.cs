using DuckDB.NET.Data;

using Extrode.Jaunty.FlatFiles.DuckDB.Tests.Helpers.Entities;

namespace Extrode.Jaunty.FlatFiles.DuckDB.Tests.Core;

public class DuckDbReRegistrationTests : IDisposable
{
    private const string SelectAll = "SELECT * FROM inventory ORDER BY \"ItemId\"";

    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), $"jaunty_reregister_{Guid.NewGuid():N}");
    private readonly string _firstCsv;
    private readonly string _secondCsv;

    public DuckDbReRegistrationTests()
    {
        Directory.CreateDirectory(_dataDir);
        _firstCsv = Path.Combine(_dataDir, "first.csv");
        _secondCsv = Path.Combine(_dataDir, "second.csv");

        WriteCsv(_firstCsv, "(1, 'Widget A', 'Electronics', 150, 29.99, true), (2, 'Widget B', 'Electronics', 0, 49.99, false)");
        WriteCsv(_secondCsv, "(10, 'Gadget', 'Tools', 5, 9.99, true), (11, 'Gizmo', 'Tools', 7, 19.99, true), (12, 'Doohickey', 'Tools', 0, 4.99, false)");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dataDir, true); } catch { }
    }

    private static void WriteCsv(string path, string values)
    {
        using var gen = new DuckDBConnection("DataSource=:memory:");
        gen.Open();
        using DuckDBCommand cmd = gen.CreateCommand();
        cmd.CommandText = $@"
            COPY (
                SELECT * FROM (VALUES {values}
                ) AS t(""ItemId"", ""ItemName"", ""Category"", ""StockQuantity"", ""UnitPrice"", ""InStock"")
            ) TO '{path.Replace("\\", "/").Replace("'", "''")}' (HEADER, DELIMITER ',')";
        cmd.ExecuteNonQuery();
    }

    private static IFileSource CsvSource(string path)
    {
        var options = new FlatFileOptions();
        options.AddCsv<InventoryItem>(path);
        return options.Sources[0];
    }

    private DuckDb OpenMutated()
    {
        var db = new DuckDb(new FlatFileOptions());
        db.RegisterSource(CsvSource(_firstCsv));
        Assert.Equal(1, db.Delete<InventoryItem>(i => i.ItemId == 2));
        return db;
    }

    [Fact]
    public void ReRegisteringAfterAMutation_ReadsTheNewFile()
    {
        using DuckDb db = OpenMutated();

        db.RegisterSource(CsvSource(_secondCsv));

        Assert.Equal([10, 11, 12], db.Query<InventoryItem>(SelectAll).Select(i => i.ItemId));
        Assert.False(db.IsModified<InventoryItem>());
        Assert.Equal(1, db.Delete<InventoryItem>(i => i.ItemId == 10));
        Assert.Equal([11, 12], db.Query<InventoryItem>(SelectAll).Select(i => i.ItemId));
    }

    [Fact]
    public async Task ReRegisteringAfterAMutation_ReadsTheNewFile_Async()
    {
        using DuckDb db = OpenMutated();

        await db.RegisterSourceAsync(CsvSource(_secondCsv));

        Assert.Equal([10, 11, 12], db.Query<InventoryItem>(SelectAll).Select(i => i.ItemId));
        Assert.False(db.IsModified<InventoryItem>());
        Assert.Equal(1, db.Delete<InventoryItem>(i => i.ItemId == 10));
        Assert.Equal([11, 12], db.Query<InventoryItem>(SelectAll).Select(i => i.ItemId));
    }

    [Fact]
    public void AFailedReRegistration_KeepsTheMutatedTable()
    {
        using DuckDb db = OpenMutated();

        Assert.ThrowsAny<Exception>(() => db.RegisterSource(CsvSource(Path.Combine(_dataDir, "missing.csv"))));

        Assert.Equal([1], db.Query<InventoryItem>(SelectAll).Select(i => i.ItemId));
        Assert.True(db.IsModified<InventoryItem>());
    }

    [Fact]
    public async Task AFailedReRegistration_KeepsTheMutatedTable_Async()
    {
        using DuckDb db = OpenMutated();

        await Assert.ThrowsAnyAsync<Exception>(async () => await db.RegisterSourceAsync(CsvSource(Path.Combine(_dataDir, "missing.csv"))));

        Assert.Equal([1], db.Query<InventoryItem>(SelectAll).Select(i => i.ItemId));
        Assert.True(db.IsModified<InventoryItem>());
    }
}
