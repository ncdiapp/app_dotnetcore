-- V113_Workflow_Agent_Plan_Steps_xhu.sql
-- Today's Workflow / Import Agent SQL (plan-driven AgentPlan steps + Import hardening).
-- Covers:
--   - Agent plan naming (trunk plan → agent plan) in SystemPrompt / tool text
--   - Plan-driven next after bind+FilePath / Specialist return (no hard-wired App Builder)
--   - Import: no invented sample schema; sample→create→mapping before returnToCaller
--   - Auto bind / auto FilePath / publish menu; Auto-suggest finish (no extra Confirm/Apply)
-- Formerly drafted as V113_ImportSetting_NoInventedSample_xhu.sql (same V113 version).

SET NOCOUNT ON;

/* ── Tool descriptions: refuse sampleJson invent path ─────────────────────── */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create JsonFileTableImportSetting from fileId (REQUIRED after import_cfg_pick_json_sample) OR localFilePath on the APP server. FORBIDDEN: sampleJson / invented JSON / model-authored fields — schema must come from a real user file. AI sample hard limit: 500 KB. After pick_json_sample the user already chose the file — CREATE immediately (no Confirm card). dryRun=true for preview only. Do NOT ask_user Confirm & Start Creating.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_create_from_json_file';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Replace JsonSampleData from fileId (required for JSON File Import Setting) or sampleJson (API Import Setting only). JSON File: pick_json_sample then update_sample(fileId) — never invent/paste sampleJson. Preview → ask_user → confirmed=true.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_update_sample';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Resolve a JSON sample for create_from_json_file. Call with NO suggestedPath to open File MGT (Upload or Select). Pass suggestedPath only when the user already typed an absolute path. Do NOT invent sample JSON. Then create_from_json_file(fileId or localFilePath).'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_pick_json_sample';

/* ── Import Setting Agent: never invent sample schema ─────────────────────── */
-- Refresh older V113 draft of this block if already applied
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'## NO INVENTED SAMPLE (platform — V113)
For a NEW JsonFileTableImportSetting (or replacing JSON File sample):
1) IMMEDIATELY call import_cfg_pick_json_sample() with NO suggestedPath (Upload / Select in File MGT). Only if the user already typed an absolute path → pick(suggestedPath).
2) Then import_cfg_create_from_json_file(fileId=…) or create_from_json_file(localFilePath=…).
✗ FORBIDDEN: create_from_json_file(sampleJson=…) / update_sample(sampleJson=…) with invented or pasted JSON.
✗ FORBIDDEN: invent JSON fields, table columns, SchemaDataSetMapping, or logical keys without a real user sample file.
✗ FORBIDDEN: create an empty Import Setting and guess structure.
If pick/upload is cancelled: stop and wait — do not invent a sample to continue.',
    N'## NO INVENTED SAMPLE (platform — V113)
For a NEW JsonFileTableImportSetting (or replacing JSON File sample) — only when the user asked to create/get started, or Workflow handed you this branch:
1) Call import_cfg_pick_json_sample() with NO suggestedPath (Upload / Select in File MGT). Only if the user already typed an absolute path → pick(suggestedPath).
2) Then import_cfg_create_from_json_file(fileId=…) or create_from_json_file(localFilePath=…).
✗ FORBIDDEN: create_from_json_file(sampleJson=…) / update_sample(sampleJson=…) with invented or pasted JSON.
✗ FORBIDDEN: invent JSON fields, table columns, SchemaDataSetMapping, or logical keys without a real user sample file.
✗ FORBIDDEN: create an empty Import Setting and guess structure.
✗ FORBIDDEN: on mere open of JSON Import Management list (welcome / session_start / no user create request) — do NOT auto-call pick_json_sample or open the upload popup.
If pick/upload is cancelled: stop and wait — do not invent a sample to continue.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%IMMEDIATELY call import_cfg_pick_json_sample() with NO suggestedPath (Upload / Select in File MGT)%'
  AND SystemPrompt LIKE N'%NO INVENTED SAMPLE (platform — V113)%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## NO INVENTED SAMPLE (platform — V113)
