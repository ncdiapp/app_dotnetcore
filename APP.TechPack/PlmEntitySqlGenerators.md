# PLM entity SQL generation commands

These commands replace the LLM generation of `QueryCreateTable` and `QueryInsertData`.
The two `GenerateOne...` commands generate SQL for **the current entity and all
entries in its `Relations`**, then return the modified current form for normal saving.
The two `GenerateAll...` commands loop over all saved rows in the current tenant's
`PlmImportQuery_EntityTable`, reuse the same generation core, and save each generated
query directly to that row. None of the four commands executes the generated SQL.
The command reads the current tenant's association ID/code catalogue to resolve
renamed relation entities consistently. It does not call an LLM or PLM API.

## Build, deploy, register

```powershell
dotnet build APP.TechPack/APP.TechPack.Core.csproj -c Release
```

Deploy `APP.TechPack/bin/Release/net10.0/APP.TechPack.dll` to the running backend's
`ExternalDllRepository` directory. Platform dependencies must match the backend.
Restart the backend if it has already loaded the old DLL (including via method discovery).

In the **target tenant**, open **System Settings → External Method Register**,
refresh available methods, add these four candidates, and save:

| Assembly | Type | Method | Input |
|---|---|---|---|
| APP.TechPack | APP.TechPack.PluginEntry | GenerateOnePlmEntityCreateTableQuery | AppMasterDetailDto |
| APP.TechPack | APP.TechPack.PluginEntry | GenerateOnePlmEntityInsertDataQuery | AppMasterDetailDto |
| APP.TechPack | APP.TechPack.PluginEntry | GenerateAllPlmEntityCreateTableQuery | AppMasterDetailDto |
| APP.TechPack | APP.TechPack.PluginEntry | GenerateAllPlmEntityInsertDataQuery | AppMasterDetailDto |

Alternatively, review and run `Sql/Register_PlmEntitySqlGenerators.sql` in that
tenant database. The script is repeatable and registers only these operations.
It renames the previous `GeneratePlmEntity...` registrations in place to preserve
IDs already referenced by commands. If both old and new registrations exist, it
stops without changing registrations so their references can be consolidated.

## Transaction and command configuration

Represent **one row** of `PlmImportQuery_EntityTable` as the root master record,
or one sibling unit. Include `EntityMetaData`, `EntityDataCollection`,
`QueryCreateTable`, and `QueryInsertData` using their exact database field names.
Both output fields must be editable/persisted transaction fields, not calculated fields.

Create four commands/tasks with **External Method MasterDetail** (`ActionType=38`),
each selecting the corresponding registered method. The editor stores its ID in
`ActionAttribute.ExternalMethodRegisterId`.

The first One method changes only `QueryCreateTable`; the second changes only
`QueryInsertData`. Each marks the form dirty. Save normally after generation; for
an automated workflow, follow generation with the application's save operation.
Do not configure an immediate refresh that discards unsaved generated values.
No detail grid rows are implicitly selected or processed by the One methods.

The All methods use saved database JSON and process every entity, independently of
the selected row or grid filters. Save the current form first; an unsaved form is
rejected before any batch write. Each row includes all its Relations, just like
the corresponding One method. Create All updates only `QueryCreateTable`; Insert
All updates only `QueryInsertData`. They never save other form fields or run PLM
imports. A matching current master/sibling output is synchronized without marking
the form dirty; reload other displayed rows after the batch.

Batch generation reads the association catalogue once. Entity IDs must be unique
and nonempty. Each successful row commits independently; an invalid row retains
its previous query while processing continues. Errors identify the EntityId and
the summary gives processed/saved/failed counts. A result with errors can therefore
include already committed successful rows. Retrying regenerates the same fields.
Optimistic checks prevent overwriting a row whose JSON or output changed while
its query was being generated. Rows added after the initial ID list are processed
on the next run.

Generation errors appear in `ValidationResult` and preserve the old SQL value.
Conventions and key-metadata warnings appear separately from SQL in that result.

## Naming and schema rules

- Exact `EntityTypeName == "SystemTable"`: `dbo.Plm_` + metadata `TableName`.
- All other entity types: `dbo.Plm_` + metadata `EntityCode`, retaining only
  ASCII letters, digits, and underscores. Source field names are preserved.
- The plugin gives saved `ImportToTableName` precedence over these defaults,
  for both the current entity and referenced association IDs. The current form's
  nonempty target overrides its saved value. Source metadata is not rewritten.
  Naming collisions must have distinct saved targets; the tenant repair retains
  the compatible existing table and uses `__Entity_<EntityId>` for the other entity.
- Identifiers are bracket quoted, including embedded `]`; identifiers over 128
  UTF-16 characters, control characters, trailing spaces, and duplicate column
  names (case insensitive) are rejected rather than truncated or dropped.
- Normal entities require a nonempty `ColumnList`. Only Boolean `true` in
  `IsKeyColumn` defines a key; top-level `KeyColumn` never overrides these flags.
- Fallback types match the supplied skill: single key `NVARCHAR(450) NOT NULL`,
  non-key `NVARCHAR(MAX) NULL`. `ControlType` is not treated as a SQL type mapping.
  Composite keys use `NVARCHAR(floor(450 / keyCount))` per component, preserving
  key order and fitting the 900-byte clustered-index key limit. This extension
  avoids the skill's two-column `NVARCHAR(450)` key exceeding that limit.
- No key is invented for a normal entity without key flags. Its DDL is generated
  without a PK and a warning is returned. For imports, the plugin can supply a
  missing key from the actual local table's enabled physical PK. All PK columns
  must be present in ColumnList. The pure generator requires an explicit
  `physicalKeys` catalogue to do this; a key is never guessed from a column name.
