# Brief (ccc): Audit round 42 F29, single-row placeholder names

**Branch:** `fix/audit-r42-f29-placeholders`, off `dev`. Push that branch only; do not merge, do not touch `dev` or `main`.

## Goal
Fix the audit findings under "Findings" below. Only F29. The design section is decided: implement it as written.

## How
1. Read `AGENTS.md`, `docs/03-development/api-design-guidelines.md` and the findings below.
2. Check each finding against the current code first. If the code shows a finding is wrong, change nothing
   for it and report `FALSE-POSITIVE Fxx` with the evidence. Never guess API names. Sync and async twins
   get the same fix. Breaking API changes are allowed (pre-1.0 GA): list each one under BREAKING in the report.
3. Every behaviour change gets a test that fails without the fix, in the matching `tests/` project next to
   where similar members are tested. XML-doc-only fixes need no test. Do not add comments to test code.
   No database servers are available: use SQLite, DuckDB, or SQL-text/unit assertions.
   Build and test (net8.0 and net10.0; install the .NET 8 and 10 SDKs with dotnet-install.sh if they are
   missing; net472 does not run on Linux):
   ```bash
   dotnet build Jaunty.slnx -c Release -v q -nologo
   dotnet test --project tests/<TestProject>/<TestProject>.csproj -c Release --no-build --no-progress
   ```
   Run every test project whose code you touched. Tests needing SQL Server, PostgreSQL or MySQL skip. Report
   any other failure, with a note on whether it also fails on `dev` without your change.
   Break-check: revert each behaviour fix (make the edit change the file's length), confirm its new test
   fails, then restore it.
4. Any reflection call added under `src/` needs an `AOT-SAFE` justification comment.
5. Do not edit `CHANGELOG.md`, `Directory.Packages.props`, `.github/`, `audit/` or `work/`. Commit one
   step per commit, with conventional prefixes (`fix:`, `docs:`, `test:`) and no AI attribution or
   Co-Authored-By trailers (CI fails on them). Push the branch.

## Report (last message)
One line per finding: `FIXED <change> + <test>`, `DOC <change>`, or `FALSE-POSITIVE <evidence>`.
Then a BREAKING list, test counts per project and TFM, the break-check results, and anything left open.

## Findings
# Cross-lane follow-up: F29

### F29 [batch 43] src/Extrode.Jaunty/Internals/Write/CrudSqlCache.cs
- **Severity:** low
- **Category:** consistency
- **Issue:** The round-39 placeholder fix was applied only to the multi-row INSERT path. The single-row CRUD statements still use `@` plus the raw column name as the placeholder. `SqlIdentifierValidator` accepts `$` for PostgreSQL and MySQL, and `#`/`$` for SQL Server. A column `price$usd` on PostgreSQL therefore gets two different placeholders:
  - `BulkInsert` emits `@price_usd_0`, which `MultiRowInsertCacheTests` pins.
  - `Insert`, `Update`, `Delete`, `Upsert` and `GetById` emit `@price$usd`.

  `MultiRowInsertCache.ParameterStem`'s doc says this is the form that "not every provider reads ... as part of a placeholder name". If that premise holds, the single-row writes fail on the same entity that bulk insert now handles. I could not confirm which provider's parser stops at `$` because no Npgsql or MySqlConnector source is in the repo. That is why this is filed as consistency and not as a confirmed bug.
- **Location:**
  - CrudSqlCache.cs: `BuildInsertSql` 143-144, `BuildUpdateSql` 172-173, `BuildDeleteByIdSql` 208-209, `BuildUpsertSql` 232/240/248, `AppendWhereClause` 273-274, `BuildSelectByIdSql` 299-300.
  - Matching binders that bind the same raw names: `WriteParameterHelper.cs` 18/33/41/54 and `DeleteCore.AddPrimaryKeyParameter` 491/500.
- **Evidence:**
  - `MultiRowInsertCache.Build` (165-177) routes placeholders through `ParameterStems`, and `BulkInsert.cs:485` and `BulkInsertAsync.cs:504` bind with the same stems.
  - A grep for `ParameterStem` in src finds no other users.
  - `SqlIdentifierValidator.cs` 62/66/69 allow `$` (and `#` on SQL Server) in column names.
  - No test covers a single-row write on a column containing `$` or `#`: the `price$usd` and `#code` cases exist only in `MultiRowInsertCacheTests`.
  - The registry has no entry for the round-39 change and none accepting the single-row gap.


## Core-lane evidence (verified against Npgsql 10.0.3's SqlQueryParser)
- `@priceusd` -> `$1`; `@price$usd` with parameter `price$usd` is left unrewritten; with a parameter named `price` the SQL becomes `$1$usd`. Microsoft.Data.Sqlite binds `@price$usd` fine.

## Design (decided; implement this)
1. One internal helper in src/Extrode.Jaunty (e.g. `Internals/Write/PlaceholderName.cs`): `For(string columnName)` returns the placeholder name WITHOUT prefix:
   - a name whose every char passes `MultiRowInsertCache.IsPlaceholderChar` is returned unchanged (no SQL text change for normal columns);
   - otherwise `MultiRowInsertCache.ParameterStem(name) + "_" + <8 lowercase hex of a stable 32-bit FNV-1a hash of the original name, ordinal>`. Deterministic per column, needs no column list, so every path agrees. Make `IsPlaceholderChar` internal to reuse it.
2. Use `"@" + PlaceholderName.For(col)` at every single-row site: CrudSqlCache.cs (insertParams/updateParams/keyParams and the '@' append near line 143), WriteParameterHelper.cs (4), Write/Upsert.cs (2) and any upsert SQL built from column names, Internals/Read/GetCore.cs (2), Internals/Write/DeleteCore.cs (2), Core/GeneratedNameCache.cs `GeneratedNames._parameters` (+ its XML doc), src/Extrode.Jaunty.Extensions.Reflection/JauntyReflectionExtensions.cs:403. Check async twins and grep `"@" +` / `ParameterName =` again for any site missed.
3. `WriteParameterCache.VerifyParameterNames`: compare the stripped parameter name against `PlaceholderName.For(columnNames[i])`, keeping the existing $type remark logic correct (update the remark).
4. MultiRowInsertCache keeps its own scheme (separate statements); do not change it.
5. Tests (UnitTests and/or Jaunty.Tests): helper unit tests (unchanged names, `$`/`#` names, determinism, two names differing only in `$` vs `_` give different placeholders); SQL-text assertions that Insert/Update/Delete/Get/Upsert SQL for a `[Column("price$usd")]` entity has no `$` inside any placeholder; SQLite end-to-end round trip (Insert, Get, Update, Upsert, Delete) on such an entity in both reflection mode and source-generated mode if a generated test entity can be added; a guard test that the parameter name bound equals the placeholder in the SQL. Break-check: make `For` return the raw name, see the new tests fail, restore.
6. Build Release 0 errors; run UnitTests full + Extrode.Jaunty.Tests touched classes + SourceGenerator.Tests + Extensions.Reflection-related classes on net8.0 and net10.0.

F02 was fixed in the ext lane (CopyImportFactoryAsync); out of scope here.