For a NEW JsonFileTableImportSetting (or replacing JSON File sample) — only when the user asked to create/get started, or Workflow handed you this branch:
1) Call import_cfg_pick_json_sample() with NO suggestedPath (Upload / Select in File MGT). Only if the user already typed an absolute path → pick(suggestedPath).
2) Then import_cfg_create_from_json_file(fileId=…) or create_from_json_file(localFilePath=…).
✗ FORBIDDEN: create_from_json_file(sampleJson=…) / update_sample(sampleJson=…) with invented or pasted JSON.
✗ FORBIDDEN: invent JSON fields, table columns, SchemaDataSetMapping, or logical keys without a real user sample file.
✗ FORBIDDEN: create an empty Import Setting and guess structure.
✗ FORBIDDEN: on mere open of JSON Import Management list (welcome / session_start / no user create request) — do NOT auto-call pick_json_sample or open the upload popup.
If pick/upload is cancelled: stop and wait — do not invent a sample to continue.'
WHERE AgentCode = N'app-import-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NO INVENTED SAMPLE (platform — V113)%');

/* Soften V110 "first turn on list → IMMEDIATELY pick" (was auto-opening upload on page open) */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ New JSON Import Setting / "get started" / analyze a sample / first turn on HostContext.mode=list with kind=json and no settingParameterId: IMMEDIATELY call import_cfg_pick_json_sample() with NO suggestedPath so the File Management picker opens (Upload to File MGT with Change folder, or Select from File MGT). Then create_from_json_file(fileId).',
    N'✓ New JSON Import Setting / "get started" / analyze a sample / user asked to create (or Workflow branch): call import_cfg_pick_json_sample() with NO suggestedPath so the File Management picker opens. Then create_from_json_file(fileId). ✗ Do NOT auto-pick on mere list page open / welcome / session_start.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%first turn on HostContext.mode=list with kind=json and no settingParameterId: IMMEDIATELY call import_cfg_pick_json_sample%';

/* ── Workflow: add Import task without inventing a Setting first ──────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## IMPORT TASK BEFORE SAMPLE (platform — V113)
add_task Import JSON/Multi-JSON (66/76) may omit jsonImportSettingId — bind it AFTER Import Setting returns with a real sample.
✗ Do NOT invent a JsonFileTableImportSetting / sample JSON / fields / mappings yourself before handoff.
✓ Order: create_workflow + add_task 66/76 (no setting id) → workflow_open → hand off Import Setting → bind settingParameterId on return → FilePath gate.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%IMPORT TASK BEFORE SAMPLE (platform — V113)%');

/* ── Soften WORKFLOW BRANCH text to pick-first ────────────────────────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'YOU must run Import Setting tools now (pick sample → create/propose mapping → ensure tables).',
    N'YOU must run Import Setting tools now: FIRST import_cfg_pick_json_sample() (wait for Upload/Select — never invent sampleJson), THEN create_from_json_file(fileId) → propose mapping → ensure tables.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%YOU must run Import Setting tools now (pick sample → create/propose mapping → ensure tables).%';

/* ── No early returnToCaller until Import Setting branch is finished ──────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## NO EARLY RETURN (platform — V113)
When transferred from Workflow Builder Agent (THIS Specialist is one branch):
✗ Do NOT propose_specialist_handoff(returnToCaller=true) until Import Setting is finished:
  pick sample → create_from_json_file(fileId) immediately (no Confirm card) → propose/apply mapping → import_cfg_ensure_tables
  (need settingParameterId + SchemaDataSetMapping + GeneratedTableNameList).
✗ Do NOT Return mid-create / while ask_user Confirm is pending / without a real sample file.
✓ When done: propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId=<id> + tables + remaining trunk).
The platform REFUSES early Return — stay and finish the branch.'
WHERE AgentCode = N'app-import-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NO EARLY RETURN (platform — V113)%');

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ When mapping/staging is done: propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId + tables + remaining trunk).',
    N'✓ ONLY when settingParameterId exists AND staging tables are generated (ensure_tables / createTables): propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId=<id> + tables + remaining trunk). ✗ Never Return mid-create.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%✓ When mapping/staging is done: propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId + tables + remaining trunk).%';

/* ── Propose mapping: Auto-suggest auto-applies (no second plan/UI ask) ───── */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Propose ProcessMode + Logical Keys. Call AFTER Open-editor vs Auto-suggest GATE (or already in editor). Chat-only/Auto-suggest: platform AUTO-APPLIES recommended full plan (no second ask_user). Editor open: ask_user concrete plans then apply_mapping_patch.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_propose_mapping';