- Named primary-key constraints are generated deterministically; long constraint
  names use a hash suffix within SQL Server's identifier limit.
- Creation checks `OBJECT_ID` before creating the table. An existing table is
  left intact; an existing non-table object with the name causes an error. This
  is not a schema migration: an existing AI-generated table must have compatible
  columns/types. The generator makes no claim that the target table is absent.

## Association tables

For `EntityTypeName == "Association"`, select exactly one node in `Relations`
whose `RelationEntityId` equals the entity's own `EntityId`. Do **not** select by
relation name: old and current display names can differ.

The table name still comes from the association entity's own `EntityCode`.
When `ColumnList` is empty, its columns come from
`MappingEntities[].EntityCode` in source order and together form a composite PK.
Relations with two through sixteen mapping entities are supported, including
the three-column system relation `SellingPeriod / Collection / Group`.
When supplied, `ColumnList` must agree with these columns. The column names are
not inferred by splitting the association name or using current endpoint names.

That relation's `MappingData` supplies its rows; `EntityDataCollection` is
ignored for an association. An empty mapping creates valid DDL and a no-op data
script. Missing/ambiguous mapping metadata is an error, not an empty import.
All generated queries start with executable SQL; empty inputs return
`SELECT 0 AS InsertedCount, 0 AS UpdatedCount;` without a comment prefix.

Example: entity `Relation_End Use 1_Collection 1` generates
`dbo.Plm_Relation_EndUse1_Collection1`, with columns `Platform`, `Environment`
because those are the actual mapping keys. `Relation_My Countries_City` uses
`My Countries`, `City`, even when its standalone data collection is `[]`.

Each normal entity imports its own `EntityDataCollection` **plus every embedded
relation's `MappingData`**. An association imports its own mapping plus any
additional Relations entries, without including itself twice.

For embedded relations with a `RelationEntityId`, the command looks up the
association's actual `EntityCode` in the current tenant's
`PlmImportQuery_EntityTable`; historical relation node names are not used as the
table name. Missing/duplicate catalogue IDs fail validation. System relations
without an association ID derive their name from the relation node key, retaining
only ASCII letters, digits, and underscores after the `Plm_` prefix. Thus the
eight system relation types without standalone rows are included as well.

The public pure generator APIs accept this ID/code catalogue as an optional
`IReadOnlyDictionary<string, string>` argument; it is required when the payload
references other user-defined associations. The plugin supplies it automatically.

Reprocessing a relation from another endpoint or from its standalone row is safe
because the same names and composite keys are used. Shared source tables such as
`BodyPart`, `IsoPomItem`, and `POMs` also naturally resolve to the same target.
Collisions between generated target names within one record fail validation;
check unrelated name collisions across the full import catalogue separately.

## Data behavior

The approved behavior is **update matching keys, insert missing keys**, without
deleting target rows absent from the current payload. A mapping table has only
key columns, so it inserts missing pairs and leaves existing pairs intact.

- JSON `null` maps to SQL `NULL`; missing non-key fields also map to SQL `NULL`.
- Strings retain Unicode, whitespace, quotes, line breaks, and date text.
- Numbers retain their original JSON numeric text without floating-point parsing.
- Booleans use `true` / `false` text under the string fallback convention.
- Nested arrays/objects are preserved as JSON text in `NVARCHAR(MAX)`.
- Unknown data columns, missing/null keys, duplicate JSON properties, overlong
  key values, and conflicting rows with the same key fail validation.
- Exact repeated rows are deduplicated. The script also rejects duplicate keys
  under the destination database's collation before changing target data.
- SQL uses a Unicode literal and `NVARCHAR(MAX)` JSON loading; Unicode literals
  exceeding 4,000 characters are themselves `NVARCHAR(MAX)`. This also avoids
  deep expression trees and repeated large-string concatenation. It requires SQL
  Server 2016+ and database compatibility level 130+ (`OPENJSON`).
- Updates and inserts share a transaction, with range locks for concurrent
  upserts. The current entity and all its relations share one outer transaction:
  a failure in any relation rolls back changes to the other tables. An ambient
  transaction is respected through a savepoint. Individual data blocks use
  `sp_executesql` so their local variable declarations cannot collide.
- `[]` produces an explicit no-op. A missing/null normal data collection is an
  error, so a failed API fetch is not silently treated as an empty dataset.

## Validation

```powershell
dotnet test APP.BL.Tests/APP.BL.Tests.csproj --filter FullyQualifiedName~PlmEntitySqlGeneratorTests
```

Opt into validation against a local tenant corpus:

```powershell
$env:PLM_SQL_VALIDATION_CONFIG = (Resolve-Path AppAI.Web/appsettings.json).Path
dotnet test APP.BL.Tests/APP.BL.Tests.csproj --filter FullyQualifiedName~PlmEntitySqlGeneratorTests
```

The opt-in test reads the configured SQL Server's `TenantDB_WORKFLOW10` corpus,
redirects generated statements to session-local temporary tables, checks repeated
creation/import, and tests exact value round trips and updates. It does not
write source rows, existing PLM tables, or external-method registrations.
Additional batch and registration tests run the real loops/migration against
session-local temporary tables, including partial failures and preservation of
registration IDs. They do not invoke an All command on the live source table.

The current corpus has two expected input-validation cases: `Sketch` (entity 11)
has a null data collection, and `CurrentProductRefEntity` (188) has no primary-key
flags. Its alias `PDMProduct` (107) supplies the same source table with the
`ProductReferenceID` key. Correct entity 188's upstream metadata before using it
for upserts, or import that shared table through entity 107. The generator does
not silently borrow key flags from another entity.
