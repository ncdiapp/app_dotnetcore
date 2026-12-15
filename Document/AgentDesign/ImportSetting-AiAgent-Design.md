# Import Setting Configurator Agent — Design

**Status:** Implemented (SkillSet + library tools + Import Setting Configurator dock + Workflow 66/76 plan bind).  
**Date:** 2026-12-07  
**Migration:** `AppAI.Web/Migrations/V109__Workflow_ImportSetting_Consolidated_xhu.sql` (Import Setting / hand-off section; extends DualPath `platform-data-integration-config`; also Interactive Specialist↔Specialist hand-off)  
**Related:** [Workflow-Agent-Design.md](./Workflow-Agent-Design.md), [ApiProvider-AiAgent-Design.md](./ApiProvider-AiAgent-Design.md), [SharedAgentEngine-Architecture.md](./SharedAgentEngine-Architecture.md), [ToolNameConvention-ProviderLimits.md](./ToolNameConvention-ProviderLimits.md)  
**UI surfaces:** JSON File Import / REST API Import editors & list pages; Excel Table Import editor & list; Agent Management (listed).

---

## 0. Dependency / revisit gate

| # | Gate | Status |
|---|------|--------|
| 1 | Form / API Provider Configurator patterns (`ask_user` / `confirmed` / `dryRun`, dock + HostContext, `Ensure*Chat`) accepted | Passed |
| 2 | Import BL exists: `AppIntergrationSettingBL`, `DataExchangeSettingBL`, `JsonSchemaBL`, `AppDatabaseTableImportBL` — no new persistence layer | Passed |
| 3 | V100 already seeded `platform-data-integration-config` + API Path B `import_cfg_*` for Workflow | Passed |
| 4 | Product lock: **dedicated** Import Setting agent (not only Workflow); **summary-only** mapping tools (never dump multi-MB `SchemaDataSetMapping`) | Passed (2026-12-07) |
| 5 | Aggregate To Parent writes `RollUpToParentNodeName` (UI + BL fixed) | Passed |

---

## 1. Why

Users configure table imports today via Import Setting UI:

| Surface | MappingInternalCode / model | Job |
|---------|------------------------------|-----|
| JSON File Import | `JsonFileTableImportSetting` | Sample JSON → `SchemaDataSetMapping` → staging tables → file/folder import |
| REST API Import (Path B) | `ApiTableImportSetting` | API Operation sample → same mapping model → live API → staging |
| Excel Import | `AppDataSet` + `TableImportSettingDto` | Sheet columns → target tables |

**Workflow Agent** already used Path B tools (`import_cfg_create_from_api` / `ensure_tables` / `test_import`) and Type **71**. It could **not**:

- Co-design JSON Import Settings from a file without opening Workflow
- Negotiate table split (CreateTable vs Aggregate vs Ignore) over a complex JSON tree
- Read mapping without pulling **multi-MB** `SchemaDataSetMapping` into the tool result (e.g. Setting 58 ~8.4MB)
- Bind Workflow Type **66 / 76** from a plan

We need a specialist that owns **Import Setting configuration** (analyze → propose → patch → ensure/test/drop), while Workflow continues to **bind** finished settings (66 / 71 / 76).

### Reference case (verified)

**TenantDB_PLMDOD** Setting `58` `AllfolderllList_Simple_json_4983`:

- Prefix `JsonImportT2`; sample ~39KB; mapping ~8.4MB
- Staging: `JsonImportT2___profiles` (incl. `deceased___*` rollup), `___images`, `___condolences`, `___eventDetails`
- Commercial split = **1 entity root + array child tables + object Aggregate** — not a table per nested object

---

## 2. Goal / Non-goals

### Goal

Managed SkillSet **Import Setting Configurator Agent** (`app-import-configurator`) that can:

