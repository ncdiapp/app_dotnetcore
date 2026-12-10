-- V116: Workflow Agent — today's consolidated migration (was briefly split as V116/V117/V118).
-- Covers:
--   - List→Loop→Detail playbook + plain-language plans (no Path B jargon first)
--   - Unique staging TablePrefix/wrap from ActionCode (no shared PLM___RootObject)
--   - Prefer platform Agent Plan Steps UI; Approve before any write tools
-- Idempotent. Apply with sqlcmd -f 65001.
-- Pair with code: AgentPlanBL.TemplateWorkflowApiListLoopDetail, SharedAgentEngine plan-gate STOP,
-- AppIntergrationSettingBL unique prefix, WorkflowValidator REST_* warnings, wf-contract-7.

SET NOCOUNT ON;

------------------------------------------------------------
-- 1) Tool descriptions
------------------------------------------------------------
IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = N'START HERE. Sectioned Workflow contract. section: overview | importPaths (Path A Call API on Form vs Path B ApiTableImport vs Path C JSON; includes listThenLoopDetail for GetAll+GetDetail) | traps | tools | edges | iteration | types | type. Call overview + importPaths before API import/enrich work.'
    WHERE LibraryKey = N'platform-workflow-config'
      AND ToolName = N'workflow_get_module_and_task_config_guide';

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = N'Validate one saved Workflow: root/edges/types/SQL/bindings/import settings/Batch sources, plus Type 71 query/path param maps (REST_API_PARAM_UNMAPPED, REST_IMPORT_KEY_WITHOUT_ITERATION, REST_IMPORT_DETAIL_WITHOUT_LOOP). Read-only; run after changes.'
    WHERE LibraryKey = N'platform-workflow-config'
      AND ToolName = N'workflow_validate';

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = N'Build a configuration PLAN for ONE Workflow (nothing is written). changesJson ops include create_workflow, add_task (actionType 200|42|49|50|205|44|45|43|59|71; 43/59 need dataTransferSettingId; 71 needs restApiDbImportSettingId + optional queryParamMappingsJson/pathParamMappingsJson where -1 = Iteration KEY), attach_task, attach_external/detach_external, detach, remove_task, reorder, set_edge, set_sql, rename_task, set_binding, add_param/set_param/remove_param, publish_to_menu, upsert_start_trigger. For list+detail APIs: plan BOTH Type 71 tasks + Iteration — never a lone GetDetail. Read section=importPaths (listThenLoopDetail) first. Platform shows Steps UI and waits for Approve before writes.'
    WHERE LibraryKey = N'platform-workflow-config'
      AND ToolName = N'workflow_plan_configuration';

    UPDATE dbo.AppAgentLibraryTool
    SET ToolDescription = N'Create ApiTableImportSetting from an API Operation (sample → mapping → staging tables). Staging TablePrefix defaults to a unique name from the API ActionCode (not shared provider prefix + RootObject). Preview → ask_user → confirmed=true.'
    WHERE LibraryKey = N'platform-data-integration-config'
      AND ToolName = N'import_cfg_create_from_api';
END
GO

