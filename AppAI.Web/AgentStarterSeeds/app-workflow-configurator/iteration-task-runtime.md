# Iteration Task — configure and runtime

## What Iteration is
UI: **Is Iteration Task**. Stored as `ActionAttribute.IsBatchCommand=true` plus a real source:

| Source | Type id | Required fields |
|--------|---------|-----------------|
| DataSet | 1 | `BatchCommandDataSetId`, `BatchCommandSourceDataSetFieldName` |
| Search | 2 | `BatchCommandSearchId`, `BatchCommandSourceViewFieldId` |
| Child Unit | 3 | `ForeachLoopSourceUnitId` |

Fake: Type 42 `SELECT … FROM (VALUES (…))` is **not** Iteration.

## Loop key = TransactionRId (root PK)
`BatchCommandSourceDataSetFieldName` (or Search view field) is **not** a free loop variable name for children.

Each row’s value becomes **TransactionRId**. Runtime (`ExecuteBatchCommand_LoopOnDataSetOrSearch`):

1. Read DataSet / Search / ChildUnit rows  
2. `targetPkValue = row[configured column]`  
3. `GetMasterDetailFormData(commandOwnerTransactionId, targetPkValue)`  
4. Re-run the same Composition with `isForceNotRunAsBatch=true`  
5. Children use that record’s `RootPrimaryKeyValue` + `DictOneToOneFields`

Blank keys are skipped.

## StyleNumber A1 / A2 / A3
- If Style **root PK** is StyleNumber → set TransactionRId DataSet Field = StyleNumber.  
- If root PK is numeric Id → DataSet must return Id; TransactionRId Field = Id; children read StyleNumber from the loaded form.

## Where to put Iteration (Workflow)
Put `IsBatchCommand` on the **peer Data Model** Composition that owns those records (e.g. Style). Workflow tree: `attach_external` Assign → Call API → Save under that Iteration parent.

Do **not** enable Iteration on the Workflow Composition while feeding Style keys — `TransactionId` would stay the Workflow and loads would miss Style rows.

`ExternalTransactionRId` on edges is **not** consumed; only Iteration/Batch on the owner Transaction supplies real keys.

## Tools
- Guide: `workflow_get_module_and_task_config_guide` **section=iteration** (also traps / edges).  
- Set: `workflow_config_one_task` `optionsJson.actionAttribute` with IsBatchCommand + source fields.  
- Confirm: `workflow_get_one_task_config`, `workflow_validate`.
