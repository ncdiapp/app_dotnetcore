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

## Tools
`workflow_get_module_and_task_config_guide` **section=iteration**.