------------------------------------------------------------
-- 2) Soften "after Path A/B call tools immediately"
------------------------------------------------------------
IF OBJECT_ID(N'dbo.AppAgentSkillSet', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentSkillSet', N'AgentCode') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'- After the user already chose Path A or Path B (or any decision-gate option): treat that as consent to continue — call the next tools immediately (create Application / propose_schema FULL response / Form / upsert_data_transfer type 4 / Call API 59 / Save / Iteration). Do not stop to rewrite a long architecture summary.',
        N'- After the user already chose Path A or Path B: if list+detail or parameterized bulk import, the platform shows Steps UI first — wait for Approve before any write tools. Otherwise treat Path choice as consent to continue. Do not stop to rewrite a long architecture summary.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%After the user already chose Path A or Path B (or any decision-gate option): treat that as consent to continue — call the next tools immediately%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'- After the user already chose Path A or Path B: if the goal is list+detail (GetAll IDs + GetOne by id) or any parameterized bulk Path B, call ask_user ONE PATH B BUILD PLAN once (Approve/Revise), then execute tools. Otherwise treat Path choice as consent to continue — call the next tools immediately. Do not stop to rewrite a long architecture summary.',
        N'- After the user already chose Path A or Path B: if list+detail or parameterized bulk import, the platform shows Steps UI first — wait for Approve before any write tools. Otherwise treat Path choice as consent to continue. Do not stop to rewrite a long architecture summary.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%if the goal is list+detail (GetAll IDs + GetOne by id) or any parameterized bulk Path B, call ask_user ONE PATH B BUILD PLAN once%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'- Path B (api-table-import-setting): PURE IMPORT. ApiTableImportSetting + Workflow Type 71 (Import Rest setting). Live API → staging tables via SchemaDataSetMapping. TX/Form optional and view-only. Prefer when the goal is bulk dump/staging shaped like the API response; use import_cfg_create_from_api → import_cfg_test_import → add_task 71 with restApiDbImportSettingId; QueryParamMappings field id -1 = current Iteration KEY.',
        N'- Path B (api-table-import-setting): PURE IMPORT. ApiTableImportSetting + Workflow Type 71. Live API → staging. When user gives list/all-IDs API + get-one-by-id API: REQUIRED listThenLoopDetail (Import Setting list + Type 71 list → Iteration KEY → Type 71 detail with {"param":-1}). FORBIDDEN: lone GetDetail Type 71 / Iteration off / referenceid Not mapped. Otherwise: import_cfg_create_from_api → test_import → add_task 71; QueryParamMappings -1 = Iteration KEY. Platform Steps UI + Approve first.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%Path B (api-table-import-setting): PURE IMPORT. ApiTableImportSetting + Workflow Type 71 (Import Rest setting). Live API → staging tables via SchemaDataSetMapping.%';
END
GO

------------------------------------------------------------
-- 3) LIST → LOOP → DETAIL playbook
------------------------------------------------------------
IF OBJECT_ID(N'dbo.AppAgentSkillSet', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentSkillSet', N'AgentCode') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## LIST → LOOP → DETAIL (platform — V116)
When the user supplies a **list/all referenceids API** AND a **get-one-by-id API** (e.g. Material_GetAllR + getMaterial?referenceid=):
0) Platform shows Agent Plan **Steps UI** first — wait for Approve. ✗ Do NOT start api_cfg_* / import_cfg_* / workflow_plan_* before Approve.
1) Provider + BOTH API Operations (+ shared header token such as IntergrationAccessToken).
2) ApiTableImportSetting for the **list** API → import_cfg_ensure_tables → test_import → KEY DataSet/SQL on the id column. If sync fails: **fix** it — do not abandon the list step. Tables uniquely named from ActionCode (not shared RootObject).
3) ApiTableImportSetting for the **detail** API → sync → test_import with one sample id.
4) Workflow tree in ONE workflow_plan_configuration when possible:
   - Type 71 list Import (restApiDbImportSettingId = list setting)
   - Iteration Composition: workflow_config_one_task optionsJson.iteration={enabled:true, sourceType:"dataset", dataSetId, keyFieldName} (or search)
   - Type 71 detail Import with queryParamMappingsJson e.g. {"referenceid":-1} (-1 = Iteration KEY)
5) Optional Transaction Form / Search from import mapping tables **after** the import loop is valid.
✗ FORBIDDEN: only one Type 71 GetDetail task; Iteration Main Loop unchecked; API Parameter Mapping left (Not mapped); claiming done while workflow_validate warns REST_API_PARAM_UNMAPPED / REST_IMPORT_DETAIL_WITHOUT_LOOP / REST_IMPORT_KEY_WITHOUT_ITERATION.
✓ Read workflow_get_module_and_task_config_guide section=importPaths (listThenLoopDetail) and section=iteration before planning.
'
    WHERE AgentCode = N'app-workflow-configurator'
      AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%LIST → LOOP → DETAIL (platform — V116)%');
END
GO

