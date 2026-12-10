using System.Data;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Fluent.Tests.Entities;
using Extrode.Jaunty.Fluent.Tests.Helpers;
using Extrode.Jaunty.Interceptors;

namespace Extrode.Jaunty.Fluent.Tests.Unit;

/// <summary>
/// AUD-R26 (batch 5, high/security; part of the interception cluster). Extrode.Jaunty.Fluent contained
/// <b>zero</b> occurrences of <c>InterceptorPipeline</c> and zero of <c>JauntyConfig.Logger</c>.
/// Thirty methods across twelve files built, bound and executed a command inline, and not one
/// consulted either hook.
///
/// <para>
/// Whether a fluent call was auditable was therefore decided by an implementation detail the caller
/// could not see: terminals that delegate to a core extension method were intercepted because
/// <em>core</em> intercepts, and terminals that ran their own command were not. The split ran
/// <em>inside a single builder</em> - <c>.Select()</c> on a joined query was audited and
/// <c>.SelectBoth()</c> on the identical query was not.
/// </para>
///
/// <para>
/// Every fluent write was unseen. Someone registering <c>Extrode.Jaunty.Diagnostics.AuditInterceptor</c> for
/// a compliance requirement and writing through the fluent API got an empty audit log, while
/// <see cref="ICommandInterceptor"/>'s own remarks promised "<i>as do all write operations</i>".
/// </para>
///
/// <para>
/// These cases are the finding's own measurement table, turned into assertions.
/// </para>
/// </summary>
public class FluentObservabilityTests : IClassFixture<FluentDatabaseFixture>, IDisposable
{
    private readonly FluentDatabaseFixture _fixture;
    private readonly CountingInterceptor _interceptor = new();
    private readonly List<string> _logged = [];
    private readonly List<object?> _loggedParameters = [];

    public FluentObservabilityTests(FluentDatabaseFixture fixture)
    {
        _fixture = fixture;

        JauntyConfig.ClearInterceptors();
        JauntyConfig.AddInterceptor(_interceptor);
        JauntyConfig.Logger = (sql, parameters) =>
        {
            _logged.Add(sql);
            _loggedParameters.Add(parameters);
        };
    }

    public void Dispose()
    {
        JauntyConfig.ClearInterceptors();
        JauntyConfig.Logger = null;
        GC.SuppressFinalize(this);
    }

    private sealed class CountingInterceptor : ICommandInterceptor
    {
        public int Executing { get; private set; }
        public int Executed { get; private set; }
        public string? LastSql { get; private set; }
        public object? LastParameters { get; private set; }

        public ValueTask OnCommandExecutingAsync(CommandContext context, CancellationToken cancellationToken)
        {
            Executing++;
            LastSql = context.CommandText;
            LastParameters = context.Parameters;
            return default;
        }

        public ValueTask OnCommandExecutedAsync(CommandContext context, CancellationToken cancellationToken)
        {
            Executed++;
            return default;
        }

        public ValueTask OnCommandFailedAsync(CommandContext context, Exception exception, CancellationToken cancellationToken) => default;
    }

    private void AssertObserved(string what)
    {
        Assert.True(_interceptor.Executing > 0,
            $"'{what}' executed a command that no registered ICommandInterceptor ever saw. " +
            "Fluent terminals that run their own command used to bypass the pipeline entirely.");

        Assert.True(_interceptor.Executed > 0,
            $"'{what}' reported Executing but never Executed - the pipeline did not wrap the whole operation.");

        Assert.NotNull(_interceptor.LastSql);
    }

    private IDbConnection Connection => _fixture.Connection;

    // ------------------------------------------------------------------
    // Reads that were already seen - controls, must not regress
    // ------------------------------------------------------------------

    [Fact]
    public void APlainSelectIsObserved()
    {
        _ = Connection.From<Product>().Select();
        AssertObserved("From<Product>().Select()");
    }

    [Fact]
    public void AJoinedSelectIsObserved()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .Select();

