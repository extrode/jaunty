using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Interfaces;

namespace Extrode.Jaunty.Fluent.SourceGen.Tests.Entities;

[Table("dollar_column_widgets")]
public partial class DollarColumnWidget : IMapped<DollarColumnWidget>
{
    [Key]
    [Column("row$id")]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public long RowId { get; set; }

    [Column("price$usd")]
    public long PriceDollar { get; set; }

    [Column("price_usd")]
    public long PriceUnderscore { get; set; }
}