1. **Create** JSON / API Import Settings from sample file, pasted sample, or API Operation
2. **Analyze** sample JSON into a compact tree with suggested `ProcessMode`
3. **Propose / apply** mapping patches (CreateTable / Aggregate / Ignore / Serialize) with HITL
4. **Ensure / force-drop / drop / test** staging tables (JSON path/folder; API query/path)
5. Optionally **open** the editor host or hand off `settingParameterId` for Workflow Types 66 / 71 / 76
6. Phase 2: list / get / test **Excel** Import Settings (shape-aligned tools)

### Non-goals

- Replacing Import Setting screens (parallel Configurator dock only)
- Dumping full `SchemaDataSetMapping` into chat / tool results
- Storing multi-MB production files in `JsonSampleData` (sample stays small; bulk via `filePath` / `folderPath`)
- Owning Workflow tree edits (that remains `app-workflow-configurator`; this agent returns ids + “next: add_task …”)
- Building a second mapping engine (tools call existing BL only)

---

## 3. Locked decisions (2026-12-07)

| # | Topic | Decision |
|---|--------|----------|
| 1 | Agent count | **Dedicated** SkillSet `app-import-configurator` — not only Workflow |
| 2 | Library | **Reuse & extend** `platform-data-integration-config` (Workflow stays subscribed) |
| 3 | Phase 1 | **JSON + API** share `SchemaDataSetMapping` / node `ProcessMode` |
| 4 | Phase 2 | **Excel** parallel tools (`import_cfg_*_excel_*` / list-get-test); different BL |
| 5 | Result size | **Summary only** — `get_mapping_summary` / `analyze_sample` / `list_staging_tables`; never return full mapping JSON |
| 6 | Write model | Preview → `ask_user` → `confirmed=true` (`dryRun` supported). Drop / forceDrop / live test = NeedsConfirm |
| 7 | Aggregate | `apply_mapping_patch` **must** set `RollUpToParentNodeName` when ProcessMode = Aggregate (2) |
| 8 | Host | Dock on editors + list pages; HostContext optional; headless OK (return `settingParameterId` + tables) |
| 9 | Menu | **Listed** under AI Agent / Agent Management (`AgentUi=1`) |
| 10 | Workflow bind | JSON → Type **66 / 76** + `jsonImportSettingId`; API → Type **71** + `restApiDbImportSettingId` |
| 11 | Chat key | `import-config:{userId}:{scope}` via `EnsureImportConfigChat` |
| 12 | MaxToolResultChars | SkillSet **8000** (same class as other configurators) |

---

## 4. Naming

| Field | Value |
|-------|--------|
| Display name | Import Setting Configurator Agent |
| AgentCode / SkillKey | `app-import-configurator` |
| LibraryKey | `platform-data-integration-config` |
| Plugin | `ApiTableImportConfigPlugin` |
| Helpers | `ImportSettingConfigBL`, `ImportConfigConstants` |
| Ensure chat | `POST …/EnsureImportConfigChat` `{ Scope }` |
| Frontend dock | `ImportConfiguratorDock` / `ImportConfiguratorLayout` |
| Tool prefix | `import_cfg_*` (+ host `request_import_setting_reload`) |

**Scopes (examples):** `import:json:58`, `import:api:123`, `import:list:json`, `import:list:api`, `import:list:excel`, `import:new:json`, `import:excel:9`.

---

## 5. Data model (agent must match UI / BL)

### 5.1 JSON / API Import Setting

```
AppIntergrationSettingParameter
  MappingInternalCode =
      JsonFileTableImportSetting  |  ApiTableImportSetting
  ActionCode, TablePrefix, DataSourceId
  JsonSampleData                  ← keep SMALL (JSON file AI sample ≤500 KB; Excel AI sample ≤500 KB; API unchanged)
  SchemaDataSetMapping            ← can be multi-MB; agent NEVER returns raw
        NodeSettingDtoList[]
          NodeName, ProcessMode, MappingToTableName
          RollUpToParentNodeName  ← required when Aggregate (2)
          Properties[] (IsCreateColumn, IsLogicalKey, …)
        GeneratedTableNameList    ← e.g. JsonImportT2___profiles
```

