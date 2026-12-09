using Xunit;

namespace Extrode.Jaunty.Tests.Unit;

/// <summary>
/// Tests that assert on the entry count of a process-wide cache run alone, so a concurrently
/// running test that fills the same cache cannot change the count mid-test.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideCacheCountCollection
{
    public const string Name = "Process-wide cache counts";
}
