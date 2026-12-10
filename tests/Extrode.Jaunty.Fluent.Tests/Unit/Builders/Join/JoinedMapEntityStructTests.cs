using System.Data;

using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Fluent.Internals;
using Extrode.Jaunty.Internals.Entity;

namespace Extrode.Jaunty.Fluent.Tests.Unit.Builders.Join;

public class JoinedMapEntityStructTests
{
    public struct StructRow
    {
        [Column("id")]
        public int Id { get; set; }

        [Column("name")]
        public string? Name { get; set; }
    }

    [Fact]
    public void MapEntity_StructEntity_KeepsEveryColumnWritten()
    {
        EntityMetadata metadata = FluentMetadataCache.GetMetadata<StructRow>();

        var table = new DataTable();
        table.Columns.Add("skipped", typeof(int));
        var values = new List<object> { 99 };
        foreach (ColumnMetadata column in metadata.Columns)
        {
            if (column.PropertyName == nameof(StructRow.Id))
            {
                table.Columns.Add(column.ColumnName, typeof(int));
                values.Add(7);
            }
            else
            {
                table.Columns.Add(column.ColumnName, typeof(string));
                values.Add("seven");
            }
        }

        table.Rows.Add([.. values]);

        using DataTableReader reader = table.CreateDataReader();
        Assert.True(reader.Read());

        StructRow row = JoinedQueryBuilder<StructRow, StructRow>.MapEntity<StructRow>(metadata, reader, 1);

        Assert.Equal(7, row.Id);
        Assert.Equal("seven", row.Name);
    }
}