| ProcessMode | Name | Typical use |
|-------------|------|-------------|
| 0 | Ignore | Decorative / rare nodes |
| 1 | CreateTable | Root entity; array-of-object children |
| 2 | AggregateToParent (RollUp) | Scalar-heavy nested object → parent columns (`child___prop`) |
| 3 | SerializeToParent | Rare; blob into parent |
| 4 | MapToExistingTable | Import onto existing tables |

Physical table name ≈ `{TablePrefix}___{MappingToTableName}`.

### 5.2 Excel Import Setting

`AppDataSet` (`UsageType` Excel table import) + `OtherSettingsDto.TableImportSettingDto` (tables / column maps). Tools summarize tables; do not dump full diagrams.

---

## 6. Architecture

```
┌─────────────────────────────────────────────────────────────┐
│ Import Setting UI (human)                                   │
│  JSON / API editors & lists · Excel editor & list           │
└─────────────────────────────────────────────────────────────┘
         │ parallel Configurator dock
         ▼
┌─────────────────────────────────────────────────────────────┐
│ app-import-configurator                                     │
│  └─ platform-data-integration-config  (import_cfg_*)        │
│  └─ hitl ask_user                                           │
│  └─ host: request_import_setting_reload / import_cfg_open   │
└─────────────────────────────────────────────────────────────┘
         │ delivers settingParameterId
         ▼
┌─────────────────────────────────────────────────────────────┐
│ app-workflow-configurator (also subscribed to same library) │
│  Path B: Type 71 + restApiDbImportSettingId                 │
│  Path C: Type 66/76 + jsonImportSettingId (+ filePath)      │
└─────────────────────────────────────────────────────────────┘
```

```mermaid
flowchart LR
  user[User]
  dock[ImportConfiguratorDock]
  agent[app-import-configurator]
  tools[platform-data-integration-config]
  bl[AppIntergrationSettingBL / DataExchangeSettingBL / AppDatabaseTableImportBL]
  db[(Staging / target tables)]
  wf[Workflow Agent 66/71/76]

  user --> dock --> agent --> tools --> bl --> db
  tools -.-> wf
```

| Agent / library | Job |
|-----------------|-----|
| `app-import-configurator` | Create / map / ensure / test Import Settings |
| `platform-data-integration-config` | Shared BuiltIn tools (Import + Workflow) |
| `app-workflow-configurator` | Bind finished settings into Workflow tasks |

---

## 7. HostContext

```json
{
  "surface": "import-setting",
  "mode": "import-configurator",
  "kind": "json | api | excel",
  "settingParameterId": 58,
  "dataSetId": 9,
  "actionCode": "AllfolderllList_Simple_json_4983",
  "dataSourceId": 12,
  "tablePrefix": "JsonImportT2"
}
```

- Prefer HostContext ids when present; mutate tools still accept explicit `settingParameterId` / `dataSetId`.
- Headless / New Chat: same tools; agent need not open UI; return working id + table list.
- After durable writes in dock: call **`request_import_setting_reload`** once.

---

## 8. Tools (`platform-data-integration-config`)

HITL on every durable write: **Preview → `ask_user` → `confirmed=true`**.

### 8.1 Discover / analyze (read-only)

| ToolName | Purpose |
|----------|---------|
| `import_cfg_list_settings` | `kind=api\|json`; summaries only |
| `import_cfg_list_api_table_settings` | Alias → kind=api (V100 compat) |
| `import_cfg_get_setting` / `import_cfg_get_api_table_setting` | Compact detail; **no** full mapping |
| `import_cfg_analyze_sample` | Tree + suggested ProcessMode from setting / apiOperation / sampleJson |
| `import_cfg_get_mapping_summary` | `nodes[{node,processMode,table,logicalKeys,createColCount}]`; `node=` for columns |
| `import_cfg_list_staging_tables` | Generated names + row counts |
| `import_cfg_preview_table_columns` | INFORMATION_SCHEMA columns (verify Aggregate) |

