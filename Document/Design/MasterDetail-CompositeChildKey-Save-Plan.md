# Master/Detail Composite Child-Key Save Improvement Plan

## Objective

Make master/detail save behavior correct and explicit when child or grandchild tables use composite primary keys, while preserving the existing convention that root and sibling units normally use one primary key shared through a one-to-one relationship.

## Current model

- The root unit is identified by one scalar primary key.
- A sibling unit is one-to-one with the root and normally uses the root key as both its primary key and parent foreign key.
- A child is retrieved using its parent-link foreign key mapping.
- A child or grandchild row is identified for insert/update/delete using its complete table primary key.
- Parent foreign keys are assigned during save and must not be used to decide whether a row is new or existing.
- The existing `AppTransactionField` metadata already describes these relationships; no new primary-key or uniqueness flags are required.

## Implementation status

Completed on branch `docs/appbuilder-tutor-plan`:

- Composite child and grandchild matching uses every configured primary-key field with a length-delimited, null-preserving key.
- Parent-key propagation copies every configured FK-to-parent-PK mapping, including composite relationships.
- Child/grandchild insert, update, delete, and identity-row classification paths use the complete key; generated identity values are written back to the DTO.
- Direct child defaults, insert errors, sibling errors, and transaction rollback are handled consistently.
- Read-only transactions are rejected before persistence.
- Runtime metadata validation rejects missing PK metadata and invalid parent-PK references before database work.
- Composite PK/FK metadata is accepted by DTO validation; `IsPrimaryKey`, `IsUnique`, `IsLinkToParentPrimaryKey`, and `LinkToParentPrimaryKeyFieldID` remain the single source of truth.
- Regression coverage was added for deterministic composite-key construction and missing-key state.

The root API remains scalar by design. Sibling units retain the existing one-to-one/single-root-PK convention. Supporting a composite root key would require changing load, post-save, workflow, and integration APIs and is outside this improvement.

## Existing metadata to use

The implementation must use the existing `AppTransactionField` columns:

- `IsPrimaryKey` — identifies every field that belongs to a unit's primary key. Multiple fields with `IsPrimaryKey = 1` represent a composite key.
- `IsUnique` — identifies a logical/business unique or display field. It must not replace primary-key identity for update/delete operations.
- `IsLinkToParentPrimaryKey` — identifies a child field that stores a parent key.
- `LinkToParentPrimaryKeyFieldID` — identifies the specific parent field referenced by that child field.

A composite parent relationship is represented by multiple child fields, each mapped to its corresponding parent field:

```text
Child.CompanyId -> Parent.CompanyId
Child.OrderId   -> Parent.OrderId
```

Runtime metadata should build `PrimaryKeyDbfieldList` from all fields where `IsPrimaryKey = 1`, and build `DictLinkToParentKeyDbfield` from all fields where `IsLinkToParentPrimaryKey = 1`, using `LinkToParentPrimaryKeyFieldID` for the parent-field mapping.

The implementation should validate that every linked child field has a valid parent-field reference. A separate composite business-unique constraint is outside this scope; `IsUnique` remains a field-level logical uniqueness indicator.

## Current gaps

1. Child and grandchild save paths partially support composite keys but still contain first-key assumptions, despite the metadata already identifying all PK fields.
2. Parent-key propagation currently uses only the first parent-link mapping.
3. Identity-key rows with a non-null key that is not present in the original snapshot are not classified consistently.
4. Direct-child inserts do not apply configured field defaults consistently.
5. Sibling insert errors and some child insert errors are not always propagated.
6. Existing-row matching uses string concatenation and needs a deterministic, collision-safe composite-key representation.

## Target behavior

### Retrieval

1. Load the root row using the root scalar key.
2. Retrieve child rows using `DictLinkToParentKeyDbfield`:

   ```text
   child foreign-key field -> parent primary-key field
   ```

3. Retrieve grandchildren using the current child row’s complete field dictionary.
4. Preserve every child/grandchild primary-key field in the DTO.

### Save classification

For each child or grandchild row:

```text
Identity PK is null                         -> INSERT
Complete PK exists in original snapshot    -> UPDATE
Complete PK is supplied but not in snapshot -> INSERT or validation error
Original complete PK absent from request   -> DELETE
```

The parent FK is assigned before persistence but is not the insert/update discriminator.

## Implementation plan

### Phase 1: Introduce unit-key helpers

Add helpers in `AppMasterDetailFormDataSaveBL.cs`:

