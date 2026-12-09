using System.Data.SQLite;

using Extrode.Jaunty.Dialects;
using Extrode.Jaunty.Internals;

using Xunit;

namespace Extrode.Jaunty.Tests.Unit.Dialects;

[Collection("Dialect Factory State")]
public class DialectResolutionGenerationTests
{
    [Fact]
    public void AResolutionThatRacedAnInvalidation_IsNotLeftCached()
    {
        SqlDialectFactory.InvalidateResolvedDialects();
        var stale = new SQLiteDialect();

        int generation = SqlDialectFactory.ResolutionGeneration;
        SqlDialectFactory.InvalidateResolvedDialects();
        SqlDialectFactory.CacheResolution(typeof(SQLiteConnection), stale, generation);

        using var connection = new SQLiteConnection();
        Assert.NotSame(stale, SqlDialectFactory.GetDialect(connection));
    }

    [Fact]
    public void AResolutionWithNoInvalidationInBetween_IsCached()
    {
        SqlDialectFactory.InvalidateResolvedDialects();
        var resolved = new SQLiteDialect();

        SqlDialectFactory.CacheResolution(typeof(SQLiteConnection), resolved, SqlDialectFactory.ResolutionGeneration);

        using var connection = new SQLiteConnection();
        Assert.Same(resolved, SqlDialectFactory.GetDialect(connection));
        SqlDialectFactory.InvalidateResolvedDialects();
    }

    [Fact]
    public void ReRegisteringTheSameDialectInstance_LeavesDerivedCachesAlone()
    {
        var dialect = new SQLiteDialect();
        try
        {
            SqlDialectFactory.RegisterDialect("ReRegisteredProbeConnection", dialect);
            int before = ConfigurationGeneration.Current;

            SqlDialectFactory.RegisterDialect("ReRegisteredProbeConnection", dialect);

            Assert.Equal(before, ConfigurationGeneration.Current);
        }
        finally
        {
            SqlDialectFactory.ResetRegistrations();
        }
    }

    [Fact]
    public void RegisteringADifferentDialectInstance_StillInvalidates()
    {
        try
        {
            SqlDialectFactory.RegisterDialect("ReRegisteredProbeConnection", new SQLiteDialect());
            int before = ConfigurationGeneration.Current;

            SqlDialectFactory.RegisterDialect("ReRegisteredProbeConnection", new SQLiteDialect());

            Assert.NotEqual(before, ConfigurationGeneration.Current);
        }
        finally
        {
            SqlDialectFactory.ResetRegistrations();
        }
    }
}