### 8.2 Create / patch (write)

| ToolName | Purpose |
|----------|---------|
| `import_cfg_create_from_api` | ApiTableImportSetting from API Operation |
| `import_cfg_pick_json_sample` | Host File Management picker: **Upload** (kept in File MGT; default folder + Change folder) or **Select existing**. Pass `suggestedPath` only when user typed an absolute path (server-disk may skip dialog). **Never** ask to paste JSON |
| `import_cfg_create_from_json_file` | JsonFileTableImportSetting from `fileId` (preferred), server `localFilePath`, or `sampleJson` |
| `import_cfg_propose_mapping` | Patch proposal (lean/full preference); read-only |
| `import_cfg_apply_mapping_patch` | Apply patches + optional `tablePrefix`; sets `RollUpToParentNodeName` |
| `import_cfg_reset_from_sample` | UI “Reset To Default Mapping” |
| `import_cfg_update_sample` | Replace `JsonSampleData` (keep small; does not auto-reset mapping) |

### 8.3 Lifecycle

| ToolName | Purpose |
|----------|---------|
| `import_cfg_ensure_tables` | Create/alter; `forceDrop=true` → recreate |
| `import_cfg_drop_staging_tables` | DROP GeneratedTableNameList |
| `import_cfg_test_import` | API: query/path JSON; JSON: sample / `filePath` / `folderPath` |
| `import_cfg_open` | Host: open editor tab |
| `request_import_setting_reload` | Host: reload editor after agent writes |

### 8.4 Excel Phase 2

| ToolName | Purpose |
|----------|---------|
| `import_cfg_list_excel_settings` | List DataSet import settings |
| `import_cfg_get_excel_setting` | Table summary by `dataSetId` |
| `import_cfg_test_excel_import` | Import from `filePath` (HITL) |

---

## 9. Skill playbook (SystemPrompt)

0. Need a new JSON sample → **`import_cfg_pick_json_sample()`** (no path → open upload now) → **`create_from_json_file(fileId)`**. Absolute path only if user already typed one. Never enumerate existing Import Settings as ask_user options. Do not ask to paste.
1. After create: brief structure note only (no multi-plan dump yet).
2. **Gate (exactly 2 options)** when `mode=list`: **A) Open Import Setting Editor** · **B) Auto-suggest mapping here**.
3A. **A** → **`import_cfg_open`** (same chat) → **`propose_mapping`** → `ask_user` with 2–3 best node-named plans + final **configure myself in the editor**.
3B. **B** (or already `mode=editor`) → **`propose_mapping`** → `ask_user` with 2–3 best plans only (no Open-editor); in editor last may be configure-myself in left pane.
4. **`apply_mapping_patch`** → **`ensure_tables`** → **`test_import`**.
5. Optional Workflow bind (66/76 / 71).
6. **`request_import_setting_reload`** when already in the editor after durable writes.

Headless delivery (no UI) remains valid; editor is for visual ProcessMode/column review, not a prerequisite to create.

---

## 10. Workflow handoff

| Path | Setting type | Workflow ActionType | Plan fields |
|------|--------------|---------------------|-------------|
| Path B | `ApiTableImportSetting` | **71** Import Rest | `restApiDbImportSettingId`, optional query/path mappings (`-1` = Iteration KEY) |
| Path C | `JsonFileTableImportSetting` | **66** Import JSON | `jsonImportSettingId`, optional `filePath` |
| Path C multi | same | **76** Import Multi JSON | `jsonImportSettingId` (+ folder flags via `workflow_config_one_task`) |
| Excel | Excel DataSet | **67 / 77** | Existing validator; create-from-plan optional later |

`workflow_get_module_and_task_config_guide` **section=importPaths** documents Path A (Form Call API), Path B, and Path C.