------------------------------------------------------------
-- 4) ONE PATH B BUILD PLAN — plain language (replaces early V116 draft)
------------------------------------------------------------
IF OBJECT_ID(N'dbo.AppAgentSkillSet', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentSkillSet', N'AgentCode') IS NOT NULL
BEGIN
    -- Prefer platform Steps UI; keep this as fallback wording if ask_user plan is needed.
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'## ONE PATH B BUILD PLAN (HITL) (platform — V116)
After Path B is chosen (or clearly implied) AND prerequisites are known (Provider/APIs and whether list+detail applies), call ask_user ONCE with a short structured plan:
1) Path B confirmed
2) Application (if needed)
3) List API + Import Setting (or N/A if single non-parameterized dump)
4) KEY source (DataSet/Search + field) — required when detail API needs id/referenceid
5) Detail API + Import Setting
6) Workflow tree: list Type 71 → Iteration Main Loop → detail Type 71 with param→-1
7) Optional later: Transaction Form from import tables
Options: Approve plan / Revise (free text). After Approve: execute without re-asking Path A vs B; prefer ONE workflow_plan_configuration for the full tree then ONE workflow_apply_configuration_plan.
Do NOT jump to create_workflow + a single add_task 71 GetDetail before this plan when list+detail APIs were provided.',
        N'## ONE PATH B BUILD PLAN (HITL) (platform — V116)
Prefer the platform Agent Plan **Steps UI** (Approve before any writes). If you must ask_user a text plan, use business sentences only:
1) How we will import (bulk tables; mention Path B only as optional short label after plain words)
2) Which APP application (real name — do not guess Profile Data Management for PLM materials)
3) Load the ID/list API into its own uniquely named tables (or N/A if a single dump API)
4) Loop key column (plain name, e.g. product reference id)
5) Load each detail record by that key
6) Automation: first load all IDs, then loop and load details for each id
7) Optional later: screens to browse imported data
✗ Do not lead with Setting # / DataSet # / Type 71 / referenceid=-1. Those belong in tools after Approve.
After Approve: execute without re-asking the style choice; prefer ONE workflow_plan_configuration for the full tree then ONE apply.
Do NOT jump to a single detail-only import task when the user gave list+detail APIs.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%## ONE PATH B BUILD PLAN (HITL) (platform — V116)
After Path B is chosen%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'## ONE PATH B BUILD PLAN (HITL) (platform — V116+V117)',
        N'## ONE PATH B BUILD PLAN (HITL) (platform — V116)')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%## ONE PATH B BUILD PLAN (HITL) (platform — V116+V117)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## ONE PATH B BUILD PLAN (HITL) (platform — V116)
Prefer the platform Agent Plan **Steps UI** (Approve before any writes). If you must ask_user a text plan, use business sentences only:
1) How we will import (bulk tables; mention Path B only as optional short label after plain words)
2) Which APP application (real name — do not guess Profile Data Management for PLM materials)
3) Load the ID/list API into its own uniquely named tables (or N/A if a single dump API)
4) Loop key column (plain name, e.g. product reference id)
5) Load each detail record by that key
6) Automation: first load all IDs, then loop and load details for each id
7) Optional later: screens to browse imported data
✗ Do not lead with Setting # / DataSet # / Type 71 / referenceid=-1. Those belong in tools after Approve.
After Approve: execute without re-asking the style choice; prefer ONE workflow_plan_configuration for the full tree then ONE apply.
Do NOT jump to a single detail-only import task when the user gave list+detail APIs.
'
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt NOT LIKE N'%## ONE PATH B BUILD PLAN (HITL) (platform — V116)%';
END
GO

