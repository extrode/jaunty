using System.Data;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Extensions.Npgsql;
using Extrode.Jaunty.Import;

using Npgsql;

using Xunit;

namespace Extrode.Jaunty.Tests.Integration.Import;

/// <summary>
/// The contract that replaced the five <c>connection.GetType().GetMethod(...)</c> probes on the
/// PostgreSQL client-side COPY path. The probes returned null under trimming; the
/// <c>BeginTextImport</c> one then fell through to server-side COPY, and the <c>Cancel</c> ones
/// committed the rows written before a mid-file failure while the caller saw an exception saying
/// the import had failed.
/// </summary>
[Collection("Copy Import Provider")]
public class CopyImportProviderTests : IDisposable
{
    private readonly CopyImportFactory? _previousFactory = JauntyConfig.CopyImportFactory;
    private readonly CopyImportFactoryAsync? _previousAsyncFactory = JauntyConfig.CopyImportFactoryAsync;

    public void Dispose()
    {
        JauntyConfig.Reconfigure(jc =>
        {
            jc.CopyImportFactory = _previousFactory;
            jc.CopyImportFactoryAsync = _previousAsyncFactory;
        });
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void UseInstallsAFactory()
    {
        JauntyConfig.Reconfigure(jc => jc.CopyImportFactory = null);

        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());

        Assert.NotNull(JauntyConfig.CopyImportFactory);
    }

    [Fact]
    public void UseInstallsAnAsyncFactory()
    {
        JauntyConfig.Reconfigure(jc => jc.CopyImportFactoryAsync = null);

        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());

        Assert.NotNull(JauntyConfig.CopyImportFactoryAsync);
    }

    [Fact]
    public async Task TheNpgsqlAsyncFactoryDeclinesConnectionsItDoesNotOwn()
    {
        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");

        ICopyImportWriter? writer = await JauntyConfig.CopyImportFactoryAsync!(connection, "COPY x FROM STDIN", CancellationToken.None);

        Assert.Null(writer);
    }

    [Fact]
    public async Task TheNpgsqlAsyncFactoryAcceptsAnNpgsqlConnection()
    {
        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());
        using var connection = new NpgsqlConnection("Host=localhost");

        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await JauntyConfig.CopyImportFactoryAsync!(connection, "COPY x FROM STDIN", CancellationToken.None));
    }

    [Fact]
    public void TheNpgsqlFactoryDeclinesConnectionsItDoesNotOwn()
    {
        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");

        ICopyImportWriter? writer = JauntyConfig.CopyImportFactory!(connection, "COPY x FROM STDIN");

        Assert.Null(writer);
    }

    [Fact]
    public void TheNpgsqlFactoryAcceptsAnNpgsqlConnection()
    {
        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());
        using var connection = new NpgsqlConnection("Host=localhost");

        // Not open, so it cannot start a copy - but it must recognise the type and try, rather than
        // decline the way it declines SQLite above. Declining is what the old reflection probe did
        // when trimming removed BeginTextImport, and it was silent.
        Assert.ThrowsAny<Exception>(() =>
            JauntyConfig.CopyImportFactory!(connection, "COPY x FROM STDIN"));
    }

    [Fact]
    public void WithNoProviderRegisteredAPostgresImportSaysSoInsteadOfFallingBack()
    {
        JauntyConfig.Reconfigure(jc => jc.CopyImportFactory = null);
        using var connection = new NpgsqlConnection("Host=localhost");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            CsvImportExtensions.RequireCopyImportProvider(connection));

        Assert.Contains("Extrode.Jaunty.Extensions.Npgsql", ex.Message);
        Assert.Contains("UseNpgsqlCopy()", ex.Message);
    }

    [Fact]
    public void TheGuardStaysOutOfTheWayOfEveryOtherProvider()
    {
        JauntyConfig.Reconfigure(jc => jc.CopyImportFactory = null);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");

        // Only Npgsql connections need a provider; the server-side COPY FROM fallback that other
        // PostgreSQL-compatible connections take is still a supported path.
        CsvImportExtensions.RequireCopyImportProvider(connection);
    }

    [Fact]
    public void TheGuardIsSilentOnceAProviderIsRegistered()
    {
        JauntyConfig.Reconfigure(jc => jc.UseNpgsqlCopy());
        using var connection = new NpgsqlConnection("Host=localhost");

        CsvImportExtensions.RequireCopyImportProvider(connection);
    }

    [Fact]
    public void OnTheAsyncPathAnAsyncFactoryAloneSatisfiesTheGuard()
    {
        JauntyConfig.Reconfigure(jc =>
        {
            jc.CopyImportFactory = null;
            jc.CopyImportFactoryAsync = (_, _, _) => new ValueTask<ICopyImportWriter?>((ICopyImportWriter?)null);
        });
        using var connection = new NpgsqlConnection("Host=localhost");

        CsvImportExtensions.RequireCopyImportProvider(connection, asyncPath: true);
        Assert.Throws<InvalidOperationException>(() => CsvImportExtensions.RequireCopyImportProvider(connection));
    }

    [Fact]
    public void TheImportPathCarriesNoReflectionAnyMore()
    {
        string source = File.ReadAllText(FindCsvImportSource());

        Assert.DoesNotContain("GetMethod(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("using System.Reflection;", source, StringComparison.Ordinal);
        Assert.Contains("CopyImportFactory", source, StringComparison.Ordinal);
    }

    private static string FindCsvImportSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "Extrode.Jaunty", "Import", "CsvImport.cs");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("src/Extrode.Jaunty/Import/CsvImport.cs was not found above the test binary.");
    }
}