Contract / applier: `WorkflowContractCatalog` + `WorkflowChangeSet` (`CreatableActionTypes` includes 66/76; `JsonFileTableImportSettingExists` resolver).

### 10.1 Flow tree / agent plan (Generic ↔ specialists)

Treat the original user request as the **agent plan** (`AgentPlan` / `AgentPlanStep`). Each Specialist is one **branch**.

**Roles (critical):**
- **Import Setting Configurator** = sample → mapping → staging tables (structure prep). Not production/live bulk load.
- **Workflow Agent** = live JSON/Excel/API import via Import-type tasks (≈66/76/71). Owns trunks like “sample → configs → import live data (+ Forms)”.
- Preferred shape: Workflow creates Import task → hand off Import Setting for mapping/staging → `returnToCaller` → bind setting → optional App Builder Forms.

1. Multi-step asks: General shows an **agent plan card** (`agent_plan` OnStep + `approve_agent_plan` ask_user; legacy `trunk_plan` / `approve_trunk_plan` still read) before Specialist Hand-off; Approve then offers Step 1 only.
2. Live-import intents: Step 1 is **Workflow** (`workflow_owned_live_import`); any other Specialist is redirected to Workflow with the same plan HITL (not only Generic).
3. Handoff `seedGoal` must keep the **full** trunk wording (never replace with the specialist skill blurb).
4. Specialist finishes its branch, then `propose_specialist_handoff(returnToCaller=true)` so the **caller** resumes; caller advances persisted `trunkPlan`.
5. Never invent the next branch on a leaf. Never hand off to App Builder for Import pick/create/mapping failures.

Prompt: `V110 BRANCH RETURN TO CALLER` / `V112_Workflow_Agent_Update` / `V113`. Tool: `returnToCaller`. Helpers: `AgentPlanBL` / `AgentPlanRuntimeBL`.

---

## 11. Frontend hosts

| Host | Scope pattern | kind |
|------|---------------|------|
| `RestApiImportEditor` | `import:json:{id}` / `import:api:{id}` | json \| api |
| `JsonFileTableImportManagement` | `import:list:json` | json |
| `RestApiImportManagement` | `import:list:api` | api |
| `ExcelTableImportEditor` | `import:excel:{dataSetId}` | excel |
| `ExcelDataImportManagement` | `import:list:excel` | excel |

Files: `AppReact/src/components/aiskill/ImportConfiguratorDock.tsx`, `ImportConfiguratorLayout.tsx`.  
API: `genericAgentSvc.EnsureImportConfigChat(scope)`.

List pages default dock **closed** (`defaultOpen={false}`); editors default **open** when AI is configured.

---

## 12. Key code map

| Area | Path |
|------|------|
| Constants | `APP.BL/AIAgent/GenericAgent/ImportConfigConstants.cs` |
| Summary / patch BL | `APP.BL/AIAgent/GenericAgent/ApiProvider/ImportSettingConfigBL.cs` |
| Tools | `APP.BL/AIAgent/GenericAgent/Plugins/ApiTableImportConfigPlugin.cs` |
| Ensure session | `AppGenericAgentSessionBL.EnsureImportConfigSession` |
| Ensure chat API | `SharedAgentController.EnsureImportConfigChat` |
| Seed | `AppAI.Web/Migrations/V109__Workflow_ImportSetting_Consolidated_xhu.sql` (Import Setting section) |
| Workflow 66/76 | `WorkflowChangeSet.cs`, `WorkflowContractCatalog.cs` (importPaths Path C) |

---

## 13. Acceptance criteria

