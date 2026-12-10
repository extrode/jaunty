namespace Extrode.Jaunty.Fluent.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialCacheCollection
{
    public const string Name = "Serial process-wide caches";
}
