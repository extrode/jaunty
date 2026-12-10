using System.Data;
using System.Data.SQLite;
using System.Reflection;

using Extrode.Jaunty.Attributes;
using Extrode.Jaunty.Fluent.Internals;
using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;

using DatabaseGeneratedAttribute = System.ComponentModel.DataAnnotations.Schema.DatabaseGeneratedAttribute;
using DatabaseGeneratedOption = System.ComponentModel.DataAnnotations.Schema.DatabaseGeneratedOption;

namespace Extrode.Jaunty.Fluent.Tests.Integration;

public enum EnumBindingStatus
{
    Open = 0,
    Closed = 1,
}

[Table("enum_binding_ticket")]
public class EnumBindingTicket
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    [Column("id")]
    public int Id { get; set; }

    [Column("status")]
    [EnumStorage(EnumStorage.String)]
    public EnumBindingStatus Status { get; set; }
}

public sealed class FluentEnumBindingTests : IClassFixture<FluentDatabaseFixture>, IDisposable
{
    private readonly FluentDatabaseFixture _fixture;
    private readonly SQLiteConnection _connection;

    public FluentEnumBindingTests(FluentDatabaseFixture fixture)
    {
        _fixture = fixture;
        _connection = new SQLiteConnection("Data Source=:memory:");
        _connection.Open();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE enum_binding_ticket (id INTEGER PRIMARY KEY AUTOINCREMENT, status TEXT NOT NULL);";
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();

    private string ReadStatus(long id)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT status FROM enum_binding_ticket WHERE id = " + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private long InsertRaw(string status)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "INSERT INTO enum_binding_ticket (status) VALUES ('" + status + "'); SELECT last_insert_rowid();";
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Insert_ValuesEntity_StoresStringEnumByName()
    {
        long id = _connection.Into<EnumBindingTicket>()
            .Values(new EnumBindingTicket { Status = EnumBindingStatus.Closed })
            .Insert();

        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public async Task InsertAsync_ValuesEntity_StoresStringEnumByName()
    {
        long id = await _connection.Into<EnumBindingTicket>()
            .Values(new EnumBindingTicket { Status = EnumBindingStatus.Closed })
            .InsertAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public void Insert_ValuesAnonymousObject_StoresStringEnumByName()
    {
        long id = _connection.Into<EnumBindingTicket>()
            .Values(new { Status = EnumBindingStatus.Closed })
            .Insert();

        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public void Insert_ValueSelector_StoresStringEnumByName()
    {
        long id = _connection.Into<EnumBindingTicket>()
            .Value(t => t.Status, EnumBindingStatus.Closed)
            .Insert();

        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public void Update_SetSelector_StoresStringEnumByName()
    {
        long id = InsertRaw("Open");

        int rows = _connection.From<EnumBindingTicket>()
            .Set(t => t.Status, EnumBindingStatus.Closed)
            .Where(t => t.Id == (int)id)
            .Update();

        Assert.Equal(1, rows);
        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public async Task UpdateAsync_SetSelector_StoresStringEnumByName()
    {
        long id = InsertRaw("Open");

        int rows = await _connection.From<EnumBindingTicket>()
            .Set(t => t.Status, EnumBindingStatus.Closed)
            .Where(t => t.Id == (int)id)
            .UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, rows);
        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public void Update_SetAnonymousObject_StoresStringEnumByName()
    {
        long id = InsertRaw("Open");

        int rows = _connection.From<EnumBindingTicket>()
            .Set(new { Status = EnumBindingStatus.Closed })
            .Where(t => t.Id == (int)id)
            .Update();

        Assert.Equal(1, rows);
        Assert.Equal("Closed", ReadStatus(id));
    }

    [Fact]
    public void ParameterCollection_BindTo_ConvertsEnumToUnderlyingValue()
    {
        var parameters = new ParameterCollection();
        parameters.Add("@status", EnumBindingStatus.Closed);
        using IDbCommand command = _connection.CreateCommand();

        parameters.BindTo(command);

        object? bound = ((IDbDataParameter)command.Parameters[0]!).Value;
        Assert.IsType<int>(bound);
        Assert.Equal(1, bound);
    }

    [Fact]
    public void JoinedQuery_BindParameters_ConvertsEnumToUnderlyingValue()
    {
        object query = _fixture.Connection.From<Product>()
            .InnerJoin<Category>()
            .On(p => p.CategoryId, c => c.CategoryId)
            .Where("p.category_id", EnumBindingStatus.Closed);

        object? bound = InvokeBindParameters(query);

        Assert.IsType<int>(bound);
        Assert.Equal(1, bound);
    }

    [Fact]
    public void GroupedQuery_BindParameters_ConvertsEnumToUnderlyingValue()
    {
        object query = _fixture.Connection.From<Product>()
            .Where("category_id", EnumBindingStatus.Closed)
            .GroupBy(p => p.CategoryId);

        object? bound = InvokeBindParameters(query);

        Assert.IsType<int>(bound);
        Assert.Equal(1, bound);
    }

    private object? InvokeBindParameters(object query)
    {
        using IDbCommand command = _fixture.Connection.CreateCommand();
        MethodInfo bind = query.GetType().GetMethod(
            "BindParameters",
            BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            [typeof(IDbCommand)],
            null)!;
        bind.Invoke(query, [command]);
        Assert.Equal(1, command.Parameters.Count);
        return ((IDbDataParameter)command.Parameters[0]!).Value;
    }
}
