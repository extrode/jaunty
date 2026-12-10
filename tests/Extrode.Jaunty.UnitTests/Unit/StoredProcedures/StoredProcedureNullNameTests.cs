using System.Data;

using Extrode.Jaunty.Core;
using Extrode.Jaunty.StoredProcedure;

using Microsoft.Data.Sqlite;

namespace Extrode.Jaunty.Tests.Unit.StoredProcedures;

public class StoredProcedureNullNameTests
{
    public sealed class Row
    {
        public int Id { get; set; }
    }

    private static readonly Dictionary<string, Func<IDbConnection, Task>> Calls = new()
    {
        ["List"] = c => Task.FromResult(c.ExecuteStoredProcedure<Row>(null!)),
        ["List+params"] = c => Task.FromResult(c.ExecuteStoredProcedure<Row>(null!, new { Id = 1 })),
        ["List+options"] = c => Task.FromResult(c.ExecuteStoredProcedure<Row>(null!, CommandOptions<Row>.WithTimeout(5))),
        ["List+params+options"] = c => Task.FromResult(c.ExecuteStoredProcedure<Row>(null!, new { Id = 1 }, CommandOptions<Row>.WithTimeout(5))),
        ["List+sp"] = c => Task.FromResult(c.ExecuteStoredProcedure<Row>(null!, (SpParameters?)null)),
        ["First"] = c => Task.FromResult(c.ExecuteStoredProcedureFirst<Row>(null!)),
        ["First+params"] = c => Task.FromResult(c.ExecuteStoredProcedureFirst<Row>(null!, new { Id = 1 })),
        ["First+params+options"] = c => Task.FromResult(c.ExecuteStoredProcedureFirst<Row>(null!, new { Id = 1 }, CommandOptions<Row>.WithTimeout(5))),
        ["First+sp"] = c => Task.FromResult(c.ExecuteStoredProcedureFirst<Row>(null!, (SpParameters?)null)),
        ["FirstOrDefault"] = c => Task.FromResult(c.ExecuteStoredProcedureFirstOrDefault<Row>(null!)),
        ["FirstOrDefault+params"] = c => Task.FromResult(c.ExecuteStoredProcedureFirstOrDefault<Row>(null!, new { Id = 1 })),
        ["FirstOrDefault+params+options"] = c => Task.FromResult(c.ExecuteStoredProcedureFirstOrDefault<Row>(null!, new { Id = 1 }, CommandOptions<Row>.WithTimeout(5))),
        ["FirstOrDefault+sp"] = c => Task.FromResult(c.ExecuteStoredProcedureFirstOrDefault<Row>(null!, (SpParameters?)null)),
        ["Scalar"] = c => Task.FromResult(c.ExecuteStoredProcedureScalar<int>(null!)),
        ["Scalar+params"] = c => Task.FromResult(c.ExecuteStoredProcedureScalar<int>(null!, new { Id = 1 })),
        ["Scalar+params+options"] = c => Task.FromResult(c.ExecuteStoredProcedureScalar<int>(null!, new { Id = 1 }, CommandOptions<int>.WithTimeout(5))),
        ["Scalar+sp"] = c => Task.FromResult(c.ExecuteStoredProcedureScalar<int>(null!, (SpParameters?)null)),
        ["NonQuery"] = c => Task.FromResult(c.ExecuteStoredProcedureNonQuery(null!)),
        ["NonQuery+params"] = c => Task.FromResult(c.ExecuteStoredProcedureNonQuery(null!, new { Id = 1 })),
        ["NonQuery+options"] = c => Task.FromResult(c.ExecuteStoredProcedureNonQuery(null!, CommandOptions.WithTimeout(5))),
        ["NonQuery+params+options"] = c => Task.FromResult(c.ExecuteStoredProcedureNonQuery(null!, new { Id = 1 }, CommandOptions.WithTimeout(5))),
        ["NonQuery+sp"] = c => Task.FromResult(c.ExecuteStoredProcedureNonQuery(null!, (SpParameters?)null)),
        ["ListAsync"] = async c => await c.ExecuteStoredProcedureAsync<Row>(null!),
        ["ListAsync+params"] = async c => await c.ExecuteStoredProcedureAsync<Row>(null!, new { Id = 1 }),
        ["ListAsync+options"] = async c => await c.ExecuteStoredProcedureAsync<Row>(null!, CommandOptions<Row>.WithTimeout(5)),
        ["ListAsync+params+options"] = async c => await c.ExecuteStoredProcedureAsync<Row>(null!, new { Id = 1 }, CommandOptions<Row>.WithTimeout(5)),
        ["ListAsync+sp"] = async c => await c.ExecuteStoredProcedureAsync<Row>(null!, (SpParameters?)null, CancellationToken.None),
        ["FirstAsync"] = async c => await c.ExecuteStoredProcedureFirstAsync<Row>(null!),
        ["FirstAsync+params+options"] = async c => await c.ExecuteStoredProcedureFirstAsync<Row>(null!, new { Id = 1 }, CommandOptions<Row>.WithTimeout(5)),
        ["FirstAsync+sp"] = async c => await c.ExecuteStoredProcedureFirstAsync<Row>(null!, (SpParameters?)null, CancellationToken.None),
        ["FirstOrDefaultAsync"] = async c => await c.ExecuteStoredProcedureFirstOrDefaultAsync<Row>(null!),
        ["FirstOrDefaultAsync+params+options"] = async c => await c.ExecuteStoredProcedureFirstOrDefaultAsync<Row>(null!, new { Id = 1 }, CommandOptions<Row>.WithTimeout(5)),
        ["FirstOrDefaultAsync+sp"] = async c => await c.ExecuteStoredProcedureFirstOrDefaultAsync<Row>(null!, (SpParameters?)null, CancellationToken.None),
        ["ScalarAsync"] = async c => await c.ExecuteStoredProcedureScalarAsync<int>(null!),
        ["ScalarAsync+params+options"] = async c => await c.ExecuteStoredProcedureScalarAsync<int>(null!, new { Id = 1 }, CommandOptions<int>.WithTimeout(5)),
        ["ScalarAsync+sp"] = async c => await c.ExecuteStoredProcedureScalarAsync<int>(null!, (SpParameters?)null, CancellationToken.None),
        ["NonQueryAsync"] = async c => await c.ExecuteStoredProcedureNonQueryAsync(null!),
        ["NonQueryAsync+params"] = async c => await c.ExecuteStoredProcedureNonQueryAsync(null!, new { Id = 1 }),
        ["NonQueryAsync+options"] = async c => await c.ExecuteStoredProcedureNonQueryAsync(null!, CommandOptions.WithTimeout(5)),
        ["NonQueryAsync+params+options"] = async c => await c.ExecuteStoredProcedureNonQueryAsync(null!, new { Id = 1 }, CommandOptions.WithTimeout(5)),
        ["NonQueryAsync+sp"] = async c => await c.ExecuteStoredProcedureNonQueryAsync(null!, (SpParameters?)null, CancellationToken.None),
    };

    public static TheoryData<string> Overloads()
    {
        var data = new TheoryData<string>();
        foreach (string name in Calls.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task ANullProcedureName_ThrowsArgumentNullException(string overload)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");

        ArgumentNullException ex = await Assert.ThrowsAsync<ArgumentNullException>(() => Calls[overload](connection));

        Assert.Equal("procedureName", ex.ParamName);
    }
}
