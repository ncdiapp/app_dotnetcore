# API paths for Workflow Agent — Path A vs Path B

Read `workflow_get_module_and_task_config_guide` **section=importPaths** first. Then `ask_user` unless the user already chose.

## Path A — Call API on any Transaction Form (`form-callapi-save`)

**Engine:** Peer TX Composition → Call API (59) + Data Transfer (type **4**, response rows `IsBlankTargetField=true`) → usually Save (49). Workflow shell Iteration + `attach_external`.

**Not only “build tables from API”.** Any existing Form can Call API to enrich records:

| Example | Pattern |
|--------|---------|
| Order Form FX refresh | Iteration KEY = OrderId (root PK) → External RID loads Order → Call rate API → map Rate → formulas → Save |
| Quote tax/shipping | Same; params from Form address fields |
| Style/Product import-shaped | KEY → non-PK field (`BatchLoopKeyMapToTransFieldId`) → new Form → Call API → Save |

**Prefer when:** working surface is a business Form; need formulas/validation/UI; curated field subset; enrich existing records.

**Configure:** API → peer TX/Form/fields (FULL response if creating warehouse DM) → `upsert_data_transfer` type 4 → peer Composition (optional Formula → 59 → 49) → Workflow Iteration + `attach_external`.

## Path B — ApiTableImportSetting (`api-table-import-setting`) — pure IMPORT

**Engine:** `import_cfg_create_from_api` → tables → `import_cfg_test_import` → Workflow Type **71** + `restApiDbImportSettingId`. Query/path map field id **`-1`** = current Iteration KEY.

**Prefer when:** bulk staging dump shaped like API JSON; Test Import before Workflow; nested JSON → many tables; Form only for viewing later.

## Shared

- Provider API Operation with sample required.
- Never fake Iteration with Type 42 `VALUES (...)`.
- Type 71 is **live API**, not sample replay.
- After Path A/B is chosen: **call tools** for the next milestone. Never end with “please confirm below” text without `ask_user` — the UI only shows buttons when `ask_user` runs.