        AssertObserved("From<Product>().InnerJoin<Category>().On(..).Select()");
    }

    // ------------------------------------------------------------------
    // The split inside a single builder - .Select() was seen, .SelectBoth()
    // on the identical query was not
    // ------------------------------------------------------------------

    [Fact]
    public void SelectBothOnTheSameJoinIsObservedToo()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .SelectBoth();

        AssertObserved("From<Product>().InnerJoin<Category>().On(..).SelectBoth()");
    }

    [Fact]
    public void SelectPartialOnAJoinIsObserved()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .SelectPartial("p.product_id, c.category_name");

        AssertObserved("SelectPartial on a join");
    }

    // ------------------------------------------------------------------
    // Grouped reads - previously unseen
    // ------------------------------------------------------------------

    [Fact]
    public void AGroupedSelectIsObserved()
    {
        _ = Connection.From<Product>()
            .GroupBy(p => p.CategoryId)
            .Select(g => new { Key = g.Key, Count = g.Count() });

        AssertObserved("From<Product>().GroupBy(..).Select(..)");
    }

    // ------------------------------------------------------------------
    // Writes - the whole fluent write surface was unseen
    // ------------------------------------------------------------------

    [Fact]
    public void AFluentInsertIsObserved()
    {
        _ = Connection.Into<Product>()
            .Value(p => p.ProductName, "observability-probe")
            .Insert();

        AssertObserved("Into<Product>().Value(..).Insert()");
        Assert.Contains(_logged, sql => sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AFluentUpdateIsObserved()
    {
        _ = Connection.Into<Product>()
            .Value(p => p.ProductName, "observability-update-seed")
            .Insert();

        _ = Connection.From<Product>()
            .Set(p => p.ProductName, "observability-updated")
            .Where(p => p.ProductName == "observability-update-seed")
            .Update();

        AssertObserved("From<Product>().Set(..).Where(..).Update()");
        Assert.Contains(_logged, sql => sql.Contains("UPDATE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AFluentDeleteIsObserved()
    {
        _ = Connection.Into<Product>()
            .Value(p => p.ProductName, "observability-delete-seed")
            .Insert();

        _ = Connection.From<Product>()
            .Where(p => p.ProductName == "observability-delete-seed")
            .Delete();

        AssertObserved("From<Product>().Where(..).Delete()");
        Assert.Contains(_logged, sql => sql.Contains("DELETE", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------
    // Async twins
    // ------------------------------------------------------------------

    [Fact]
    public async Task AFluentInsertAsyncIsObserved()
    {
        _ = await Connection.Into<Product>()
            .Value(p => p.ProductName, "observability-probe-async")
            .InsertAsync(TestContext.Current.CancellationToken);

        AssertObserved("Into<Product>().Value(..).InsertAsync()");
    }

    [Fact]
    public async Task SelectPartialAsyncIsObserved()
    {
        _ = await Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .SelectPartialAsync(
                "p.product_id, c.category_name",
                TestContext.Current.CancellationToken);

        AssertObserved("SelectPartialAsync on a join");
    }

    // ------------------------------------------------------------------
    // The logger was the other half of the same gap
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // AUD-R31: what is reported must be what executes
    // ------------------------------------------------------------------

    [Fact]
    public void AJoinedMappedSelectFirstReportsThePagedSqlItActuallyExecutes()
    {
        // SelectWithMapper applied the limit inside the callback CommandObservation.Execute
        // wraps, so the pipeline was handed the un-paginated text while the command that ran
        // carried LIMIT.
        _ = Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .SelectFirst(r => r.GetInt32(0));

        AssertObserved("SelectFirst(mapper) on a join");
        Assert.Contains("LIMIT", _interceptor.LastSql!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AJoinedMappedSelectFirstAsyncReportsThePagedSqlItActuallyExecutes()
    {
        _ = await Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .SelectFirstAsync(r => r.GetInt32(0), TestContext.Current.CancellationToken);

        AssertObserved("SelectFirstAsync(mapper) on a join");
        Assert.Contains("LIMIT", _interceptor.LastSql!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheLoggerSeesFluentCommandsToo()
    {
        JauntyConfig.ClearInterceptors();

        _ = Connection.From<Product>()
            .InnerJoin<Category>()
            .On((p, c) => p.CategoryId == c.CategoryId)
            .SelectBoth();

        Assert.NotEmpty(_logged);
    }

    private void AssertInterceptorAndLoggerSawTheSameParameters()
    {
        Assert.NotNull(_interceptor.LastParameters);
        Assert.Same(_interceptor.LastParameters, Assert.Single(_loggedParameters));
    }

    [Fact]
    public void ThreeTableSelectAllDescribesItsParametersOnce()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>()
            .On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>()
            .On(p => p.SupplierId, s => s.SupplierId)
            .Where((p, c, s) => p.ProductId > 0)
            .SelectAll();

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task ThreeTableSelectAllAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.From<Product>()
            .InnerJoin<Category>()
            .On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>()
            .On(p => p.SupplierId, s => s.SupplierId)
            .Where((p, c, s) => p.ProductId > 0)
            .SelectAllAsync(TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void FourTableSelectAllDescribesItsParametersOnce()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>().On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>().On(p => p.SupplierId, s => s.SupplierId)
            .LeftJoin<Product, Category, Supplier, Order>().On("orders.order_id > 0")
            .Where((p, c, s, o) => p.ProductId > 0)
            .SelectAll();

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task FourTableSelectAllAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.From<Product>()
            .InnerJoin<Category>().On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>().On(p => p.SupplierId, s => s.SupplierId)
            .LeftJoin<Product, Category, Supplier, Order>().On("orders.order_id > 0")
            .Where((p, c, s, o) => p.ProductId > 0)
            .SelectAllAsync(TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void InsertDescribesItsParametersOnce()
    {
        _ = Connection.Into<Product>()
            .Value(p => p.ProductName, "observability-describe-once")
            .Insert();

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task InsertAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.Into<Product>()
            .Value(p => p.ProductName, "observability-describe-once-async")
            .InsertAsync(TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    private IJoinedQuery<Product, Category> TwoTable() =>
        Connection.From<Product>()
            .InnerJoin<Category>()
            .On(p => p.CategoryId, c => c.CategoryId)
            .Where((p, c) => p.ProductId > 0);

    [Fact]
    public void JoinedSelectBothDescribesItsParametersOnce()
    {
        _ = TwoTable().SelectBoth();

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task JoinedSelectBothAsyncDescribesItsParametersOnce()
    {
        _ = await TwoTable().SelectBothAsync(TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void JoinedMapperSelectDescribesItsParametersOnce()
    {
        _ = TwoTable().Select(r => r.GetInt32(0));

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task JoinedMapperSelectAsyncDescribesItsParametersOnce()
    {
        _ = await TwoTable().SelectAsync(r => r.GetInt32(0), TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void JoinedSelectPartialDescribesItsParametersOnce()
    {
        _ = TwoTable().SelectPartial("p.product_id, c.category_name");

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task JoinedSelectPartialAsyncDescribesItsParametersOnce()
    {
        _ = await TwoTable().SelectPartialAsync("p.product_id, c.category_name", TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void GroupedSelectDescribesItsParametersOnce()
    {
        _ = Connection.From<Product>()
            .Where(p => p.ProductId > 0)
            .GroupBy(p => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() });

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task GroupedSelectAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.From<Product>()
            .Where(p => p.ProductId > 0)
            .GroupBy(p => p.CategoryId)
            .SelectAsync(g => new { CategoryId = g.Key, Count = g.Count() }, TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void GroupedJoinSelectDescribesItsParametersOnce()
    {
        _ = TwoTable()
            .GroupBy((p, c) => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() });

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task GroupedJoinSelectAsyncDescribesItsParametersOnce()
    {
        _ = await TwoTable()
            .GroupBy((p, c) => p.CategoryId)
            .SelectAsync(g => new { CategoryId = g.Key, Count = g.Count() }, TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void GroupedThreeTableJoinSelectDescribesItsParametersOnce()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>().On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>().On(p => p.SupplierId, s => s.SupplierId)
            .Where((p, c, s) => p.ProductId > 0)
            .GroupBy((p, c, s) => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() });

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task GroupedThreeTableJoinSelectAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.From<Product>()
            .InnerJoin<Category>().On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>().On(p => p.SupplierId, s => s.SupplierId)
            .Where((p, c, s) => p.ProductId > 0)
            .GroupBy((p, c, s) => p.CategoryId)
            .SelectAsync(g => new { CategoryId = g.Key, Count = g.Count() }, TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void GroupedFourTableJoinSelectDescribesItsParametersOnce()
    {
        _ = Connection.From<Product>()
            .InnerJoin<Category>().On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>().On(p => p.SupplierId, s => s.SupplierId)
            .LeftJoin<Product, Category, Supplier, Order>().On("orders.order_id > 0")
            .Where((p, c, s, o) => p.ProductId > 0)
            .GroupBy((p, c, s, o) => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() });

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task GroupedFourTableJoinSelectAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.From<Product>()
            .InnerJoin<Category>().On(p => p.CategoryId, c => c.CategoryId)
            .InnerJoin<Supplier>().On(p => p.SupplierId, s => s.SupplierId)
            .LeftJoin<Product, Category, Supplier, Order>().On("orders.order_id > 0")
            .Where((p, c, s, o) => p.ProductId > 0)
            .GroupBy((p, c, s, o) => p.CategoryId)
            .SelectAsync(g => new { CategoryId = g.Key, Count = g.Count() }, TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public void DeleteDescribesItsParametersOnce()
    {
        _ = Connection.From<Product>().Where(p => p.ProductName == "observability-no-such-row").Delete();

        AssertInterceptorAndLoggerSawTheSameParameters();
    }

    [Fact]
    public async Task UpdateAsyncDescribesItsParametersOnce()
    {
        _ = await Connection.From<Product>()
            .Set(p => p.ProductName, "observability-renamed")
            .Where(p => p.ProductName == "observability-no-such-row")
            .UpdateAsync(TestContext.Current.CancellationToken);

        AssertInterceptorAndLoggerSawTheSameParameters();
    }
}