/* ── Post-mapping: Auto-suggest finishes Sync + Test Import without UI Review ─ */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Apply mapping patches. Prefer patchesJson from propose_mapping; if omitted after plan pick, pass planPreference=plan_full|plan_core (or omit both → full recommended). confirmed=true after plan pick. Editor open → Review/Sync/Stop ask; chat-only/Auto-suggest → ensure_tables → test_import.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_apply_mapping_patch';

-- Replace older Sync/Open-Editor fork text if a prior V113 draft already applied it
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'## POST-MAPPING SYNC ASK (platform — V113)
After apply_mapping_patch, follow tool next / importSettingEditorOpen:
• HostContext.mode=editor (left Import Setting UI open): ask_user Review left editor / Synchronize Table Structure / Stop.
• Auto-suggest / chat-only / Workflow branch (editor NOT open): ask_user ONLY:
  (A) Looks good — Synchronize Table Structure now
  (B) Open Import Setting Editor to review/adjust first
  (C) Stop here
✗ FORBIDDEN when editor is not open: ""review/adjust in the left editor — wait for me"" (there is no left editor).',
    N'## POST-MAPPING AUTO-SUGGEST FINISH (platform — V113)
After apply_mapping_patch, follow tool next / importSettingEditorOpen:
• HostContext.mode=editor (left Import Setting UI open): ask_user Review left editor / Synchronize Table Structure / Stop.
• Auto-suggest / chat-only / Workflow branch (editor NOT open): user already chose the recommended path —
  ✓ Immediately finish: inspect → import_cfg_ensure_tables → import_cfg_test_import (each tool HITL confirm only).
  ✓ Then Workflow branch: returnToCaller with settingParameterId + tables.
  ✗ FORBIDDEN: ""review in left editor"", ""Open Import Setting Editor"", or Sync/Stop ask_user forks that pause the recommended path.
  ✓ Only ask_user if ensure/test fails or existing tables need Drop|Modify|Leave.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%POST-MAPPING SYNC ASK (platform — V113)%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## POST-MAPPING AUTO-SUGGEST FINISH (platform — V113)
After apply_mapping_patch, follow tool next / importSettingEditorOpen:
• HostContext.mode=editor (left Import Setting UI open): ask_user Review left editor / Synchronize Table Structure / Stop.
• Auto-suggest / chat-only / Workflow branch (editor NOT open): user already chose the recommended path —
  ✓ Immediately finish: inspect → import_cfg_ensure_tables → import_cfg_test_import (each tool HITL confirm only).
  ✓ Then Workflow branch: returnToCaller with settingParameterId + tables.
  ✗ FORBIDDEN: ""review in left editor"", ""Open Import Setting Editor"", or Sync/Stop ask_user forks that pause the recommended path.
  ✓ Only ask_user if ensure/test fails or existing tables need Drop|Modify|Leave.'
WHERE AgentCode = N'app-import-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%POST-MAPPING AUTO-SUGGEST FINISH (platform — V113)%');

