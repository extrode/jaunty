using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Extrode.Jaunty.SourceGenerator.Tests;

/// <summary>
/// Spec 011. Extrode.Jaunty binds a parameters object by reflecting over its public properties, and on a
/// NativeAOT publish the trimmer removes those getters - measured on <c>samples/NativeAOT-Basic</c>,
/// 2026-07-30, as <c>No property found on type '&lt;&gt;f__AnonymousType0`1' matching SQL parameter
/// '@Id'. Available properties:</c> with the list empty. Spec 009's remedy was unavailable here: a
/// parameters object is not an entity, is usually anonymous, and Extrode.Jaunty has never been told about it.
///
/// <para>
/// What is available is the call site. These tests pin what the generator emits after reading the
/// consumer's own <c>Query</c>/<c>Execute</c> invocations. As with spec 009, they cannot prove the
/// trimmer keeps anything - only publishing and running the binary does that, and it is the acceptance
/// criterion in the spec. What they do prove is the two things a published binary cannot tell apart
/// from a coincidence: that the emitted rooting <em>compiles</em>, and that it names the right types.
/// </para>
/// </summary>
public class ParameterRootingEmissionTests
{
    /// <summary>
    /// A consumer's file, with the pieces every case needs. <c>Execute(sql, parameters)</c> is used
    /// rather than a Query overload because it carries no entity constraint, so a test case can pass
    /// any shape as the parameters object without also having to satisfy a mapper.
    /// </summary>
    private static string Consumer(string body, string members = "") => $$"""
        using System.Collections.Generic;
        using System.Data;

        using Extrode.Jaunty;

        namespace RootProbe;

        public class DataAccess
        {
            public void Run(IDbConnection connection)
            {
                {{body}}
            }

            {{members}}
        }
        """;

    // ------------------------------------------------------------------
    // What gets rooted
    // ------------------------------------------------------------------

    [Fact]
    public void AKeywordNamedParameterProperty_IsEmittedEscaped()
    {
        var generated = RunGenerator(Consumer("""connection.Execute("UPDATE t SET x = 1 WHERE class = @class", new { @class = 3 });""")).Source;

        Assert.Contains("PreserveParameters(new { @class = default(int) });", generated, StringComparison.Ordinal);
    }