| # | Criterion |
|---|-----------|
| 1 | V107 seeds SkillSet + tools; Import + Workflow subscribed to `platform-data-integration-config` |
| 2 | On Setting 58-class data: `get_mapping_summary` / `list_staging_tables` name ~4 tables and Aggregate rollup columns **without** returning full mapping |
| 3 | `apply_mapping_patch` with ProcessMode=2 persists `RollUpToParentNodeName`; ensure + preview columns shows `parent___child` style fields |
| 4 | `create_from_json_file` + test via `filePath`/`folderPath` works; sample remains small |
| 5 | Dock opens on JSON/API/Excel editors; `request_import_setting_reload` reloads host |
| 6 | Workflow plan can `add_task` 66/76 with valid `jsonImportSettingId`; 71 unchanged |

---

## 14. Risks & constraints

| Risk | Mitigation |
|------|------------|
| Mapping multi-MB blows MaxToolResultChars | Forbid raw mapping in results; node-scoped summaries |
| Agent pastes 50MB into sample | Cap analyze/update sample (~500KB); bulk via path/folder |
| Destructive drop/recreate | NeedsConfirm; clear preview table list |
| Aggregate without parent path | Patch helper always derives/writes `RollUpToParentNodeName` |
| Excel richer than list/get/test | Phase 2 MVP; expand create/mapping tools later if needed |

---

## 15. Changelog

| Date | Note |
|------|------|
| 2026-12-07 | Initial design + implementation: dedicated agent, summary tools, JSON/API write path, docks, Workflow 66/76 + importPaths Path C, Excel Phase 2 list/get/test, V107 seed. |
| 2026-12-07 | `import_cfg_pick_json_sample` host upload; create supports `localFilePath`; prompt forbids paste-for-file. |
| 2026-12-07 | Richer mapping ask_user (node tree); `import_cfg_open` continues chat via `continueChatKey` into Import Setting Editor. |
| 2026-12-07 | `pick_json_sample(suggestedPath)`: server-disk skip upload; else picker with file-name hint (no browser auto-fill of file input). |
| 2026-12-07 | HostContext `mode=editor` + `editorAlreadyOpen`; no “open editor” ask_user option when already in editor; `import_cfg_open` no-ops if same setting open. |
| 2026-12-07 | Two-step UX: gate Open-editor vs Auto-suggest (2 options); mapping plans only after choice; editor path continues chat then plans + configure-myself. |
| 2026-12-07 | Create confirm: omit Table Prefix in ask_user; confirm label = Confirm & Start Creating Import Setting. |
| 2026-12-07 | After create on list: `request_import_setting_reload` refreshes management list immediately (no confirm wait). |
| 2026-12-07 | Editor open handoff: sessionStorage + `currentChatSessionKey` backup; auto-continue mapping ask; `localFilePath` create sets Original File (`ExternalFieldName`). |
| 2026-12-07 | After user picks mapping plan: `apply_mapping_patch(confirmed=true)` immediately — no second Confirm Mapping Patches. |
| 2026-12-07 | `apply_mapping_patch` saves via `SaveAppIntergrationSettingParameterExDto` (keeps HierachyNodeNameList); old UpdateSchemaMapping path wiped the JSON tree. |
| 2026-12-08 | Handoff keeps Original user request / trunk plan verbatim (`CreateHandoffAsync`). |
| 2026-12-08 | Flow tree: after any Specialist branch, `propose_specialist_handoff(returnToCaller=true)` resumes the caller (incl. General) to continue the trunk. `V110 BRANCH RETURN TO CALLER`. |
| 2026-12-08 | Multi-step: agent plan HITL before Step-1 Hand-off (`AgentPlanBL` + `agent_plan` UI card; legacy `trunkPlan`/`trunk_plan` still read); return advances persisted `agentPlan`. |
| 2026-12-14 | Platform continue after Return (`platformContinue` + `TryForceContinueAfterReturnAsync`); sticky Plan Rail + Resume; shell-first Workflow plan; 71 may omit `restApiDbImportSettingId` at scaffold. See `Workflow-Agent-Plan-Continue-UX.md`. |
| 2026-12-08 | Live import trunk: Workflow owns sample→live load; Import Setting is mapping/staging branch only (`V112_Workflow_Agent_Update_xhu.sql`, scoring + plan templates). |