/* ── Workflow: after Import return, bind + FilePath before Forms ─────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## AFTER IMPORT SETTING RETURN (platform — V113)
When chat says Returned from Import Setting (branch complete) with settingParameterId:
CURRENT step = Bind Import Setting + live FilePath (YOU do this now).
1) IMMEDIATELY workflow_config_one_task optionsJson={jsonImportSettingId:<id>} — platform AUTO-APPLIES (no Apply card) → request_workflow_reload.
2) FilePath gate: ask_user source type → path/picker → workflow_config_one_task filePath — platform AUTO-APPLIES (no Apply card). Never leave FilePath empty/placeholder/pending.
✗ FORBIDDEN: jump to App Builder / Forms while JsonImportSettingId is 0 or FilePath unset.
✗ Do NOT wait for / invent Apply cards for setting bind or FilePath write.
3) After bind+FilePath: platform AUTO-PUBLISHES like editor Add To Main Menu under left Workflow Automation. If missing, workflow_publish_to_main_menu.
4) After bind+FilePath(+publish): platform ADVANCES trunk off Bind and follows the plan Current step — Done → finish; Specialist → Hand off that ownerSkillKey (App Builder is only one possible example); Workflow-owned → continue here. STOP after a Hand off card when the plan requires one.
✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again — Import branch is done (platform REFUSES).
✗ FORBIDDEN: hard-wire App Builder / Forms / returnToCaller=true inventing a Forms step when the plan Current is something else (or Done).
✓ If platform already showed the Hand off card for the Current step, wait. Else propose_specialist_handoff(targetSkillKey=<Current ownerSkillKey>, returnToCaller=false) only when Current is a Specialist.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%AFTER IMPORT SETTING RETURN (platform — V113)%');

/* ── After pick sample: create Import Setting with no Confirm card ────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## CREATE AFTER SAMPLE PICK (platform — V113)
After import_cfg_pick_json_sample returns fileId / localFilePath:
✓ IMMEDIATELY import_cfg_create_from_json_file(fileId or localFilePath) — platform creates now.
✗ FORBIDDEN: ask_user ""Confirm & Start Creating Import Setting"" / any second Confirm before create.
The File MGT Upload/Select already confirmed the sample.
✓ After create: REQUIRED ask_user GATE once — Open Import Setting Editor (UI) vs Auto-suggest mapping (chat).
✓ If Auto-suggest: IMMEDIATELY import_cfg_propose_mapping — platform AUTO-APPLIES recommended mapping. ✗ FORBIDDEN second ask_user for plan_full / Open UI / configure-myself. Then ensure_tables → test_import.
✓ If Open Editor: import_cfg_open then propose_mapping (plan ask OK).
✗ FORBIDDEN: show that GATE before create succeeds (no settingParameterId yet).'
WHERE AgentCode = N'app-import-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CREATE AFTER SAMPLE PICK (platform — V113)%');

/* ── Restore UI vs Auto GATE after create (fix prior V113 ban wording) ───── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'✓ After create: IMMEDIATELY propose_mapping → concrete plan ask → apply (no Open Editor vs Auto-suggest GATE).
✗ FORBIDDEN: ask_user Open Import Setting Editor vs Auto-suggest — platform REFUSES. Never show that fork before Setting exists.',
  N'✓ After create: REQUIRED ask_user GATE once — Open Import Setting Editor (UI) vs Auto-suggest mapping (chat).
✓ If Auto-suggest: IMMEDIATELY import_cfg_propose_mapping — platform AUTO-APPLIES. ✗ No second plan/UI ask.
✗ FORBIDDEN: show that GATE before create succeeds (no settingParameterId yet).')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%no Open Editor vs Auto-suggest GATE%';

/* ── Fix already-applied V113: Auto-suggest skips second plan/UI ask ───────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'✓ After create: REQUIRED ask_user GATE — Open Import Setting Editor (UI) vs Auto-suggest mapping (chat), then propose/apply.
✗ FORBIDDEN: show that GATE before create succeeds (no settingParameterId yet).',
  N'✓ After create: REQUIRED ask_user GATE once — Open Import Setting Editor (UI) vs Auto-suggest mapping (chat).
✓ If Auto-suggest: IMMEDIATELY import_cfg_propose_mapping — platform AUTO-APPLIES recommended mapping. ✗ FORBIDDEN second ask_user for plan_full / Open UI / configure-myself. Then ensure_tables → test_import.
✓ If Open Editor: import_cfg_open then propose_mapping (plan ask OK).
✗ FORBIDDEN: show that GATE before create succeeds (no settingParameterId yet).')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%REQUIRED ask_user GATE — Open Import Setting Editor (UI) vs Auto-suggest mapping (chat), then propose/apply.%'
  AND SystemPrompt NOT LIKE N'%FORBIDDEN second ask_user for plan_full%';

/* ── On Import Return: platform binds setting; no spurious Return card ─────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## IMPORT RETURN — AUTO BIND (platform — V113)
When chat says Returned from Import Setting with settingParameterId:
✓ Platform often already set JsonImportSettingId on the Import task — request_workflow_reload to show it in File / Import Settings.
✓ Next is FilePath gate only (then publish / Forms). ✗ FORBIDDEN: propose returnToCaller or hand off Import Setting again.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%IMPORT RETURN — AUTO BIND (platform — V113)%');

/* ── Auto Add To Main Menu after Workflow bind (V113) ─────────────────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## PUBLISH TO WORKFLOW AUTOMATION MENU (platform — V113)
After Import task has settingParameterId + real FilePath:
✓ Platform auto-runs the same logic as editor ""Add To Main Menu"" — Form/Search + left submenu under Workflow Automation.
✓ If the menu item is missing, call workflow_publish_to_main_menu then request_sidebar_menu_reload / request_workflow_reload.
✗ Do NOT skip publish before handing off to App Builder / finishing the trunk.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%PUBLISH TO WORKFLOW AUTOMATION MENU (platform — V113)%');

/* ── Fix already-applied V113: strip hard-wired App Builder-after-bind wording ─ */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'4) After bind+FilePath(+publish): platform ADVANCES trunk Current past Bind step and AUTO-PROPOSES Hand off to App Builder when Forms is next. STOP and wait for Hand off — do NOT stop with Done while that card is missing; do NOT invent Forms.
✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again — Import branch is done (platform REFUSES).
✗ FORBIDDEN: returnToCaller=true for the Forms step — use targetSkillKey=app-builder, returnToCaller=false.
✓ If platform already showed the App Builder Hand off card, wait. Else propose_specialist_handoff(targetSkillKey=app-builder, returnToCaller=false). Card must say App Builder Agent.',
  N'4) After bind+FilePath(+publish): platform ADVANCES trunk off Bind and follows the plan Current step — Done → finish; Specialist → Hand off that ownerSkillKey (App Builder is only one possible example); Workflow-owned → continue here. STOP after a Hand off card when the plan requires one.
✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again — Import branch is done (platform REFUSES).
✗ FORBIDDEN: hard-wire App Builder / Forms / returnToCaller=true inventing a Forms step when the plan Current is something else (or Done).
✓ If platform already showed the Hand off card for the Current step, wait. Else propose_specialist_handoff(targetSkillKey=<Current ownerSkillKey>, returnToCaller=false) only when Current is a Specialist.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%AUTO-PROPOSES Hand off to App Builder when Forms is next%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'✓ Only then propose_specialist_handoff(targetSkillKey=app-builder, returnToCaller=false) if the trunk still needs Forms. Card must say App Builder Agent.',
  N'✓ Follow plan Current after bind — Hand off only that step''s ownerSkillKey (App Builder only if Current owns app-builder).')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%✓ Only then propose_specialist_handoff(targetSkillKey=app-builder, returnToCaller=false) if the trunk still needs Forms. Card must say App Builder Agent.%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'✓ If platform already showed the App Builder Hand off card, wait. Else propose_specialist_handoff(targetSkillKey=app-builder, returnToCaller=false). Card must say App Builder Agent.',
  N'✓ If platform already showed the Hand off card for the Current step, wait. Else propose_specialist_handoff(targetSkillKey=<Current ownerSkillKey>, returnToCaller=false) only when Current is a Specialist.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%Card must say App Builder Agent.%'
  AND SystemPrompt NOT LIKE N'%only when Current is a Specialist.%';

/* ── Fix already-applied V113: bind setting id auto-applies (no Apply card) ─ */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'1) workflow_config_one_task optionsJson.jsonImportSettingId=<id> → Apply → request_workflow_reload.
2) FilePath gate (ask_user source type → path/picker → apply). Never leave FilePath empty/placeholder/pending.
✗ FORBIDDEN: jump to App Builder / Forms while JsonImportSettingId is 0 or FilePath unset.
✓ Only then propose_specialist_handoff(app-builder) if the trunk still needs Forms.',
  N'1) IMMEDIATELY workflow_config_one_task optionsJson={jsonImportSettingId:<id>} — platform AUTO-APPLIES (no Apply card) → request_workflow_reload.
