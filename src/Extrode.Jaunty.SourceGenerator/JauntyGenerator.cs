using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Extrode.Jaunty.SourceGenerator;

/// <summary>
/// Source generator that creates entity mappers for classes marked with table mapping attributes.
/// </summary>
[Generator]
public partial class JauntyGenerator : IIncrementalGenerator
{
    /// <summary>
    /// Reported when two mapped properties resolve to the same effective column name (a literal
    /// duplicate or a case-variant, since <c>ParameterMap</c>'s dictionary comparer is
    /// <see cref="StringComparer.OrdinalIgnoreCase"/>). Left unreported, the generated
    /// <c>ParameterMap</c> collection initializer would contain a duplicate key and throw
    /// <see cref="ArgumentException"/> at the entity's static-constructor time instead of failing
    /// visibly at generate time.
    /// </summary>
    private static readonly DiagnosticDescriptor DuplicateColumnNameDescriptor = new(
        id: "JAUNTYGEN001",
        title: "Duplicate mapped column name",
        messageFormat: "Entity '{0}' has more than one property mapped to column '{1}'; ParameterMap keeps only the first ('{2}'), and the column is still emitted twice in InsertColumns/EntityColumns, so BindInsert/BindUpdate bind the same parameter name twice and the command fails at execution",
        category: "JauntySourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>
    /// Reported when a type implements <c>IMapped&lt;T&gt;</c> by hand instead of being
    /// source-generated. Spec 009.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A source-generated entity implements <c>IGeneratedAccessors&lt;T&gt;</c>, so Extrode.Jaunty takes its
    /// mapper as a delegate and the generated <c>ReadEntity</c> is statically referenced - the trimmer
    /// keeps it. A hand-written <c>IMapped&lt;T&gt;</c> has no such reference, so
    /// <c>MappedCache&lt;T&gt;</c> falls back to <c>typeof(T).GetMethod("ReadEntity")</c>, and on a
    /// trimmed or NativeAOT publish that member can be removed. The failure then surfaces at runtime
    /// as <c>No mapper found for type 'X'</c>, with nothing connecting it to trimming - which is
    /// exactly the defect spec 009 exists to remove. Reporting it here converts a runtime surprise
    /// into a build-time warning that names the type.
    /// </para>
    /// <para>
    /// Warning rather than error on purpose: a hand-written <c>IMapped&lt;T&gt;</c> is legitimate and
    /// works fine on the JIT, so this must not break those builds. It does fire for JIT-only consumers
    /// who will never trim; if that proves noisy, the fix is to gate it on the consumer's
    /// <c>PublishTrimmed</c>/<c>IsTrimmable</c> via a <c>CompilerVisibleProperty</c> shipped in the
    /// package's .props, not to lower the severity - the condition it reports is real.
    /// </para>
    /// </remarks>
    private static readonly DiagnosticDescriptor HandWrittenMapperNotTrimSafeDescriptor = new(
        id: "JAUNTYGEN002",
        title: "Hand-written mapper or binder members will not survive trimming",
        messageFormat: "Type '{0}' supplies {1}, so Extrode.Jaunty locates {2} by reflection and a trimmed or NativeAOT publish can remove them - a read fails at runtime with \"No mapper found for type '{0}'\", and a write silently binds nothing. Add [Table] so Extrode.Jaunty generates them, implement IGeneratedAccessors<{0}>, or root {2} with [DynamicDependency].",
        category: "JauntySourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>
    /// Reported when a <c>[Table]</c> entity is nested inside a type the generated partial cannot be
    /// re-declared in, so no mapper is emitted for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// AUD-R33-006. A nested entity is discovered like any other, but the emitted file used to
    /// reconstruct only <c>namespace + class</c>, putting the partial at namespace scope - where it
    /// is a <i>different type</i> from the entity. Every member it emitted then named something that
    /// type does not declare (CS1061), and a nested <c>private</c>/<c>protected</c> entity emitted an
    /// accessibility illegal at namespace scope (CS1527), all inside a <c>.g.cs</c> the consumer
    /// cannot edit and with nothing saying why. Nesting is now reconstructed properly; this
    /// diagnostic covers what remains impossible - an enclosing type that is not <c>partial</c>
    /// (CS0260 if we emitted anyway) or is generic (its type parameters would have to be threaded
    /// through the mapper's signatures).
    /// </para>
    /// <para>
    /// Warning rather than error, and generation is skipped: without a generated mapper the
    /// entity is only mapped when reflection mapping is switched on, and then it loses
    /// the AOT-safe path. Otherwise the first call that needs it throws. The warning exists so that
    /// is known at build time.
    /// </para>
    /// </remarks>
    private static readonly DiagnosticDescriptor UnsupportedNestingDescriptor = new(
        id: "JAUNTYGEN004",
        title: "No mapper was generated for the entity",
        messageFormat: "No mapper was generated for entity '{0}' because {1}. Without a generated mapper it is mapped only by reflection, which needs Extrode.Jaunty.Extensions.Reflection referenced (it then enables itself) or UseReflectionMapping() called inside JauntyConfig.Configure, and which a trimmed or NativeAOT publish can break.",
        category: "JauntySourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>
    /// Reported when the generated mapper drops a property the reflection mapper maps, so referencing
    /// the generator package silently changes which columns an entity has.
    /// </summary>
    /// <remarks>
    /// <para>
    /// AUD-R34-030, from the round-33 carry-forward. Two skips in <c>BuildEntityModel</c> are
    /// invisible divergences rather than agreed exclusions. An <c>init</c>-only setter cannot be
    /// assigned by the post-construction <c>entity.Prop = value</c> this generator emits (CS8852),
    /// and a setter that exists but is not accessible from the entity class gives CS0272
    /// (AUD-R33-007) - so both have to be skipped here. Neither is a problem for the reflection
    /// twin: <c>MetadataBuilder</c> tests <c>property.CanWrite</c>, which is true for both, and
    /// <c>SetValue</c> reaches an init-only or non-public setter happily. The column is therefore
    /// read, written and mapped under reflection and silently absent once the generator package is
    /// referenced - the same silent-column-loss shape as the inherited-property defect AUD-R26
    /// fixed, and not something a green test suite catches, because the entity still maps.
    /// </para>
    /// <para>
    /// Warning rather than a fix on either side: closing the gap properly means emitting an object
    /// initializer, which cannot express "leave the property alone when the column is NULL" (the
    /// behaviour AUD-R33-009 settled on and the reflection twin shares), and dropping the property
    /// from the reflection path instead would remove working behaviour from entities that never see
    /// the generator. So the divergence stands and is made loud: <c>[Ignore]</c>/<c>[NotMapped]</c>
    /// silences it and records that the exclusion is intended.
    /// </para>
    /// </remarks>
    private static readonly DiagnosticDescriptor PropertyDroppedByGeneratorDescriptor = new(
        id: "JAUNTYGEN005",
        title: "Property is mapped by reflection but dropped by the generated mapper",
        messageFormat: "Property '{0}.{1}' is not mapped by the generated mapper because {2}, but Extrode.Jaunty's reflection mapper does map it - so referencing the generator package silently drops this column. Give it a plain accessible setter, or mark it [Ignore] to record that the exclusion is intended.",
        category: "JauntySourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <summary>The two <c>[Table]</c> attributes the generator recognizes, by metadata name.</summary>
    private const string JauntyTableAttribute = "Extrode.Jaunty.Attributes.TableAttribute";
    private const string DataAnnotationsTableAttribute = "System.ComponentModel.DataAnnotations.Schema.TableAttribute";

    // AUD-R35-070. The rest of the recognized set, listed Extrode.Jaunty-first because that is the
    // precedence MetadataBuilder applies: it asks for Extrode.Jaunty's typed attribute and only falls back
    // to the DataAnnotations name when there is none. Matching by full name rather than simple name
    // is what keeps a consumer's own ColumnAttribute/NotMappedAttribute - both names several
    // libraries define - from renaming or dropping a column on the generated path while reflection
    // maps it as declared. AUD-R34-031 fixed exactly this hazard for [Table] alone.
    private const string JauntyColumnAttribute = "Extrode.Jaunty.Attributes.ColumnAttribute";
    private const string DataAnnotationsColumnAttribute = "System.ComponentModel.DataAnnotations.Schema.ColumnAttribute";
    private const string JauntyKeyAttribute = "Extrode.Jaunty.Attributes.KeyAttribute";
    private const string DataAnnotationsKeyAttribute = "System.ComponentModel.DataAnnotations.KeyAttribute";
    private const string JauntyIgnoreAttribute = "Extrode.Jaunty.Attributes.IgnoreAttribute";
    private const string DataAnnotationsNotMappedAttribute = "System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute";
    private const string JauntyDatabaseGeneratedAttribute = "Extrode.Jaunty.Attributes.DatabaseGeneratedAttribute";
    private const string DataAnnotationsDatabaseGeneratedAttribute = "System.ComponentModel.DataAnnotations.Schema.DatabaseGeneratedAttribute";
    private const string JauntyEnumStorageAttribute = "Extrode.Jaunty.Attributes.EnumStorageAttribute";

    /// <summary>The interface a hand-written mapper implements, by metadata name.</summary>
    private const string MappedInterfaceMetadataName = "IMapped`1";

    /// <summary>The namespace <see cref="MappedInterfaceMetadataName"/> must live in to count.</summary>
    private const string JauntyInterfacesNamespace = "Extrode.Jaunty.Interfaces";

    /// <summary>
    /// Initializes the source generator by registering syntax providers and source output callbacks.
    /// </summary>
    /// <remarks>
    /// AUD-R25 (B8-7): the pipeline used to be a <c>CreateSyntaxProvider</c> yielding
    /// <c>ClassDeclarationSyntax</c>, collected and <c>Combine</c>d with
    /// <see cref="IncrementalGeneratorInitializationContext.CompilationProvider"/>, feeding a single
    /// source output that emitted every entity in the project. Both halves of that input defeat the
    /// driver's caching: syntax nodes have reference equality, and the compilation is a new object
    /// after every keystroke <i>anywhere</i>. So a character typed in a file containing no entity at
    /// all still re-ran semantic analysis for, and re-emitted, every <c>[Table]</c> class in the
    /// project - the generator's whole cost, on every keystroke, in the IDE's typing loop.
    ///
    /// <para>
    /// Three changes fix it. <c>ForAttributeWithMetadataName</c> replaces the hand-written
    /// predicate/transform pair - the compiler indexes attribute usages, so candidates are found
    /// without running a semantic check over every attributed class. The transform yields
    /// <see cref="EntityModel"/>, a value-equatable snapshot holding no symbols, so an edit that does
    /// not change an entity's mapping produces an equal model and everything downstream is skipped.
    /// And the source output is registered per entity rather than over the collected array, so
    /// editing one entity does not re-emit its neighbours.
    /// </para>
    ///
    /// <para>
    /// One deliberate narrowing comes with it. Recognition was previously by simple name, so <i>any</i>
    /// attribute called <c>TableAttribute</c> - including one a consumer declared themselves - marked
    /// a class as an entity. <c>ForAttributeWithMetadataName</c> matches fully-qualified names, so
    /// only the two documented attributes are recognized now. That is what the XML docs and the
    /// attribute reference always claimed; a third same-named attribute being silently honoured was
    /// undocumented behaviour, not a feature. Aliased usage is unaffected - the match is on the
    /// resolved symbol, not on the spelling at the use site.
    /// </para>
    /// </remarks>
    /// <param name="context">The initialization context for configuring the generator.</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<EntityModel> jauntyTables = context.SyntaxProvider.ForAttributeWithMetadataName(
            JauntyTableAttribute,
            predicate: static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
            transform: static (ctx, _) => BuildEntityModel(ctx));

        IncrementalValuesProvider<EntityModel> annotatedTables = context.SyntaxProvider.ForAttributeWithMetadataName(
            DataAnnotationsTableAttribute,
            predicate: static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
            transform: static (ctx, _) => BuildEntityModel(ctx));

        IncrementalValuesProvider<EntityModel> entities = jauntyTables.Collect()
            .Combine(annotatedTables.Collect())
            .SelectMany(static (both, _) => Deduplicate(both.Left, both.Right));

        context.RegisterSourceOutput(entities, static (spc, entity) =>
        {
            // AUD-R33-006. Emitting a partial that cannot compile is strictly worse than emitting
            // nothing: the reflection fallback still maps the entity, whereas broken generated
            // source fails the consumer's build in a file they cannot open.
            if (entity.UnsupportedNestingReason is not null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    UnsupportedNestingDescriptor,
                    entity.DiagnosticLocation?.ToLocation(),
                    entity.ClassName,
                    entity.UnsupportedNestingReason));
                return;
            }

            // AUD-R34-030: only once a mapper is actually emitted. If generation was skipped above,
            // the reflection fallback maps the entity in full and there is no divergence to report.
            foreach (DroppedPropertyInfo dropped in entity.DroppedProperties)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    PropertyDroppedByGeneratorDescriptor,
                    dropped.Location?.ToLocation() ?? entity.DiagnosticLocation?.ToLocation(),
                    entity.ClassName,
                    dropped.PropertyName,
                    dropped.Reason));
            }