    /// <summary>
    /// The shipped sample's exact shape, and the case that cannot be solved any other way: an
    /// anonymous type has no name, so neither <c>PreserveParameters&lt;T&gt;()</c> nor
    /// <c>[DynamicDependency]</c> can reach it. The witness overload supplies the type by inference
    /// from a structurally identical instance, which C# unifies with the consumer's own.
    /// </summary>
    [Fact]
    public void AnAnonymousParametersObject_IsRootedByAStructurallyIdenticalWitness()
    {
        var generated = RunGenerator(Consumer("""connection.Execute("UPDATE t SET x = 1 WHERE id = @Id", new { Id = 1 });""")).Source;

        Assert.Contains(
            "global::Extrode.Jaunty.JauntyAot.PreserveParameters(new { Id = default(int) });",
            generated,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Property order is part of an anonymous type's identity, so a witness that reorders them is a
    /// <em>different</em> type and roots nothing. This is the failure that would look like success:
    /// the rooting compiles, the build is clean, and the published binary still throws.
    /// </summary>
    [Fact]
    public void AnAnonymousWitness_KeepsPropertyOrderAndTypes()
    {
        var generated = RunGenerator(Consumer("""connection.Execute("UPDATE t SET x = @Name WHERE id = @Id", new { Id = 1, Name = "a", Active = true });""")).Source;

        Assert.Contains(
            "new { Id = default(int), Name = default(string), Active = default(bool) }",
            generated,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ANamedParametersType_IsRootedByName()
    {
        var generated = RunGenerator(Consumer(
            """connection.Execute("UPDATE t SET x = 1 WHERE id = @Id", new ProductQuery());""",
            "public class ProductQuery { public int Id { get; set; } }")).Source;

        Assert.Contains(
            "global::Extrode.Jaunty.JauntyAot.PreserveParameters<global::RootProbe.DataAccess.ProductQuery>();",
            generated,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The single most load-bearing character sequence in the emitted file. Measured while building
    /// this: the same rooting calls in an ordinary method nobody invokes preserve nothing, because the
    /// trimmer removes the method and the annotations inside it. The published sample failed exactly as
    /// it had before, with a generated file present and correct-looking.
    /// </summary>
    [Fact]
    public void TheRootingMethod_IsAModuleInitializer()
    {
        var generated = RunGenerator(Consumer("""connection.Execute("DELETE FROM t WHERE id = @Id", new { Id = 1 });""")).Source;

        Assert.Contains(
            "[global::System.Runtime.CompilerServices.ModuleInitializer]",
            generated,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Two call sites passing the same shape must produce one rooting call, and the emitted text must
    /// not depend on visit order - two builds of unchanged source have to produce identical output or
    /// the compiler's generated-file cache thrashes.
    /// </summary>
    [Fact]
    public void RepeatedParameterTypes_AreEmittedOnce()
    {
        var generated = RunGenerator(Consumer("""
            connection.Execute("UPDATE t SET x = 1 WHERE id = @Id", new { Id = 1 });
            connection.Execute("DELETE FROM t WHERE id = @Id", new { Id = 2 });
            """)).Source;

        string[] lines = generated.Split('\n');

        Assert.Single(lines, l => l.Contains("PreserveParameters(new { Id =", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------
    // What is deliberately not rooted
    // ------------------------------------------------------------------

    /// <summary>
    /// A dictionary is bound by key and a scalar takes its name from the SQL text; neither reaches
    /// property reflection, so rooting them would be noise. <c>null</c> is asked of the semantic model
    /// rather than the syntax, because the library's own no-parameter overloads spell it
    /// <c>(object?)null</c> - a cast, not a literal - and a syntax check missed all twenty of them,
    /// reporting JAUNTYGEN003 against Extrode.Jaunty's own source.
    /// </summary>
    [Theory]
    [InlineData("""connection.Execute("DELETE FROM t WHERE id = @Id", new Dictionary<string, object?> { ["Id"] = 1 });""")]
    [InlineData("""connection.Execute("DELETE FROM t WHERE id = @Id", 5);""")]
    [InlineData("""connection.Execute("DELETE FROM t WHERE id = @Id", (object?)null);""")]
    [InlineData("""connection.Execute("DELETE FROM t");""")]
    public void ShapesThatNeedNoPreservation_EmitNothing(string body)
    {
        var result = RunGenerator(Consumer(body));

        Assert.DoesNotContain("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
    }

    /// <summary>
    /// The syntax predicate matches on the name at the use site and so admits a consumer's own
    /// <c>Execute…</c>; the semantic check is what rejects it. Without this the generator would emit
    /// rooting for types that never reach Extrode.Jaunty at all.
    /// </summary>
    [Fact]
    public void AMethodThatIsNotJauntys_IsIgnored()
    {
        var result = RunGenerator("""
            namespace RootProbe;

            public class NotJaunty
            {
                public void Run()
                {
                    ExecuteSomething("sql", new { Id = 1 });
                }

                private static void ExecuteSomething(string sql, object parameters) { }
            }
            """);

        Assert.DoesNotContain("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
    }

    // ------------------------------------------------------------------
    // JAUNTYGEN003
    // ------------------------------------------------------------------

    /// <summary>
    /// The concrete type was known one line earlier and erased by the declaration, so this is
    /// actionable at this call site - which is what makes it worth a diagnostic.
    /// </summary>
    [Fact]
    public void AnObjectTypedLocal_ReportsJAUNTYGEN003()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator(Consumer("""
            object p = new { Id = 1 };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """)).Diagnostics;

        Assert.Single(diagnostics, d => d.Id == "JAUNTYGEN003");
    }

    /// <summary>
    /// Forwarding an <c>object</c> is the one shape where the diagnostic would be useless: the concrete
    /// type is not knowable at a forwarding site, so the author of that line can do nothing about it.
    /// Measured while building this - without the exclusion it fired 170 times inside Extrode.Jaunty's own
    /// source, every internal overload handing <c>object? parameters</c> to the next, and broke the
    /// library's own warnings-as-errors build.
    /// </summary>
    /// <remarks>
    /// This test also pins the honest limit of the whole approach, which the first version of it got
    /// wrong by asserting the outer call site would be rooted. It is not: an <c>object</c>-typed
    /// consumer wrapper is invisible from <em>both</em> ends - the inner call site is excused here, and
    /// the outer one is a call to the consumer's own method, which this generator has no reason to
    /// inspect. Such a chain needs <c>JauntyAot.PreserveParameters&lt;T&gt;()</c> or a generic wrapper.
    /// Asserting the gap keeps it from being rediscovered as a bug, and keeps it from being closed by
    /// accident without a decision.
    /// </remarks>
    [Fact]
    public void AForwardedObjectParameter_IsNeitherRootedNorReported()
    {
        var result = RunGenerator(Consumer(
            """Forward(connection, "DELETE FROM t WHERE id = @Id", new { Id = 1 });""",
            """
            private static void Forward(IDbConnection connection, string sql, object parameters)
                => connection.Execute(sql, parameters);
            """));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// A generic wrapper is excused as well, and this test exists because the opposite was tried first.
    /// Reporting it looked strictly better - the consumer has a specific fix in annotating their own
    /// type parameter - until it was measured against the library: Extrode.Jaunty's own generic write plumbing
    /// forwards the entity to <c>CommandObservation.Execute(sql, parameters, ...)</c>, where
    /// <c>parameters</c> feeds interceptors and logging rather than binding, so trimmed getters cost log
    /// detail and not a failed query. Six of those, warnings-as-errors, and the library stopped
    /// building. The two shapes are syntactically identical, so separating them would be a guess.
    /// </summary>
    [Fact]
    public void AForwardedTypeParameter_IsExcusedToo()
    {
        var result = RunGenerator(Consumer(
            """Forward(connection, "DELETE FROM t WHERE id = @Id", new { Id = 1 });""",
            """
            private static void Forward<TParam>(IDbConnection connection, string sql, TParam parameters)
                => connection.Execute(sql, parameters!);
            """));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
    }

    // ------------------------------------------------------------------
    // AUD-R35-057: the two shape predicates against what ParameterBinder actually does
    // ------------------------------------------------------------------

    /// <summary>
    /// A string-keyed dictionary really is bound by key, so claiming it here is right - and the
    /// runtime now agrees for any TValue, not only <c>object</c>.
    /// </summary>
    [Fact]
    public void AStringKeyedDictionary_IsTreatedAsBoundByKey()
    {
        var result = RunGenerator(Consumer("""
            var p = new Dictionary<string, int> { ["Id"] = 1 };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// A dictionary with a non-string key is not a dictionary of named values: the binder has no
    /// key to look up, so it falls through to the property path and throws. This used to be claimed
    /// as a dictionary shape, which suppressed the diagnostic that would have said so at build time.
    /// </summary>
    [Fact]
    public void ANonStringKeyedDictionary_IsNotTreatedAsBoundByKey()
    {
        var result = RunGenerator(Consumer("""
            var p = new Dictionary<int, string> { [1] = "x" };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """));

        Assert.Contains("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void AClassImplementingOnlyAStringToIntReadOnlyDictionary_IsNotTreatedAsBoundByKey()
    {
        var result = RunGenerator(Consumer(
            """
            Bag p = null!;
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """,
            """
            public abstract class Bag : IReadOnlyDictionary<string, int>
            {
                public abstract int this[string key] { get; }
                public abstract IEnumerable<string> Keys { get; }
                public abstract IEnumerable<int> Values { get; }
                public abstract int Count { get; }
                public abstract bool ContainsKey(string key);
                public abstract bool TryGetValue(string key, out int value);
                public abstract IEnumerator<KeyValuePair<string, int>> GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            """));

        Assert.Contains("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void AClassImplementingAStringToObjectReadOnlyDictionary_IsTreatedAsBoundByKey()
    {
        var result = RunGenerator(Consumer(
            """
            Bag p = null!;
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """,
            """
            public abstract class Bag : IReadOnlyDictionary<string, object?>
            {
                public abstract object? this[string key] { get; }
                public abstract IEnumerable<string> Keys { get; }
                public abstract IEnumerable<object?> Values { get; }
                public abstract int Count { get; }
                public abstract bool ContainsKey(string key);
                public abstract bool TryGetValue(string key, out object? value);
                public abstract IEnumerator<KeyValuePair<string, object?>> GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            """));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void AConsumersOwnIDictionaryInterface_IsNotTreatedAsBoundByKey()
    {
        var result = RunGenerator(Consumer(
            """
            Bag p = new Bag();
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """,
            """
            public interface IDictionary<TKey, TValue> { }

            public sealed class Bag : IDictionary<string, object> { public int Id { get; set; } }
            """));

        Assert.Contains("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>BigInteger</c> was on the scalar list here and is not on <c>ParameterBinder.IsScalarType</c>'s,
    /// so the binder reflects over its properties - the exact case rooting exists for.
    /// </summary>
    [Fact]
    public void ABigInteger_IsNotTreatedAsAScalar()
    {
        var result = RunGenerator(Consumer("""
            var p = new System.Numerics.BigInteger(1);
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """));

        Assert.Contains("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>System.Array</c> has a <c>SpecialType</c>, which is what the old predicate keyed on, and is
    /// no more a scalar than <c>object</c> is.
    /// </summary>
    [Fact]
    public void ASystemArrayTypedParameter_IsNotTreatedAsAScalar()
    {
        var result = RunGenerator(Consumer("""
            System.Array p = new int[] { 1 };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """));

        Assert.Contains("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The control for the four above: a genuine scalar still short-circuits, and a nullable one
    /// still resolves through <c>Nullable&lt;T&gt;</c> - which the allowlist rewrite had to be
    /// ordered carefully not to break.
    /// </summary>
    [Theory]
    [InlineData("int p = 1;")]
    [InlineData("int? p = 1;")]
    [InlineData("string p = \"x\";")]
    [InlineData("System.Guid p = System.Guid.Empty;")]
    [InlineData("System.DateTime p = System.DateTime.UtcNow;")]
    [InlineData("byte[] p = new byte[] { 1 };")]
    public void AScalarParameter_IsStillTreatedAsAScalar(string declaration)
    {
        var result = RunGenerator(Consumer($"""
            {declaration}
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("JauntyAotParameterRoots", result.Source, StringComparison.Ordinal);
    }

    /// <summary>
    /// A private nested type cannot be named from the generated file, which lives elsewhere in the
    /// assembly. Reporting it is the honest answer; emitting a name that does not resolve would break
    /// the consumer's build, which is strictly worse than the runtime failure being warned about.
    /// </summary>
    [Fact]
    public void AnInaccessibleParametersType_ReportsJAUNTYGEN003RatherThanEmittingIt()
    {
        var result = RunGenerator(Consumer(
            """connection.Execute("DELETE FROM t WHERE id = @Id", new Hidden());""",
            "private class Hidden { public int Id { get; set; } }"));

        Assert.Single(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("Hidden", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void AProtectedInternalParametersType_IsRootedByName()
    {
        var result = RunGenerator(Consumer(
            """connection.Execute("DELETE FROM t WHERE id = @Id", new Args());""",
            "protected internal class Args { public int Id { get; set; } }"));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.Contains(
            "global::Extrode.Jaunty.JauntyAot.PreserveParameters<global::RootProbe.DataAccess.Args>();",
            result.Source,
            StringComparison.Ordinal);
        Assert.Empty(result.CompileErrors);
    }

    [Fact]
    public void AnAnonymousObjectHoldingAProtectedInternalType_IsRootedByAWitness()
    {
        var result = RunGenerator(Consumer(
            """connection.Execute("DELETE FROM t WHERE id = @Id", new { Id = 1, Filter = new Args() });""",
            "protected internal class Args { public int Id { get; set; } }"));

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.Contains("default(global::RootProbe.DataAccess.Args)", result.Source, StringComparison.Ordinal);
        Assert.Empty(result.CompileErrors);
    }

    [Theory]
    [InlineData("private protected class Args { public int Id { get; set; } }")]
    [InlineData("protected class Args { public int Id { get; set; } }")]
    public void AProtectedOrPrivateProtectedParametersType_StillReportsJAUNTYGEN003(string members)
    {
        var result = RunGenerator(Consumer(
            """connection.Execute("DELETE FROM t WHERE id = @Id", new Args());""",
            members));

        Assert.Single(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("Args", result.Source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCachedParameterSite_HoldsNoRoslynLocation()
    {
        Type site = typeof(global::Extrode.Jaunty.SourceGenerator.JauntyGenerator)
            .GetNestedType("ParameterSite", System.Reflection.BindingFlags.NonPublic)!;

        IEnumerable<Type> fieldTypes = site
            .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Select(f => Nullable.GetUnderlyingType(f.FieldType) ?? f.FieldType);

        Assert.DoesNotContain(fieldTypes, t => typeof(Location).IsAssignableFrom(t));
    }

    [Fact]
    public void JAUNTYGEN003_IsStillReportedAtTheArgument()
    {
        string source = Consumer("""
            object p = new { Id = 1 };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """);

        Diagnostic diagnostic = Assert.Single(RunGenerator(source).Diagnostics, d => d.Id == "JAUNTYGEN003");

        int expectedStart = source.IndexOf(", p);", StringComparison.Ordinal) + 2;
        Assert.Equal(expectedStart, diagnostic.Location.SourceSpan.Start);
        Assert.Equal(1, diagnostic.Location.SourceSpan.Length);
        Assert.Equal(
            source[..expectedStart].Count(c => c == '\n'),
            diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    /// <summary>
    /// The message has to say what to do about it, not merely that something is wrong - the round-26
    /// lesson about error text naming a symptom and leaving the cause to guesswork.
    /// </summary>
    [Fact]
    public void TheDiagnosticMessage_NamesBothWaysOut()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator(Consumer("""
            object p = new { Id = 1 };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """)).Diagnostics;

        var message = Assert.Single(diagnostics, d => d.Id == "JAUNTYGEN003").GetMessage();

        Assert.Contains("JauntyAot.Parameters", message, StringComparison.Ordinal);
        Assert.Contains("PreserveParameters", message, StringComparison.Ordinal);
        Assert.Contains("Available properties:", message, StringComparison.Ordinal);
    }

    /// <summary>Warning, not error: the code is correct on the JIT and only a trimmed publish is affected.</summary>
    [Fact]
    public void TheDiagnostic_IsAWarning()
    {
        ImmutableArray<Diagnostic> diagnostics = RunGenerator(Consumer("""
            object p = new { Id = 1 };
            connection.Execute("DELETE FROM t WHERE id = @Id", p);
            """)).Diagnostics;

        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(diagnostics, d => d.Id == "JAUNTYGEN003").Severity);
    }

    // ------------------------------------------------------------------
    // The emitted code has to compile
    // ------------------------------------------------------------------

    /// <summary>
    /// The one test the published binary cannot substitute for. A witness expression is generated C#
    /// assembled from symbol display strings; if any shape produces something that does not compile,
    /// the consumer gets a build error in a file they did not write and cannot edit. Every shape that
    /// reaches emission is compiled here together with its source.
    /// </summary>
    [Theory]
    [InlineData("""connection.Execute("s @Id", new { Id = 1 });""", "")]
    [InlineData("""connection.Execute("s @Name", new { Name = "a", When = System.DateTime.Now, Amount = 1.5m });""", "")]
    [InlineData("""connection.Execute("s @Id", new { Id = (int?)1, Tags = new[] { 1, 2 } });""", "")]
    [InlineData("""connection.Execute("s @Id", new { Outer = 1, Nested = new { Inner = 2 } });""", "")]
    [InlineData("""connection.Execute("s @Id", new Named());""", "public class Named { public int Id { get; set; } }")]
    [InlineData("""connection.Execute("s @Id", new Generic<int>());""", "public class Generic<T> { public T? Value { get; set; } }")]
    [InlineData("""connection.Execute("s @Id", new Rec(1));""", "public record Rec(int Id);")]
    public void TheEmittedRooting_Compiles(string body, string members)
    {
        var result = RunGenerator(Consumer(body, members));

        Assert.Empty(result.CompileErrors);
    }

    // ------------------------------------------------------------------
    // Harness
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // AUD-R34-025/026/027
    // ------------------------------------------------------------------

    /// <summary>
    /// The Fluent surface. <c>Set</c> and the three <c>*Raw</c> predicates all reach
    /// <c>ParameterCache.Get(x.GetType())</c> and <c>prop.Getter(x)</c>, but the syntax predicate
    /// admitted only <c>Values</c>, <c>Query*</c> and <c>Execute*</c> - so a consumer writing
    /// <c>.Set(new { Name = "x" })</c> got a clean build, no JAUNTYGEN003, and a trimmed publish
    /// that threw with an empty property list. The stubs live in a <c>Extrode.Jaunty.Fluent</c> namespace
    /// because that is the whole of <c>IsJauntyMethod</c>'s test.
    /// </summary>
    private static string FluentConsumer(string body) => $$"""
        using System.Collections.Generic;
        using System.Data;

        using Extrode.Jaunty;
        using Extrode.Jaunty.Fluent;

        namespace Extrode.Jaunty.Fluent
        {
            public static class FluentProbe
            {
                public static object Set(this object target, object values) => target;
                public static object WhereRaw(this object target, string rawSql, object parameters) => target;
                public static object AndRaw(this object target, string rawSql, object parameters) => target;
                public static object OrRaw(this object target, string rawSql, object parameters) => target;
            }
        }

        namespace RootProbe
        {
            public class FluentDataAccess
            {
                public void Run(IDbConnection connection)
                {
                    {{body}}
                }
            }
        }
        """;

    [Theory]
    [InlineData("""((object)connection).Set(new { Name = "x" });""")]
    [InlineData("""((object)connection).WhereRaw("x = @X", new { Name = "x" });""")]
    [InlineData("""((object)connection).AndRaw("x = @X", new { Name = "x" });""")]
    [InlineData("""((object)connection).OrRaw("x = @X", new { Name = "x" });""")]
    public void TheFluentParameterBindingCalls_AreRootedToo(string call)
    {
        var generated = RunGenerator(FluentConsumer(call)).Source;

        Assert.Contains(
            "global::Extrode.Jaunty.JauntyAot.PreserveParameters(new { Name = default(string) });",
            generated,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// An array type is writable by name - <c>default(global::System.Int32[])</c> compiles - but
    /// <c>IsNameableFrom</c> rejected every array outright, and one array-typed property made
    /// <c>BuildAnonymousWitness</c> abandon the witness for the whole anonymous type. So
    /// <c>new { Ids = ids }</c>, the idiomatic shape for Extrode.Jaunty's own IN-clause expansion, rooted
    /// nothing while the same object with a <c>List&lt;int&gt;</c> rooted fine.
    /// </summary>
    [Fact]
    public void AnArrayTypedProperty_DoesNotAbandonTheWholeWitness()
    {
        var generated = RunGenerator(Consumer(
            """connection.Execute("DELETE FROM t WHERE id IN @Ids", new { Id = 1, Ids = new[] { 1, 2 } });""")).Source;

        Assert.Contains(
            "new { Id = default(int), Ids = default(int[]) }",
            generated,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AnArrayOfANamedType_IsRootedByName()
    {
        var generated = RunGenerator(Consumer(
            """connection.Execute("DELETE FROM t WHERE id = @Id", new ProductQuery[0]);""",
            "public class ProductQuery { public int Id { get; set; } }")).Source;

        Assert.Contains(
            "PreserveParameters<global::RootProbe.DataAccess.ProductQuery[]>();",
            generated,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>ExecuteBatch</c> passed the syntax predicate and then fell out of
    /// <c>FindParametersParameter</c>, whose only accepted shape was an <c>object</c>-typed
    /// parameter named <c>parameters</c>/<c>values</c>. Its parameter is
    /// <c>IEnumerable&lt;object&gt; parameterSets</c>, and it is the element type that has to be
    /// rooted.
    /// </summary>
    [Fact]
    public void ExecuteBatch_RootsTheElementTypeOfTheParameterSets()
    {
        var generated = RunGenerator(Consumer(
            """connection.ExecuteBatch("UPDATE t SET x = 1 WHERE id = @Id", new[] { new { Id = 1 }, new { Id = 2 } });""")).Source;

        Assert.Contains(
            "global::Extrode.Jaunty.JauntyAot.PreserveParameters(new { Id = default(int) });",
            generated,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ExecuteBatch_RootsANamedElementTypeByName()
    {
        var generated = RunGenerator(Consumer(
            """connection.ExecuteBatch("UPDATE t SET x = 1 WHERE id = @Id", new ProductQuery[0]);""",
            "public class ProductQuery { public int Id { get; set; } }")).Source;

        Assert.Contains(
            "global::Extrode.Jaunty.JauntyAot.PreserveParameters<global::RootProbe.DataAccess.ProductQuery>();",
            generated,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// And the shape that cannot be rooted from the call site is still excused rather than reported,
    /// because the sequence is a forwarded parameter.
    /// </summary>
    [Fact]
    public void ExecuteBatch_OverAForwardedSequence_IsNotReported()
    {
        (string _, ImmutableArray<Diagnostic> diagnostics, IEnumerable<Diagnostic> _) = RunGenerator(Consumer(
            """connection.ExecuteBatch("UPDATE t SET x = 1 WHERE id = @Id", sets);""",
            "").Replace("Run(IDbConnection connection)", "Run(IDbConnection connection, IEnumerable<object> sets)"));

        Assert.Empty(diagnostics.Where(d => d.Id == "JAUNTYGEN003"));
    }

    [Theory]
    [InlineData("new Args { Id = 1 }")]
    [InlineData("new { A = new Args() }")]
    public void ATypeNestedInAnOpenGenericType_IsReportedNotRooted(string argument)
    {
        var result = RunGenerator(Consumer(
            "",
            $$"""
            public class Repo<T>
            {
                public class Args { public int Id { get; set; } }

                public void Load(IDbConnection connection)
                    => connection.Execute("DELETE FROM t WHERE id = @Id", {{argument}});
            }
            """));

        Assert.Single(result.Diagnostics, d => d.Id == "JAUNTYGEN003");
        Assert.DoesNotContain("Repo<T>", result.Source, StringComparison.Ordinal);
        Assert.Empty(result.CompileErrors);
    }

    private static (string Source, ImmutableArray<Diagnostic> Diagnostics, IEnumerable<Diagnostic> CompileErrors) RunGenerator(string source)
    {
        var compilation = CSharpCompilation.Create(
            "RootProbe",
            [CSharpSyntaxTree.ParseText(source)],
            ReferenceAssemblies(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver
            .Create(new global::Extrode.Jaunty.SourceGenerator.JauntyGenerator().AsSourceGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out _);

        GeneratorDriverRunResult result = driver.GetRunResult();

        var emitted = string.Join(
            "\n",
            result.Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));

        return (
            emitted,
            result.Diagnostics,
            updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    /// <summary>
    /// Everything already loaded, plus the three assemblies these probes name explicitly.
    /// </summary>
    /// <remarks>
    /// <c>System.Data.Common</c> is the one that is easy to miss and expensive to misread. Without it
    /// <c>IDbConnection</c> resolves to an error type, the <c>connection.Execute(...)</c> invocation
    /// binds to nothing, and the generator correctly emits nothing - so 17 of these tests failed with
    /// an empty generated source, which reads exactly like a broken generator. It is the same trap the
    /// sibling <c>GeneratedAccessorsEmissionTests</c> harness documents for <c>[Table]</c>.
    /// </remarks>
    private static IEnumerable<MetadataReference> ReferenceAssemblies()
    {
        IEnumerable<string> loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => a.Location);

        string[] required =
        [
            typeof(global::Extrode.Jaunty.Attributes.TableAttribute).Assembly.Location,
            typeof(global::Extrode.Jaunty.JauntyAot).Assembly.Location,
            typeof(System.Data.IDbConnection).Assembly.Location,
        ];

        foreach (var path in loaded.Concat(required).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            yield return MetadataReference.CreateFromFile(path);
    }
}