2) FilePath gate: ask_user source type → path/picker → workflow_config_one_task filePath — platform AUTO-APPLIES (no Apply card). Never leave FilePath empty/placeholder/pending.
✗ FORBIDDEN: jump to App Builder / Forms while JsonImportSettingId is 0 or FilePath unset.
✗ Do NOT wait for / invent Apply cards for setting bind or FilePath write.
✓ Only then propose_specialist_handoff(app-builder) if the trunk still needs Forms.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%workflow_config_one_task optionsJson.jsonImportSettingId=<id> → Apply → request_workflow_reload.%';

/* ── Fix already-applied V113: FilePath write also auto-applies ───────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'2) FilePath gate (ask_user source type → path/picker → workflow_config_one_task filePath with Apply confirm). Never leave FilePath empty/placeholder/pending.
✗ FORBIDDEN: jump to App Builder / Forms while JsonImportSettingId is 0 or FilePath unset.
✗ Do NOT wait for / invent an Apply card for the setting-id bind.',
  N'2) FilePath gate: ask_user source type → path/picker → workflow_config_one_task filePath — platform AUTO-APPLIES (no Apply card). Never leave FilePath empty/placeholder/pending.
✗ FORBIDDEN: jump to App Builder / Forms while JsonImportSettingId is 0 or FilePath unset.
✗ Do NOT wait for / invent Apply cards for setting bind or FilePath write.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%workflow_config_one_task filePath with Apply confirm%';

/* ── After agent-plan Approve: auto-apply create_workflow + Import task scaffold ─ */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## AGENT PLAN APPROVED — AUTO SCAFFOLD (platform — V113)
After the user clicked Approve plan — continue in Workflow Builder Agent:
✓ Immediately workflow_plan_configuration (create_workflow if needed + add_task Import 66/76/71) then workflow_apply_configuration_plan.
✓ Platform auto-applies that scaffold — do NOT wait for / invent a second Apply/Revise card.
✗ Do NOT ask_user again to Approve the same agent plan or to Apply the Import-task scaffold.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%AGENT PLAN APPROVED — AUTO SCAFFOLD (platform — V113)%')
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%TRUNK APPROVED — AUTO SCAFFOLD (platform — V113)%');

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'## TRUNK APPROVED — AUTO SCAFFOLD (platform — V113)
After the user clicked Approve plan — continue in Workflow Builder Agent:
✓ Immediately workflow_plan_configuration (create_workflow if needed + add_task Import 66/76/71) then workflow_apply_configuration_plan.
✓ Platform auto-applies that scaffold — do NOT wait for / invent a second Apply/Revise card.
✗ Do NOT ask_user again to Approve the same trunk or to Apply the Import-task scaffold.',
  N'## AGENT PLAN APPROVED — AUTO SCAFFOLD (platform — V113)
After the user clicked Approve plan — continue in Workflow Builder Agent:
✓ Immediately workflow_plan_configuration (create_workflow if needed + add_task Import 66/76/71) then workflow_apply_configuration_plan.
✓ Platform auto-applies that scaffold — do NOT wait for / invent a second Apply/Revise card.
✗ Do NOT ask_user again to Approve the same agent plan or to Apply the Import-task scaffold.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%TRUNK APPROVED — AUTO SCAFFOLD (platform — V113)%';

