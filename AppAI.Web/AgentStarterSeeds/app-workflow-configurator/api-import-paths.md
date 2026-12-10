# API paths for Workflow Agent — Path A vs Path B

Read `workflow_get_module_and_task_config_guide` **section=importPaths** first. Then `ask_user` unless the user already chose.

## Talking to the user (required)

- Explain **two styles in plain language first** before saying "Path A/B".
  - Style 1 — Business forms: API fills editable APP forms.
  - Style 2 — Bulk table import: API JSON → staging tables (volume / nightly); screens later.
- Plan cards must read like a business checklist (what runs first, what loops, which key). Never lead with Type 71 / Setting #9 / DataSet #2068 / `referenceid=-1`.
- Staging tables: each API gets its own TablePrefix/wrap from ActionCode — **never** shared `PLM___RootObject` for every array API.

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

## List → Loop → Detail (REQUIRED when user gives both APIs)

When the user provides **(1) list/all IDs API** and **(2) get-one-by-id API** (e.g. `Material_GetAllR` + `getMaterial?referenceid=`):

| Step | What to build |
|------|----------------|
| 1 | Provider + both API Operations (+ shared header token) |
| 2 | Import Setting for **list** API → `ensure_tables` → test import → KEY DataSet/SQL on the id column |
| 3 | Import Setting for **detail** API → sync → test with one sample id |
| 4 | `ask_user` **ONE PATH B BUILD PLAN** (Approve/Revise) — Path alone is not enough |
| 5 | Workflow: Type **71** list Import → **Iteration Main Loop** (KEY=id) → Type **71** detail Import with e.g. `queryParamMappingsJson: {"referenceid":-1}` |
| 6 | Optional Transaction Form / Search from import mapping tables (after import works) |

**FORBIDDEN**

- Lone GetDetail Type 71 with Iteration unchecked
- `referenceid` left **(Not mapped)**
- Creating only the detail Import Setting / task and abandoning GetAllR after a sync hiccup — **fix** list sync, do not drop the list step
- Claiming “done” when `workflow_validate` still reports `REST_API_PARAM_UNMAPPED` or `REST_IMPORT_DETAIL_WITHOUT_LOOP`

## Shared

- Provider API Operation with sample required.
- Never fake Iteration with Type 42 `VALUES (...)`.
- Type 71 is **live API**, not sample replay.
- After Path A/B is chosen: if list+detail (or parameterized bulk Path B), call `ask_user` **ONE PATH B BUILD PLAN** once, then tools. Otherwise call tools for the next milestone. Never end with “please confirm below” text without `ask_user` — the UI only shows buttons when `ask_user` runs.
