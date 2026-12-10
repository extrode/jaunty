using System.Globalization;

namespace Extrode.Jaunty.Fluent.Expressions;

/// <summary>
/// Issues the value-parameter names the WHERE and EXISTS visitors bind, from the per-query counts
/// they share.
/// </summary>
/// <remarks>
/// A repeat of a base name is the base plus a number, so it can spell another column's base name:
/// the second <c>address</c> parameter is <c>address2</c>, which is also the first parameter of a
/// column called <c>address2</c>, and <c>ParameterCollection.Add</c> refused the valid query as a
/// duplicate. Every issued name is therefore recorded as taken, and a candidate that is taken is
/// skipped. A key in the counts means "this name has been issued"; its value is how
/// many names have been tried from it as a base.
/// </remarks>
internal static class ParameterNameAllocator
{
    public static string Next(Dictionary<string, int> counts, string prefix, string baseName)
    {
        int count = counts.TryGetValue(baseName, out int issued) ? issued : 0;
        string name;

        do
        {
            count++;
            name = count == 1 ? baseName : baseName + count.ToString(CultureInfo.InvariantCulture);
        }
        while (count > 1 && counts.ContainsKey(name));

        counts[baseName] = count;
        if (count > 1)
            counts[name] = 1;

        return prefix + name;
    }
}