            var source = GenerateMapper(entity, spc.ReportDiagnostic);
            spc.AddSource($"{entity.HintName}.JauntyMapper.g.cs", SourceText.From(source, Encoding.UTF8));
        });

        // Spec 009 / JAUNTYGEN002. No attribute to key on here, so this is the one place the
        // generator has to look at plain class declarations. The predicate stays syntax-only and
        // cheap - a class with a base list - and the transform yields a small value-equatable
        // struct (or null), so an edit that does not change the answer is cached like everything
        // else in the pipeline.
        IncrementalValuesProvider<HandWrittenMapper?> handWrittenMappers = context.SyntaxProvider.CreateSyntaxProvider(
            // AUD-R38 generator audit: records too, as [Table] discovery accepts them - a record
            // implementing IMapped<T> by hand went unwarned and failed on a trimmed publish.
            predicate: static (node, _) => node is TypeDeclarationSyntax candidate and (ClassDeclarationSyntax or RecordDeclarationSyntax)
                && (candidate.BaseList is not null || DeclaresConventionBinderByName(candidate)),
            transform: static (ctx, _) => FindHandWrittenMapper(ctx));

        context.RegisterSourceOutput(handWrittenMappers, static (spc, mapper) =>
        {
            if (mapper is { } m)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    HandWrittenMapperNotTrimSafeDescriptor,
                    m.Location?.ToLocation() ?? Location.None,
                    m.TypeName,
                    m.Supplies,
                    m.Members));
            }
        });

        // Spec 011. Unlike everything above, this reads the consumer's *call sites* rather than their
        // type declarations: the parameter objects passed to Query/Execute are frequently anonymous
        // and are never declared as entities, so the call site is the only place their types are
        // knowable. See ParameterRooting.cs.
        RegisterParameterRooting(context);
    }

    /// <summary>
    /// A hand-written <c>IMapped&lt;T&gt;</c> implementation worth warning about. A value type holding
    /// no symbols, so the incremental driver can compare two results and skip downstream work.
    /// </summary>
    private readonly struct HandWrittenMapper : IEquatable<HandWrittenMapper>
    {
        public HandWrittenMapper(string typeName, string supplies, string members, LocationInfo? location)
        {
            TypeName = typeName;
            Supplies = supplies;
            Members = members;
            Location = location;
        }

        public string TypeName { get; }

        /// <summary>What the type does by hand, for the diagnostic's first clause.</summary>
        public string Supplies { get; }

        /// <summary>The member names the trimmer can remove, for the diagnostic's second clause.</summary>
        public string Members { get; }

        /// <summary>
        /// AUD-R35-230. This was a Roslyn <see cref="Microsoft.CodeAnalysis.Location"/>, which roots
        /// the <c>SyntaxTree</c> it came from - the reason <see cref="LocationInfo"/> exists at all
        /// (AUD-R25-031) and what every other cached model in this file already uses. This provider
        /// is the one <c>CreateSyntaxProvider</c> left in the generator and it runs over every class
        /// with a base list, so the rooted trees were held for the whole IDE session.
        /// </summary>
        public LocationInfo? Location { get; }

        public bool Equals(HandWrittenMapper other)
            => TypeName == other.TypeName
                && Supplies == other.Supplies
                && Members == other.Members
                && Nullable.Equals(Location, other.Location);

        public override bool Equals(object? obj) => obj is HandWrittenMapper other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = TypeName?.GetHashCode() ?? 0;
                hash = (hash * 397) ^ (Supplies?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (Members?.GetHashCode() ?? 0);
                return (hash * 397) ^ (Location?.GetHashCode() ?? 0);
            }
        }
    }

    /// <summary>
    /// Returns the class under the cursor when it implements <c>Extrode.Jaunty.Interfaces.IMapped&lt;T&gt;</c>
    /// by hand, or <see langword="null"/> otherwise.
    /// </summary>
    /// <remarks>
    /// <c>[Table]</c> entities are excluded: the generator emits <c>IMapped&lt;T&gt;</c> and
    /// <c>IGeneratedAccessors&lt;T&gt;</c> for them, so they are trim-safe and warning about them
    /// would be a false positive. They also would not be caught semantically here - a generator does
    /// not see its own output - but the attribute check makes that independent of that detail rather
    /// than reliant on it.
    /// </remarks>
    private static HandWrittenMapper? FindHandWrittenMapper(GeneratorSyntaxContext ctx)
    {
        if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node) is not INamedTypeSymbol symbol)
            return null;

        // AUD-R34-031: by fully-qualified name, matching discovery. A consumer's own unrelated
        // TableAttribute does not make this type generated, so it must not suppress the warning that
        // says it is not.
        if (GetRecognizedTableAttribute(symbol) is not null)
            return null;

        // Already trim-safe by declaring the accessors itself.
        if (symbol.AllInterfaces.Any(static i => i.MetadataName == "IGeneratedAccessors`1"
                && i.ContainingNamespace?.ToDisplayString() == JauntyInterfacesNamespace))
            return null;

        bool hasMapped = symbol.AllInterfaces.Any(static i => i.MetadataName == MappedInterfaceMetadataName
            && i.ContainingNamespace?.ToDisplayString() == JauntyInterfacesNamespace);

        string binders = DescribeConventionBinders(symbol);

        if (!hasMapped && binders.Length == 0)
            return null;

        string supplies = (hasMapped, binders.Length) switch
        {
            (true, 0) => $"IMapped<{symbol.Name}> by hand",
            (false, _) => $"{binders} by convention",
            _ => $"IMapped<{symbol.Name}> by hand and {binders} by convention",
        };

        string members = (hasMapped, binders.Length) switch
        {
            (true, 0) => "ReadEntity",
            (false, _) => binders,
            _ => $"ReadEntity and {binders}",
        };

        return new HandWrittenMapper(symbol.Name, supplies, members, LocationInfo.From(ctx.Node.GetLocation()));
    }

    /// <summary>
    /// The three write-path members <c>WriteParameterCache.TryGetGeneratedBinder</c> looks up by
    /// name, in the order the message should list them.
    /// </summary>
    private static readonly string[] ConventionBinderNames = ["BindInsert", "BindUpdate", "BindDelete"];

    /// <summary>
    /// The syntax-only half of the convention-binder check, so the predicate stays cheap: does this
    /// class declare a method with one of the three names at all?
    /// </summary>
    /// <remarks>
    /// A class supplying only convention binders need not have a base list, which is why the
    /// predicate cannot be <c>BaseList: not null</c> alone. That gap was the reason the write path's
    /// reflection went unwarned while the read path's did not.
    /// </remarks>
    private static bool DeclaresConventionBinderByName(TypeDeclarationSyntax candidate)
    {
        foreach (MemberDeclarationSyntax member in candidate.Members)
        {
            if (member is MethodDeclarationSyntax method
                && Array.IndexOf(ConventionBinderNames, method.Identifier.ValueText) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lists the convention binders this type declares in the shape
    /// <c>WriteParameterCache.TryGetGeneratedBinder</c> requires - <c>public static void
    /// Bind*(IDbCommand, T)</c> - or the empty string when it declares none.
    /// </summary>
    private static string DescribeConventionBinders(INamedTypeSymbol symbol)
    {
        string? found = null;

        foreach (string name in ConventionBinderNames)
        {
            foreach (ISymbol member in symbol.GetMembers(name))
            {
                if (member is not IMethodSymbol
                    {
                        IsStatic: true,
                        DeclaredAccessibility: Accessibility.Public,
                        ReturnsVoid: true,
                    } method)
                {
                    continue;
                }

                if (method.Parameters.Length != 2
                    || method.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() != "System.Data.IDbCommand"
                    || !SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, symbol))
                {
                    continue;
                }

                found = found is null ? name : found + "/" + name;
                break;
            }
        }

        return found ?? string.Empty;
    }

    /// <summary>
    /// Collects the entity's public, settable-shaped instance properties, including those it
    /// inherits.
    /// </summary>
    /// <remarks>
    /// AUD-R26: this used to be <c>classSymbol.GetMembers()</c>, which returns only the members
    /// <b>declared on the type itself</b>. The reflection path enumerates
    /// <c>type.GetProperties(BindingFlags.Instance | BindingFlags.Public)</c>
    /// (<c>MetadataBuilder.cs:67</c>), which <b>does</b> include inherited properties. So a base
    /// class holding shared columns - the ordinary audit-columns pattern,
    /// <c>class Order : AuditableEntity</c> - produced two different mappings for one entity
    /// depending on whether the generator was referenced: reflection mapped <c>CreatedAt</c> and
    /// <c>CreatedBy</c>, the generated mapper silently did not. Measured, and pinned from both
    /// sides, in <c>InheritedPropertyTests</c>.
    ///
    /// <para>
    /// Silently is the operative word. The generated mapper simply omitted those columns - no
    /// diagnostic, no compile error - so an entity that round-tripped correctly under reflection
    /// would quietly stop persisting half its columns once the generator package was added.
    /// </para>
    ///
    /// <para>
    /// The hierarchy is walked derived-first and stops at <see cref="object"/>, whose members are
    /// never columns. The first declaration of a name wins, so an <c>override</c> or a
    /// <c>new</c> shadow is taken from the most derived type that declares it - the same
    /// most-derived-wins rule used by <c>MappedPropertyFilter</c> in Extrode.Jaunty.FlatFiles.DuckDB.
    /// </para>
    /// </remarks>
    private static List<IPropertySymbol> GetMappableProperties(INamedTypeSymbol classSymbol)
    {
        var result = new List<IPropertySymbol>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (INamedTypeSymbol? type = classSymbol;
             type is not null && type.SpecialType != SpecialType.System_Object;
             type = type.BaseType)
        {
            foreach (IPropertySymbol property in type.GetMembers().OfType<IPropertySymbol>())
            {
                // AUD-R25: !IsIndexer is the third guard against the same hazard. An indexer
                // (`public object this[int i] { get; set; }`) surfaces as a public instance property
                // named "Item" with index parameters, and C# forbids naming an indexer through
                // member access - so it would be emitted as `entity.Item = ...` in
                // ReadEntity/CreateRowMapper and `((Order)e).Item` in the ColumnInfo/EntityColumnInfo
                // lambdas, none of which compile. The reflection path degrades gracefully here (the
                // indexer is simply not a column); the generated path would break the build inside a
                // .g.cs the user cannot edit. Both MetadataBuilder and ParameterCache already skip
                // these.
                if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public)
                    continue;

                // Walking derived-first means a name already recorded came from a more derived
                // type, which shadows or overrides this declaration.
                if (!seen.Add(property.Name))
                    continue;

                result.Add(property);
            }
        }

        return result;
    }

    /// <summary>
    /// Merges the two recognized-attribute streams into one entity per generated file, keyed on the
    /// hint name.
    /// </summary>
    /// <remarks>
    /// AUD-R25: two distinct routes reach the same hint name. A class carrying both a Extrode.Jaunty and a
    /// DataAnnotations <c>[Table]</c> appears in both streams; a <c>partial</c> class whose parts each
    /// carry a <c>[Table]</c> appears twice in one of them. Calling <c>AddSource</c> twice with one
    /// hint name fails the build, so both are collapsed here - keeping the first occurrence, which
    /// makes the emitted table/schema agree with <c>GetTableNameAndSchema</c>'s own first-match rule.
    ///
    /// <para>
    /// This replaces a dedupe keyed on <see cref="INamedTypeSymbol"/>. Hint name is the right key now
    /// because it is what actually has to be unique, and because a symbol cannot be held in a cached
    /// model - see <see cref="EntityModel"/>. It is derived from the fully-qualified type name, so
    /// two entities collapse here only if they would have collided on output anyway.
    /// </para>
    /// </remarks>
    private static ImmutableArray<EntityModel> Deduplicate(
        ImmutableArray<EntityModel> jauntyTables, ImmutableArray<EntityModel> annotatedTables)
    {
        if (jauntyTables.IsDefaultOrEmpty && annotatedTables.IsDefaultOrEmpty)
            return ImmutableArray<EntityModel>.Empty;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        ImmutableArray<EntityModel>.Builder merged
            = ImmutableArray.CreateBuilder<EntityModel>(jauntyTables.Length + annotatedTables.Length);

        foreach (EntityModel entity in jauntyTables)
        {
            if (seen.Add(entity.HintName))
                merged.Add(entity);
        }

        foreach (EntityModel entity in annotatedTables)
        {
            if (seen.Add(entity.HintName))
                merged.Add(entity);
        }

        return merged.ToImmutable();
    }

    /// <summary>
    /// Extracts an entity's complete mapping metadata from the compilation into a value-equatable
    /// <see cref="EntityModel"/>.
    /// </summary>
    /// <remarks>
    /// AUD-R25 (B8-7): this is the boundary between the half of the generator that touches Roslyn
    /// symbols and the half that only formats strings. Everything below this method must work from
    /// the model alone - see <see cref="EntityModel"/> for why.
    /// </remarks>
    /// <param name="context">The attribute syntax context for a matched <c>[Table]</c> class.</param>
    private static EntityModel BuildEntityModel(GeneratorAttributeSyntaxContext context)
    {
        var classSymbol = (INamedTypeSymbol)context.TargetSymbol;
        var className = classSymbol.Name;

        // AUD-R25: !IsIndexer is the third guard against the same hazard. An indexer
        // (`public object this[int i] { get; set; }`) surfaces as a public instance property named
        // "Item" with index parameters, and C# forbids naming an indexer through member access - so
        // it would be emitted as `entity.Item = ...` in ReadEntity/CreateRowMapper and
        // `((Order)e).Item` in the ColumnInfo/EntityColumnInfo lambdas, none of which compile. The
        // reflection path degrades gracefully here (the indexer is simply not a column); the
        // generated path would break the build inside a .g.cs the user cannot edit. Both
        // MetadataBuilder and ParameterCache already skip these.
        List<IPropertySymbol> allProperties = GetMappableProperties(classSymbol);

        var properties = new List<PropertyMetadata>();
        var dropped = new List<DroppedPropertyInfo>();
        foreach (IPropertySymbol? prop in allProperties)
        {
            // Support [Ignore] and [NotMapped]
            if (HasRecognizedAttribute(prop, JauntyIgnoreAttribute, DataAnnotationsNotMappedAttribute)) continue;

            // A get-only property has no SetMethod at all; an init-only property has one, but it
            // can only be assigned inside an object initializer, not via the post-construction
            // `entity.Prop = value` assignments this generator emits in ReadEntity/CreateRowMapper/
            // the ColumnInfo and EntityColumnInfo setter lambdas. Either would emit an assignment
            // that fails to compile (CS0200/CS8852), so treat both as implicitly [Ignore]d.
            if (prop.SetMethod is null) continue;

            // AUD-R34-030: but init-only is a divergence, not an agreed exclusion - the reflection
            // twin maps it, so the column is silently lost here. Reported rather than fixed; see
            // PropertyDroppedByGeneratorDescriptor for why neither side can simply move.
            if (prop.SetMethod.IsInitOnly)
            {
                // Stryker disable once Linq : a property symbol always has at least one location (source or metadata), so First() cannot throw here
                dropped.Add(new DroppedPropertyInfo(
                    prop.Name,
                    "its setter is 'init'-only and the generated mapper assigns properties after construction",
                    LocationInfo.From(prop.Locations.FirstOrDefault())));
                continue;
            }

            // AUD-R33-007: and a setter that exists but cannot be reached from the entity class is
            // the same defect one step along. Since GetMappableProperties walks base types (AUD-R26)
            // a base-class `public string CreatedBy { get; private set; }`, or an `internal set` on a
            // base type in another assembly, reaches this loop; the emitted `entity.CreatedBy = ...`
            // then fails with CS0272 inside a .g.cs. The accessibility question is not answerable
            // from DeclaredAccessibility alone - it depends on where the setter was declared and on
            // assembly boundaries and InternalsVisibleTo - so ask the compilation, which is what
            // decides it. The reflection twin has no equivalent problem: MetadataBuilder tests
            // property.CanWrite, which is true here, and SetValue does reach a non-public setter.
            if (!context.SemanticModel.Compilation.IsSymbolAccessibleWithin(prop.SetMethod, classSymbol))
            {
                // AUD-R34-030: same silent divergence as the init-only case above - CanWrite is true
                // and SetValue reaches a non-public setter, so reflection maps this column.
                // Stryker disable once Linq : a property symbol always has at least one location (source or metadata), so First() cannot throw here
                dropped.Add(new DroppedPropertyInfo(
                    prop.Name,
                    "its setter is not accessible from the entity class, so the generated assignment would not compile",
                    LocationInfo.From(prop.Locations.FirstOrDefault())));
                continue;
            }

            // The binders and the ColumnInfo/EntityColumnInfo getter lambdas read every mapped
            // property, so a write-only property gives CS0154 and a base-class `private get` gives
            // CS0271 inside the .g.cs. MetadataBuilder tests CanWrite only and maps both, so this is
            // the same reported divergence as the setter cases above.
            if (prop.GetMethod is null
                || !context.SemanticModel.Compilation.IsSymbolAccessibleWithin(prop.GetMethod, classSymbol))
            {
                // Stryker disable once Linq : a property symbol always has at least one location (source or metadata), so First() cannot throw here
                dropped.Add(new DroppedPropertyInfo(
                    prop.Name,
                    "it has no getter accessible from the entity class, and the generated binders read every mapped property",
                    LocationInfo.From(prop.Locations.FirstOrDefault())));
                continue;
            }

            // Support [Column] from both
            // AUD-R38 generator audit: looked up one at a time, because an empty Extrode.Jaunty
            // [Column("")] beside a DataAnnotations [Column("x")] maps to "x" under MetadataBuilder,
            // which falls through to the DataAnnotations attribute; taking the first match fell back
            // to the property name instead.
            // AUD-R32-006: an empty [Column("")] falls back to the property name rather than
            // generating a mapping to "". The null-coalesce alone did not catch it, and the
            // reflection MetadataBuilder carries the matching guard so both modes agree.
            // AUD-R35-228: `is string`, not `?.ToString()`. A first constructor argument of any
            // other type used to be stringified into a column name, so a foreign [Column(3)]-style
            // ordinal attribute mapped the property to a column literally named "3". The reflection
            // twin requires `nameArg is string` and falls back to the property name otherwise.
            var columnAttrName = GetRecognizedAttribute(prop, JauntyColumnAttribute)?.ConstructorArguments.FirstOrDefault().Value as string;
            if (string.IsNullOrEmpty(columnAttrName))
                columnAttrName = GetRecognizedAttribute(prop, DataAnnotationsColumnAttribute)?.ConstructorArguments.FirstOrDefault().Value as string;
            var columnName = string.IsNullOrEmpty(columnAttrName) ? prop.Name : columnAttrName!;

            // Support [Key] from both, plus conventions
            var isKey = HasRecognizedAttribute(prop, JauntyKeyAttribute, DataAnnotationsKeyAttribute) || prop.Name.Equals("Id", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals($"{className}Id", StringComparison.OrdinalIgnoreCase);

            // Support [DatabaseGenerated] from both
            AttributeData? dbGenAttr = GetRecognizedAttribute(prop, JauntyDatabaseGeneratedAttribute, DataAnnotationsDatabaseGeneratedAttribute);
            var isIdentity = false;
            var isComputed = false;
            if (dbGenAttr != null)
            {
                TypedConstant arg = dbGenAttr.ConstructorArguments.FirstOrDefault();
                // Both Extrode.Jaunty and DataAnnotations use 1 for Identity, 2 for Computed
                if (arg.Value is int val)
                {
                    if (val == 1) isIdentity = true;
                    else if (val == 2) isComputed = true;
                }
            }
            // AUD-R25: an int/long key with no explicit [DatabaseGenerated] is *inferred* to be an
            // identity column. Recorded as inferred rather than applied outright, because the
            // inference is only defensible for a single-key entity - see the post-pass below.
            var isIdentityInferred = false;
            if (dbGenAttr is null && isKey
                && (prop.Type.SpecialType == SpecialType.System_Int32 || prop.Type.SpecialType == SpecialType.System_Int64))
            {
                isIdentity = true;
                isIdentityInferred = true;
            }

            // FullyQualifiedFormat (global::-prefixed for non-special types) avoids a subtle
            // ambiguity: a bare ToDisplayString() for a property type declared in a namespace
            // whose leading segment collides with a type name elsewhere in the compilation
            // (e.g. a "Extrode.Jaunty.*" entity namespace colliding with the "Extrode.Jaunty" extension-methods
            // class) resolves the leading segment as that type instead of the namespace,
            // producing a CS0426 in the generated code. Built-in/special types (int, string,
            // decimal?, etc.) are unaffected - FullyQualifiedFormat keeps their keyword form.
            // AUD-R25: a nullable value type arrives as Nullable<T>, so unwrap before asking about
            // TypeKind - otherwise `Severity?` reads as a struct and misses the enum handling.
            ITypeSymbol underlyingType = prop.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType
                ? nullableType.TypeArguments[0]
                : prop.Type;

            // AUD-R30: [EnumStorage] participates in the write path (BindInsert/BindUpdate), so it
            // must be captured here like [Column]/[DatabaseGenerated]. Raw int rather than the enum
            // type keeps the model free of Extrode.Jaunty-assembly references.
            int? enumStorageOverride = null;
            if (underlyingType.TypeKind == TypeKind.Enum
                && GetRecognizedAttribute(prop, JauntyEnumStorageAttribute)?.ConstructorArguments.FirstOrDefault().Value is int storageValue)
            {
                enumStorageOverride = storageValue;
            }

            properties.Add(new PropertyMetadata(
                prop.Name, columnName, isKey, isIdentity, isComputed,
                prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                underlyingType.TypeKind == TypeKind.Enum,
                isIdentityInferred,
                enumStorageOverride,
                // AUD-R35-069: the generated twin of PropertyContext.IsNonNullable. Nullable<T> is
                // itself a value type, so the Nullable check is what makes this mean "a NULL cannot
                // be represented here", rather than merely "not a reference type".
                prop.Type.IsValueType
                    && prop.Type is not INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T },
                ColumnNameIsExplicit: !string.IsNullOrEmpty(columnAttrName)));
        }

        // AUD-R25: the implicit-identity inference applies only to a single-key entity.
        //
        // Applied per property, as it was, it marked *every* int/long key column identity - so a
        // composite-key entity like `[Key] int OrderId` + `[Key] int ProductId` had both key columns
        // dropped from InsertColumns and from BindInsert, and the generated INSERT wrote a row with
        // no key values at all. No database has two identity columns, so there is no schema for
        // which that emission is correct; it is a plain defect rather than a debatable convention.
        //
        // The convention itself is left alone for the single-key case, where it is defensible and
        // where the generator has always behaved this way. That case still diverges from the
        // reflection path, which infers nothing and leaves such a column in the INSERT - see the
        // matching note in MetadataBuilder.BuildMetadata. Converging the two is a product decision
        // (either direction silently changes the SQL of existing entities on one path), so it is
        // recorded and test-pinned rather than settled here.
        var keyCount = properties.Count(x => x.IsPrimaryKey);
        if (keyCount > 1)
        {
            for (int i = 0; i < properties.Count; i++)
            {
                if (properties[i].IsIdentityInferred)
                {
                    var reset = properties[i] with { IsIdentity = false };
                    // Stryker disable once Boolean : IsIdentityInferred is read only by this post-pass, so the value written back is never observed
                    properties[i] = reset with { IsIdentityInferred = false };
                }
            }
        }

        (var tableName, var schemaName, var tableNameIsExplicit) = GetTableNameAndSchema(classSymbol);

        (EquatableArray<ContainingTypeInfo> containingTypes, var unsupportedNesting) = BuildContainingTypes(classSymbol);

        // AUD-R34-028: the entity's own declaration, which AUD-R33-006 checked only for enclosing
        // types. Same rule and same reporting: emitting a partial that cannot compile is strictly
        // worse than emitting nothing, because the reflection fallback still maps the entity.
        unsupportedNesting ??= UnsupportedDeclarationReason(classSymbol);
        unsupportedNesting ??= ReservedMemberNameReason(classSymbol, properties);

        return new EntityModel(
            Namespace: classSymbol.ContainingNamespace.IsGlobalNamespace
                ? null
                : classSymbol.ContainingNamespace.ToDisplayString(),
            ClassName: className,
            AccessibilityKeyword: AccessibilityKeyword(classSymbol.DeclaredAccessibility),
            IsRecord: classSymbol.IsRecord,
            HintName: GetHintName(classSymbol),
            TableName: tableName,
            SchemaName: schemaName,
            Properties: new EquatableArray<PropertyMetadata>(properties.ToImmutableArray()),
            // Stryker disable once Linq : the entity class is the [Table]-attributed syntax node, so its symbol always has a source location
            DiagnosticLocation: LocationInfo.From(classSymbol.Locations.FirstOrDefault()),
            ContainingTypes: containingTypes,
            UnsupportedNestingReason: unsupportedNesting,
            DroppedProperties: new EquatableArray<DroppedPropertyInfo>(dropped.ToImmutableArray()),
            TableNameIsExplicit: tableNameIsExplicit,
            HidesInheritedJaunty: InheritsMember(classSymbol, NestedClassName),
            HidesInheritedReadEntity: InheritsMember(classSymbol, "ReadEntity"));
    }

    /// <summary>
    /// A reason the entity's own declaration cannot carry the generated partial, or
    /// <see langword="null"/> when it can.
    /// </summary>
    /// <remarks>
    /// AUD-R34-028. <c>GenerateMapper</c> assumes a concrete, instantiable, non-generic,
    /// <c>partial</c>, non-file-local class, and every violation emitted a <c>.g.cs</c> that failed
    /// the consumer's build with nothing explaining it: <c>abstract</c> gives CS0144 on the emitted
    /// <c>new Order()</c> (the reflection twin throws a clear <c>InvalidOperationException</c>
    /// instead), a parameterized-only constructor gives CS1729, a non-public parameterless one
    /// (internal, protected internal, private protected) gives CS0310 against the <c>new()</c>
    /// constraint, <c>static</c> cannot implement <c>IMapped&lt;T&gt;</c>, a generic <c>Repo&lt;T&gt;</c> generates an arity-0
    /// <c>partial class Repo</c> that is a different type so every member access is CS1061, a
    /// non-<c>partial</c> class gives CS0260, and a <c>file</c>-local one gets a distinct
    /// non-file-local partial in another file.
    /// </remarks>
    private static string? UnsupportedDeclarationReason(INamedTypeSymbol classSymbol)
    {
        if (classSymbol.IsStatic)
            return "it is declared 'static' and a static class cannot implement the mapper interface";

        // AUD-R38 generator audit: discovery accepts any RecordDeclarationSyntax, which includes a
        // `record struct`, and the partial below is emitted as `record` or `class`, so a struct
        // entity got CS0261 on top of the attribute-target error its own source already has.
        if (classSymbol.TypeKind != TypeKind.Class)
            return "it is a struct and the mapper is generated for classes only";

        if (classSymbol.IsAbstract)
            return "it is abstract and the generated mapper has to construct it";

        if (classSymbol.IsGenericType)
            return "it is generic";

        if (classSymbol.IsFileLocal)
            return "it is declared 'file'-local, so the generated partial in another file would be a different type";

        if (!IsDeclaredPartial(classSymbol))
            return "it is not declared 'partial'";

        // AUD-R38 generator audit: a parameterless constructor marked [SetsRequiredMembers]
        // satisfies new() despite required members, and the generated `new T()` compiles.
        if (!classSymbol.InstanceConstructors.Any(c => c.Parameters.Length == 0 && SetsRequiredMembers(c)))
        {
            for (INamedTypeSymbol? type = classSymbol; type is not null; type = type.BaseType)
            {
                foreach (ISymbol member in type.GetMembers())
                {
                    if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                        return $"'{member.Name}' is a required member, which the mapper interface's 'new()' constraint cannot satisfy";
                }
            }
        }

        var hasParameterlessConstructor = false;

        foreach (IMethodSymbol constructor in classSymbol.InstanceConstructors)
        {
            if (constructor.Parameters.Length == 0
                && constructor.DeclaredAccessibility == Accessibility.Public)
            {
                if (IsObsoleteAsError(constructor))
                    return "its public parameterless constructor is marked [Obsolete] as an error, so the generated mapper cannot call it";

                hasParameterlessConstructor = true;
                // Stryker disable once Statement : equivalent: removing the break lets the constructor loop visit the remaining constructors, which can only set hasParameterlessConstructor to true again, so the result is identical
                break;
            }
        }

        if (!hasParameterlessConstructor)
            return "it has no public parameterless constructor, which the mapper interface's 'new()' constraint requires";

        return null;
    }

    /// <summary>The nested class <c>GenerateMapper</c> declares on the entity to hold the mapper.</summary>
    private const string NestedClassName = "Jaunty";

    /// <summary>The expression the generated members read the <c>GeneratedNameCache</c> through.</summary>
    private const string NameCacheField = "NameHolder.Cache";

    /// <summary>
    /// A reason the entity cannot take the generated members, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Every generated member lives in the nested <c>Jaunty</c> class, so an entity member can clash
    /// only with that class or with <c>ReadEntity</c>, which <c>IMapped&lt;T&gt;</c> requires on the
    /// entity itself. A mapped base-class property of either name would be hidden from the generated
    /// reader. An exact-signature <c>BindInsert</c>, <c>BindUpdate</c>, <c>BindDelete</c> or
    /// <c>CreateRowMapper</c> no longer clashes, but the generated mapper would silently replace it,
    /// so that entity keeps the reflection mapper, which uses the entity's own method.
    /// </remarks>
    private static string? ReservedMemberNameReason(INamedTypeSymbol classSymbol, List<PropertyMetadata> properties)
    {
        if (classSymbol.Name == NestedClassName)
            return $"it is named '{NestedClassName}', the name of the nested class that holds the generated mapper";

        foreach (ISymbol member in classSymbol.GetMembers(NestedClassName))
            return $"it declares a member named '{member.Name}', the name of the nested class that holds the generated mapper";

        foreach (ISymbol member in classSymbol.GetMembers("ReadEntity"))
        {
            if (member is IMethodSymbol method && IsOverloadOfGeneratedMethod(method, classSymbol))
                continue;

            return "it declares a member named 'ReadEntity', which the generated mapper also declares";
        }

        foreach (string name in new[] { "BindInsert", "BindUpdate", "BindDelete", "CreateRowMapper" })
        {
            foreach (ISymbol member in classSymbol.GetMembers(name))
            {
                if (member is IMethodSymbol method && !IsOverloadOfGeneratedMethod(method, classSymbol))
                    return $"it declares its own '{name}', which the generated mapper would replace";
            }
        }

        foreach (PropertyMetadata property in properties)
        {
            if (property.PropertyName is NestedClassName or "ReadEntity")
                return $"its mapped property '{property.PropertyName}' is named like a member the generated mapper declares";
        }

        return null;
    }

    /// <summary>
    /// Whether a base type of <paramref name="classSymbol"/> already has a member named
    /// <paramref name="name"/>, or is a <c>[Table]</c> entity whose generated partial will declare
    /// one. The generated member then hides it and is emitted with <c>new</c>.
    /// </summary>
    private static bool InheritsMember(INamedTypeSymbol classSymbol, string name)
    {
        for (INamedTypeSymbol? type = classSymbol.BaseType; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            if (!type.GetMembers(name).IsEmpty || HasRecognizedAttribute(type, JauntyTableAttribute, DataAnnotationsTableAttribute))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="method"/> can sit beside the generated method of the same name: true
    /// for a public generated method whose parameter types differ, false for an exact match and for
    /// the private helpers.
    /// </summary>
    private static bool IsOverloadOfGeneratedMethod(IMethodSymbol method, INamedTypeSymbol classSymbol)
    {
        string[]? generated = method.Name switch
        {
            "ReadEntity" or "CreateRowMapper" => ["System.Data.IDataReader"],
            "BindInsert" or "BindUpdate" or "BindDelete" => ["System.Data.IDbCommand", classSymbol.ToDisplayString()],
            _ => null,
        };

        // Stryker disable once Boolean : unreachable: both callers pass only members fetched by GetMembers("ReadEntity"/"BindInsert"/"BindUpdate"/"BindDelete"/"CreateRowMapper"), whose Name is always one of the arms above
        if (generated is null)
            return false;

        if (method.Parameters.Length != generated.Length)
            return true;

        for (int i = 0; i < generated.Length; i++)
        {
            // AUD-R42 F20: strip nullability so IDataReader? matches the generated IDataReader signature.
            if (method.Parameters[i].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() != generated[i])
                return true;
        }

        return false;
    }

    private static bool SetsRequiredMembers(IMethodSymbol constructor)
        => constructor.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");

    private static bool IsObsoleteAsError(IMethodSymbol constructor)
    {
        foreach (AttributeData attribute in constructor.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute"
                && attribute.ConstructorArguments.Length == 2
                && attribute.ConstructorArguments[1].Value is true)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Walks the chain of types enclosing <paramref name="classSymbol"/> and returns it outermost
    /// first, or a reason why the mapper cannot be generated into it.
    /// </summary>
    /// <remarks>
    /// AUD-R33-006. An enclosing type must be <c>partial</c> for a second declaration of it to be
    /// legal at all, and must be non-generic because the generated members would otherwise have to
    /// close over its type parameters. Both are checked here, at model-build time, so the decision
    /// travels in the value-equatable model rather than being re-derived from symbols at emit time.
    /// </remarks>
    private static (EquatableArray<ContainingTypeInfo> ContainingTypes, string? UnsupportedReason) BuildContainingTypes(INamedTypeSymbol classSymbol)
    {
        if (classSymbol.ContainingType is null)
            return (new EquatableArray<ContainingTypeInfo>(ImmutableArray<ContainingTypeInfo>.Empty), null);

        var chain = new List<ContainingTypeInfo>();

        for (INamedTypeSymbol? containing = classSymbol.ContainingType; containing is not null; containing = containing.ContainingType)
        {
            if (containing.IsGenericType)
                return (default, $"its enclosing type '{containing.Name}' is generic");

            if (!IsDeclaredPartial(containing))
                return (default, $"its enclosing type '{containing.Name}' is not declared 'partial'");

            string? keyword = TypeKeyword(containing);

            if (keyword is null)
                // Stryker disable once String : unreachable: IsDeclaredPartial returns false first for any enclosing type whose declaration is not a TypeDeclarationSyntax, and TypeKeyword is non-null for class, struct, record and interface
                return (default, $"its enclosing type '{containing.Name}' is not a class, struct, record or interface");

            chain.Add(new ContainingTypeInfo(
                AccessibilityKeyword(containing.DeclaredAccessibility),
                keyword,
                containing.Name));
        }

        chain.Reverse();
        return (new EquatableArray<ContainingTypeInfo>(chain.ToImmutableArray()), null);
    }

    /// <summary>
    /// Returns <see langword="true"/> when every source declaration of <paramref name="symbol"/>
    /// carries the <c>partial</c> modifier.
    /// </summary>
    private static bool IsDeclaredPartial(INamedTypeSymbol symbol)
    {
        foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not TypeDeclarationSyntax declaration)
                return false;

            var isPartial = false;

            foreach (SyntaxToken modifier in declaration.Modifiers)
            {
                if (modifier.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword))
                {
                    isPartial = true;
                    // Stryker disable once Statement : equivalent: isPartial is only ever set to true, so scanning the remaining modifiers changes nothing
                    break;
                }
            }

            if (!isPartial)
                return false;
        }

        return !symbol.DeclaringSyntaxReferences.IsEmpty;
    }

    /// <summary>
    /// The C# keyword a type must be re-declared with, or <see langword="null"/> for a type kind
    /// that cannot enclose a partial declaration (an enum or delegate, which cannot nest types).
    /// </summary>
    private static string? TypeKeyword(INamedTypeSymbol symbol) => symbol.TypeKind switch
    {
        TypeKind.Class => symbol.IsRecord ? "record" : "class",
        TypeKind.Struct => symbol.IsRecord ? "record struct" : "struct",
        TypeKind.Interface => "interface",
        _ => null
    };

    /// <summary>
    /// A symbol name as it has to be written in C# source: <c>@</c>-prefixed when it is a reserved
    /// keyword. <see cref="ISymbol.Name"/> drops the <c>@</c>, so an entity <c>@event</c> or a
    /// property <c>@default</c> was emitted bare and the .g.cs did not compile. Contextual keywords
    /// are valid identifiers where the generator emits names and need no prefix.
    /// </summary>
    private static string EscapeIdentifier(string name)
        => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    /// <summary>
    /// Builds a collision-resistant hint name for the generated source file from the entity's
    /// fully-qualified type name, so two <c>[Table]</c> classes with the same simple name in
    /// different namespaces don't produce a duplicate hint name (which fails the build).
    /// </summary>
    /// <param name="classSymbol">The entity class symbol.</param>
    private static string GetHintName(INamedTypeSymbol classSymbol)
    {
        var fullName = classSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (fullName.StartsWith("global::", StringComparison.Ordinal))
            fullName = fullName.Substring("global::".Length);

        // R16: escape original underscores as "__" so a literal '_' in a namespace/class name
        // can never be confused with the single '_' used below as the delimiter for every other
        // non-alphanumeric character (dots, generic brackets, etc.) - otherwise e.g. namespace
        // "MyApp.Foo" class "Bar_Baz" and namespace "MyApp.Foo.Bar" class "Baz" both flattened to
        // "MyApp_Foo_Bar_Baz", producing a duplicate hint name that fails the build.
        var sb = new StringBuilder(fullName.Length);
        foreach (char c in fullName)
        {
            // '@' is a verbatim marker, not part of the name: `@class` and `class` are one
            // identifier, so dropping it cannot merge two types, while mapping it to '_' made
            // `Q.@class` collide with a global `Q_class`.
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
            else if (c == '@')
                // Stryker disable once Statement : equivalent: the if/else-if chain is the whole loop body, so an empty arm also moves on to the next character
                continue;
            else if (c == '_')
                sb.Append("__");
            else
                sb.Append('_');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Renders an entity's declared accessibility as the C# keyword to emit on the generated partial
    /// declaration.
    /// </summary>
    /// <remarks>
    /// AUD-R25: this used to be a literal <c>public</c>. C# requires every partial declaration of a
    /// type to agree on accessibility, so <c>[Table("orders")] internal partial class Order</c>
    /// failed to compile with CS0262 - and nothing in the attribute docs, the generator or the
    /// scaffolder said entities had to be public. The reflection path imposes no such restriction:
    /// <c>MetadataBuilder.BuildMetadata</c> works on any <see cref="System.Type"/>.
    /// </remarks>
    private static string AccessibilityKeyword(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        Accessibility.Protected => "protected",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        Accessibility.Private => "private",
        // NotApplicable shouldn't reach here for a named type; internal is the C# default for a
        // type declaration with no modifier, so it is the safest thing to mirror.
        // Stryker disable once String : unreachable: Accessibility.NotApplicable does not occur for a named type
        _ => "internal"
    };

    /// <summary>
    /// Generates the complete source text for a Extrode.Jaunty entity mapper partial class,
    /// including <c>ReadEntity</c>, <c>BindInsert</c>, <c>BindUpdate</c>, <c>BindDelete</c>,
    /// an ordinal-caching <c>OrdinalMap</c>, and column-info static properties.
    /// </summary>
    /// <param name="entity">The extracted mapping metadata for the entity class.</param>
    /// <param name="reportDiagnostic">Callback used to surface generator diagnostics, e.g. a duplicate mapped column name.</param>
    /// <returns>The generated C# source code as a string.</returns>
    static string GenerateMapper(EntityModel entity, Action<Diagnostic> reportDiagnostic)
    {
        var namespaceName = entity.Namespace;
        var isGlobalNamespace = namespaceName is null;
        var className = EscapeIdentifier(entity.ClassName);
        var tableName = entity.TableName;
        var schemaName = entity.SchemaName;
        EquatableArray<PropertyMetadata> properties = entity.Properties;

        var propertyIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < properties.Count; i++)
            propertyIndex[properties[i].PropertyName] = i;

        // ParameterMap is emitted as a Dictionary<string, ColumnInfo> collection initializer keyed
        // by column name (OrdinalIgnoreCase). A duplicate key there compiles but throws
        // ArgumentException at the entity's static-constructor time, so duplicates (including
        // case-variants) are reported as a diagnostic and only the first occurrence is kept for
        // that emission. AUD-R35-232: the other emissions below (ReadEntity, Bind*, InsertColumns/
        // UpdateColumns/DeleteColumns/EntityColumns) are array/list-based, so they are unaffected in
        // the sense that they still compile - but they keep *both* properties, which means the
        // column appears twice and BindInsert/BindUpdate call AddParam twice with the same @name.
        // SQL Server rejects that at execution. The diagnostic's message says so rather than
        // reading as a ParameterMap-only truncation; the reflection path has the same duplicate
        // mapping, so this is a message/behaviour mismatch and not a divergence between the two.
        var seenColumnNames = new Dictionary<string, PropertyMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (PropertyMetadata p in properties)
        {
            if (seenColumnNames.TryGetValue(p.ColumnName, out PropertyMetadata first))
            {
                reportDiagnostic(Diagnostic.Create(
                    DuplicateColumnNameDescriptor,
                    entity.DiagnosticLocation?.ToLocation() ?? Location.None,
                    entity.ClassName, p.ColumnName, first.PropertyName));
                continue;
            }

            seenColumnNames.Add(p.ColumnName, p);
        }

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Data;");
        sb.AppendLine("using System.Data.Common;");
        sb.AppendLine("using System.Runtime.CompilerServices;");
        sb.AppendLine("using Extrode.Jaunty.Interfaces;");
        sb.AppendLine();
        if (!isGlobalNamespace)
        {
            sb.AppendLine($"namespace {namespaceName}");
            sb.AppendLine("{");
        }
        // AUD-R33-006: re-declare every enclosing type, or the partial below lands at namespace
        // scope and is a different type from the entity - see UnsupportedNestingDescriptor.
        foreach (ContainingTypeInfo containing in entity.ContainingTypes)
            sb.AppendLine($"    {containing.AccessibilityKeyword} partial {containing.Keyword} {EscapeIdentifier(containing.Name)}").AppendLine("    {");

        sb.AppendLine($"    {entity.AccessibilityKeyword} partial {(entity.IsRecord ? "record" : "class")} {className} : IMapped<{className}>, IEntityMetadataSource, IGeneratedAccessors<{className}>");
        sb.AppendLine("    {");

        // IMapped<T> requires ReadEntity on the entity itself; it is the one generated member there.
        string hidesReadEntity = entity.HidesInheritedReadEntity ? "new " : "";
        sb.AppendLine("        #if NET8_0_OR_GREATER");
        sb.AppendLine($"        public {hidesReadEntity}static {className} ReadEntity(IDataReader reader) => {NestedClassName}.ReadEntity(reader);");
        sb.AppendLine("        #else");
        sb.AppendLine($"        public {hidesReadEntity}{className} ReadEntity(IDataReader reader) => {NestedClassName}.ReadEntity(reader);");
        sb.AppendLine("        #endif");
        sb.AppendLine();

        // Every other generated member lives in one nested class, so the entity's own members, a
        // TableName column property for one, cannot clash with them.
        sb.AppendLine($"        public {(entity.HidesInheritedJaunty ? "new " : "")}static class {NestedClassName}");
        sb.AppendLine("        {");
        int nestedStart = sb.Length;
        sb.AppendLine("        public readonly struct ColumnInfo");
        sb.AppendLine("        {");
        sb.AppendLine("            public ColumnInfo(string columnName, string propertyName, bool isPrimaryKey, bool isIdentity, global::System.Type propertyType, global::System.Func<object, object?> getter, global::System.Action<object, object?> setter)");
        sb.AppendLine("            {");
        sb.AppendLine("                ColumnName = columnName;");
        sb.AppendLine("                PropertyName = propertyName;");
        sb.AppendLine("                IsPrimaryKey = isPrimaryKey;");
        sb.AppendLine("                IsIdentity = isIdentity;");
        sb.AppendLine("                PropertyType = propertyType;");
        sb.AppendLine("                Getter = getter;");
        sb.AppendLine("                Setter = setter;");
        sb.AppendLine("            }");
        sb.AppendLine("            public string ColumnName { get; }");
        sb.AppendLine("            public string PropertyName { get; }");
        sb.AppendLine("            public bool IsPrimaryKey { get; }");
        sb.AppendLine("            public bool IsIdentity { get; }");
        sb.AppendLine("            public global::System.Type PropertyType { get; }");
        sb.AppendLine("            public global::System.Func<object, object?> Getter { get; }");
        sb.AppendLine("            public global::System.Action<object, object?> Setter { get; }");
        sb.AppendLine("        }");
        sb.AppendLine();

        // AUD-R25: every property type not named explicitly in GetReaderTypeInfo lands in its
        // catch-all arm, and the catch-all used to emit a raw unboxing cast -
        // `(global::MyApp.Severity)reader.GetValue(ord[i])` on the IDataReader path, and
        // `dbReader.GetFieldValue<global::MyApp.Severity>(ord[i])` on the DbDataReader path, whose
        // base DbDataReader implementation is the same `(T)GetValue(ordinal)` cast. Unboxing a
        // boxed Int32 to an enum type throws InvalidCastException unconditionally in .NET - a
        // language-level guarantee, not provider behaviour - so a source-generated entity with an
        // enum property failed on every provider on the IDataReader path, and on any provider that
        // does not specialise GetFieldValue<T> for enums on the other. It worked only because the
        // one enum test entity was read through Microsoft.Data.Sqlite, which does specialise.
        //
        // Enums are the sharpest case but not the only one: DateOnly, TimeOnly, char, uint, ulong,
        // sbyte, ushort and byte[] all land here too, and all four scaffolder type mappers emit
        // DateOnly for `date` and TimeOnly for `time` columns - so default scaffolder output
        // routinely produces properties that reach this arm.
        //
        // ReadFallback<T> converts instead of casting. The reflection path has handled enums
        // deliberately all along (Enum.Parse with a numeric fallback, in
        // MetadataCache.CreateStringEnumSetter/CreateConvertingSetter); this brings the generated
        // path to the same place. The cost is that fallback-typed properties now read through
        // GetValue (which boxes) rather than GetFieldValue<T> on providers that specialise it -
        // paid only by types that were previously broken or provider-dependent.
        var needsFallbackHelper = properties.Any(p => GetReaderTypeInfo(p.TypeName).Getter == "reader.GetValue");
        var hasDecimal = properties.Any(p => GetReaderTypeInfo(p.TypeName).Getter == DecimalGetter);
        var hasNonNullable = properties.Any(p => p.IsNonNullableValueType);
        if (needsFallbackHelper)
        {
            sb.AppendLine("        /// <summary>Converts a value read via GetValue to the property's type. See AUD-R25.</summary>");
            sb.AppendLine("        private static T ReadFallback<T>(object value)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (value is T typed)");
            sb.AppendLine("                return typed;");
            sb.AppendLine();
            sb.AppendLine("            global::System.Type target = typeof(T);");
            sb.AppendLine();
            sb.AppendLine("            if (target.IsEnum)");
            sb.AppendLine("            {");
            // AUD-R35-118: this used to widen through long (Convert.ToInt64) while the core
            // converter widens through the enum's own underlying type. A ulong-backed enum with a
            // member above long.MaxValue - the same class of value AUD-R34-029 had to fix for
            // SQLite storage - round-trips on the core path and threw OverflowException here.
            // Same column, same entity, two answers.
            sb.AppendLine("                return value is string enumText");
            sb.AppendLine("                    ? (T)global::System.Enum.Parse(target, enumText, true)");
            sb.AppendLine("                    : (T)global::System.Enum.ToObject(target, global::System.Convert.ChangeType(value, global::System.Enum.GetUnderlyingType(target), global::System.Globalization.CultureInfo.InvariantCulture));");
            sb.AppendLine("            }");
            sb.AppendLine();
            // AUD-R35-118: char had no arm here at all, so a blank-padded CHAR(n) column - or any
            // multi-character string - read into a char succeeded under reflection ('' -> '\0',
            // "abc" -> 'a') and threw FormatException ("String must be exactly one character
            // long") under the generator, via Convert.ChangeType. char is a catch-all type in
            // GetReaderTypeInfo, so every char property on the IDataReader path reaches here.
            sb.AppendLine("            if (target == typeof(char) && value is string charText)");
            sb.AppendLine("                return (T)(object)(charText.Length > 0 ? charText[0] : '\\0');");
            sb.AppendLine();
            sb.AppendLine("        #if NET6_0_OR_GREATER");
            sb.AppendLine("            if (target == typeof(global::System.DateOnly))");
            sb.AppendLine("            {");
            sb.AppendLine("                return (T)(object)(value is string dateText");
            sb.AppendLine("                    ? global::System.DateOnly.Parse(dateText, global::System.Globalization.CultureInfo.InvariantCulture)");
            sb.AppendLine("                    : global::System.DateOnly.FromDateTime(global::System.Convert.ToDateTime(value, global::System.Globalization.CultureInfo.InvariantCulture)));");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            if (target == typeof(global::System.TimeOnly))");
            sb.AppendLine("            {");
            sb.AppendLine("                if (value is string timeText)");
            sb.AppendLine("                    return (T)(object)global::System.TimeOnly.Parse(timeText, global::System.Globalization.CultureInfo.InvariantCulture);");
            sb.AppendLine("                if (value is global::System.TimeSpan timeSpan)");
            sb.AppendLine("                    return (T)(object)global::System.TimeOnly.FromTimeSpan(timeSpan);");
            sb.AppendLine("                return (T)(object)global::System.TimeOnly.FromDateTime(global::System.Convert.ToDateTime(value, global::System.Globalization.CultureInfo.InvariantCulture));");
            sb.AppendLine("            }");
            sb.AppendLine("        #endif");
            sb.AppendLine();
            sb.AppendLine("            // Convert.ChangeType cannot reach these - none of them is IConvertible-convertible");
            sb.AppendLine("            // from string - and a provider on the IDataReader path may well hand back text.");
            sb.AppendLine("            if (value is string text)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (target == typeof(global::System.TimeSpan))");
            sb.AppendLine("                    return (T)(object)global::System.TimeSpan.Parse(text, global::System.Globalization.CultureInfo.InvariantCulture);");
            sb.AppendLine("                if (target == typeof(global::System.DateTimeOffset))");
            sb.AppendLine("                    return (T)(object)global::System.DateTimeOffset.Parse(text, global::System.Globalization.CultureInfo.InvariantCulture);");
            sb.AppendLine("                if (target == typeof(global::System.Guid))");
            sb.AppendLine("                    return (T)(object)global::System.Guid.Parse(text);");
            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            if (target == typeof(global::System.DateTimeOffset) && value is global::System.DateTime dateTime)");
            sb.AppendLine("                return (T)(object)new global::System.DateTimeOffset(dateTime);");
            sb.AppendLine();
            // AUD-R35-049: this used to be
            //     if (target == typeof(System.Guid) && value is byte[] guidBytes)
            //         return (T)(object)new System.Guid(guidBytes);
            // which is the opposite of what the core converter decided. DbValueConversion
            // refuses a byte[] for a Guid on purpose, and says why at length: the byte order of
            // a binary GUID is provider-specific, so constructing one from the raw bytes
            // produces a silently wrong Guid on every provider whose layout is not SQL
            // Server's. The branch was unreachable until AUD-R34-034 routed Guid/Guid? through
            // GetValue + ReadFallback, at which point a decision documented as settled became
            // live and settled the other way on the generated IDataReader path - same column,
            // same entity, reflection throwing and generated returning a wrong value. The
            // generated path now refuses it with the same message the core path uses.
            sb.AppendLine("            if (target == typeof(global::System.Guid) && value is byte[])");
            sb.AppendLine("                throw new global::System.InvalidCastException(");
            sb.AppendLine("                    $\"Cannot convert a value of type '{value.GetType().FullName}' to '{target.FullName}'. \" +");
            sb.AppendLine("                    \"If the provider returns this column as a byte array, map the property as byte[] and \" +");
            sb.AppendLine("                    \"convert it yourself - the byte order of a binary GUID is provider-specific and Extrode.Jaunty \" +");
            sb.AppendLine("                    \"will not guess it.\");");
            sb.AppendLine();
            sb.AppendLine("            return (T)global::System.Convert.ChangeType(value, target, global::System.Globalization.CultureInfo.InvariantCulture);");
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        // 1. ReadEntity - dual path for DbDataReader (fast) vs IDataReader (fallback)
        // Cache the reader type once to avoid per-row type check overhead
        sb.AppendLine($"        public static {className} ReadEntity(IDataReader reader)");
        sb.AppendLine("        {");
        sb.AppendLine("            var entry = OrdinalMap.Resolve(reader);");
        sb.AppendLine("            var ord = entry.Ordinals;");
        if (hasDecimal)
            sb.AppendLine($"            var {RealColumnsLocal} = entry.DecimalAsDouble;");
        sb.AppendLine($"            var entity = new {className}();");
        sb.AppendLine($"            bool {TypeHandlerFlagLocal} = global::Extrode.Jaunty.Core.GeneratedBindingSupport.HasHandlers;");
        sb.AppendLine("            bool isDbReader = reader is DbDataReader;");
        string blockIndent = "            ";
        if (hasNonNullable)
        {
            sb.AppendLine("            try");
            sb.AppendLine("            {");
            blockIndent = "                ";
        }
        string readIndent = blockIndent + "    ";
        sb.AppendLine($"{blockIndent}if (isDbReader)");
        sb.AppendLine($"{blockIndent}{{");
        sb.AppendLine($"{readIndent}var dbReader = (DbDataReader)reader;");
        for (int i = 0; i < properties.Count; i++)
        {
            PropertyMetadata p = properties[i];
            ReaderTypeInfo typeInfo = GetReaderTypeInfo(p.TypeName);
            var typeForGetFieldValue = typeInfo.TypeForGetFieldValue;

            // DbDataReader path: direct typed getters (no generic dispatch);
            // ReadFallback<T> over GetValue for the catch-all types (TimeSpan/DateTimeOffset/
            // enums/unknown) - see the AUD-R25 note on the emitted helper above.
            var dbValue = ReadExpression(p, typeInfo, typeForGetFieldValue, "dbReader", i, isDbDataReader: true);
            AppendPropertyRead(sb, readIndent, p, typeInfo, "dbReader", i, dbValue);
        }
        sb.AppendLine($"{blockIndent}}}");
        sb.AppendLine($"{blockIndent}else");
        sb.AppendLine($"{blockIndent}{{");
        for (int i = 0; i < properties.Count; i++)
        {
            PropertyMetadata p = properties[i];
            ReaderTypeInfo typeInfo = GetReaderTypeInfo(p.TypeName);
            // IDataReader has no generic GetFieldValue<T>, so catch-all types are read via GetValue
            // and converted by ReadFallback<T>. This used to be a raw `({p.TypeName})reader.GetValue`
            // cast, which is where enums threw InvalidCastException on every provider - see the
            // AUD-R25 note on the emitted helper above.
            var value = ReadExpression(p, typeInfo, typeInfo.TypeForGetFieldValue, "reader", i, isDbDataReader: false);

            // Fallback IDataReader path
            AppendPropertyRead(sb, readIndent, p, typeInfo, "reader", i, value);
        }
        sb.AppendLine($"{blockIndent}}}");
        if (hasNonNullable)
            AppendNullDiagnosisCatch(sb, "            ", "reader");
        sb.AppendLine("            return entity;");
        sb.AppendLine("        }");

        // 1b. CreateRowMapper - per-result-set factory: validates shape ONCE via
        // OrdinalMap.Resolve, then returns a closure that maps rows with zero
        // per-row validation. The closure is valid for the result set it was
        // created against and nothing else: every library caller resolves it
        // per result set (DrDispatcher.Resolve, GridReader per NextResult).
        // It used to compare reader.FieldCount on every row and fall back to
        // ReadEntity when a stale delegate met a changed shape. Do not restore
        // that guard: FieldCount is a native call per row on
        // Microsoft.Data.Sqlite, about 0.4 ms per 10,000 rows, paid on every
        // row to cover a misuse no caller in this repository commits.
        // docs/decisions/2026-09-02-011-row-mapper-no-per-row-fieldcount-guard.md
        sb.AppendLine($"        public static Func<IDataReader, {className}> CreateRowMapper(IDataReader reader)");
        sb.AppendLine("        {");
        sb.AppendLine("            var entry = OrdinalMap.Resolve(reader);");
        sb.AppendLine("            var ord = entry.Ordinals;");
        if (hasDecimal)
            sb.AppendLine($"            var {RealColumnsLocal} = entry.DecimalAsDouble;");
        sb.AppendLine("            if (reader is DbDataReader)");
        sb.AppendLine("            {");
        sb.AppendLine("                return r =>");
        sb.AppendLine("                {");
        sb.AppendLine("                    var rr = (DbDataReader)r;");
        sb.AppendLine($"                    var entity = new {className}();");
        sb.AppendLine($"                    bool {TypeHandlerFlagLocal} = global::Extrode.Jaunty.Core.GeneratedBindingSupport.HasHandlers;");
        string dbRowIndent = "                    ";
        if (hasNonNullable)
        {
            sb.AppendLine("                    try");
            sb.AppendLine("                    {");
            dbRowIndent = "                        ";
        }
        for (int i = 0; i < properties.Count; i++)
        {
            PropertyMetadata p = properties[i];
            ReaderTypeInfo typeInfo = GetReaderTypeInfo(p.TypeName);
            var rowValue = ReadExpression(p, typeInfo, typeInfo.TypeForGetFieldValue, "rr", i, isDbDataReader: true);
            AppendPropertyRead(sb, dbRowIndent, p, typeInfo, "rr", i, rowValue);
        }
        if (hasNonNullable)
            AppendNullDiagnosisCatch(sb, "                    ", "rr");
        sb.AppendLine("                    return entity;");
        sb.AppendLine("                };");
        sb.AppendLine("            }");
        sb.AppendLine("            return r =>");
        sb.AppendLine("            {");
        sb.AppendLine($"                var entity = new {className}();");
        sb.AppendLine($"                bool {TypeHandlerFlagLocal} = global::Extrode.Jaunty.Core.GeneratedBindingSupport.HasHandlers;");
        string rowIndent = "                ";
        if (hasNonNullable)
        {
            sb.AppendLine("                try");
            sb.AppendLine("                {");
            rowIndent = "                    ";
        }
        for (int i = 0; i < properties.Count; i++)
        {
            PropertyMetadata p = properties[i];
            ReaderTypeInfo typeInfo = GetReaderTypeInfo(p.TypeName);
            var rowValue = ReadExpression(p, typeInfo, typeInfo.TypeForGetFieldValue, "r", i, isDbDataReader: false);
            AppendPropertyRead(sb, rowIndent, p, typeInfo, "r", i, rowValue);
        }
        if (hasNonNullable)
            AppendNullDiagnosisCatch(sb, "                ", "r");
        sb.AppendLine("                return entity;");
        sb.AppendLine("            };");
        sb.AppendLine("        }");
        sb.AppendLine();

        if (hasNonNullable)
        {
            // Perf: the per-column IsDBNull pre-check this replaces cost a native call per column
            // per row on Microsoft.Data.Sqlite (1.8 ms of a 6.2 ms 10k-row read, measured
            // 2026-09-02), and every supported provider already throws from its typed getter on a
            // NULL. The named error AUD-R35-069 introduced is kept: a try region is free until an
            // exception is thrown, and the catch re-examines the row to name the property.
            // Do not restore the pre-check: docs/decisions/2026-09-02-010-null-guard-by-catch-not-precheck.md
            // has the measurements and the per-provider proof that typed getters throw on NULL.
            sb.AppendLine("        private static void ThrowIfNonNullableColumnIsNull(IDataReader reader, int[] ord, Exception inner)");
            sb.AppendLine("        {");
            for (int i = 0; i < properties.Count; i++)
            {
                if (!properties[i].IsNonNullableValueType)
                    continue;
                sb.AppendLine($"            if (reader.IsDBNull(ord[{i}]))");
                sb.AppendLine($"                throw new global::System.InvalidOperationException(\"Cannot assign NULL to non-nullable property '{properties[i].PropertyName}'.\", inner);");
            }
            sb.AppendLine("        }");
            sb.AppendLine();
        }

        // AUD-R30: the write path must apply the same value conversion the reflection binder's
        // BuildValueConverter does - TypeHandlerRegistry first, then [EnumStorage] /
        // JauntyConfig.DefaultEnumStorage for enums. Before this, BindInsert/BindUpdate/BindDelete
        // handed the raw boxed enum to IDbDataParameter.Value: a string-stored enum entity READ
        // correctly (the generated reader parses names) but WROTE its numeric value back, and
        // registered type handlers were ignored entirely - so adding the generator package
        // silently changed write behaviour for the same entity.
        string BindParamCall(PropertyMetadata p)
        {
            string name = $"n.Parameter({propertyIndex[p.PropertyName]})";
            if (!p.IsEnum)
                return $"AddParam(command, p, {name}, entity.{EscapeIdentifier(p.PropertyName)});";
            string storage = p.EnumStorageOverride switch
            {
                1 => "global::Extrode.Jaunty.Attributes.EnumStorage.String",
                0 => "global::Extrode.Jaunty.Attributes.EnumStorage.Numeric",
                _ => "(global::Extrode.Jaunty.Attributes.EnumStorage?)null",
            };
            return $"AddEnumParam(command, p, {name}, entity.{EscapeIdentifier(p.PropertyName)}, {storage});";
        }

        // 2. BindInsert
        sb.AppendLine($"        public static void BindInsert(IDbCommand command, {className} entity)");
        sb.AppendLine("        {");
        sb.AppendLine("            var p = command.Parameters;");
        if (properties.Any(x => !x.IsIdentity && !x.IsComputed))
            sb.AppendLine($"            var n = {NameCacheField}.Current.Names;");
        foreach (PropertyMetadata p in properties.Where(x => !x.IsIdentity && !x.IsComputed))
        {
            sb.AppendLine($"            {BindParamCall(p)}");
        }
        sb.AppendLine("        }");

        // 3. BindUpdate
        sb.AppendLine($"        public static void BindUpdate(IDbCommand command, {className} entity)");
        sb.AppendLine("        {");
        sb.AppendLine("            var p = command.Parameters;");
        if (properties.Any(x => x.IsPrimaryKey || (!x.IsIdentity && !x.IsComputed)))
            sb.AppendLine($"            var n = {NameCacheField}.Current.Names;");
        foreach (PropertyMetadata p in properties.Where(x => !x.IsPrimaryKey && !x.IsIdentity && !x.IsComputed))
        {
            sb.AppendLine($"            {BindParamCall(p)}");
        }
        foreach (PropertyMetadata p in properties.Where(x => x.IsPrimaryKey))
        {
            sb.AppendLine($"            {BindParamCall(p)}");
        }
        sb.AppendLine("        }");

        // 4. BindDelete
        sb.AppendLine($"        public static void BindDelete(IDbCommand command, {className} entity)");
        sb.AppendLine("        {");
        sb.AppendLine("            var p = command.Parameters;");
        if (properties.Any(x => x.IsPrimaryKey))
            sb.AppendLine($"            var n = {NameCacheField}.Current.Names;");
        foreach (PropertyMetadata p in properties.Where(x => x.IsPrimaryKey))
        {
            sb.AppendLine($"            {BindParamCall(p)}");
        }
        sb.AppendLine("        }");

        sb.AppendLine("        private static void AddParam(IDbCommand cmd, IDataParameterCollection pc, string name, object? value)");
        sb.AppendLine("        {");
        sb.AppendLine("            var p = cmd.CreateParameter();");
        sb.AppendLine("            p.ParameterName = name;");
        sb.AppendLine("            // AUD-R30: route through the same type-handler/enum-storage conversion the");
        sb.AppendLine("            // reflection binder applies, via the public bridge in Extrode.Jaunty core.");
        sb.AppendLine("            p.Value = global::Extrode.Jaunty.Core.GeneratedBindingSupport.ToDbValue(value) ?? global::System.DBNull.Value;");
        sb.AppendLine("            pc.Add(p);");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void AddEnumParam(IDbCommand cmd, IDataParameterCollection pc, string name, object? value, global::Extrode.Jaunty.Attributes.EnumStorage? storage)");
        sb.AppendLine("        {");
        sb.AppendLine("            var p = cmd.CreateParameter();");
        sb.AppendLine("            p.ParameterName = name;");
        sb.AppendLine("            p.Value = global::Extrode.Jaunty.Core.GeneratedBindingSupport.ToDbEnumValue(value, storage) ?? global::System.DBNull.Value;");
        sb.AppendLine("            pc.Add(p);");
        sb.AppendLine("        }");

        sb.AppendLine("        private static class OrdinalMap");
        sb.AppendLine("        {");
        sb.AppendLine("            private static readonly ConditionalWeakTable<IDataReader, CacheEntry> _cache = new();");
        sb.AppendLine("#if !NET8_0_OR_GREATER");
        sb.AppendLine("            private static readonly object _cacheWriteLock = new();");
        sb.AppendLine("#endif");
        // Thread-local: a shared static _last is constantly overwritten under concurrent access
        // from multiple threads reading different readers of the same entity type, degrading the
        // fast path to an almost-always-miss (falls through to the ConditionalWeakTable lookup on
        // every call). [ThreadStatic] gives each thread its own slot so its own repeated reads of
        // the same reader still hit the fast path regardless of what other threads are doing.
        // AUD-R34-032: weak, because the slot is per thread and is only ever overwritten by the
        // next resolve of the same entity type on that same thread. A strong reference pinned the
        // CacheEntry - and through its _reader field the reader, its command and its connection -
        // for as long as the thread lived, so a pooled or idle thread that mapped one entity and
        // then went quiet held the whole chain past Dispose for an unbounded time. The
        // ConditionalWeakTable beside it is deliberately weak for exactly this reason; this was the
        // one strong root undoing it. Weak costs one TryGetTarget on the fast path and nothing else:
        // while the reader is alive the CWT keeps the entry alive, so the memo still hits.
        sb.AppendLine("            [ThreadStatic]");
        sb.AppendLine("            private static WeakReference<CacheEntry>? _last;");
        sb.AppendLine();
        sb.AppendLine($"            public static CacheEntry Resolve(IDataReader reader)");
        sb.AppendLine("            {");
        sb.AppendLine($"                var names = {NameCacheField}.Current.Names;");
        sb.AppendLine("                var lastRef = _last;");
        sb.AppendLine("                if (lastRef is not null && lastRef.TryGetTarget(out var last) && last.Matches(reader, names))");
        sb.AppendLine("                    return last;");
        sb.AppendLine();
        sb.AppendLine("                if (_cache.TryGetValue(reader, out var cached) && cached.Matches(reader, names))");
        sb.AppendLine("                {");
        sb.AppendLine("                    SetLast(cached);");
        sb.AppendLine("                    return cached;");
        sb.AppendLine("                }");
        sb.AppendLine();
        sb.AppendLine($"                var ords = new int[{properties.Count}];");
        for (int i = 0; i < properties.Count; i++)
        {
            sb.AppendLine($"                ords[{i}] = reader.GetOrdinal(names.Column({i}));");
        }
        sb.AppendLine("                var entry = new CacheEntry(reader, ords);");
        // Remove-then-Add on a ConditionalWeakTable races with itself (two threads both miss,
        // both remove, both add, second Add throws ArgumentException) - and this pair lives in
        // generated code the consumer cannot edit. The #if is resolved in the consumer's own
        // compilation, mirroring MetadataCache.GetSetters' fix.
        sb.AppendLine("#if NET8_0_OR_GREATER");
        sb.AppendLine("                _cache.AddOrUpdate(reader, entry);");
        sb.AppendLine("#else");
        sb.AppendLine("                lock (_cacheWriteLock)");
        sb.AppendLine("                {");
        sb.AppendLine("                    _cache.Remove(reader);");
        sb.AppendLine("                    _cache.Add(reader, entry);");
        sb.AppendLine("                }");
        sb.AppendLine("#endif");
        sb.AppendLine("                SetLast(entry);");
        sb.AppendLine("                return entry;");
        sb.AppendLine("            }");
        sb.AppendLine();
        sb.AppendLine("            private static void SetLast(CacheEntry entry)");
        sb.AppendLine("            {");
        sb.AppendLine("                var lastRef = _last;");
        sb.AppendLine("                if (lastRef is null)");
        sb.AppendLine("                    _last = new WeakReference<CacheEntry>(entry);");
        sb.AppendLine("                else");
        sb.AppendLine("                    lastRef.SetTarget(entry);");
        sb.AppendLine("            }");
        sb.AppendLine();
        sb.AppendLine("            public sealed class CacheEntry");
        sb.AppendLine("            {");
        sb.AppendLine("                private readonly IDataReader _reader;");
        sb.AppendLine("                private readonly int _fieldCount;");
        sb.AppendLine();
        sb.AppendLine("                public CacheEntry(IDataReader reader, int[] ordinals)");
        sb.AppendLine("                {");
        sb.AppendLine("                    _reader = reader;");
        sb.AppendLine("                    _fieldCount = reader.FieldCount;");
        sb.AppendLine("                    Ordinals = ordinals;");
        if (hasDecimal)
        {
            sb.AppendLine($"                    DecimalAsDouble = new bool[{properties.Count}];");
            for (int i = 0; i < properties.Count; i++)
            {
                if (GetReaderTypeInfo(properties[i].TypeName).Getter == DecimalGetter)
                    sb.AppendLine($"                    DecimalAsDouble[{i}] = reader.GetFieldType(ordinals[{i}]) == typeof(double);");
            }
        }
        sb.AppendLine("                }");
        sb.AppendLine();
        sb.AppendLine("                public int[] Ordinals { get; }");
        if (hasDecimal)
        {
            sb.AppendLine();
            sb.AppendLine("                /// <summary>True where a decimal property's column reports double, so it is read through GetDouble.</summary>");
            sb.AppendLine("                public bool[] DecimalAsDouble { get; }");
        }
        sb.AppendLine();
        sb.AppendLine("                public bool Matches(IDataReader reader, global::Extrode.Jaunty.Core.GeneratedNames names)");
        sb.AppendLine("                {");
        sb.AppendLine("                    if (!ReferenceEquals(reader, _reader))");
        sb.AppendLine("                        return false;");
        sb.AppendLine();
        sb.AppendLine("                    if (reader.FieldCount != _fieldCount)");
        sb.AppendLine("                        return false;");
        sb.AppendLine();
        for (int i = 0; i < properties.Count; i++)
        {
            sb.AppendLine($"                    var ord{i} = Ordinals[{i}];");
            sb.AppendLine($"                    if ((uint)ord{i} >= (uint)reader.FieldCount)");
            sb.AppendLine("                        return false;");
            sb.AppendLine($"                    if (!string.Equals(reader.GetName(ord{i}), names.Column({i}), global::System.StringComparison.OrdinalIgnoreCase))");
            sb.AppendLine("                        return false;");
            sb.AppendLine();
        }
        sb.AppendLine("                    return true;");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("        }");

        var insertProps = properties.Where(x => !x.IsIdentity && !x.IsComputed).ToList();
        var updateProps = properties.Where(x => !x.IsPrimaryKey && !x.IsIdentity && !x.IsComputed).ToList();
        var deleteProps = properties.Where(x => x.IsPrimaryKey).ToList();

        string ColumnInfoCtor(PropertyMetadata p)
            => $"new ColumnInfo(n.Column({propertyIndex[p.PropertyName]}), \"{p.PropertyName}\", {p.IsPrimaryKey.ToString().ToLower()}, {p.IsIdentity.ToString().ToLower()}, " +
               $"typeof({p.TypeName}), e => (object?)(({className})e).{EscapeIdentifier(p.PropertyName)}, (e, v) => (({className})e).{EscapeIdentifier(p.PropertyName)} = ({p.TypeName})v!)";

        // IEntityMetadataSource - public, reflection-free metadata surface for Extrode.Jaunty core.
        // AUD-R35: the [EnumStorage] override is emitted here as well as into AddEnumParam. The
        // binders (AUD-R30) baked it in, but EntityColumnInfo did not carry it, so every core
        // caller that reaches for ColumnMetadata.Property - Upsert, Get, the bulk value setters -
        // found null on the generated path and silently fell back to DefaultEnumStorage. Insert
        // wrote "Active" and Upsert wrote 1 into the same column.
        string EntityColumnInfoCtor(PropertyMetadata p)
            => $"new EntityColumnInfo(n.Column({propertyIndex[p.PropertyName]}), \"{p.PropertyName}\", {p.IsPrimaryKey.ToString().ToLower()}, {p.IsIdentity.ToString().ToLower()}, {p.IsComputed.ToString().ToLower()}, " +
               $"typeof({p.TypeName}), e => (object?)(({className})e).{EscapeIdentifier(p.PropertyName)}, (e, v) => (({className})e).{EscapeIdentifier(p.PropertyName)} = ({p.TypeName})v!, " +
               p.EnumStorageOverride switch
               {
                   1 => "global::Extrode.Jaunty.Attributes.EnumStorage.String)",
                   0 => "global::Extrode.Jaunty.Attributes.EnumStorage.Numeric)",
                   _ => "(global::Extrode.Jaunty.Attributes.EnumStorage?)null)",
               };

        string Literal(string? value) => value is null ? "null" : $"\"{EscapeStringLiteral(value)}\"";

        // docs/plans/2026-08-29-005: only the attribute names are fixed here. The defaults go to
        // GeneratedNameCache, which resolves every name through the core NameResolution - the
        // order MetadataBuilder uses - so the JauntyConfig resolvers apply to this entity as they
        // do under reflection, and are re-applied whenever the configuration generation moves.
        // Every name-dependent member below is built from those resolved names, once per
        // generation, so the SQL, the binders' parameter names, the reader's ordinal lookups and
        // these public statics always agree.
        // The cache lives in its own nested class so it is initialized on first use, whatever
        // order the partial files' static initializers run in: a user initializer reading
        // TableName must not find it still null.
        sb.AppendLine();
        sb.AppendLine("        private static class NameHolder");
        sb.AppendLine("        {");
        sb.AppendLine("            internal static readonly global::Extrode.Jaunty.Core.GeneratedNameCache<Named> Cache = new global::Extrode.Jaunty.Core.GeneratedNameCache<Named>(");
        sb.AppendLine($"                typeof({className}),");
        sb.AppendLine($"                {Literal(entity.TableNameIsExplicit ? tableName : null)},");
        sb.AppendLine($"                {Literal(schemaName)},");
        sb.AppendLine($"                new string[] {{ {string.Join(", ", properties.Select(p => Literal(p.PropertyName)))} }},");
        sb.AppendLine($"                new string?[] {{ {string.Join(", ", properties.Select(p => Literal(p.ColumnNameIsExplicit ? p.ColumnName : null)))} }},");
        sb.AppendLine("                n => new Named(n));");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private sealed class Named");
        sb.AppendLine("        {");
        sb.AppendLine("            public Named(global::Extrode.Jaunty.Core.GeneratedNames n)");
        sb.AppendLine("            {");
        sb.AppendLine("                Names = n;");
        sb.AppendLine("                PrimaryKeyColumnNames = new string[] {");
        foreach (PropertyMetadata p in deleteProps)
        {
            sb.AppendLine($"                    n.Column({propertyIndex[p.PropertyName]}),");
        }
        sb.AppendLine("                };");
        foreach ((string member, List<PropertyMetadata> list) in new[] { ("InsertColumns", insertProps), ("UpdateColumns", updateProps), ("DeleteColumns", deleteProps) })
        {
            sb.AppendLine($"                {member} = new ColumnInfo[] {{");
            foreach (PropertyMetadata p in list)
            {
                sb.AppendLine($"                    {ColumnInfoCtor(p)},");
            }
            sb.AppendLine("                };");
        }
        // First occurrence wins, as the build-time collection initializer did. A resolver can now
        // make two columns collide at runtime, which a collection initializer would turn into an
        // ArgumentException here; EntityMetadata.ThrowIfDuplicateColumnNames rejects the mapping
        // with a named error instead, as it does under reflection.
        sb.AppendLine("                var parameterMap = new global::System.Collections.Generic.Dictionary<string, ColumnInfo>(global::System.StringComparer.OrdinalIgnoreCase);");
        foreach (PropertyMetadata p in properties)
        {
            int index = propertyIndex[p.PropertyName];
            sb.AppendLine($"                if (!parameterMap.ContainsKey(n.Column({index}))) parameterMap.Add(n.Column({index}), {ColumnInfoCtor(p)});");
        }
        sb.AppendLine("                ParameterMap = parameterMap;");
        sb.AppendLine("                EntityColumns = new EntityColumnInfo[] {");
        foreach (PropertyMetadata p in properties)
        {
            sb.AppendLine($"                    {EntityColumnInfoCtor(p)},");
        }
        sb.AppendLine("                };");
        sb.AppendLine("            }");
        sb.AppendLine();
        sb.AppendLine("            public global::Extrode.Jaunty.Core.GeneratedNames Names { get; }");
        sb.AppendLine("            public global::System.Collections.Generic.IReadOnlyList<string> PrimaryKeyColumnNames { get; }");
        sb.AppendLine("            public global::System.Collections.Generic.IReadOnlyList<ColumnInfo> InsertColumns { get; }");
        sb.AppendLine("            public global::System.Collections.Generic.IReadOnlyList<ColumnInfo> UpdateColumns { get; }");
        sb.AppendLine("            public global::System.Collections.Generic.IReadOnlyList<ColumnInfo> DeleteColumns { get; }");
        sb.AppendLine("            public global::System.Collections.Generic.Dictionary<string, ColumnInfo> ParameterMap { get; }");
        sb.AppendLine("            public global::System.Collections.Generic.IReadOnlyList<EntityColumnInfo> EntityColumns { get; }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine($"        public static string TableName => {NameCacheField}.Current.Names.TableName;");
        sb.AppendLine($"        public static string? SchemaName => {NameCacheField}.Current.Names.SchemaName;");
        sb.AppendLine($"        public static global::System.Collections.Generic.IReadOnlyList<string> PrimaryKeyColumnNames => {NameCacheField}.Current.PrimaryKeyColumnNames;");
        sb.AppendLine($"        public static global::System.Collections.Generic.IReadOnlyList<ColumnInfo> InsertColumns => {NameCacheField}.Current.InsertColumns;");
        sb.AppendLine($"        public static global::System.Collections.Generic.IReadOnlyList<ColumnInfo> UpdateColumns => {NameCacheField}.Current.UpdateColumns;");
        sb.AppendLine($"        public static global::System.Collections.Generic.IReadOnlyList<ColumnInfo> DeleteColumns => {NameCacheField}.Current.DeleteColumns;");
        sb.AppendLine($"        public static global::System.Collections.Generic.Dictionary<string, ColumnInfo> ParameterMap => {NameCacheField}.Current.ParameterMap;");
        sb.AppendLine($"        public static global::System.Collections.Generic.IReadOnlyList<EntityColumnInfo> EntityColumns => {NameCacheField}.Current.EntityColumns;");

        string nested = sb.ToString(nestedStart, sb.Length - nestedStart);
        sb.Length = nestedStart;
        string[] nestedLines = nested.Split('\n');
        for (int i = 0; i < nestedLines.Length - 1; i++)
        {
            string line = nestedLines[i].TrimEnd('\r');
            sb.AppendLine(line.Length == 0 ? "" : "    " + line);
        }
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine($"        string IEntityMetadataSource.TableName => {NestedClassName}.TableName;");
        sb.AppendLine($"        string? IEntityMetadataSource.SchemaName => {NestedClassName}.SchemaName;");
        sb.AppendLine($"        global::System.Collections.Generic.IReadOnlyList<EntityColumnInfo> IEntityMetadataSource.Columns => {NestedClassName}.EntityColumns;");

        // IGeneratedAccessors<T> - spec 009. Hands the members emitted above to Extrode.Jaunty as delegates
        // so MappedCache<T>/WriteParameterCache<T> reach them by interface dispatch instead of
        // typeof(T).GetMethod(name). Each body is a static method group reference, which is an
        // ordinary IL call the trimmer must honour - that reference, and nothing else, is what keeps
        // these members alive on a trimmed or NativeAOT publish. Measured before this existed:
        // NativeAOT-Basic threw "No mapper found for type 'Product'" and Insert threw "No parameter
        // binder found", while the identical code on the JIT worked.
        //
        // Explicit implementations: these are the consumer's own entity classes, so the accessors
        // stay off their public surface, exactly as IEntityMetadataSource.Columns does above.
        sb.AppendLine();
        sb.AppendLine($"        Func<IDataReader, {className}> IGeneratedAccessors<{className}>.RowMapper => {NestedClassName}.ReadEntity;");
        sb.AppendLine($"        Func<IDataReader, Func<IDataReader, {className}>> IGeneratedAccessors<{className}>.RowMapperFactory => {NestedClassName}.CreateRowMapper;");
        sb.AppendLine($"        Action<IDbCommand, {className}> IGeneratedAccessors<{className}>.InsertBinder => {NestedClassName}.BindInsert;");
        sb.AppendLine($"        Action<IDbCommand, {className}> IGeneratedAccessors<{className}>.UpdateBinder => {NestedClassName}.BindUpdate;");
        sb.AppendLine($"        Action<IDbCommand, {className}> IGeneratedAccessors<{className}>.DeleteBinder => {NestedClassName}.BindDelete;");

        sb.AppendLine("    }");

        for (int i = 0; i < entity.ContainingTypes.Count; i++)
            sb.AppendLine("    }");

        if (!isGlobalNamespace)
            sb.AppendLine("}");

        return sb.ToString();
    }

    /// <summary>
    /// Returns the first <see cref="AttributeData"/> on <paramref name="symbol"/> whose class is,
    /// or derives from, one of <paramref name="recognizedFullNames"/>, or <see langword="null"/>
    /// when the symbol carries none of them.
    /// </summary>
    /// <param name="symbol">The symbol to inspect.</param>
    /// <param name="recognizedFullNames">
    /// The recognized attribute types by fully-qualified name, in precedence order - the first name
    /// that matches wins, regardless of the order the attributes appear in source, so a type
    /// carrying both Extrode.Jaunty's attribute and the DataAnnotations one resolves the same way
    /// <c>MetadataBuilder</c> resolves it.
    /// </param>
    /// <remarks>
    /// AUD-R35-070. Replaces a pair of helpers that compared <c>AttributeClass?.Name</c>, the simple
    /// class name, so any namespace's <c>[Column]</c>, <c>[NotMapped]</c>, <c>[Key]</c>,
    /// <c>[DatabaseGenerated]</c> or <c>[EnumStorage]</c> was honoured. Matching is exact - see
    /// <see cref="IsAttribute"/>.
    /// </remarks>
    private static AttributeData? GetRecognizedAttribute(ISymbol symbol, params string[] recognizedFullNames)
    {
        ImmutableArray<AttributeData> attributes = symbol.GetAttributes();
        foreach (string fullName in recognizedFullNames)
        {
            foreach (AttributeData attribute in attributes)
            {
                if (IsAttribute(attribute.AttributeClass, fullName))
                    return attribute;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="symbol"/> carries one of
    /// <paramref name="recognizedFullNames"/>. See <see cref="GetRecognizedAttribute"/>.
    /// </summary>
    private static bool HasRecognizedAttribute(ISymbol symbol, params string[] recognizedFullNames)
        => GetRecognizedAttribute(symbol, recognizedFullNames) is not null;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="attributeClass"/> is exactly
    /// <paramref name="fullName"/>.
    /// </summary>
    /// <remarks>
    /// AUD-R38 generator audit: this used to walk base types, so a consumer's
    /// <c>SnakeColumn : System.ComponentModel.DataAnnotations.Schema.ColumnAttribute</c> renamed the
    /// column on the generated path only - the reflection twins match DataAnnotations attributes by
    /// exact <c>AttributeType.FullName</c> (MetadataBuilder.HasAttribute/GetAttributeData, and the
    /// DuckDB MappedPropertyFilter). Extrode.Jaunty's own attributes are all sealed, so their
    /// <c>GetCustomAttribute&lt;T&gt;</c> matching is exact too.
    /// </remarks>
    private static bool IsAttribute(INamedTypeSymbol? attributeClass, string fullName)
        => attributeClass?.ToDisplayString() == fullName;

    /// <summary>
    /// The <c>[Table]</c> attribute the generator recognizes - Extrode.Jaunty's or DataAnnotations' - or
    /// <see langword="null"/> when the type carries neither.
    /// </summary>
    /// <remarks>
    /// AUD-R34-031 (round-33 carry-forward). Entity discovery keys on the two attributes by
    /// <em>fully-qualified metadata name</em> (<c>ForAttributeWithMetadataName</c>, narrowed in
    /// AUD-R25), but the two places that ask a symbol about its <c>[Table]</c> after discovery went
    /// through a helper that compared the simple name only (since replaced by
    /// <see cref="GetRecognizedAttribute"/>, AUD-R35-070). A
    /// consumer's own unrelated <c>TableAttribute</c> - the name is common enough that several
    /// libraries define one - therefore had two effects it should not have. On a hand-written
    /// <c>IMapped&lt;T&gt;</c> it suppressed the JAUNTYGEN002 warning, which exists precisely because
    /// that type is <em>not</em> generated and so is not trim-safe; and on a real entity carrying
    /// both a recognized <c>[Table]</c> and a foreign one, <c>FirstOrDefault</c> could read the table
    /// name and schema off whichever came first in source order, generating SQL against the wrong
    /// table with nothing reported.
    /// </remarks>
    private static AttributeData? GetRecognizedTableAttribute(ISymbol symbol)
        => GetRecognizedAttribute(symbol, JauntyTableAttribute, DataAnnotationsTableAttribute);

    /// <summary>
    /// Escapes a value for safe interpolation inside a generated C# string literal, doubling
    /// backslashes and escaping embedded double quotes so a table/column name (sourced from a
    /// [Table]/[Column] attribute, not a compiler-validated identifier) cannot break out of the
    /// literal and produce invalid or semantically different generated code.
    /// </summary>
    /// <param name="value">The raw value to escape.</param>
    /// <remarks>
    /// AUD-R35-024: this escaped backslash and double quote only, which is the same too-narrow
    /// escape AUD-R26-015 fixed in the twin (<c>EntityCodeGenerator.EscapeStringLiteral</c>); the
    /// fix was never carried across. A regular C# string literal cannot span a line, and a quoted
    /// identifier may contain one, so a name holding a line terminator was emitted raw and the
    /// generated <c>.g.cs</c> failed with CS1010 - in a file the consumer cannot open. The two
    /// implementations now cover the same set: the whole control range plus U+0085/U+2028/U+2029,
    /// which the C# lexer also treats as line terminators.
    /// </remarks>
    private static string EscapeStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length);

        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\0': sb.Append("\\0"); break;
                case '\a': sb.Append("\\a"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\v': sb.Append("\\v"); break;
                default:
                    if (char.IsControl(c) || c is '\u0085' or '\u2028' or '\u2029')
                        sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Resolves the table name and optional schema name for an entity class from its
    /// <c>[Table]</c> attribute, matched by exact fully-qualified name: only
    /// <c>Extrode.Jaunty.Attributes.TableAttribute</c> or
    /// <c>System.ComponentModel.DataAnnotations.Schema.TableAttribute</c> is read, and any other
    /// <c>TableAttribute</c> is ignored. Falls back to the class name when no recognized attribute
    /// is present.
    /// Schema is read from either a positional second constructor argument (Extrode.Jaunty's
    /// <c>TableAttribute(name, schema)</c>) or a named <c>Schema</c> argument (DataAnnotations
    /// style, or Extrode.Jaunty via named argument).
    /// </summary>
    /// <param name="classSymbol">The entity class symbol.</param>
    private static (string TableName, string? SchemaName, bool TableNameIsExplicit) GetTableNameAndSchema(INamedTypeSymbol classSymbol)
    {
        var tableName = classSymbol.Name;
        string? schemaName = null;
        var tableNameIsExplicit = false;

        // AUD-R34-031: the recognized two by fully-qualified name, matching discovery. A simple-name
        // match could read the name and schema off a foreign TableAttribute that happened to come
        // first in source order.
        AttributeData? tableAttr = GetRecognizedTableAttribute(classSymbol);
        if (tableAttr is null)
            return (tableName, schemaName, tableNameIsExplicit);

        if (tableAttr.ConstructorArguments.Length > 0 && tableAttr.ConstructorArguments[0].Value is string name && !string.IsNullOrEmpty(name))
        {
            tableName = name;
            tableNameIsExplicit = true;
        }

        if (tableAttr.ConstructorArguments.Length > 1 && tableAttr.ConstructorArguments[1].Value is string ctorSchema && !string.IsNullOrEmpty(ctorSchema))
            schemaName = ctorSchema;

        foreach (KeyValuePair<string, TypedConstant> namedArg in tableAttr.NamedArguments)
        {
            if (namedArg.Key == "Schema" && namedArg.Value.Value is string namedSchema && !string.IsNullOrEmpty(namedSchema))
                schemaName = namedSchema;
        }

        return (tableName, schemaName, tableNameIsExplicit);
    }

    /// <summary>
    /// AUD-R35-069. Emits the read of one property, including what happens when the column is NULL.
    /// </summary>
    /// <remarks>
    /// <para>
    /// NULL into a non-nullable property used to behave three different ways, decided by the
    /// property's type and by whether the generator package was referenced at all. The reflection
    /// twin is uniform: <c>PropertySetter&lt;T&gt;.Set</c> throws
    /// <c>InvalidOperationException("Cannot assign NULL to non-nullable property 'X'")</c> for every
    /// non-nullable value type. The generated mapper instead emitted (a) an unguarded typed getter
    /// for int/long/bool/decimal/double/float/short/byte/DateTime/Guid, so the caller got a
    /// provider-specific <c>InvalidCastException</c>/<c>SqlNullValueException</c> rather than the
    /// named error, and (b) for every catch-all type - enum, DateOnly, TimeOnly, char, uint, ulong,
    /// sbyte, ushort - a skip, because <c>GetReaderTypeInfo</c>'s <c>_</c> arm hardcodes
    /// <c>NeedsNullCheck: true</c> regardless of nullability. So a non-nullable enum column that
    /// went NULL produced a loud named error under reflection and a quietly wrong entity once the
    /// generator package was added.
    /// </para>
    /// <para>
    /// Distinct from AUD-R33-009, which settled skip-versus-reset for <em>nullable</em> properties;
    /// that behaviour is unchanged here.
    /// </para>
    /// </remarks>
    private static void AppendPropertyRead(
        StringBuilder sb,
        string indent,
        PropertyMetadata property,
        ReaderTypeInfo typeInfo,
        string readerLocal,
        int ordinalIndex,
        string valueExpression)
    {
        // A non-nullable value type reads unguarded: the typed getter throws on NULL on every
        // supported provider, and the enclosing catch (AppendNullDiagnosisCatch) turns that into the
        // named error. The per-column IsDBNull pre-check that used to sit here was one native call
        // per column per row on Microsoft.Data.Sqlite.
        if (property.IsNonNullableValueType)
        {
            sb.AppendLine($"{indent}entity.{EscapeIdentifier(property.PropertyName)} = {valueExpression};");
            return;
        }

        if (typeInfo.NeedsNullCheck)
        {
            // AUD-R33-009: skip rather than reset, matching the reflection twin - a property with an
            // initializer keeps it when the column is NULL.
            sb.AppendLine($"{indent}if (!{readerLocal}.IsDBNull(ord[{ordinalIndex}]))");
            sb.AppendLine($"{indent}    entity.{EscapeIdentifier(property.PropertyName)} = {valueExpression};");
            return;
        }

        sb.AppendLine($"{indent}entity.{EscapeIdentifier(property.PropertyName)} = {valueExpression};");
    }

    /// <summary>
    /// Maps a C# type name to reader accessor details used when generating <c>ReadEntity</c> body.
    /// Returns the appropriate <c>IDataReader</c> getter method name, the type argument for
    /// <c>GetFieldValue&lt;T&gt;</c>, and whether a DBNull check is required.
    /// </summary>
    /// <param name="typeName">The fully-qualified or short C# type name (e.g. <c>"int?"</c>, <c>"string"</c>).</param>
    /// <returns>A <see cref="ReaderTypeInfo"/> describing the reader access pattern for the type.</returns>
    private static ReaderTypeInfo GetReaderTypeInfo(string typeName)
    {
        // AUD-R25: one spelling per type, because only one is reachable. typeName always comes
        // from prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) at the single
        // call site that builds PropertyMetadata, and that format renders special types in keyword
        // form (int, long, string, ...) and everything else global::-qualified. The arms this table
        // used to carry for the BCL simple names ("Int32", "Boolean", ...) and for
        // namespace-qualified spellings without the global:: prefix ("System.Int32", "System.Guid",
        // ...) could therefore never match; they were residue from before the FullyQualifiedFormat
        // change whose own comment, at that call site, explains why the format was switched. They
        // were harmless but actively misleading - the table read as if it accepted several
        // spellings per type, so anyone adding a type had no way to tell which spelling actually
        // has to be present. Note also that FullyQualifiedFormat does not include the nullable
        // *reference* type modifier, so a `string?` property arrives here as "string"; only value
        // types get a "?" suffix.
        return typeName switch
        {
            // Non-nullable value types - no null check needed
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "int" => new("reader.GetInt32", "int", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "long" => new("reader.GetInt64", "long", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "bool" => new("reader.GetBoolean", "bool", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "decimal" => new("reader.GetDecimal", "decimal", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "double" => new("reader.GetDouble", "double", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "float" => new("reader.GetFloat", "float", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "short" => new("reader.GetInt16", "short", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "byte" => new("reader.GetByte", "byte", false),
            // AUD-R34-034: GetValue, not GetGuid. Guid does not implement IConvertible, and a
            // provider that stores a GUID column as TEXT or BLOB - SQLite above all - throws
            // InvalidCastException from GetGuid on the IDataReader path and from the base
            // GetFieldValue<Guid> (an unboxing cast) on the other. The reflection twin has accepted
            // a string GUID all along (DbValueConversion.Convert), and the emitted ReadFallback<T>
            // already carried the string and byte[] branches for it - they were simply unreachable,
            // because nothing routed a Guid property through the helper. Same trade AUD-R25 made for
            // enums and DateTimeOffset: one boxed read on Guid columns, in exchange for the type
            // working on every provider instead of the ones that specialise the typed getter.
            // AUD-R35-231: the type argument is emitted into GetFieldValue<T>/ReadFallback<T> in
            // the consumer's namespace, so it has to be global::-qualified for the same reason
            // PropertyMetadata.TypeName is FullyQualifiedFormat - an entity in a namespace that
            // declares its own Guid, DateTime, TimeSpan or DateTimeOffset produced CS0426 in a
            // .g.cs the consumer cannot edit. The `_` arm below already got this right by passing
            // the qualified typeName straight through.
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "global::System.Guid" => new("reader.GetValue", "global::System.Guid", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "global::System.DateTime" => new("reader.GetDateTime", "global::System.DateTime", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "global::System.TimeSpan" => new("reader.GetValue", "global::System.TimeSpan", false),
            // Stryker disable once Boolean : NeedsNullCheck is read only after the IsNonNullableValueType early return in AppendPropertyRead, so this flag is never observed for a non-nullable value type
            "global::System.DateTimeOffset" => new("reader.GetValue", "global::System.DateTimeOffset", false),

            // Nullable value types - needs null check
            "int?" => new("reader.GetInt32", "int", true),
            "long?" => new("reader.GetInt64", "long", true),
            "bool?" => new("reader.GetBoolean", "bool", true),
            "decimal?" => new("reader.GetDecimal", "decimal", true),
            "double?" => new("reader.GetDouble", "double", true),
            "float?" => new("reader.GetFloat", "float", true),
            "short?" => new("reader.GetInt16", "short", true),
            "byte?" => new("reader.GetByte", "byte", true),
            "global::System.DateTime?" => new("reader.GetDateTime", "global::System.DateTime", true),

            // Reference types - needs null check
            "string" => new("reader.GetString", "string", true),

            // Everything else (Guid?, TimeSpan?, DateTimeOffset?, enums, DateOnly/TimeOnly, char,
            // uint, ulong, sbyte, ushort, byte[], ...) - needs null check, read through GetValue and convert.
            // TypeForGetFieldValue must be the actual (non-nullable-suffixed) type so the
            // DbDataReader fast path's call is directly assignable to the property without an
            // invalid cast from object (CS0266).
            _ => new("reader.GetValue", typeName.TrimEnd('?'), true)
        };
    }

    /// <summary>
    /// The local the emitted read blocks hold <c>GeneratedBindingSupport.HasHandlers</c> in, read
    /// once per row. See <see cref="WrapForTypeHandler"/>.
    /// </summary>
    private const string TypeHandlerFlagLocal = "__jauntyHasHandlers";

    /// <summary>The getter <see cref="GetReaderTypeInfo"/> assigns to <c>decimal</c> and <c>decimal?</c>.</summary>
    private const string DecimalGetter = "reader.GetDecimal";

    /// <summary>
    /// The local holding <c>CacheEntry.DecimalAsDouble</c>: one flag per property, true when the
    /// column behind a decimal property reports <c>typeof(double)</c> from <c>GetFieldType</c>.
    /// </summary>
    /// <remarks>
    /// Microsoft.Data.Sqlite implements <c>GetDecimal</c> on a REAL column as text formatting plus
    /// <c>decimal.Parse</c>; measured 2026-09-02 at 4.8 ms per 10k rows against 1.8 ms for
    /// <c>GetDouble</c>. The cast rounds to 15 significant digits, the same value the reflection
    /// mapper's <c>Convert.ChangeType</c> produces from the boxed double. <c>GetDecimal</c> can differ
    /// past the 15th digit: SQLite 3.53 formats REAL with up to 17 (docs/decisions 013). Decided
    /// once per result set from <c>GetFieldType</c>; on providers whose column is a real decimal
    /// the flag is false and <c>GetDecimal</c> is reached unchanged.
    /// </remarks>
    private const string RealColumnsLocal = "__real";

    /// <summary>
    /// Closes the try region opened around a row's reads and emits the catch that names the
    /// non-nullable property whose column was NULL, re-throwing anything else untouched.
    /// </summary>
    private static void AppendNullDiagnosisCatch(StringBuilder sb, string indent, string readerVariable)
    {
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}catch (Exception ex)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    ThrowIfNonNullableColumnIsNull({readerVariable}, ord, ex);");
        sb.AppendLine($"{indent}    throw;");
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>
    /// AUD-R35: routes a read through a registered <c>ITypeHandler</c> when one exists.
    /// </summary>
    /// <remarks>
    /// The generated write path has consulted <c>TypeHandlerRegistry</c> since AUD-R30-002 and the
    /// reflection read path re-resolves it per call, but the generated read path never did - so a
    /// registered handler converted a value on the way in and not on the way out, for the same
    /// entity, as soon as the generator package was referenced. The registry is mutable process
    /// state, so the flag is read per row rather than captured; when it is false - nearly always -
    /// this costs one local read and a predictable branch, and the typed getter below is reached
    /// unchanged. The second, per-type check matters: <c>ReadFallback&lt;T&gt;</c> accepts provider
    /// shapes the shared converter behind <c>FromDbValue</c> does not, so a handler registered for
    /// one type must not divert every other property on the entity away from the fast path.
    /// </remarks>
    private static string WrapForTypeHandler(
        string fastExpression, string typeArgument, string readerVariable, int ordinalIndex, bool isNullableValueType)
        => $"({TypeHandlerFlagLocal} && global::Extrode.Jaunty.Core.GeneratedBindingSupport.HasHandlerFor<{typeArgument}>() " +
           $"? global::Extrode.Jaunty.Core.GeneratedBindingSupport.{(isNullableValueType ? "FromDbValueNullable" : "FromDbValue")}<{typeArgument}>({readerVariable}.GetValue(ord[{ordinalIndex}])) " +
           $": {fastExpression})";

    // AUD-R38-048: FullyQualifiedFormat gives only Nullable<T> a "?" suffix, so the suffix alone
    // says whether a handler's null can reach the property as null.
    private static string ReadExpression(
        PropertyMetadata property, ReaderTypeInfo typeInfo, string typeArgument, string readerVariable, int ordinalIndex, bool isDbDataReader)
        => WrapForTypeHandler(
            FastReadExpression(typeInfo, typeArgument, readerVariable, ordinalIndex, isDbDataReader, property.IsEnum),
            typeArgument, readerVariable, ordinalIndex, property.TypeName.EndsWith("?", StringComparison.Ordinal));

    /// <summary>
    /// Builds the expression that reads one column into a property, for a given reader variable.
    /// </summary>
    /// <remarks>
    /// AUD-R25: the four emission sites (ReadEntity and CreateRowMapper, each with a
    /// <c>DbDataReader</c> and an <c>IDataReader</c> branch) previously each spelled this out
    /// themselves, and the two pairs disagreed about how a catch-all type should be read - the
    /// <c>DbDataReader</c> branches used <c>GetFieldValue&lt;T&gt;</c> and the <c>IDataReader</c>
    /// branches used a cast over <c>GetValue</c>. Both were unboxing casts underneath, and both were
    /// wrong for enums; sharing one builder is what keeps all four in step now that catch-all types
    /// convert rather than cast.
    /// </remarks>
    /// <param name="typeInfo">The reader access pattern resolved for the property type.</param>
    /// <param name="typeArgument">The non-nullable type to read as.</param>
    /// <param name="readerVariable">The name of the reader variable in the emitted scope.</param>
    /// <param name="ordinalIndex">The property's index into the generated ordinal map.</param>
    /// <param name="isDbDataReader">
    /// Whether the emitted scope's reader is a <c>DbDataReader</c>, and so has
    /// <c>GetFieldValue&lt;T&gt;</c>.
    /// </param>
    /// <param name="isEnum">Whether the property's type (or its nullable underlying type) is an enum.</param>
    private static string FastReadExpression(
        ReaderTypeInfo typeInfo, string typeArgument, string readerVariable, int ordinalIndex, bool isDbDataReader, bool isEnum)
    {
        // See RealColumnsLocal: a REAL column is read through GetDouble and cast.
        if (typeInfo.Getter == DecimalGetter)
            return $"({RealColumnsLocal}[{ordinalIndex}] ? (decimal){readerVariable}.GetDouble(ord[{ordinalIndex}]) : {readerVariable}.GetDecimal(ord[{ordinalIndex}]))";

        // Typed getters are unchanged - GetInt32, GetString and friends were never in question.
        if (typeInfo.Getter != "reader.GetValue")
            return $"{readerVariable}.{typeInfo.Getter.Substring("reader.".Length)}(ord[{ordinalIndex}])";

        // A catch-all type on the DbDataReader path keeps GetFieldValue<T>, because a provider that
        // specialises it converts better than anything emitted here can: Microsoft.Data.Sqlite
        // stores TimeSpan as a string and parses it back in its GetFieldValue<TimeSpan>, which no
        // general-purpose conversion over GetValue's boxed string would get right. The exception is
        // enums, where the base DbDataReader.GetFieldValue<T> is `(T)GetValue(ordinal)` - an
        // unboxing cast that throws for every enum on every provider that doesn't special-case it.
        // Guid is the other (AUD-R38 generator audit): AUD-R34-034 routed it to GetValue so a TEXT
        // GUID column would parse as it does under reflection, but this branch still emitted
        // GetFieldValue<Guid>, so on a DbDataReader that does not specialise it (SqlClient over a
        // varchar column, DataTableReader) the generated read threw where DbValueConversion parses.
        if (isDbDataReader && !isEnum && typeArgument != "global::System.Guid")
            return $"{readerVariable}.GetFieldValue<{typeArgument}>(ord[{ordinalIndex}])";

        // IDataReader has no GetFieldValue<T> at all, so every catch-all type here used to be a raw
        // unboxing cast over GetValue. ReadFallback<T> converts instead.
        return $"ReadFallback<{typeArgument}>({readerVariable}.GetValue(ord[{ordinalIndex}]))";
    }

    /// <summary>
    /// Captures the reader accessor method, the type argument for <c>GetFieldValue&lt;T&gt;</c>,
    /// and whether a DBNull guard is required for a given C# property type.
    /// </summary>
    private readonly struct ReaderTypeInfo(string getter, string typeForGetFieldValue, bool needsNullCheck)
    {
        public string Getter => getter;
        public string TypeForGetFieldValue => typeForGetFieldValue;
        public bool NeedsNullCheck => needsNullCheck;
    }
}
