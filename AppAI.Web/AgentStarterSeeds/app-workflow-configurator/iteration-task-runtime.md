# Iteration Task — configure and runtime (dual path)

## Preferred: Workflow shell LOOP
| Layer | Responsibility |
|-------|----------------|
| Workflow Composition (`IsBatchCommand`) | Owns DataSet/Search KEY list (A1…A1000) |
| Each tick | Keep Workflow form; set loop KEY |
| External child (Style/Product) | Receives KEY as **TransactionRId** and processes **one** record |

Style commands must **not** query the full KEY list.

### Configure
1. Workflow Composition → Enable Iteration; Source DataSet/Search; TransactionRId field = KEY column (peer root PK).
2. Peer DM: per-record commands **without** IsBatchCommand for this pattern.
3. Workflow: `attach_external` those commands under the Iteration Composition.
4. `workflow_config_one_task` actionAttribute on Workflow Composition; confirm with `workflow_get_one_task_config` / `workflow_validate`.

### Runtime
`ExecuteShellBatchCommandOneInstance` → `BatchCommandIterationRecordKey=KEY` → Composition → External `ExecuteOneChildCommonadById(..., KEY)`.

## Legacy: peer-DM Iteration (still supported)
`IsBatchCommand` on Style/Product Composition → `GetMasterDetailFormData(peerId, KEY)` → internal children in that record context. Older configs keep working; do not migrate unless asked.

## Path B: list IDs → Iteration → detail Import (Type 71)

When a list/all-IDs API feeds a get-one-by-id API:

1. Type **71** list Import Setting loads IDs into a staging/KEY table (or DataSet SQL on that column).
2. Workflow **Iteration Main Loop** on Composition: KEY = that id column (`optionsJson.iteration`).
3. Peer/child Type **71** detail Import maps API params with field id **`-1`** (= current Iteration KEY), e.g. `{"referenceid":-1}`.
4. `workflow_validate` must clear `REST_API_PARAM_UNMAPPED`, `REST_IMPORT_KEY_WITHOUT_ITERATION`, `REST_IMPORT_DETAIL_WITHOUT_LOOP`.

Do **not** leave a single GetDetail Type 71 under the root with Iteration off and params Not mapped.

## Tools
`workflow_get_module_and_task_config_guide` **section=iteration** and **section=importPaths** (`listThenLoopDetail`).