------------------------------------------------------------
-- 5) Plain-language + unique staging + Steps UI (merged from former V117/V118)
------------------------------------------------------------
IF OBJECT_ID(N'dbo.AppAgentSkillSet', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentSkillSet', N'AgentCode') IS NOT NULL
BEGIN
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(SystemPrompt,
        N'## PLAIN-LANGUAGE IMPORT PLAN (platform — V117)',
        N'## PLAIN-LANGUAGE IMPORT PLAN (platform — V116)')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%## PLAIN-LANGUAGE IMPORT PLAN (platform — V117)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## PLAIN-LANGUAGE IMPORT PLAN (platform — V116)
Users are business operators, not developers. When you ask_user to choose an approach or approve a plan:
✗ FORBIDDEN in the user-visible question/plan: leading with "Path A" / "Path B" / "Path C" before those terms were explained; "Type 71"; "Import Setting #9"; "DataSet #2068"; "queryParamMappingsJson"; "referenceid = -1" as the only explanation; DTO/field dumps.
✓ FIRST explain the two styles in plain words (then optional short labels):
  - Style 1 — Business form: keep data on editable APP forms; call the API to fill/update form fields; good when people will open and edit records.
  - Style 2 — Bulk table import: pull API JSON into database staging tables (for volume / nightly load); forms can be added later to browse.
✓ Prefer platform Agent Plan Steps UI; wait for Approve before write tools.
✓ Internal tool args may still use Path B / Type 71 / field id -1 — never paste those as the main user-facing plan text.
'
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt NOT LIKE N'%PLAIN-LANGUAGE IMPORT PLAN (platform — V116)%'
      AND SystemPrompt NOT LIKE N'%PLAIN-LANGUAGE IMPORT PLAN (platform — V117)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(SystemPrompt,
        N'## UNIQUE STAGING TABLE NAMES (platform — V117)',
        N'## UNIQUE STAGING TABLE NAMES (platform — V116)')
    WHERE AgentCode IN (N'app-workflow-configurator', N'app-import-configurator')
      AND SystemPrompt LIKE N'%## UNIQUE STAGING TABLE NAMES (platform — V117)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## UNIQUE STAGING TABLE NAMES (platform — V116)
Top-level JSON arrays used to wrap as RootObject under a shared provider TablePrefix (e.g. PLM___RootObject). That COLLIDES when a second PLM array API is imported.
✓ Platform now defaults ApiTableImportSetting TablePrefix (and array wrap node) from the API ActionCode — e.g. PLM_Material_GetAllR___… not PLM___RootObject.
✓ When creating/reviewing Import Settings: verify GeneratedTableNameList is unique per API. If you still see …___RootObject under a short shared prefix (PLM / JsonImport), rename via mapping patch / TablePrefix before Sync.
✗ FORBIDDEN: reuse one RootObject / Anonymous staging table for multiple different APIs.
'
    WHERE AgentCode IN (N'app-workflow-configurator', N'app-import-configurator')
      AND SystemPrompt NOT LIKE N'%UNIQUE STAGING TABLE NAMES (platform — V116)%'
      AND SystemPrompt NOT LIKE N'%UNIQUE STAGING TABLE NAMES (platform — V117)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(SystemPrompt,
        N'## AGENT PLAN STEPS UI (platform — V118)',
        N'## AGENT PLAN STEPS UI (platform — V116)')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%## AGENT PLAN STEPS UI (platform — V118)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## AGENT PLAN STEPS UI (platform — V116)
When the platform shows the multi-step **agent plan** card UI (Step 1 / Step 2 … Done / Current) for list→loop→detail or live import:
✓ Wait for Approve before any write tools. Then follow Current step; keep explanations short and business-facing.
✗ FORBIDDEN: start api_cfg_* / import_cfg_* / workflow_plan_* before Approve.
✗ FORBIDDEN after Steps Approve: second ask_user ""Approve Plan & Start Import"" / proposed Path B / Style 2 paragraph plan — platform returns PLAN_ALREADY_APPROVED; immediately call workflow_plan_configuration / apply and continue (do not stop).
If the user clicks Stay / Revise: wait for their notes — do not dump DTO formulas or keep building.
Internal tools may still use Path B / Type 71 / field id -1 after Approve.
'
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt NOT LIKE N'%AGENT PLAN STEPS UI (platform — V116)%'
      AND SystemPrompt NOT LIKE N'%AGENT PLAN STEPS UI (platform — V118)%';

    -- Refresh already-applied V116 Steps block with PLAN_ALREADY_APPROVED guidance
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'✗ FORBIDDEN: replace that UI with a second ask_user titled ""Proposed Path B"" / Type 71 / Setting # checklist in the same turn.
✗ FORBIDDEN: invent a parallel text-only plan when the Steps card is already visible.
If the user clicks Revise / Stay: update the plan in plain language, then re-emit or wait — do not dump DTO formulas.',
        N'✗ FORBIDDEN after Steps Approve: second ask_user ""Approve Plan & Start Import"" / proposed Path B / Style 2 paragraph plan — platform returns PLAN_ALREADY_APPROVED; immediately call workflow_plan_configuration / apply and continue (do not stop).
