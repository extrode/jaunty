# Changelog

All notable changes to Jaunty are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and versioning follows [SemVer 2.0](https://semver.org). Package versions are
set at release time from the git tag (`vMAJOR.MINOR.PATCH`); the local/dev
default lives in `src/Directory.Build.props`.

## [Unreleased]

## [1.0.0-rc.6] - 2026-12-10

### Breaking changes

- A parameters object whose property names differ only in case (`new { Id = 1, ID = 2 }`) throws `ArgumentException`; the later value used to be bound silently.
- A NULL column read through a type handler into a non-nullable value-type property throws "Cannot assign NULL to non-nullable property" on the source-generated path, as reflection already did, instead of storing `default`.
- Fluent: a `Take` smaller than the terminal's own is honoured, so `Take(1).SelectSingle()` reads one row and `Take(0)` returns nothing.
- Fluent: `Contains` over a list holding `null` matches NULL rows (`col IN (...) OR col IS NULL`); the DuckDB translator does the same.
- Fluent: enum constants in projections and `GROUP BY` render as their number, not the bare member name.
- Fluent: the hidden paged write members on `IPagedClause`/`IPagedWhereClause` throw `InvalidOperationException`, the same as the runtime guard, instead of `NotSupportedException`.
- Fluent: `IJoinedQuery3` and `IJoinedQuery4` gain the typed `Select*`/`SelectPartial*` terminals of the two-table query; external implementations of those interfaces no longer compile.
- `SqlDialectFactory.RegisterDialect` with the instance already registered under that name does nothing, so it no longer clears derived caches.
- SQL Server and PostgreSQL bulk copy accept a wrapped provider connection (profilers, decorators) where they threw `ArgumentException`.
- DuckDB: `Save<T>(WriteBackMode.Overwrite)` on a remote source throws `InvalidOperationException`; `Save<T>(string)` and `Export<T>(string)` pass a remote output URL to `COPY TO` unchanged.
- In-memory SQLite CSV import keeps CRLF and CR inside quoted fields, and a quote inside an unquoted field no longer merges rows.
- The `SpParameters` async stored-procedure overloads reject a non-`DbConnection` when called, before any interceptor or logger runs.
- MySQL case-insensitive `Contains`/`StartsWith`/`EndsWith` compare `LOWER(col) LIKE LOWER(@p)`, so they fold case on `_bin` and case-sensitive collations too; such a LIKE can no longer use an index on the column.
- `BulkInsertIgnoreConstraints[Async]` on PostgreSQL and MySQL no longer switch to native bulk copy at `MinimumRowsForNativeBulkCopy`: native copy skipped the foreign-key bypass, so large batches were checked while small ones were not.
- `RegisterDialect<TConnection>` evicts cached resolutions for every connection type with the same `Type.Name`, as the string overload does, and does nothing when the same instance is already registered.
- A parameter placeholder may contain non-ASCII letters, as SQL identifiers may: `@prixé` is one name, so SQL where such a letter directly follows a placeholder parses differently.
- Fluent: `ToDeleteSql()` after `Take`/`Skip` is a compile error (CS0619), like the paged `Delete` terminals.
- Fluent: `Having` over an aggregate whose selector is negated or otherwise wrapped (`g.Sum(x => -x.Price)`) throws `NotSupportedException` instead of dropping the operator.
- Fluent: a bool literal compared with a computed expression in `Where` binds as a parameter instead of emitting `1 = 1`/`1 = 0`.
- DuckDB: `Save`/`Export` (sync and async) reject output schemes outside the allowlist with `ArgumentException` (`outputPath`).
- DuckDB: registering a source again for the same entity and table drops the earlier promoted copy, so unsaved changes to it are discarded and the new file is read.
- Reflection extension: an exception thrown by a configured resolver or mapper surfaces as itself, not wrapped in `TargetInvocationException`.
- Scaffolding: a column whose name differs from its property only in case gets `[Column("...")]`; SQLite foreign-key names come from the constraint id, so a composite key's columns share one name.

- `ExecuteBatch[Async]` and `BulkDelete[Async]` return -1 when a statement reports no row count (`SET NOCOUNT ON`, DDL); a negative count was added into the total.
- `BulkInsert[Async]` reports the rows sent on every route when the provider returns -1, not only on native bulk copy.
- A dictionary of parameters with two keys differing only in case throws `ArgumentException`, as the object form does, even when one key matches the placeholder exactly.
- A null stored-procedure name throws `ArgumentNullException` on netstandard2.0, as on net8.0+.
- Fluent: a set operation added after `Take`/`Skip` on a set-operation chain throws; a `Where` value operand that references an entity column (arithmetic, string-method argument, collection `Contains`) throws `NotSupportedException`; generated parameter names are unique case-insensitively.
- Logging: when `LogParameters` is off, or the command binds a sensitive parameter, a failed command's entry carries the exception type instead of its message and attaches no exception object.
- Sensitive-parameter masking matches a word with or without a plural `s` (`Credentials` masks `UserCredential`, `ApiKey` masks `ApiKeys`).
- Scaffolding: SQLite declared types containing `INT` (`UNSIGNED BIG INT`, `INT4`) map to `long`; singularization handles `Menus`, `Taxis`, `APIs`-style plurals.

### Fixed

- Sensitive-parameter masking catches numbered names (`Password1`, `ApiKey1`) and prefixed configured names (`@Pin`).
- MySQL bulk copy no longer carries values between rows through its reused buffers, and prepares the reused command once.
- A dialect or multi-entity mapper resolved while the configuration was being invalidated is no longer cached under the new generation.
- `FlatFileImporter.OpenAsync` rejects two sources with the same table name; DuckDB `Update`/`Delete` translate the predicate before promoting a view.
- Fluent: parameter names no longer collide between WHERE and EXISTS visitors; `x.Value` on a nullable column names the column in WHERE, JOIN and EXISTS; SQL Server set operations paged without `ORDER BY` no longer fail with Msg 104; arity-3/4 `SelectAll` and `Insert` describe their parameters once for interceptor and logger.
- Async batch and bulk paths call `PrepareAsync` on net8.0+; a diagnostic subscriber that throws on "executing" no longer stops the command; an out-of-range `TimeSpan` read into `TimeOnly` names the valid range.
- A cancelled `ImportCsv` through a package-manager `sqlite3` shim (Chocolatey, Scoop) stops at once on net8.0+: the whole CLI process tree is killed.
- The `dotnet-jaunty` tool stays on Microsoft.Data.SqlClient 7.1.1 for net10.0: 8.0.0 fails its NativeAOT publish with IL2026 errors inside SqlClient.
- `ImportCsv` through a sqlite3 CLI older than 3.32.0 throws instead of reporting every row imported: the old CLI rejected `.import --skip 1`, imported nothing and exited 0.
- A parameters object whose write-only `new` property hides a readable base property binds the base property again; since the F39 fix it bound neither.
- Scaffolding: the duplicate-class-name error gives advice that can resolve it.
- XML docs and API reference examples corrected across `Query*`, `BulkInsert*`, `Insert*`, `TypeHandler`, `ISqlDialect.GenerateLength` and configuration.

- Native bulk copy applied no `ITypeHandler` or `EnumStorage` once a batch passed the native threshold; values now convert as they do on the multi-row path.
- Fluent `Join` aliases are validated like the `FROM` alias.
- SQL lexing: nested block comments (PostgreSQL, SQL Server), PostgreSQL `E'..\\'..'` strings and MySQL `#` comments no longer misplace parameters.
- A null `object` property binds `DBNull` instead of expanding as a collection.
- Multi-row insert placeholders are built from a sanitised column name; `$` and spaces in a column name no longer break the command.
- `GridReader` cleanup after a cancelled read no longer uses the cancelled token, and a stream discarded before its first `MoveNext` releases its claim.
- Stored-procedure `SpParameters` calls go through the command observer (interceptors, diagnostics, logger); options-only overloads no longer bind a bare `null` to the wrong overload.
- `ImportCsv` via the SQLite CLI: a missing table no longer loses the first data row, wrong field counts throw `InvalidDataException`, the child's stdout is drained and cancellation kills the process.
- FlatFiles rejects an undefined `ConflictStrategy`; DuckDB `Query` rejects a null parameter name.
- `GetRequired`/`GetRequiredAsync` throw for a missing struct entity (`IMapped<T>`) instead of returning an all-default value.
- MySQL bulk-copy dialect wrapper keeps the fractional `AVG`; setter-only properties are skipped by the metadata builder; the `System.Data.SqlClient` fallback names its own assembly.
- Source generator escapes keyword-named properties in the parameter-rooting witness.
- Sensitive-parameter masking in the default `WholeWord` mode masks single-case spellings of seeded multi-word names (`@apikey`, `APIKEY`, `:privatekey`), which only `Exact` mode masked.
- SQL Server bulk copy looks through wrapped transactions to the `SqlTransaction` underneath.
- `UpsertAsync` in its own transaction no longer reports a committed write as cancelled when the token fires after the statement ran.
- DuckDB: `Contains` with `EqualityComparer<T>.Default` of a non-string `T` translates instead of throwing; remote write-back loads its extension explicitly.
- `ImportCsvAsync` into PostgreSQL opens the `COPY` asynchronously and stops if its token fires while opening; `JauntyConfigBuilder.CopyImportFactoryAsync` is the new async hook, which `UseNpgsqlCopy()` sets alongside the sync factory.
- Fluent: struct entities in two- to four-table `SelectAll` keep their column values; `GroupBy` after `From<T>(alias)` declares the alias, so a correlated `WhereExists` stays bound; netstandard2.0 async joined selects close the connection off the calling thread.
- Source generator: an `IDataReader?`-annotated hand-written overload matches the generated signature; a parameter type nested in an open generic type is reported (JAUNTYGEN003) instead of rooted.
- XML docs: `Sql.Length`, `ISqlDialect` escape character, `CommandContext.Parameters` masking default, `JauntyConfig.Configure` handler equality, `FlatFileOptions.AddXxx` table-name order, `MultiEntityMapperCore` remarks.

- Fluent raw-binding paths (`ParameterCollection`, joined and grouped builders) apply type handlers and `EnumStorage`; a captured bool in `HAVING` renders `1 = 1`/`1 = 0`.
- Single-row CRUD placeholders are sanitised like multi-row ones, so a column such as `price$usd` works on PostgreSQL.
- PostgreSQL native bulk copy converts integer and enum values to the destination column's numeric type, so an `int` property into a `BIGINT` column no longer fails; fractional values into integer columns are not rounded.
- Reflection read paths assign type-handler and string-stored enum values through a compiled delegate instead of `PropertyInfo.SetValue`.
- `ImportCsvAsync` into PostgreSQL accepts `CopyImportFactoryAsync` alone.
- DuckDB: a failed re-registration keeps the promoted table and its unsaved changes.
- Source generator: a `protected internal` parameters type is rooted instead of reported (JAUNTYGEN003); the diagnostic no longer holds its syntax tree in the cache.
- Scaffolding: a class-name collision across schemas names the schemas and points at `IncludeSchemas`.
- XML docs: MySQL upsert affected-row count, partial-reader NULL exceptions, `Sql.Trim`, `IPagedClause` crefs, `UseNativeBulkCopy` providers; stored-procedures reference lists the options-free overloads.

## [1.0.0-rc.5] - 2026-10-30

### Fixed

- The NuGet icon is the flame on a transparent background, so it reads on nuget.org's light and dark themes.
- The shipped packages' nuspec dependencies are back to the rc.3 set: rc.4's central transitive pinning had added pinned `Microsoft.Extensions.*.Abstractions`, `System.Diagnostics.DiagnosticSource`, `Microsoft.Bcl.AsyncInterfaces` and `Microsoft.CSharp` dependencies to five packages. `System.Security.Cryptography.Pkcs` is now pinned only in the non-shipping projects that pull it through SqlClient.

## [1.0.0-rc.4] - 2026-10-30

### Fixed

- `System.Security.Cryptography.Pkcs` is pinned to the patched 8.0.2 (net8.0) and 10.0.13 (net10.0), past CVE-2026-84008 and CVE-2026-70162, which Microsoft.Data.SqlClient 7.1.0 pulled in transitively.
- Fluent: a bool condition under more than one cast in `WhereExists` or a JOIN (`(bool)(object)flag`) is compared to TRUE instead of being emitted as a bare column or parameter, which SQL Server rejects as a condition.
- Pre-release tags (`-rc.N`) are marked as pre-release on the GitHub Release.

## [1.0.0-rc.3] - 2026-10-02

### Breaking changes

- **Warning: this breaks the build of any app that sets a Jaunty mapping setting. Mapping
  settings are now set once, at startup, through `JauntyConfig.Configure`, and their setters are
  gone.** `TableNameResolver`, `SchemaNameResolver`, `ColumnNameResolver`, `DefaultEnumStorage`,
  `CopyImportFactory`, the `Reflection*Resolver` hooks and `SpecialTypeMapperResolver` are
  read-only on `JauntyConfig` and set on the builder:
  `JauntyConfig.Configure(c => { c.ColumnNameResolver = Snake; c.RegisterTypeHandler(new MoneyHandler()); })`.
  `JauntyConfig.RegisterTypeHandler` moved onto the builder and `RemoveTypeHandler` was removed.
  `JauntyReflectionExtensions.UseReflectionMapping()` is now `c.UseReflectionMapping()`,
  `SpecialTypeMappers.Register()` takes the builder, and `JauntyNpgsql.Use()` is now
  `c.UseNpgsqlCopy()`. One operation read these settings several times, so a change from another
  thread could pair SQL built from one setting with parameters built from another. `Configure`
  runs once: a repeat with the same settings does nothing, one with different settings throws
  (use the new `JauntyConfig.ConfigureOnce` for a call that can repeat), and a call after the first
  query, or after any read of a mapping setting, throws.
  `Logger`, the capacities, interceptors, `BulkCopyConfiguration` and dialect registration are
  unchanged. Generated code is unaffected. See
  [Upgrading to JauntyConfig.Configure](docs/06-releases/upgrading-to-configure.md) and
  [decision 014](docs/decisions/2026-10-02-014-configuration-is-set-once-at-startup.md).
- **`ISqlDialect` has a new member, `UpsertBatchIsAtomic`.** A custom dialect must implement it:
  return true only if the multi-statement command from `GenerateUpsertSql` runs as one transaction
  without the caller supplying one. When it is false, `Upsert` wraps the command in a transaction
  of its own whenever a key column is missing from `insertColumns` and there are update columns,
  which is when the built-in dialects emit their UPDATE-then-INSERT pair. The built-in dialects
  return true for SQL Server and PostgreSQL, false for MySQL, SQLite and DuckDB.
- **The members the source generator adds to an entity moved into a nested `Jaunty` class.**
  `Product.TableName`, `Product.BindInsert(...)`, `Product.ColumnInfo` and the other generated
  statics are now `Product.Jaunty.TableName`, `Product.Jaunty.BindInsert(...)` and so on, so an
  entity can have its own `TableName`, `SchemaName` or `ParameterMap` column without falling back to
  reflection. `ReadEntity` stays on the entity, as `IMapped<T>` requires. Inside an entity's own
  code, a bare `Jaunty.X` now means the nested class; write `Extrode.Jaunty.X` for the namespace.
  Extrode.Jaunty itself never called these members by name, so only code calling them directly
  changes.
- **A DELETE after `Distinct()` and `Take`/`Skip`, in either order, no longer compiles.**
  `From<T>().Take(5).Distinct().Where(...).Delete()` used to compile and delete every matching row,
  because the paging is not carried into a DELETE. `IDistinctClause<T>.Take`/`Skip` and
  `IPagedClause<T>.Distinct` now return the new `IPagedDistinctClause<T>`, whose `Where` family
  leads to the paged WHERE clause that has no `Delete`. A paged query stored in an un-paged
  variable (`IFromClause<T> q = ...Take(5)`) still compiles, and now throws
  `InvalidOperationException` before any SQL runs instead of writing every matching row. The errors
  explain why and show the fix: select the keys, then write by key in one transaction. See
  [Writes after Take or Skip](docs/01-api-reference/fluent-api.md#writes-after-take-or-skip).
  Code that recompiles without errors is unaffected; assemblies compiled against the old return
  types must be rebuilt.
- **FlatFiles now names tables and columns through `JauntyConfig.TableNameResolver` and
  `ColumnNameResolver`, in core's order.** It used to ignore both, so with a resolver set an import
  created a table core could not find. Unchanged when no resolver is set, except in three cases:
  - `[Table("")]` and `[Column("")]` now fall through to the resolver or default instead of
    producing an empty name that DuckDB rejected.
  - A class that inherits a DataAnnotations `[Table]` from its base now takes its own lowercased
    class name, as core does, instead of the base's table name.
  - With a column resolver set, FlatFiles looks for the resolved names in the file header too.
    Give a property a `[Column]` name to fix one name for both the file and the database.

  No schema is applied: file views stay in DuckDB's default schema and imports write to the
  unqualified table name. The table default stays the lowercased class name.
- **C# namespaces, assembly names, and project/folder names now carry the `Extrode.Jaunty.` prefix,
  matching the package IDs that have used it since rc.2.** Every `namespace Jaunty...` declaration,
  `using Jaunty...` statement, and `.csproj`/folder name under `src/`, `tests/`, `benchmarks/`, and
  `tools/` moved to `Extrode.Jaunty...`. A consumer on rc.2 or earlier who recompiles against a new
  package will see `using Jaunty;` fail to resolve; change it to `using Extrode.Jaunty;` (and
  likewise for `Jaunty.Fluent`, `Jaunty.FlatFiles`, etc.). The product name ("Jaunty"), the
  `Jaunty.slnx` solution file, and the `github.com/extrode/jaunty` repository are unchanged.

### Added

- **An UPDATE's WHERE can now open with `In`, `Between`, `Exists` and `InSubquery`** (new
  `ISetClause` members), not only with a plain predicate.
- **Async stored-procedure overloads that take `SpParameters` and a `CancellationToken`.** Passing
  an `SpParameters` where a plain parameters object is expected now throws instead of binding its
  properties.

### Fixed

- **A first write rejected by the configuration no longer breaks every later write of that type.**
  If the first `Insert`, `Update`, `Delete` or bulk write of an entity type ran while its mapping
  could not be built (for example a `ColumnNameResolver` mapping two properties to one column),
  every later write of that type threw `TypeInitializationException` for the rest of the process,
  even after the resolver was fixed. Now only that call fails, with the original exception.

- **`Upsert` of an entity with a database-generated key now updates the matching row.** The key
  is left out of the INSERT, so on PostgreSQL, SQLite, MySQL/MariaDB and DuckDB the
  `ON CONFLICT` / `ON DUPLICATE KEY` form never conflicted and every call inserted a new row.
  Those dialects now emit an UPDATE followed by a guarded INSERT, matching SQL Server's MERGE: a
  matching key updates, any other key inserts and the database assigns it. Source-generated
  entities with a single `int`/`long` key and no `[DatabaseGenerated]` count as generated.
  The pair is atomic everywhere: PostgreSQL runs it as one implicit transaction, and on
  MySQL/MariaDB, SQLite and DuckDB Jaunty begins its own transaction around it when you pass none,
  so a concurrent DELETE cannot bring the row back under a new key. See [Upsert](docs/01-api-reference/write-methods.md#why-the-two-statements-always-run-as-one-unit).
- **Placeholders inside square brackets are now bound on PostgreSQL, DuckDB and MySQL.**
  `ARRAY[@a, @b]`, `tags[@i]` and DuckDB's `[@a, @b]` list literal used to be skipped as if
  they were SQL Server bracket identifiers, so their parameters were never bound or expanded.
  SQL Server and SQLite still read `[...]` as an identifier.
- **`WhereInSubquery` no longer rejects a custom `IQueryTerminal` whose SQL has an `@` inside a
  double-quoted or backticked identifier** such as `"owner@domain"`. Only single-quoted literals
  and comments were skipped before.
- **A `[Table]` entity whose only parameterless constructor is `internal`, `protected internal` or
  `private protected` now gets a `JAUNTYGEN004` warning instead of a CS0310 build error inside the
  generated file.** The generated mapper implements `IMapped<T>`, which requires a public
  parameterless constructor. Make the constructor `public` to get a generated mapper.
- **A `[Table]` entity with a `required` member, or whose public parameterless constructor is
  `[Obsolete(..., error: true)]`, now gets a `JAUNTYGEN004` warning** instead of CS9040, CS9035 or
  CS0619 build errors inside the generated file.
  A parameterless constructor marked `[SetsRequiredMembers]` satisfies the constraint, so such an
  entity now gets a generated mapper.
- **The source generator no longer emits a generated file that fails to compile** for these entity
  shapes:
  - A write-only property, or an inherited one whose getter is `private`. It is left out of the
    generated mapper and reported as `JAUNTYGEN005`, like an inaccessible setter.
  - A C# keyword used as a name, such as `@event` or `@default`, for the entity, an enclosing type,
    or a property. The column name stays the bare word.
  - An entity property named `System`, `DBNull` or `StringComparison`.
  - An entity with a member named `Jaunty` or `ReadEntity`, or its own exact-signature
    `BindInsert`/`BindUpdate`/`BindDelete`/`CreateRowMapper`. It now gets `JAUNTYGEN004` and falls
    back to reflection. Overloads with different parameters are still allowed.
  - A `[Table] record struct`. It now gets `JAUNTYGEN004`.
- **A generated `Guid` read on a `DbDataReader` now parses a text GUID**, as the reflection path
  does. It used `GetFieldValue<Guid>`, which throws on providers that do not specialise it.
- **Generated and reflection mapping now agree on two attribute edge cases.**
  - A subclass of a DataAnnotations attribute, such as `MyColumn : ColumnAttribute`, is no longer
    honoured on the generated path. Reflection never honoured it.
  - An empty Jaunty `[Column("")]` beside a DataAnnotations `[Column("x")]` now maps to `x` on
    both paths.
- **`JAUNTYGEN002` now also warns about a record** that implements `IMapped<T>` by hand or
  supplies convention binders.
- **Two `[Table]` types whose names differ only by a verbatim `@`**, such as `Q.@class` and a
  global `Q_class`, no longer get the same generated file name.
- **A `[Table]` record (non-positional, with a public parameterless constructor) now gets a
  generated mapper.** It was silently skipped before, so the first call threw
  `No parameter binder found`. A positional record gets a `JAUNTYGEN004` warning.
- **`JAUNTYGEN004` no longer says the entity will be mapped by reflection.** It is mapped only if
  reflection mapping is on: `Extrode.Jaunty.Extensions.Reflection` is referenced (it enables
  itself on first use) or `UseReflectionMapping()` is called. Otherwise the first call that needs
  it throws. The diagnostic title and message now say so.

- **DuckDB flat files:** write-back refuses glob sources, Excel sheets and ranges, and `SkipRows`
  preambles instead of writing to the wrong place; promotion joins the caller's transaction, checks
  the catalog, and uses a unique scratch table name; the connection string quotes a path holding
  `;`; import DDL and conflict resolution honour DataAnnotations `[Key]`; an importer closes a
  target connection it opened and registers sources asynchronously so cancellation is observed; a
  null string search value or an entity-reading operand in a predicate throws
  `NotSupportedException`; glob and extension `ArgumentException`s name `filePath`.
- **PostgreSQL:** primary keys are read from `pg_catalog`, so SELECT-only roles see them; `TIMETZ`
  reads into `TimeOnly`/`TimeSpan`, and an out-of-range `DateTimeOffset` read is reported instead of
  wrapped; `system_user` is quoted as a keyword; a failed server-side `COPY FROM` names
  PostgreSQL's own permissions and the client-side `COPY ... FROM STDIN` route.
- **MySQL/MariaDB:** `Length` counts characters, not bytes; the keyword set covers MySQL 8.4 and
  MariaDB reserved words; identifiers starting with a digit are quoted; CSV import reads
  backslashes literally.
- **SQL Server:** a connection string with credentials but no catalog is no longer mistaken for
  SQLite; pseudo-columns such as `$action` and dollar signs inside identifiers no longer parse as
  parameters.
- **Parameters:** collection type handlers are honoured by IN-clause expansion, and dictionary
  collections expand; a property declared `object` (or as an interface an array implements) that
  is null or scalar on one call no longer stops a later array from expanding; parameters objects
  count as dictionaries only when the binder reads them by key; a `Nullable<T>` type-handler
  registration is honoured, and a handler's null stays null on generated reads.
- **Fluent:** join parameter names compare case-insensitively, and `jp<n>` names are no longer
  reserved; a redefined join clause drops its earlier parameters; insert values that sanitize
  alike get distinct placeholders; `@` inside literals and comments is ignored when vetting a
  set-operation operand; fragment parameters are renamed using the dialect's bracket and backslash
  rules; async terminals release commands, readers and connections asynchronously; a getter's own
  exception surfaces from the evaluator fast path.
- **Multi-entity reads:** a struct entity is rejected with `NotSupportedException` at every arity
  before the resolver check, and a custom `ReflectionMultiMapperResolver` that returns null or the
  wrong delegate is named instead of being told to load the Reflection extension.
- **A hand-written `IMapped<T>` struct with an instance `ReadEntity`** (netstandard2.0) maps instead
  of throwing `TypeInitializationException`.
- **A generated identity too large for the entity's `IEntity<TId>` key now throws
  `InvalidOperationException`** instead of wrapping (for example 3000000001 into an `int` Id
  becoming negative). The row has been inserted when this throws.
- **`SpParameters.Get` and `HasValue` ignore a leading `@`**, as binding already did.
- **SQLite foreign keys are re-enabled after commit** even when the caller's token is cancelled.
- **A `GridReader` stream holds its result set until its iterator ends.**
- **Diagnostics:** null sensitive names are dropped, the slow-query threshold is read live, and
  generic dictionary parameters are logged; audit records read the guarded database name.
- **`QueryPartialListAsync` disposes its command and reader asynchronously.**
- **A non-`DbTransaction` on a sync call no longer says an async operation failed.**
- **Interception wrappers throw `ArgumentNullException` for a null delegate** before any hook runs.
- **A default or parameterless `EntityColumnInfo` in a source-generated metadata source** throws
  `InvalidOperationException` naming the entity and index, instead of a later
  `NullReferenceException`.
- **Scaffolding:** generated attributes are rooted at `global::`, so an entity or namespace named
  `Extrode` compiles; `Singularize` keeps an all-caps name all-caps (`CATEGORIES` -> `CATEGORY`);
  every file is generated before any is written, so a generator failure leaves no partial output;
  `ListTablesAsync` rejects a blank connection string with `ArgumentException`; `list-tables`
  reports the cause chain; the `--force` help no longer promises a prompt.
- **Docs:** `IEntity` is documented as driving identity write-back (typed key overloads need
  `IEntity<TId>`); multi-entity and partial-mapping reads no longer claim to throw for an unmatched
  property; type handlers are documented as never receiving null.

### Changed

- **`JauntyConfig.TableNameResolver`, `SchemaNameResolver` and `ColumnNameResolver` now apply to
  source-generated entities too**, in the same order as reflection: a non-empty `[Table]` or
  `[Column]` name, then the resolver, then the type or property name. Before, a generated entity
  kept its build-time names in CRUD SQL, Fluent SQL, its binders and its reader, while partial
  reads of the same entity used the resolver. With no resolver set, nothing changes. Generated
  names follow a resolver changed at runtime, as reflection metadata already did.
  - The generated `Jaunty` members (`TableName`, `SchemaName`, `PrimaryKeyColumnNames`, the
    `*Columns` lists, `ParameterMap`, `EntityColumns`) now return the names under the current resolvers.
    Any `JauntyConfig` change hands out new instances, so read them when needed rather than
    caching them, and do not modify the `ParameterMap` dictionary.
  - A resolver that maps two properties of a generated entity to one column is now rejected with
    an `ArgumentException` on reads too, as reflection does; before, both properties read the same
    column.
  - Entities compiled against an earlier package keep their build-time names until rebuilt.
- **The reflection path no longer calls a naming resolver for a name an attribute already fixes.**
  Metadata discarded that result, but the reflection reader also bound it as an extra column name:
  `[Column("fixed_price")] UnitPrice` under a snake_case `ColumnNameResolver` also read a
  `unit_price` column. It now reads `fixed_price` (or the property name) only, as the generated
  reader does. A resolver with side effects, or one that throws, also notices.
- **SQLite bundle is now SQLitePCLRaw 3.0.5 (SQLite 3.53.4); Microsoft.Data.SqlClient is 7.1.0.**
  SQLite 3.53 formats `REAL` with up to 17 significant digits, so `GetDecimal` on a `REAL` column
  can now differ past the 15th digit from Jaunty's own reads. Every Jaunty read path, generated
  and reflection, converts a `REAL` to `decimal` with 15-significant-digit rounding. Hand-written
  mappers that call `GetDecimal` may see the extra digits.
- **`Extrode.Jaunty.FlatFiles.DuckDB` now depends on DuckDB.NET.Data.Full 1.5.6** (was 1.5.5).
- **SQL Server `Length` now counts trailing spaces** (`LEN(REPLACE(x, ' ', '.'))`), matching the
  other dialects. `LEN` alone ignored them.
- **MySQL/MariaDB `Avg` returns a fractional `double`** (`AVG(x + 0E0)`); bare `AVG` returned a
  4-decimal `DECIMAL`.
- **Translating a grouped projection, building joined select lists and resolving special-type
  constructors each happen once instead of per call or per row.**

## [1.0.0-rc.2] - 2026-09-03

### Breaking changes since 1.0.0-rc.1

Anyone on `1.0.0-rc.1` should read this section before upgrading. Each item is a change a
recompile alone will not surface.

- **Every package ID carries the `Extrode.Jaunty.` prefix (2026-08-26).** The assembly names,
  namespaces and public API are unchanged; only the NuGet package IDs moved, along with the
  repository, to `github.com/extrode/jaunty`. A consumer still referencing the rc.1 package IDs
  from the private feed will never be offered an update, because nothing will ever be published
  under those IDs again.

  | Package | Since |
  |---|---|
  | `Extrode.Jaunty` | rc.1 |
  | `Extrode.Jaunty.Fluent` | rc.1 |
  | `Extrode.Jaunty.FlatFiles` | rc.1 |
  | `Extrode.Jaunty.FlatFiles.DuckDB` | rc.1 |
  | `Extrode.Jaunty.Extensions.Reflection` | rc.1 |
  | `Extrode.Jaunty.Scaffolding` | rc.1 |
  | `Extrode.Jaunty.Scaffolding.Cli` | rc.1 |
  | `Extrode.Jaunty.Extensions.Logging` | new |
  | `Extrode.Jaunty.Extensions.Npgsql` | new |

  The two new packages are not new functionality so much as relocated functionality:
  `Extensions.Logging` holds the `ILogger` interceptor and the DI registration extensions that
  used to force `Microsoft.Extensions.*` references onto core.

- **Licensing changed, in the consumer's favour. Jaunty is free to use, including in commercial
  production (2026-08-29).** rc.1 shipped a dual model - ISL-EULA for binaries, ISL-R for source -
  under which use was conditioned on a paid Order. That is retired. Two documents now apply:
  [`LICENSE.md`](LICENSE.md) (ISL-R) and
  [`LICENSE-DISTRIBUTION-EXCEPTION.md`](LICENSE-DISTRIBUTION-EXCEPTION.md), a royalty-free rider
  that permits shipping the unmodified packages inside your own application.

  The rider is not a formality. ISL-R §2(b) forbids Distribution, and deploying an application
  that references a .NET library distributes that library, so without it the free grant would not
  have covered ordinary use. `LICENSE-EULA.md` is retained for the historical record and does not
  govern use under the free model.

  **The ethical restrictions in ISL-R sections 4 and 5 are conditions of the grant, not of
  payment**, and are unchanged. What is sold now is support; its terms are available on
  request and are not published in this repository.

- **`BulkInsert` now validates constraints on SQL Server above the native-copy threshold
  (AUD-R26).** `BulkCopyConfiguration.DefaultCheckConstraints` defaulted to `false` in rc.1, which
  routed large batches through `SqlBulkCopy` without its `CheckConstraints` option. Measured, the
  same call with a CHECK-violating row threw at 50 rows and succeeded at 200 - so a plain
  `BulkInsert` silently skipped validation, but only on one provider and only above 100 rows.

  It now validates on every route. **This will surface violations that previously landed in the
  table unreported, and it is slower.** To keep the old behaviour: per call use
  `BulkInsertIgnoreConstraints`, whose name says what it does; globally set
  `BulkCopyConfiguration.DefaultCheckConstraints = false`.

- **Misconfigured timeouts and batch sizes now throw at the point they are set.** In rc.1
  `CommandOptions.CommandTimeout` and the `BulkCopyConfiguration` properties were unvalidated
  fields, so `WithTimeout(-1)` was accepted where it was written and surfaced much later as a
  provider-specific exception naming nothing (AUD-R35-144, AUD-R35-149).

  | Setting | Rejects | Zero means |
  |---|---|---|
  | `CommandOptions.CommandTimeout` | negative | no timeout |
  | `BulkCopyConfiguration.DefaultTimeout` | negative | no timeout |
  | `BulkCopyConfiguration.DefaultBatchSize` | zero and negative | - |
  | `BulkCopyConfiguration.MinimumRowsForNativeBulkCopy` | negative | always take the native path |
  | `BulkCopyConfiguration.DefaultIdentityMode` | undefined enum values | - |

  `ExpectedRowCount` deliberately does **not** throw: it is a pre-sizing hint, so a bad value is
  normalised (non-positive reads as no hint, anything above 1,048,576 is capped) rather than
  failing the query it was meant to speed up.

The two `Removed` entries below - the 13 obsolete multi-entity overloads and
`MultiEntityCommandOptions.Mapper1..MapperN` - are also breaking and are recorded in their own
section.

### .NET 10 migration (spec 010, 2026-07-30)

Every project now targets `net8.0` + `net10.0` (ns2.0/net472 support unchanged), with 21
project-reference pins duplicated per TFM and a loader assertion that fails any leg that
silently loads the wrong build. The first clean net10 builds exposed six latent defects green
CI had hidden — a dropped package group (CS0234), a non-generic `Expression.Lambda` (IL3050),
trim-analyzer strictness (IL2060/75), and IL2070/IL2075/IL2057 in FlatFiles and Scaffolding —
four fixed properly, two recorded as reflection-by-design scope exclusions. CI gained net10
test legs and a dual net8/net10 NativeAOT publish; all four AOT samples publish and run with
byte-identical stdout on both TFMs. Benchmarks: net10 is a median 2–3% faster with no
regression; the flagship 1-row query narrowed from 1.51x to 1.19x of Dapper.

Twenty-six audit rounds since `v1.0.0-rc.1`, plus the Dapper-parity and torture-test
work. The suite runs 12,207 tests green across `net8.0` and `net472` with all four
server dialects configured.

### Security

Every item here was reachable from caller-supplied input.

- **Identifier-escaping bypass in generated DML/DDL.** Table and column names reached
  the generated statement unescaped on several paths.
- **`LIKE` wildcard escaping** in `Contains`/`StartsWith`/`EndsWith` — `%` and `_` in a
  caller's value were treated as wildcards.
- **Embedded quotes** unescaped in `ExpressionTranslator` and `ImportExecutor`
  identifiers, and in `CsvFileSource`'s `Delimiter`/`QuoteChar` SQL.
- **Alias injection and parameter-name collisions** in joined queries; interpolated
  parameter placeholder names are now sanitised.
- **Caller-supplied column names** are validated and escaped in `SelectPartial*` and
  `ToSql`.
- **Import paths hardened:** `CsvImport` identifier escaping; the sqlite3 CLI import
  path validates `dbPath` and dialect-escapes `tableName`; `ImportExecutor` quotes its
  target per dialect.
- **Connection strings leaked through interceptors** — the masking prefix gap exposed
  passwords to interceptor output.
- **Format-string injection** on a logging path.

### Added

- `docs/08-learn/how-jaunty-got-fast.md`: the read path from 1.80x slower than hand-coded
  ADO.NET to 1.42x faster, each step with the code before and after and the measurement that
  drove it. Decision 010 records why the generated mapper names a NULL column by catching
  rather than pre-checking, and the audit record lists it under fixes that were later reworked.
- `QueryBenchmarks`: two custom-mapper cases that read the SQLite `REAL` price through
  `GetDouble`, with and without `WithExpectedRowCount`, beside the two `GetDecimal` cases.
- `docs/reports/benchmarks-2026-09-02.md`: full four-provider run on a corrected
  harness. The hand-coded baseline reads each column as its reported type (it paid a text
  round-trip on SQLite `REAL` before, which is why two libraries measured faster than ADO.NET
  in July), RepoDb's SQLite bool workaround is registered for SQLite only, and the warm job
  runs 15 iterations. The README tables and charts are regenerated from it.

- **Fluent API fanout (2026-08-02)** — three long-standing asymmetries between sibling
  interfaces closed together, all additive:
  `IUpdateWhereClause<T>` gains the `And`/`Or` × `Between`/`Exists`/`InSubquery` families
  (and their `Not` forms) that `IWhereClause<T>` already had;
  the 3-way and 4-way `IJoinClause` gain the predicate-expression `On(...)` overload the
  2-way interface had, with join values renumbered against the query-wide parameter
  sequence so a third or fourth join cannot re-mint a name the query already bound;
  `IGroupedJoinedQuery{,3,4}` gain the `Select`/`SelectAsync` `CommandOptions` overloads,
  so a grouped joined query can finally take a caller's transaction or a timeout.
- **`GROUP BY` on joined queries** — 2-way, 3-way and 4-way, via the new
  `JoinedGroupByExpressionVisitor`. Aggregate and grouping columns are qualified with
  the table alias, and compound `HAVING` works across joins.
- **Async multi-entity query parity for arities 3–7**, matching the sync surface.
- **`CommandOptions` and transaction overloads** across the terminal read methods, bulk
  `Delete`/`Update`, the join-builder family and `QueryPartialList`. Adds
  `MultiEntityCommandOptions<T1,T2>` and the missing `QueryStreamAsync<T1,T2>`.
- **`On<TValue>` parameterised raw-condition overload** on 3- and 4-way joins, and raw
  join conditions can now name their parameter.
- **Source-gen-first metadata tier.** `CrudSqlCache` and the fluent resolver consult
  generated metadata before falling back to reflection. The generator emits
  `TableName`, `SchemaName` and `PrimaryKeyColumnNames` statics, and the new
  `IEntityMetadataSource` contract replaces reflection over that generated metadata.
  Internally `ColumnMetadata` gained `PropertyName`/`PropertyType`/`Getter`/`Setter` so
  a column no longer requires a `PropertyInfo` (`Property` is now nullable) — it is
  `internal`, so this changes no public surface.
- ~~**Dual licensing:** ISL-EULA for binaries, ISL-R for source.~~ Superseded before release by
  the free-to-use model; see the breaking-changes section above.
- **Span-based `array.Contains()`** is recognised for `IN`-clause detection, and `Sql`
  function comparisons to null translate to `IS NULL`/`IS NOT NULL`.
- **Reference ports** preserved as samples: Conduit/RealWorld and eShopOnWeb migrated
  from EF Core, 15 canonical Sakila queries via the fluent API, a NativeAOT sample, and
  4-dialect docker-compose infrastructure with seed scripts.

### Changed

- **Read path: a `decimal` property on a column that reports `double` is read through `GetDouble`
  and cast, decided once per result set.** Microsoft.Data.Sqlite implements `GetDecimal` on a REAL
  column as text formatting plus `decimal.Parse`; SQLite formats REAL with 15 significant digits,
  the same rounding `decimal(double)` applies, so the value is unchanged. Measured on SQLite,
  10k rows: `GetDecimal` 4.8 ms, `GetDouble` 1.8 ms. Providers whose column is a real decimal
  still reach `GetDecimal`. A `float`/`double precision` column can now be read into a `decimal`
  property on every provider; before, SqlClient and Npgsql threw from `GetDecimal`.
- **Read path: the generated mapper no longer calls `IsDBNull` ahead of every non-nullable
  value-type column.** The typed getter throws on NULL on every supported provider; the mapper
  catches that, names the property in the same `InvalidOperationException` as before, and
  carries the provider's exception as `InnerException`. Any other getter failure propagates
  unchanged. On Microsoft.Data.Sqlite the pre-check was one native call per column per row:
  1.8 ms of a 6.2 ms 10k-row read.
- **Read path: a custom mapper from `CommandOptions<T>.WithMapper` runs without a wrapping
  delegate on the `DbDataReader` path.** One closure per query and one delegate call per row
  fewer; the mapper you pass is the one that runs.
- **Read path: the generated row mapper no longer compares `reader.FieldCount` on every row.**
  The closure `CreateRowMapper` returns is valid for the result set it was created against,
  which is how every library caller uses it; the per-row guard that fell back to `ReadEntity`
  for a delegate reused across `NextResult()` was one native call per row on
  Microsoft.Data.Sqlite. `Query<T>` at 10k rows on SQLite: 5.42 ms to 4.95 ms
  ([decision 011](docs/decisions/2026-09-02-011-row-mapper-no-per-row-fieldcount-guard.md)).
- **Docs: why an unhinted `Query<T>` trails the hinted one at 10k rows, and why the default
  capacity stays 64.** The list's last doubling lands on the large-object heap and costs a Gen2;
  pre-sizing the harness to 10,000 removed the whole 3.7 ms gap on PostgreSQL. README, report,
  article and `QueryResultCapacity` say to pass `WithExpectedRowCount`
  ([decision 012](docs/decisions/2026-09-02-012-result-list-default-capacity-stays-64.md)).
- **Docs: the accuracy pass over the README, `SECURITY.md`, the docs index and the quick-start.**
  The README, the quick-start, the learn and API-reference indexes and the comparison chart
  claimed positional parameter binding; there is none. A lone scalar binds the one parameter the
  SQL names and throws against two or more, and the quoted "Parameter count mismatch" message
  never existed. Also corrected: `net472` is a test leg, not a target of `src/Jaunty`; two
  interceptors ship, not three; the SQLite benchmark column now shows the run after the
  `FieldCount` guard removal; the quick-start's build, test, layout and dependency pages describe
  the current tree (ten test projects, `Category=AllocationBudget` as the only trait, the
  coverage script, the seeded server databases, the nightly cadence).
- **Docs: what this repository says about JauntyQ's pricing and licensing now matches JauntyQ's
  own pricing page.** `docs/06-releases/pricing.md` had "boundary not yet drawn, no published
  prices"; JauntyQ decided its free core, paid team-safety tier, flat per-organization tiers,
  bundled support and pre-1.0 preview licenses on 2026-08-01 and 2026-08-30. The same page said
  Jaunty's ISL-EULA was retained; it was withdrawn. The order-form template no longer offers a
  JauntyQ or bundle order, and the quick-start decision tree no longer routes on target framework,
  since both products ship a `netstandard2.0` runtime. Also: the Fluent alias notes in
  `error-messages.md` and `exercises.md` now state the self-join `t1`/`t2` fallback and every
  reason a name is declined, the rendered `ON (...)` matches the builder's output, and
  `DocumentedApiTests` now also scans HTML under `docs/` and the XML doc comments in `src/`.
- **The owner name retired on 2026-08-26 no longer appears anywhere in the tree.** `.mailmap` is
  gone too: every commit on `dev` and `main` already carries one author identity, so it mapped
  nothing. `PackageIdentityTests` scans every text file to keep the name out.
- **CI: the nightly workflow runs on hosted runners again.** The fuzz job installed only the 8.0
  SDK for a tree that targets net10.0, the benchmark job ran a multi-targeted project without
  `--framework`, and the full suite could pass with SQL Server unreachable; all three fixed, and
  `Jaunty.UnitTests` compiles on net472 again. The net472 test legs now run in their own
  Windows job, because a Linux runner has no .NET Framework runtime for them.
- **Docs: second public-readiness pass.** Personal paths removed from two archived scripts, one
  cleanup script and one tasklist; CONTRIBUTING names the 10.0 SDK and no longer tells a newcomer
  to sign a draft CLA; the release runbook's branch-protection item is unblocked; the
  Redistribution Exception's note 4 no longer calls the removed EULA "retained".
- **Docs: third public-readiness pass.** The CI docs describe the hosted runners that run today
  instead of the retired self-hosted one; the testing-strategy plan and the runner notes drop
  machine details; the commercial templates cite ISL-R 1.2 and no longer mention an EULA or an
  Individual tier; two links and the release index's version fixed; `scripts/build-docs.sh`
  fails with a message when the external docs tool is absent.
- **Tests: two CSV import tests reopen the pooled SQLite connection inside the no-GC region.**
  On .NET Framework a collection landed between the import and the reopen, the pool handed back
  a fresh handle, and the temp table the test had built was gone.
- **Docs: the API reference now matches the code it describes.** The async signatures in
  `api-summary.md` return `ValueTask`, which is what every core async method has always
  returned; `QueryScalar` takes the generic `CommandOptions<T>`; `Take` and `Skip` return
  `IPagedClause<T>`; the CRUD pages document `this IDbConnection` and `where T : new()` rather
  than `DbConnection` and a `class` constraint the code does not impose;
  `DefaultCheckConstraints` defaults to `true`; the `CommandOptions` constructors show all five
  and all three parameters; three examples that would not compile are fixed (the `With*`
  factories are static and do not chain, `TableAttribute.Schema` is get-only so the schema is
  positional, and `IDataReader.GetInt32` takes an ordinal); and the stale note claiming
  configuration cannot change after first use is replaced by what the same page's opening and
  `JauntyConfig` both say.
- **Docs: fourth public-readiness pass.** Specs, plans and archived reports no longer point at
  a private tracker, a private findings registry, local worktree directories or a self-hosted
  runner by name, and three archived links that pointed at files under a different name or
  path are corrected.
- **Docs: the published HTML under `dist/docs-site` is regenerated.** It was two passes stale
  and still carried text that had been removed from `docs/`.
- **Docs: the release runbook disagreed with the conventions, the package IDs and the
  package count.** It instructed `git merge --ff-only dev` for the release merge where
  `conventions.md` specifies `--no-ff`, so a maintainer following it produced a history with no
  commit meaning "this is what shipped". Its consume command was `dotnet add package Jaunty`,
  the rc.1 ID, which does not resolve against the feed — the IDs are `Extrode.`-prefixed. It
  said 7 shippable packages where there are 9, `Extensions.Logging` and `Extensions.Npgsql`
  having been added for rc.2. The procedure is now version-neutral rather than pinned to rc.1.
- **Docs: the four `NativeAOT-*` samples and `torture-test-sakila-queries` now have READMEs.**
  Five of the eight samples shipped with no statement of what they demonstrate or how to run
  them. Each now says what it proves, what it deliberately does not reference, and the command
  to run it; the four AOT samples were each run to confirm the documented output.
- **Docs: `TEST-SETUP.md` gave two different skip counts for the same unconfigured run**
  (4,791 and 4,898, 107 apart). The unsourced one is replaced by a pointer to the measured
  table that shows its arithmetic.
- **Cleanup scripts: two of them named a path and a branch that do not exist.**
  `merged-branch-sweep.ps1` set its working directory from a hardcoded absolute path that has
  never been this repository's location, so on any other machine it either failed or swept
  branches somewhere else entirely; it now resolves the root with `git rev-parse --show-toplevel`
  like every other script in the directory. `zero-dependency-core.ps1` listed a branch whose name
  had been mangled by an earlier text substitution, and three of its closing notes had been
  substituted into unreadable English. Five references to files the repository does not contain
  are reworded.
- **Docs: internal-backlog pointers in the public API documentation are reworded.** Six XML
  documentation comments in `src/` told the reader to consult a file kept in a private
  repository. The decisions they describe are unchanged; only the pointer is.
- **CI: the mutation tier is held back until a runner answers to its label.** `runs-on` is a
  fallback expression, so a label no runner carries does not fail the job - it queues,
  indefinitely, with no error and no badge. The job now also requires
  `vars.CI_MUTATION_ENABLED == 'true'`, which makes the unconnected state a visible skip.
- **Docs: the four torture-test documents are held privately.** The brief the test was run
  from, the log of what it found about Jaunty, the process notes and the results were
  referenced from four sample READMEs, the seed README and two specs. They were restored to
  the tree earlier in this release and then moved to the private work repository before
  publication; the references that pointed at them now name them in prose instead.

- **A non-generic `CommandOptions` now binds to the entity overload (2026-08-02).** Passing a
  `CommandOptions` where an anonymous parameter object was expected bound to the parameters
  overload and was serialised as a WHERE clause; the entity overload now wins. Source-compatible,
  but **recompilation changes behaviour** for any call site that was relying on the old binding.
- **CSV import rejects ragged rows** instead of silently dropping the extra fields.
- **`ParameterBinder` throws** instead of silently dropping scalar parameters bound to
  stored procedures.
- **`SpParameters` overloads treat null as empty** instead of throwing.
- **`OrderBy`/`Take`/`Skip` are rejected** on set-operation operands and on the outer
  chain, where they were silently ignored.
- **`HAVING` rejects closure-captured variables and parameters** rather than emitting
  SQL that could not bind.
- **docker-compose host ports remapped** so the test stack cannot collide with a locally
  installed server: PostgreSQL `5432` → **`5433`**, MySQL `3306` → **`3308`**.

### Removed

- `LICENSE-EULA.md`. The Order-conditioned EULA stopped governing Jaunty at the 2026-08-30 model
  decision and had been kept at the root for the record; a EULA at the root reads as a condition
  on use, so it is gone from the tree and stays in history. `LICENSE-DISTRIBUTION-EXCEPTION.md`
  says where it went; `LicenseFileTests` now checks `LICENSE.md` for unfilled placeholders.

- **Breaking: the 13 obsolete multi-entity overloads (2026-08-02).** The `[Obsolete]`
  `QueryMultiEntity`/`QueryMultiEntityAsync` entry points that reimplemented reader mapping
  inline are gone. Every multi-table mapping route now runs through the shared core, and the
  routes are test-pinned against one table pair. Callers still on the obsolete forms must move
  to the supported overloads.
- `MultiEntityCommandOptions.Mapper1..MapperN` — per-position custom mapper fields that
  were never wired to anything.
- `WriteBackOptions`, which nothing constructed or consumed.

### Fixed

**The scaffolding tool package was 83.5 MB, two thirds of it unusable (2026-09-03)**

- `Extrode.Jaunty.Scaffolding.Cli` packed at **83,487,302 bytes compressed, 171.53 MB across
  216 files**, against 1.18 MB for the core package. `SQLitePCLRaw.bundle_e_sqlite3` carries
  `e_sqlite3` built for all 34 runtime identifiers it knows, and `PackAsTool` cannot infer where
  a tool will be installed, so every one of them was packed and then doubled across the `net8.0`
  and `net10.0` tool folders. Roughly 70 MB was iOS, Android, wasm and Mac Catalyst native code;
  `dotnet tool install` runs on none of those platforms, so that code could never be loaded.
- `TrimToolRuntimeAssets` in `Jaunty.Scaffolding.Cli.csproj` now keeps eleven identifiers -
  `win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `linux-musl-x64`,
  `linux-musl-arm64`, `osx-x64`, `osx-arm64`, and the two that are not native at all, `win` and
  `unix`, which hold the RID-specific *managed* `Microsoft.Data.SqlClient`,
  `System.Diagnostics.EventLog` and `System.Runtime.Caching` assemblies. Losing either of those
  two breaks SQL Server scaffolding at connection time rather than at build time.
- **27,600,719 bytes, 68.27 MB unpacked, 170 files** - a 67% cut, with the other eight packages
  byte-identical apart from zip timestamps. Verified end to end on Windows: `dotnet tool install`
  from the trimmed package, then `list-tables` and `scaffold` against a SQLite database, plus a
  NativeAOT `win-x64` publish whose binary reads the same database.
- `scripts/check-tool-package.py` runs in `release.yml` between pack and the first push, and
  fails the release if the packed identifiers stop matching the ones the csproj declares, or if
  the package passes a 35 MB ceiling. The trim keys on `RuntimeTargetsCopyLocalItems`, an SDK
  item name rather than documented contract; if a future SDK stops populating it the csproj
  still reads as though the trim were in force and the only symptom is a package three times
  the size. Checked against the untrimmed rc.2 package, which it rejects with all 23 extra
  identifiers named.

**Test suites that never ran (2026-08-01)**

- `tests/Jaunty.Fluent.SourceGen.Tests` was absent from `Jaunty.slnx` from the day spec 003
  created it, so solution-wide builds and tests skipped it silently. Now listed.
- Neither `Jaunty.Fluent.SourceGen.Tests` (17 tests) nor `Jaunty.Scaffolding.Cli.Tests`
  (34) had a CI step, and `release.yml`'s name-based filter matched neither
  (`~Jaunty.Fluent.Tests` does not match `Jaunty.Fluent.SourceGen.Tests`, and
  `~Jaunty.Scaffolding.Tests` does not match the CLI suite). Both now run in CI on
  `net8.0` and `net10.0` and in the release gate.
- `SolutionLayoutTests` asserts every `tests/**/*.csproj` on disk appears in `Jaunty.slnx`,
  so the next omission fails a test instead of disappearing.

**Transactions and connection lifetime**

- `AsyncTransactionValidator` wired into 8 files: async paths silently dropped a
  transaction that was not a `DbTransaction`. Sync `command.Transaction` assignments
  guarded across 12 more.
- Fluent `QueryBuilder.ExecuteNonQueryAsync` silently dropped a non-`DbTransaction`.
- `ExecuteQueryMultiple(Async)` leaked its command and connection, and mis-set
  `CommandType` and the transaction.
- Sync bulk-write rollback no longer masks the original exception.
- `GridReader` row loops are wrapped in `try`/`finally` around `Advance()`, and dispose
  asynchronously in the internal-disposal callback overloads.

**Mapping and metadata**

- `EntityDataReaderCache` cached layout-blind, so a reader with a different column
  layout reused the wrong plan. The arity-2 `MultiEntityMapper` is now keyed by reader
  schema; `BuildSchemaKey` was missing its separator, and the layout key components are
  separated with `0x1F`.
- Nullable `DateTime`/`Guid` properties made the generator emit uncompilable code, as
  did three further entity shapes.
- Get-only and init-only properties are excluded; indexer properties are skipped; the
  parameter-limit undercount is corrected.
- Flat-file mapping ignored `[Ignore]` and `[NotMapped]`.
- The read path baked in `DefaultEnumStorage` while the write path re-checked it.

**Dialects**

- PostgreSQL: `bit`/`bit varying`/`varbit` collapsed to `bool`; dollar-quote misparsing
  and prefix-detection gaps; `InsertBuilder` identity SQL hardcoded an `'id'` column.
- SQL Server: `Upsert` MERGE identity-PK bug; `OFFSET`/`FETCH` emitted without
  `ORDER BY`; the schema reader crashed marking PK columns; user-defined alias types now
  resolve to their base type; `SqlServerImportDialect` bracket-quotes identifiers.
- SQLite: composite PKs reported declaration order rather than column order;
  case-insensitive `LIKE` could not pair with its own patterns; import `Skip` diverged
  from the sibling dialects.
- `AND`/`OR` `WHERE`-precedence bug, and `CachedDialectMetadata` double-escaped column
  names that were already escaped — which broke keyword-named columns.

**Bulk copy and import**

- `BulkCopyOptions.EnableStreaming` was documented but never wired.
- `SqlServerBulkCopyProvider` returned `-1` instead of the actual `RowsCopied`, did not
  validate the connection type, and had a null-type guard missing in
  `MapBulkCopyOptions`. `EntityMetadata.SchemaName` is now passed through
  `IBulkCopyProvider`.
- CSV import threw `NotSupportedException` for every engine after `UseNativeBulkCopy()`.
- `CountCsvRows` honoured neither `CsvImportOptions.Encoding` nor RFC 4180 quoted
  newlines; `HasHeader=false` was broken; the keyless-entity Skip/Upsert conflict
  strategy was unguarded.
- SQL Server `BULK INSERT` now sniffs the CSV's line endings. Under `FORMAT = 'CSV'`,
  SQL Server expands the `'\n'` `ROWTERMINATOR` escape to `\r\n`, so an LF-only file
  failed outright with `IID_IColumnsInfo`; `0x0a` fixes that but leaves a trailing CR on
  a CRLF file.
- `BulkInsert` undercounted when an id was `> 0`.

**Interceptors and logging**

- `Insert`/`Update`/`Delete`/`GetById` bypassed the interceptor pipeline entirely.
- `SpParameters` stored-procedure overloads were invisible to interceptors and the
  logger, as were `QueryStreamMultiEntityCore`/`Fast` for arities 2–7, which also failed
  to set `CommandType`.
- Diagnostics never fired without a registered interceptor;
  `LoggingConfiguration.LogExecutionTime` was a no-op; a premature `MinimumLogLevel`
  gate blocked slow-query warnings.
- Interceptor TOCTOU race, and `JauntyConfig.InterceptorPipeline` is restored around
  `Reset()`.

**Culture**

- Six `Convert.ChangeType` sites parsed numbers under the host's locale rather than
  invariantly. Scalar conversion is culture-invariant, `GROUP BY` constants are
  culture-safe, and joined-query `HAVING` literals are parameterised rather than
  formatted into the SQL.

**Scaffolding and source generator**

- Scaffold writes are atomic; `ScaffoldAsync` propagates cancellation; the LOB
  `max_length` sentinel is handled.
- Scaffolded output composes with the source generator instead of colliding with it.
- Hint-name collisions, string-literal escaping and a `GetValue`-fallback cast.
- Singularisation only alternates `f`/`fe` for the closed `-ves` class.
- Computed-column binding and semantic attribute matching.

**Other**

- Swallowed exceptions causing data corruption, dialect state discarded, a `Guid`
  conversion gap, silent type-guard returns, dispose-on-throw, sync-over-async, and
  chunking defects, all found by audit.
- FlatFile registry thread safety, SQL null checks, and an `.xls` write mismatch.
- `TsvFileSource.GenerateCopyToOptions()` honours `NullString`;
  `CsvFileSource.GenerateCopyToOptions` honours `Delimiter`/`QuoteChar`/`NullString`.

### Performance

- **The source generator had no incremental caching at all** — every keystroke re-ran
  the full pipeline.
- `ResultMapperPlan` looked up column ordinals once per row; `GridReader.Read`/
  `ReadStream` resolved the mapper before reading rather than after.
- `EvaluateExpression` compiled an expression tree for every closure-captured value.
- `TypeHandlerRegistry` resolution moved from per-read to static initialisation.
- Expression visitors bypassed `CachedDialectMetadata`.
- Reflection cached for anonymous-object parameter and value binding, for the seven
  `UseReflectionMapping` resolvers, and for `Write`/`WriteAsync` `MethodInfo` in
  `PostgreSqlBulkCopyProvider`.
- `ExecuteBatch` uses `Prepare()`.

### NativeAOT

- Trim-safety attributes added to `CsvImport`'s Npgsql reflection probe.

## [1.0.0-rc.1] - 2026-07-05

### Changed (2026-07-04 enterprise readiness pass)

- **Versioning switched from CalVer to SemVer.** Dev baseline is `1.0.0-rc.1`;
  the first GA tag should be `v1.0.0`.
- **BREAKING:** `Extrode.Jaunty` no longer depends on the full
  `Microsoft.Extensions.DependencyInjection` container package - only
  `.Abstractions`. `ApplyJauntyInterceptors(IServiceCollection)` was removed
  (it built a throwaway provider - ASP0000); use
  `ApplyJauntyInterceptors(IServiceProvider)` after `Build()`.
- All library awaits now use `ConfigureAwait(false)` (CA2007 enforced as error
  for `src/`).
- Scaffolding CLI migrated from `System.CommandLine` 2.0.0-beta4 to 2.0.9 GA.
- Microsoft.Extensions.* netstandard2.0 pins bumped from EOL 6.0.0 to 8.0.x;
  High-severity transitive vulnerabilities remediated
  (SQLitePCLRaw native sqlite GHSA-2m69-gcr7-jv3q, Regex GHSA-cmhx-cq75-c4mj).
- Package validation (`EnablePackageValidation`) enabled; benchmarks/samples/
  source generator excluded from packing.
- **BREAKING (netstandard2.0 only):** streaming APIs unified across TFMs.
  `QueryStreamAsync`, `QueryPartialStreamAsync`, `QueryPartialUnbufferedAsync`,
  and `GetAllStreamAsync` now return `IAsyncEnumerable<T>` on netstandard2.0
  (via `Microsoft.Bcl.AsyncInterfaces`) exactly as on net8.0; the
  `ValueTask<IEnumerable<T>>` variants were removed. `EntityMetadata.ParameterMap`
  is now `IReadOnlyDictionary<string, ColumnMetadata>` on both TFMs. The
  ApiCompat suppression baseline is gone - the public API is identical across
  TFMs and validation now fails on any new divergence.

### Added

- `ISyncCommandInterceptor`: synchronous interceptor hooks. The sync APIs
  (`Query<T>`, `Execute`, ...) no longer block a thread on the async interceptor
  pipeline when interceptors implement it; built-in `LoggingInterceptor` and
  `AuditInterceptor` do. Async-only interceptors still work on the sync path
  (invoked with a blocking wait, as before).

- **BREAKING:** internals hygiene before GA. `EntityMetadata` and
  `ColumnMetadata` are now `internal` (use `JauntyConfig` resolvers, which are
  `object`-typed by design). `MappingMode` and `IBulkCopyProvider` moved from
  `Jaunty.Internals.*` namespaces to `Jaunty.Configuration` (they are real
  public contracts - config resolvers and custom dialects). No public type
  remains under a `Jaunty.Internals` namespace.

- Test infrastructure: all test projects now on xunit.v3 3.2.2 (xunit 2.9.3 was
  flagged deprecated/legacy). Custom dialect data attributes migrated to the v3
  `DataAttribute` API; unavailable providers now surface as skipped rows.

- Release pipeline publishes to GitHub Packages (private feed) using the
  built-in `GITHUB_TOKEN`; the `NUGET_API_KEY` secret is no longer required.
- Source generator: per-result-set `CreateRowMapper` + direct typed getters;
  10k-row SQLite reads went from 1.80x to 1.03x vs hand-coded ADO.NET
  (Dapper parity). See docs/reports/benchmarks-2026-07-04.md.

### Fixed

- **Generated mapper NULL handling (correctness):** the source-generated
  `DbDataReader` fast path mapped SQL `NULL` to `0`/`false`/default instead of
  `null` for nullable value type properties (`decimal?`, `int?`, `bool?`, ...).
  The generated ternary now uses a property-typed `default`. (PRD-001)
- **Packaging:** `Extrode.Jaunty` now ships `Jaunty.SourceGenerator.dll` under
  `analyzers/dotnet/cs`. Previously the published package contained no
  analyzer, so `IMapped<T>` mappers were never generated for package consumers.
  (PRD-013)
- **Release build:** the solution no longer excludes the source generator from
  Release configuration; `dotnet build Jaunty.slnx -c Release` succeeds from a
  clean clone. (PRD-012)
- `JoinedQueryBuilder.SelectPartialFirstAsync` (non-generic) now throws
  `InvalidOperationException` on an empty result, per the `IJoinedQuery`
  contract, instead of returning `null`. (PRD-016)

### Added

- `tests/Jaunty.SourceGenerator.Tests`: runtime shape-safety validation of the
  actual generator output against SQLite (reordered columns, result-set
  changes, interleaved readers, narrowed shapes). (PRD-001)
- NuGet metadata for all packages: SourceLink, symbol packages (snupkg),
  license-acceptance flag, repository info, XML documentation. (PRD-013)
- `TreatWarningsAsErrors` for all `src/` projects; the codebase builds with
  zero warnings. (PRD-016)

### Changed

- `JauntyConfig.Logger` is now `Action<string, object?>` (parameter payload
  may be null). Source-compatible for typical lambda subscribers.

## [2026.01.01] - baseline

Initial internal version. Core query/CRUD/bulk APIs, fluent builder,
scaffolding, FlatFiles/DuckDB providers, NativeAOT source generation,
logging and command interception.
