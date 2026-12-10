using Extrode.Jaunty.FlatFiles.Interfaces;

namespace Extrode.Jaunty.FlatFiles.DuckDB.Tests.Write;

public class RejectedWriteLeavesTheViewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"jaunty_rejected_write_{Guid.NewGuid():N}");
    private readonly string _csv;

    public class Row
    {
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    public RejectedWriteLeavesTheViewTests()
    {
        Directory.CreateDirectory(_dir);
        _csv = Path.Combine(_dir, "rows.csv");
        File.WriteAllText(_csv, "Id,Name\n1,a\n2,b\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
        GC.SuppressFinalize(this);
    }

    private (DuckDb Db, IFileSource Source) Open()
    {
        var options = new FlatFileOptions();
        options.AddCsv<Row>(_csv);
        return (new DuckDb(options), options.Sources[0]);
    }

    [Fact]
    public void AnUntranslatablePredicate_DoesNotPromoteOnUpdate()
    {
        var (db, source) = Open();
        using (db)
        {
            Assert.Throws<NotSupportedException>(() => db.Update<Row>(r => r.Name!.GetHashCode() == 1, r => r.Name!, "z"));
            Assert.False(source.IsPromotedToTable);
        }
    }

    [Fact]
    public void AnUnresolvableColumn_DoesNotPromoteOnUpdate()
    {
        var (db, source) = Open();
        using (db)
        {
            Assert.Throws<ArgumentException>(() => db.Update<Row>(r => r.Id == 1, r => r.Id + 1, 5));
            Assert.False(source.IsPromotedToTable);
        }
    }

    [Fact]
    public async Task AnUntranslatablePredicate_DoesNotPromoteOnUpdateAsync()
    {
        var (db, source) = Open();
        await using (db)
        {
            await Assert.ThrowsAsync<NotSupportedException>(async () => await db.UpdateAsync<Row>(r => r.Name!.GetHashCode() == 1, r => r.Name!, "z"));
            Assert.False(source.IsPromotedToTable);
        }
    }

    [Fact]
    public void AnUntranslatablePredicate_DoesNotPromoteOnDelete()
    {
        var (db, source) = Open();
        using (db)
        {
            Assert.Throws<NotSupportedException>(() => db.Delete<Row>(r => r.Name!.GetHashCode() == 1));
            Assert.False(source.IsPromotedToTable);
        }
    }

    [Fact]
    public async Task AnUntranslatablePredicate_DoesNotPromoteOnDeleteAsync()
    {
        var (db, source) = Open();
        await using (db)
        {
            await Assert.ThrowsAsync<NotSupportedException>(async () => await db.DeleteAsync<Row>(r => r.Name!.GetHashCode() == 1));
            Assert.False(source.IsPromotedToTable);
        }
    }

    [Fact]
    public void ATranslatableUpdate_StillPromotesAndWrites()
    {
        var (db, source) = Open();
        using (db)
        {
            Assert.Equal(1, db.Update<Row>(r => r.Id == 1, r => r.Name!, "z"));
            Assert.True(source.IsPromotedToTable);
        }
    }
}