✗ FORBIDDEN: invent a parallel text-only plan when the Steps card is already visible.
If the user clicks Revise / Stay: update the plan in plain language, then re-emit or wait — do not dump DTO formulas.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%replace that UI with a second ask_user titled ""Proposed Path B""%'
      AND SystemPrompt NOT LIKE N'%PLAN_ALREADY_APPROVED%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = REPLACE(
        SystemPrompt,
        N'✗ FORBIDDEN: replace Steps UI with a second ask_user titled "Proposed Path B" / Type 71 / Setting # checklist.
If the user clicks Stay / Revise: wait for their notes — do not dump DTO formulas or keep building.',
        N'✗ FORBIDDEN after Steps Approve: second ask_user "Approve Plan & Start Import" / proposed Path B / Style 2 paragraph plan — platform returns PLAN_ALREADY_APPROVED; immediately call workflow_plan_configuration / apply and continue (do not stop).
If the user clicks Stay / Revise: wait for their notes — do not dump DTO formulas or keep building.')
    WHERE AgentCode = N'app-workflow-configurator'
      AND SystemPrompt LIKE N'%replace Steps UI with a second ask_user titled "Proposed Path B"%'
      AND SystemPrompt NOT LIKE N'%PLAN_ALREADY_APPROVED%';

    -- API Import Setting: same Open Editor vs Auto-suggest GATE as JSON (platform-enforced)
    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## API IMPORT MAPPING UI GATE (platform — V116)
After import_cfg_create_from_api (and before silent mapping):
✓ Platform asks Open Import Setting Editor vs Auto-suggest — same as JSON Import Setting.
✓ Open Editor → user reviews/corrects tables & columns in the left UI; propose_mapping shows plans; wait for pick before apply.
✓ Auto-suggest → then propose_mapping may auto-apply.
✗ FORBIDDEN: invent/apply API Import ProcessMode/columns/tables behind the user without that GATE.
'
    WHERE AgentCode = N'app-import-configurator'
      AND SystemPrompt NOT LIKE N'%API IMPORT MAPPING UI GATE (platform — V116)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## LIVE API SAMPLE + NO STYLE RE-ASK (platform — V116)
After Agent Plan Steps Approve for list→loop→detail:
✗ FORBIDDEN ask_user Style 1 vs Style 2 / Path A vs B again — continue tools.
✓ After api_cfg_upsert_api: REQUIRED api_cfg_capture_sample (live GET) before import_cfg_create_from_api.
✗ FORBIDDEN: invent JsonSampleData / fake response JSON in upsert.
✓ Open Import Setting Editor GATE: UI must open; wait for mapping plan confirm before apply/ensure_tables.
'
    WHERE AgentCode IN (N'app-workflow-configurator', N'app-import-configurator')
      AND SystemPrompt NOT LIKE N'%LIVE API SAMPLE + NO STYLE RE-ASK (platform — V116)%';

    UPDATE dbo.AppAgentSkillSet
    SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## REUSE EXISTING API (platform — V116)
Before api_cfg_upsert_api CREATE: list existing APIs (same provider / URL / ActionCode).
✓ Platform asks Reuse vs Create new when a match exists — prefer Reuse; do not invent duplicates.
✗ FORBIDDEN: create another ApiOperation with the same http(s) URL when one already exists unless the user chose Create new.
'
    WHERE AgentCode IN (N'app-workflow-configurator', N'app-api-configurator', N'app-import-configurator')
      AND SystemPrompt NOT LIKE N'%REUSE EXISTING API (platform — V116)%';
END
GO