- `GetUnitKeyValues(unit, values)` — returns all configured PK fields and validates that required values exist.
- `BuildUnitKey(unit, values)` — returns a deterministic key using all PK field names and values.
- `AssignParentKeyValues(childValues, parentValues, childUnit)` — copies every configured parent PK to child FK.
- `ValidateUnitKey(unit, values)` — produces a save validation error instead of allowing a missing key to reach SQL.

Do not change the root scalar API unless composite root keys are later required by the product.

Use the existing `AppTransactionField` metadata as the source of truth; do not add another `IsPrimaryKey`, `IsUnique`, or parent-link flag.

### Phase 2: Correct child/grandchild classification

Update:

- `ClassifyChildUnitDataSet`
- `ClassifyGrandChildUnitDataSet`
- `GetOneUnitCombineKey`
- `RemoveGrandChildNotModifiedRecord`

Use the complete unit key for all comparisons. Ensure an identity row with a non-null, unknown key is explicitly classified as an insert or rejected as invalid; it must not silently disappear from the save operation.

Ensure null or incomplete composite keys are handled deterministically and cannot collide with another row.

### Phase 3: Correct parent-key propagation

Replace the first-mapping logic in `PassRootKeyValueToSiblingOrChildUnit` with mapping over every entry in `DictLinkToParentKeyDbfield`.

For grandchildren, map each grandchild FK from the corresponding child PK field before insert or update.

Validate that every mapped parent key exists before writing the child row.

### Phase 4: Correct update and delete predicates

Verify that the SQL generated by `GetOneToOneUpdateWithPrimaryKeyValueSqlCmdDto` uses every primary-key field in the `WHERE` clause.

Verify that delete paths use all PK fields for:

- Deleted child rows
- Deleted grandchild rows
- Sibling existence checks where applicable

Add SQL-level tests for predicates such as:

```sql
WHERE OrderId = @OrderId
  AND LineNumber = @LineNumber
```

### Phase 5: Complete insert behavior

Apply configured defaults to direct child rows before insert, matching the existing grandchild behavior.

After an identity child insert:

1. Capture the generated PK.
2. Write it back to the child DTO.
3. Use it when assigning grandchild foreign keys.

### Phase 6: Error and transaction handling

Propagate return values from:

- `InsertAppChildDataDto`
- `InsertOneSiblingUnit`
- Grandchild insert/update/delete operations

Ensure that any error causes the active transaction to roll back and prevents a later commit. Fix the update error message so it reports sibling and child errors separately.

### Phase 7: Regression tests

Add or extend tests in `APP.BL.Tests` for:

1. Single-key root with single-key child.
2. Single-key root with composite-key child.
3. Composite-key child update.
4. Composite-key child delete.
5. Composite-key grandchild insert with generated child PK.
6. Composite-key grandchild update and delete.
7. Multiple parent-link mappings.
8. Missing parent-key validation.
9. Duplicate composite child keys in one request.
10. Unknown non-null identity child key.
11. Child default values during insert.
12. Rollback when a child or grandchild operation fails.
13. Metadata validation for multiple `IsPrimaryKey` fields on one unit.
14. Metadata validation for every `IsLinkToParentPrimaryKey` field having a valid `LinkToParentPrimaryKeyFieldID`.

## Files in scope

- `APP.BL/TenantBusiness/AppMasterDetailFormDataSaveBL.cs`
- `APP.BL/TenantBusiness/AppMasterDetailFormDataLoadBL.cs`
- `APP.BL.Tests` tests covering master/detail save and load behavior
- SQL-command helper tests, if the update helper is implemented outside the save class

## Acceptance criteria

- A child with a composite PK can be loaded, updated, inserted, and deleted without affecting another row with the same first key component.
- A grandchild receives all parent FK values from the child row.
- Existing `IsPrimaryKey`, `IsLinkToParentPrimaryKey`, and `LinkToParentPrimaryKeyFieldID` metadata is used without adding duplicate schema flags.
- No save path relies on `PrimaryKeyDbfieldList[0]` except the explicitly supported root/sibling scalar-key convention.
- No save path relies on `DictLinkToParentKeyDbfield.First()` for child or grandchild relationships.
- Missing or incomplete keys produce validation errors.
- Failed child/grandchild operations roll back the entire master/detail save.
- Existing single-key root/sibling behavior remains unchanged.

## Suggested implementation order

1. Add key and parent-mapping helpers.
2. Update classification and key comparison.
3. Update parent-key propagation.
4. Verify generated update/delete SQL.
5. Apply child defaults and generated-key propagation.
6. Fix error aggregation and transaction handling.
7. Add regression tests and run the full relevant test suite.
