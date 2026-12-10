namespace Extrode.Jaunty.Scaffolding.Cli.Tests;

public class SqlClientAotPinTests
{
    [Fact]
    public void TheToolShipsSqlClient7_BecauseSqlClient8FailsNativeAotPublish()
    {
        Version version = typeof(Microsoft.Data.SqlClient.SqlConnection).Assembly.GetName().Version!;

        Assert.Equal(7, version.Major);
    }
}
