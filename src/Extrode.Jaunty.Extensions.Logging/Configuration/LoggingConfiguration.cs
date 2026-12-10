using Microsoft.Extensions.Logging;

namespace Extrode.Jaunty.Configuration;

/// <summary>
/// Provides configuration options for Extrode.Jaunty's logging behavior.
/// </summary>
public sealed class LoggingConfiguration
{
    private readonly SensitiveNameSet _sensitiveParameterNames = new();

    /// <summary>
    /// Gets or sets the minimum log level for Extrode.Jaunty commands.
    /// </summary>
    /// <remarks>
    /// Default is <see cref="LogLevel.Information"/>. This is the level the executing and completed
    /// entries are written at, so the host's own filter decides whether they appear;
    /// <see cref="LogLevel.None"/> turns them off. Failures are always written at
    /// <see cref="LogLevel.Error"/>, and a slow query at <see cref="LogLevel.Warning"/> or at this
    /// level, whichever is higher.
    /// </remarks>
    public LogLevel MinimumLogLevel { get; set; } = LogLevel.Information;

    /// <summary>
    /// Gets or sets the threshold for slow query logging.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Commands that take longer than this threshold are logged at <see cref="LogLevel.Warning"/> or at
    /// <see cref="MinimumLogLevel"/>, whichever is higher; a <see cref="MinimumLogLevel"/> of
    /// <see cref="LogLevel.None"/> still logs them at <see cref="LogLevel.Warning"/>.
    /// </para>
    /// <para>
    /// Default is 1 second. Set to <see cref="TimeSpan.Zero"/> to disable slow query logging.
    /// </para>
    /// </remarks>
    public TimeSpan SlowQueryThreshold { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Gets or sets whether parameter values should be included in log output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When true, parameter values are logged alongside the SQL command.
    /// Sensitive parameters (see <see cref="SensitiveParameterNames"/>) are always masked.
    /// </para>
    /// <para>
    /// Default is true. Set to false to disable parameter logging for security or privacy.
    /// </para>
    /// </remarks>
    public bool LogParameters { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the SQL command text should be included in log output.
    /// </summary>
    /// <remarks>
    /// Default is true. Set to false to only log execution times and metadata.
    /// </remarks>
    public bool LogSql { get; set; } = true;

    /// <summary>
    /// Gets or sets whether execution time should be included in log output.
    /// </summary>
    /// <remarks>
    /// Default is true. When enabled, all logged commands include elapsed time in milliseconds.
    /// </remarks>
    public bool LogExecutionTime { get; set; } = true;

    /// <summary>
    /// Gets the set of parameter names that should be masked in log output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Parameter names in this set will have their values replaced with "***MASKED***" in log output.
    /// Comparison is case-insensitive and, by default, matches a configured name as a <em>whole
    /// word</em> anywhere in the parameter name - see <see cref="SensitiveParameterMatching"/>. So the
    /// seeded <c>Password</c> also masks <c>NewPassword</c>, <c>PasswordHash</c> and
    /// <c>password_hash</c>, and the seeded <c>Token</c> also masks <c>AccessToken</c> and
    /// <c>RefreshToken</c> - but not <c>TokenizerVersion</c>, where "Token" is not a word. A word
    /// also matches with or without a trailing plural <c>s</c>, so the seeded <c>Credentials</c>
    /// masks <c>UserCredential</c> and the seeded <c>ApiKey</c> masks <c>ApiKeys</c>. Under
    /// <see cref="Configuration.SensitiveParameterMatching.Exact"/> none of this applies: only the
    /// whole name, as configured, is masked.
    /// </para>
    /// <para>
    /// Seeded by default: "Password", "Secret", "Token", "ApiKey", "ApiSecret", "Credentials",
    /// "PrivateKey". Add your own with <see cref="WithSensitiveParameters"/>; a name you add is
    /// matched the same way, so adding "Ssn" also masks "EmployeeSsnValue".
    /// </para>
    /// </remarks>
    public ISet<string> SensitiveParameterNames => _sensitiveParameterNames;

    /// <summary>
    /// Gets or sets how parameter names are compared against <see cref="SensitiveParameterNames"/>.
    /// Default is <see cref="Configuration.SensitiveParameterMatching.WholeWord"/>.
    /// </summary>
    /// <remarks>
    /// AUD-R26 (batch 4, medium/security). This was fixed exact-equality matching, which meant the
    /// seeded names masked almost nothing real: <c>NewPassword</c>, <c>PasswordHash</c>,
    /// <c>AccessToken</c>, <c>RefreshToken</c>, <c>ClientSecret</c> and <c>Api_Key</c> all logged in
    /// clear, at Information level, with <see cref="LogParameters"/> defaulting to
    /// <see langword="true"/> and nothing in the documentation saying matching was exact.
    /// <para>
    /// <b>This is a behaviour change</b>: names that used to log in clear are now masked. It can
    /// still over-mask, but only on a real word - <c>TokenizerVersion</c> is safe because "Token" is
    /// not a word in it, whereas adding a broad name like "Key" of your own would mask
    /// <c>PartitionKey</c> and <c>SortKey</c> along with the credentials you meant. Prefer specific
    /// names; where over-masking does happen, a masked column is a nuisance and a logged credential
    /// is an incident. Set this to
    /// <see cref="Configuration.SensitiveParameterMatching.Exact"/> to restore the old behaviour:
    /// a parameter is masked only when its whole name, less any <c>@</c>, <c>:</c>, <c>?</c> or
    /// <c>$</c> prefix, equals a configured name ignoring case.
    /// </para>
    /// </remarks>
    public SensitiveParameterMatching SensitiveParameterMatching { get; set; } = SensitiveParameterMatching.WholeWord;

    /// <summary>
    /// Whether <paramref name="parameterName"/> should have its value masked in log output.
    /// </summary>
    /// <remarks>
    /// Lives here rather than in <see cref="Interceptors.LoggingInterceptor"/> so that the
    /// configuration owns the definition of "sensitive", and anything else that formats parameters
    /// answers the question the same way.
    /// </remarks>
    public bool IsSensitiveParameter(string? parameterName)
    {
        if (string.IsNullOrEmpty(parameterName))
            return false;

        // AUD-R38-010: Exact used to compare word sequences, so "apikey" (one word) never equalled
        // the seeded "ApiKey" (two) and logged in clear, though Exact is documented as the old
        // whole-name, case-insensitive match - which is what it is again now.
        if (SensitiveParameterMatching == SensitiveParameterMatching.Exact)
            return _sensitiveParameterNames.ExactNames.Contains(StripPrefix(parameterName!));

        List<string> candidate = SplitWords(parameterName!);
        if (candidate.Count == 0)
            return false;

        // AUD-R35-139 and AUD-R35-140. This used to re-split every configured name on every call -
        // eight List/StringBuilder pairs per parameter with the seeded set, once per parameter per
        // logged command - and it enumerated the live HashSet while doing it, so a
        // WithSensitiveParameters() call on one thread threw InvalidOperationException out of a
        // logging call on another. The set now splits each name once when it changes and publishes
        // the result as an immutable snapshot; reading that snapshot is a single volatile read.
        List<string>[] needles = _sensitiveParameterNames.SplitNames;

        for (int i = 0; i < needles.Length; i++)
        {
            if (ContainsSequence(candidate, needles[i]) || ContainsJoined(candidate, needles[i]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether one of <paramref name="candidate"/>'s words spells <paramref name="needle"/>'s words
    /// run together, ignoring case.
    /// </summary>
    /// <remarks>
    /// AUD-R42 F01: a single-case name has no camel-case boundary, so <c>@apikey</c> and
    /// <c>APIKEY</c> split into one word and never matched the seeded <c>ApiKey</c> (two words) -
    /// they logged in clear under WholeWord while Exact masked them.
    /// </remarks>
    private static bool ContainsJoined(List<string> candidate, List<string> needle)
    {
        if (needle.Count < 2)
            return false;

        int length = 0;
        for (int i = 0; i < needle.Count; i++)
            length += needle[i].Length;

        for (int c = 0; c < candidate.Count; c++)
        {
            string word = candidate[c];
            if (word.Length < length - 1 || word.Length > length + 1)
                continue;

            int position = 0;
            bool matched = true;
            for (int i = 0; i < needle.Count - 1 && matched; i++)
            {
                matched = string.Compare(word, position, needle[i], 0, needle[i].Length, StringComparison.OrdinalIgnoreCase) == 0;
                position += needle[i].Length;
            }

            // AUD-R43 F01-1: the last word may differ by a plural "s", as in WordMatches, so
            // "apikeys" matches ApiKey.
            if (matched && word.Length - position >= 2 && WordMatches(word.Substring(position), needle[needle.Count - 1]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Splits a parameter name into words, dropping a leading provider prefix, treating
    /// <c>_</c>, <c>-</c> and <c>.</c> as separators and breaking on camel-case boundaries - so
    /// <c>@api_key</c>, <c>Api-Key</c> and <c>apiKey</c> all yield <c>[api, key]</c>.
    /// </summary>
    /// <remarks>
    /// Word boundaries rather than a plain substring test, because a substring test over-matches in
    /// a way that quietly makes the log useless: "Token" occurs inside <c>TokenizerVersion</c>, and
    /// masking a tokenizer's version number teaches people to turn masking off. Splitting into words
    /// keeps every real hit - <c>AccessToken</c>, <c>RefreshToken</c>, <c>TokenValue</c> - and drops
    /// that class of false positive.
    /// </remarks>
    private static string StripPrefix(string name) =>
        name.Length > 0 && name[0] is '@' or ':' or '?' or '$' ? name.Substring(1) : name;

    private static List<string> SplitWords(string name)
    {
        var words = new List<string>();
        int start = name.Length > 0 && name[0] is '@' or ':' or '?' or '$' ? 1 : 0;

        var current = new System.Text.StringBuilder(name.Length);

        void Flush()
        {
            if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        for (int i = start; i < name.Length; i++)
        {
            char c = name[i];

            if (c is '_' or '-' or '.')
            {
                Flush();
                continue;
            }

            // AUD-R41 F01: a digit run is its own word, so "Password1" and "Token2Value" yield
            // [Password, 1] and [Token, 2, Value] and the seeded names still match them.
            if (current.Length > 0 && char.IsDigit(c) != char.IsDigit(name[i - 1]))
            {
                Flush();
            }
            else if (char.IsUpper(c) && current.Length > 0)
            {
                char previous = name[i - 1];

                // "accessToken" -> Access|Token, and "APIKey" -> API|Key (an upper run ending
                // where a new capitalised word begins).
                bool afterLowerOrDigit = char.IsLower(previous) || char.IsDigit(previous);
                bool endOfAcronym = char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]);

                if (afterLowerOrDigit || endOfAcronym)
                    Flush();
            }

            current.Append(c);
        }

        Flush();
        return words;
    }

    /// <summary>
    /// Whether two words are the same word, ignoring case and a plural <c>s</c> on either side.
    /// </summary>
    /// <remarks>
    /// AUD-R43 F01-1: words were compared for equality only, so the seeded <c>Credentials</c> did
    /// not mask <c>@Credential</c> or <c>UserCredential</c>, and <c>Token</c>, <c>Secret</c>,
    /// <c>Password</c> and <c>ApiKey</c> did not mask <c>Tokens</c>, <c>ClientSecrets</c>,
    /// <c>OldPasswords</c> or <c>ApiKeys</c>.
    /// </remarks>
    private static bool WordMatches(string word, string needle)
    {
        if (word.Length == needle.Length)
            return string.Equals(word, needle, StringComparison.OrdinalIgnoreCase);

        string longer = word.Length > needle.Length ? word : needle;
        string shorter = ReferenceEquals(longer, word) ? needle : word;

        return longer.Length == shorter.Length + 1
            && shorter.Length >= 2
            && longer[longer.Length - 1] is 's' or 'S'
            && string.Compare(longer, 0, shorter, 0, shorter.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    /// <summary>Whether <paramref name="needle"/>'s words appear consecutively in <paramref name="candidate"/>, as <see cref="WordMatches"/> compares them.</summary>
    private static bool ContainsSequence(List<string> candidate, List<string> needle)
    {
        if (needle.Count > candidate.Count)
            return false;

        for (int offset = 0; offset <= candidate.Count - needle.Count; offset++)
        {
            bool matched = true;
            for (int i = 0; i < needle.Count; i++)
            {
                if (!WordMatches(candidate[offset + i], needle[i]))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets or sets the format string for masked sensitive values.
    /// </summary>
    /// <remarks>
    /// Default is "***MASKED***". This value is used to replace sensitive parameter values in logs.
    /// </remarks>
    public string MaskedValueFormat { get; set; } = "***MASKED***";

    /// <summary>
    /// Initializes a new instance of the <see cref="LoggingConfiguration"/> class.
    /// </summary>
    public LoggingConfiguration()
    {
        // Add common sensitive parameter names by default
        _sensitiveParameterNames.Add("Password");
        _sensitiveParameterNames.Add("Secret");
        _sensitiveParameterNames.Add("Token");
        _sensitiveParameterNames.Add("ApiKey");
        _sensitiveParameterNames.Add("ApiSecret");
        _sensitiveParameterNames.Add("Credentials");
        _sensitiveParameterNames.Add("PrivateKey");
    }

    /// <summary>
    /// Adds parameter names to the sensitive set.
    /// </summary>
    /// <param name="names">The parameter names to mark as sensitive.</param>
    /// <returns>This configuration instance for chaining.</returns>
    public LoggingConfiguration WithSensitiveParameters(params string[] names)
    {
        if (names is not null)
        {
            foreach (var name in names)
            {
                if (!string.IsNullOrEmpty(name))
                    _sensitiveParameterNames.Add(name);
            }
        }
        return this;
    }

    /// <summary>
    /// Configures the slow query threshold.
    /// </summary>
    /// <param name="threshold">The threshold for slow query logging.</param>
    /// <returns>This configuration instance for chaining.</returns>
    public LoggingConfiguration WithSlowQueryThreshold(TimeSpan threshold)
    {
        SlowQueryThreshold = threshold;
        return this;
    }

    /// <summary>
    /// Configures the minimum log level.
    /// </summary>
    /// <param name="level">The minimum log level.</param>
    /// <returns>This configuration instance for chaining.</returns>
    public LoggingConfiguration WithMinimumLogLevel(LogLevel level)
    {
        MinimumLogLevel = level;
        return this;
    }

    /// <summary>
    /// The sensitive-name set, with each name pre-split into words.
    /// </summary>
    /// <remarks>
    /// AUD-R35-139 (performance) and AUD-R35-140 (thread safety), which are one fix because they
    /// have one cause: the configuration handed out its live, non-thread-safe
    /// <see cref="HashSet{T}"/> and then enumerated it on the hot path, re-splitting every name on
    /// every call. A <see cref="LoggingConfiguration"/> is normally a DI singleton, so
    /// <c>.Add(...)</c> from startup code racing a logged command on a request thread threw
    /// <see cref="InvalidOperationException"/> out of the <c>foreach</c> - and the class documented
    /// no thread-safety contract either way, so neither side was wrong.
    /// <para>
    /// Every mutation takes the lock and republishes <see cref="SplitNames"/> as a fresh array that
    /// nothing subsequently modifies, so a reader either sees the state before the change or the
    /// state after it and never a set being written. Enumeration and <see cref="CopyTo"/> likewise
    /// hand back a snapshot rather than the live storage.
    /// </para>
    /// </remarks>
    private sealed class SensitiveNameSet : ISet<string>
    {
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new();
        private volatile List<string>[] _splitNames = [];
        private volatile HashSet<string> _exactNames = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Each configured name, split into words, as an array no one mutates in place.</summary>
        internal List<string>[] SplitNames => _splitNames;

        /// <summary>The configured names as a case-insensitive set no one mutates after publishing.</summary>
        internal HashSet<string> ExactNames => _exactNames;

        public int Count
        {
            get { lock (_sync) { return _names.Count; } }
        }

        public bool IsReadOnly => false;

        private void Republish()
        {
            var split = new List<string>[_names.Count];
            int next = 0;
            foreach (string name in _names)
            {
                List<string> words = SplitWords(name);
                if (words.Count > 0)
                    split[next++] = words;
            }

            if (next != split.Length)
            {
                var trimmed = new List<string>[next];
                Array.Copy(split, 0, trimmed, 0, next);
                split = trimmed;
            }

            _splitNames = split;
            // AUD-R41 F03: the parameter name loses its provider prefix before the lookup, so the
            // configured name must too, or "@Pin" never matches a parameter named "@Pin".
            var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in _names)
                exact.Add(StripPrefix(name));
            _exactNames = exact;
        }

        private bool Mutate(Func<bool> change)
        {
            lock (_sync)
            {
                bool changed = change();
                if (changed)
                    Republish();
                return changed;
            }
        }

        // AUD-R38-065: a null used to go into the set and make every later Republish throw from
        // SplitWords, so a name added afterwards was reported present but never masked. Nulls are
        // dropped here as WithSensitiveParameters already drops them.
        public bool Add(string item) => item is not null && Mutate(() => _names.Add(item));

        void ICollection<string>.Add(string item) => Add(item);

        public void Clear() => Mutate(() =>
        {
            bool had = _names.Count > 0;
            _names.Clear();
            return had;
        });

        public bool Remove(string item) => Mutate(() => _names.Remove(item));

        public bool Contains(string item)
        {
            lock (_sync) { return _names.Contains(item); }
        }

        public void CopyTo(string[] array, int arrayIndex)
        {
            lock (_sync) { _names.CopyTo(array, arrayIndex); }
        }

        public void ExceptWith(IEnumerable<string> other) => Mutate(() => { _names.ExceptWith(other); return true; });

        public void IntersectWith(IEnumerable<string> other) => Mutate(() => { _names.IntersectWith(other); return true; });

        public void SymmetricExceptWith(IEnumerable<string> other) => Mutate(() => { _names.SymmetricExceptWith(WithoutNulls(other)); return true; });

        public void UnionWith(IEnumerable<string> other) => Mutate(() => { _names.UnionWith(WithoutNulls(other)); return true; });

        private static IEnumerable<string> WithoutNulls(IEnumerable<string> names)
        {
            foreach (string name in names ?? throw new ArgumentNullException(nameof(names)))
            {
                if (name is not null)
                    yield return name;
            }
        }

        public bool IsProperSubsetOf(IEnumerable<string> other)
        {
            lock (_sync) { return _names.IsProperSubsetOf(other); }
        }

        public bool IsProperSupersetOf(IEnumerable<string> other)
        {
            lock (_sync) { return _names.IsProperSupersetOf(other); }
        }

        public bool IsSubsetOf(IEnumerable<string> other)
        {
            lock (_sync) { return _names.IsSubsetOf(other); }
        }

        public bool IsSupersetOf(IEnumerable<string> other)
        {
            lock (_sync) { return _names.IsSupersetOf(other); }
        }

        public bool Overlaps(IEnumerable<string> other)
        {
            lock (_sync) { return _names.Overlaps(other); }
        }

        public bool SetEquals(IEnumerable<string> other)
        {
            lock (_sync) { return _names.SetEquals(other); }
        }

        public IEnumerator<string> GetEnumerator()
        {
            string[] snapshot;
            lock (_sync)
            {
                snapshot = new string[_names.Count];
                _names.CopyTo(snapshot, 0);
            }

            return ((IEnumerable<string>)snapshot).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