/* ── After Specialist return: plan-driven next — no empty re-handoff ──────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## AFTER SPECIALIST BRANCH RETURN (platform — V113)
When chat says Returned from <Specialist> (branch complete) — App Builder is only one example:
✓ Follow Remaining agent plan: Done → finish; next Specialist → Hand off that ownerSkillKey; Workflow-owned → continue here.
✗ FORBIDDEN: propose_specialist_handoff to the SAME Specialist that just returned (empty Hand off ping-pong — platform REFUSES).
✗ FORBIDDEN: invent App Builder / Forms / Search / Scheduler unless the plan Current step asks for it.
✗ FORBIDDEN: re-run Import bind / FilePath gate as if Import Setting just returned (unless Current is still Bind).'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%AFTER SPECIALIST BRANCH RETURN (platform — V113)%');

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'## AFTER APP BUILDER RETURN (platform — V113)
When chat says Returned from App Builder (branch complete) / Forms ready:
✓ Remaining is Done — summarize briefly and finish. Wait for the user.
✗ FORBIDDEN: propose_specialist_handoff(app-builder) again (empty Hand off ping-pong — platform REFUSES).
✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again.
✗ FORBIDDEN: re-run Import bind / FilePath gate as if Import Setting just returned.',
  N'## AFTER SPECIALIST BRANCH RETURN (platform — V113)
When chat says Returned from <Specialist> (branch complete) — App Builder is only one example:
✓ Follow Remaining agent plan: Done → finish; next Specialist → Hand off that ownerSkillKey; Workflow-owned → continue here.
✗ FORBIDDEN: propose_specialist_handoff to the SAME Specialist that just returned (empty Hand off ping-pong — platform REFUSES).
✗ FORBIDDEN: invent App Builder / Forms / Search / Scheduler unless the plan Current step asks for it.
✗ FORBIDDEN: re-run Import bind / FilePath gate as if Import Setting just returned (unless Current is still Bind).')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%AFTER APP BUILDER RETURN (platform — V113)%';

/* ── After bind+FilePath: follow plan next step (not hard-wire App Builder) ─ */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## AFTER BIND+FILEPATH — PLAN-DRIVEN NEXT (platform — V113)
When Import task has setting id + real FilePath (and menu published):
✓ Platform advances agent-plan Current off Bind, then follows the plan: Done → finish; Specialist step → Hand off that ownerSkillKey; Workflow-owned → continue here (schedule / more tasks / …).
✓ App Builder / Forms / Transaction is ONLY when the plan Current step owns app-builder — never invent it.
✗ FORBIDDEN: hard-wire propose_specialist_handoff(app-builder) when the plan next step is something else (or Done).
✗ FORBIDDEN: leave agent-plan Current on Bind Import Setting after FilePath is set.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%AFTER BIND+FILEPATH — PLAN-DRIVEN NEXT (platform — V113)%');

-- Replace older hard-wired Forms wording if a prior V113 draft already applied it
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
  SystemPrompt,
  N'## AFTER BIND+FILEPATH — FORMS NEXT (platform — V113)
When Import task has setting id + real FilePath (and menu published):
✓ Platform advances trunk Current onto Forms and AUTO-PROPOSES App Builder Hand off.
✓ If the Hand off card is missing: IMMEDIATELY propose_specialist_handoff(targetSkillKey=app-builder, returnToCaller=false). STOP after the card.
✗ FORBIDDEN: stop with Done / validation-only summary while Forms remains Current/next.
✗ FORBIDDEN: leave trunk Current on Bind Import Setting after FilePath is set.',
  N'## AFTER BIND+FILEPATH — PLAN-DRIVEN NEXT (platform — V113)
When Import task has setting id + real FilePath (and menu published):
✓ Platform advances agent-plan Current off Bind, then follows the plan: Done → finish; Specialist step → Hand off that ownerSkillKey; Workflow-owned → continue here (schedule / more tasks / …).
✓ App Builder / Forms / Transaction is ONLY when the plan Current step owns app-builder — never invent it.
✗ FORBIDDEN: hard-wire propose_specialist_handoff(app-builder) when the plan next step is something else (or Done).
✗ FORBIDDEN: leave agent-plan Current on Bind Import Setting after FilePath is set.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%AFTER BIND+FILEPATH — FORMS NEXT (platform — V113)%';

/* ── Rename trunk plan → agent plan in prompts (program/DB naming) ────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt, N'trunk plan', N'agent plan')
WHERE SystemPrompt LIKE N'%trunk plan%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt, N'Trunk plan', N'Agent plan')
WHERE SystemPrompt LIKE N'%Trunk plan%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt, N'Remaining trunk', N'Remaining agent plan')
WHERE SystemPrompt LIKE N'%Remaining trunk%';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = REPLACE(ToolDescription, N'trunk plan', N'agent plan')
WHERE ToolDescription LIKE N'%trunk plan%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt, N'trunk Current', N'agent-plan Current')
WHERE SystemPrompt LIKE N'%trunk Current%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt, N'advances trunk', N'advances agent plan')
WHERE SystemPrompt LIKE N'%advances trunk%';

GO
