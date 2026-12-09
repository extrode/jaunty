using System.Data;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Internals;

namespace Extrode.Jaunty.Internals.Read;

/// <summary>
/// Hook for multi-entity mapping. Actual implementation resides in extensions or source-gen.
/// </summary>
internal sealed class MultiEntityMapper<T1, T2> where T1 : new() where T2 : new()
{
    // Keyed by reader column layout (field count + names), not just (typeof(T1), typeof(T2)) -
    // mirrors MultiEntityMapperN.cs's arity-3..7 BuildSchemaKey. CreateMapper does not read the
    // reader, and the built-in Extrode.Jaunty.Extensions.Reflection resolver returns a delegate
    // that does its own schema-keyed lookup per row, so for it every key maps to an equivalent
    // mapper and the schema key only costs a string join per query. The key is kept for custom
    // JauntyConfig.ReflectionMultiMapperResolver implementations whose delegate binds to the
    // column layout of the first reader it sees: keyed on the type pair alone, a second query
    // with a different layout would reuse that binding
    // (MultiEntityMapperTests.Build_Arity2_DifferentColumnSets_SameFieldCount_DoNotCollide).
    //
    // AUD-R26-053: bounded. The key is the result set's column-name list, so it is caller-controlled
    // through the SELECT list, and this was a ConcurrentDictionary that nothing ever removed from -
    // a permanent entry per distinct shape, for the process lifetime. See
    // BoundedCache.SchemaCacheMaxEntries for why the cap is 256 rather than the 4096 the two
    // parameter caches use.
    private static readonly BoundedCache<string, MultiEntityMapper<T1, T2>> _cache =
        new(StringComparer.Ordinal, BoundedCacheLimits.SchemaCacheMaxEntries);

    private readonly Action<T1, T2, IDataRecord> _map;

    private MultiEntityMapper(Action<T1, T2, IDataRecord> map) => _map = map;

    internal static MultiEntityMapper<T1, T2> Build(IDataReader reader)
    {
        string key = BuildSchemaKey(reader);

        MultiEntityMapper<T1, T2>? cached = _cache.Get(key);
        if (cached is not null)
            return cached;

        MultiEntityMapper<T1, T2> mapper = CreateMapper(reader);
        _cache.TryAdd(key, mapper);
        return mapper;
    }

    private static string BuildSchemaKey(IDataReader reader)
    {
        int fieldCount = reader.FieldCount;
        var parts = new string[fieldCount + 1];
        // AUD-R34-023: the generation is part of the key, so a JauntyConfig.ColumnNameResolver
        // change (or JauntyConfig.Reset()) retires mappers built under the old configuration
        // instead of serving them for the process lifetime. Same fix as the reflection-side
        // MultiEntityMapper caches this layer delegates to.
        parts[0] = ConfigurationGeneration.Current.ToString() + "|" + fieldCount.ToString();
        for (int i = 0; i < fieldCount; i++) parts[i + 1] = reader.GetName(i) ?? string.Empty;
        return string.Join("\u001F", parts);
    }

    /// <remarks>
    /// AUD-R26. This used to split the resolver's combined mapper into two one-entity closures -
    /// <c>(t1, r) =&gt; combined(t1, default!, r)</c> and <c>(t2, r) =&gt; combined(default!, t2, r)</c> -
    /// which every arity-2 call site then invoked in sequence, once per row. Two problems fell out
    /// of that, and both disappear by handing the combined mapper straight through.
    ///
    /// <para>
    /// The reflection side's combined delegate starts with <c>MultiEntityMapper&lt;T1, T2&gt;.Get(reader)</c>,
    /// whose per-reader memoization exists precisely because it is called per row - and every hit is
    /// validated by <c>ReaderCacheEntry.Matches</c>, which compares <c>reader.GetName(i)</c> across
    /// the full field count. Calling it twice per row doubled the one cost that memoization was
    /// added to remove: a 20-column join over 10k rows paid 20k lookups and 400k string comparisons
    /// where 10k and 200k would do. The N-ary path never had this shape; only arity 2 paid double.
    /// </para>
    ///
    /// <para>
    /// The <c>default!</c> arguments were the second problem. The reflection side's <c>Map</c>
    /// null-guards each target, so for a reference type the discarded half was skipped - but
    /// <c>T1</c>/<c>T2</c> are only constrained to <c>new()</c>, and for a value-type entity
    /// <c>default</c> is a zeroed struct, not null. That is not null, so <c>Map</c> ran that type's
    /// full setter list against a boxed throwaway copy and dropped it: work done, twice per row,
    /// with no observable effect.
    /// </para>
    /// </remarks>
    // The reader parameter is deliberately unread (R27 CF-3): it exists so the caller's cache key
    // can be the reader's column list, matching the arity-3..7 siblings' signature; the resolver
    // itself keys on the type pair alone.
    private static MultiEntityMapper<T1, T2> CreateMapper(IDataReader reader)
    {
        // AUD-R34-015: a struct entity is passed by value to the combined delegate, so its setters
        // write to a copy and the caller gets an all-default entity back. Same rejection as the
        // N-ary path - see MultiEntityMapperNGuard.RequireReferenceTypes.
        MultiEntityMapperNGuard.RequireReferenceTypes(new[] { typeof(T1), typeof(T2) });

        Func<Type, Type, object>? resolver = JauntyConfig.ReflectionMultiMapperResolver;
        if (resolver is null)
        {
            throw new InvalidOperationException(
                $"No multi-mapper found for types '{typeof(T1).Name}' and '{typeof(T2).Name}'. " +
                "Ensure 'Extrode.Jaunty.Extensions.Reflection' is loaded for runtime multi-mapping.");
        }

        object? resolved = resolver(typeof(T1), typeof(T2));
        if (resolved is Action<T1, T2, IDataRecord> combined)
            return new MultiEntityMapper<T1, T2>(combined);

        // AUD-R38-134: a resolver that is set but answered wrongly used to get the same "ensure the
        // extension is loaded" text as no resolver at all, telling the author of a custom resolver
        // to load a package that was already loaded. The N-ary guard names each case; so does this.
        string expected = $"Action<{typeof(T1).Name}, {typeof(T2).Name}, IDataRecord>";
        throw new InvalidOperationException(resolved is null
            ? $"JauntyConfig.ReflectionMultiMapperResolver returned null for arity 2 ({typeof(T1).Name}, {typeof(T2).Name}). It must return an {expected}."
            : $"JauntyConfig.ReflectionMultiMapperResolver returned a '{resolved.GetType().Name}' for arity 2 ({typeof(T1).Name}, {typeof(T2).Name}), where an {expected} was expected.");
    }

    /// <summary>Populates both targets from one row, in a single pass over the resolved mapper.</summary>
    internal void Map(T1 target1, T2 target2, IDataRecord record) => _map(target1, target2, record);
}