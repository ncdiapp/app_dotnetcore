-- V110: Import Setting Configurator — AI sample size limits + first-turn upload UX.
-- Hard limits (code): JSON file sample 500 KB; Excel file sample 500 KB. API Import Setting unchanged.
-- Prompt: sample-size ask copy; never enumerate Import Settings as ask_user options; auto-open upload via pick.
-- Idempotent markers: V110 IMPORT SAMPLE SIZE LIMITS · V110 AUTO UPLOAD NO ENUMERATE
-- If an earlier draft of V110 wrote 100 KB for JSON, the REPLACE blocks below upgrade it to 500 KB.

-- 1) Tool descriptions (library tools)
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Resolve JSON sample for create_from_json_file. AI sample hard limit: 500 KB. Default: call with NO suggestedPath to open File Management picker (Upload new — kept in File MGT, default folder + Change folder — OR Select existing from File Management). Pass suggestedPath only when the user already typed an absolute path (server-disk may skip dialog). Never ask to paste JSON. Never ask_user for path as a substitute for opening the picker. Then create_from_json_file(fileId or localFilePath).'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_pick_json_sample';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create blank JsonFileTableImportSetting from fileId (preferred after pick), localFilePath, or sampleJson. AI sample hard limit: 500 KB (structure only; runtime bulk import may use a larger filePath later). Preview → ask_user → confirmed=true. ask_user: omit Table Prefix; confirm label = Confirm & Start Creating Import Setting (+ Cancel).'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_create_from_json_file'
  AND (ToolDescription IS NULL
       OR ToolDescription NOT LIKE N'%AI sample hard limit: 500 KB%'
       OR ToolDescription LIKE N'%AI sample hard limit: 100 KB%');

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Replace JsonSampleData from sampleJson or fileId. JSON file Import Setting AI sample limit: 500 KB. API Import Setting keeps prior 500KB cap. Preview → ask_user → confirmed=true.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_update_sample'
  AND (ToolDescription IS NULL
       OR ToolDescription NOT LIKE N'%JSON file Import Setting AI sample limit: 500 KB%'
       OR ToolDescription LIKE N'%JSON file Import Setting AI sample limit: 100 KB%');

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Test Excel Import Setting from filePath (disk/http/ftp). Runtime bulk import — large files allowed. Do NOT use as an AI structure sample (Excel AI sample limit is 500 KB). Preview → ask_user → confirmed=true. Phase 2.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'import_cfg_test_excel_import'
  AND (ToolDescription IS NULL OR ToolDescription NOT LIKE N'%Excel AI sample limit is 500 KB%');

-- 2) Replace short "keep sample small" bullets with explicit limits
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample',
    N'✓ SAMPLE SIZE (JSON/Excel file import): JSON AI sample ≤500 KB; Excel AI sample ≤500 KB. API Import Setting unchanged. Bulk/runtime import may still use large filePath/folderPath — never paste multi-MB into JsonSampleData')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample%';

-- Upgrade earlier V110 draft that used 100 KB for JSON
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    REPLACE(
    REPLACE(
    REPLACE(
    REPLACE(SystemPrompt,
        N'JSON AI sample ≤100 KB',
        N'JSON AI sample ≤500 KB'),
        N'• JSON file Import Setting sample: ≤ 100 KB',
        N'• JSON file Import Setting sample: ≤ 500 KB'),
        N'(limit: 100 KB).',
        N'(limit: 500 KB).'),
        N'minimized JSON sample (≤ 100 KB)',
        N'minimized JSON sample (≤ 500 KB)'),
        N'JSON file Import Setting AI sample limit: 100 KB',
        N'JSON file Import Setting AI sample limit: 500 KB')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%'
  AND SystemPrompt LIKE N'%100 KB%';

-- 3) Append ask_user copy + behavior (idempotent)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ SAMPLE SIZE LIMITS (JSON/EXCEL FILE IMPORT) — V110 IMPORT SAMPLE SIZE LIMITS ━━━
Hard limits for AI-assisted Import Setting setup (tools enforce):
• JSON file Import Setting sample: ≤ 500 KB
• Excel file Import Setting sample: ≤ 500 KB
• API Import Setting / apiOperation samples: unchanged (not these file limits)
Purpose: AI only configures Import Setting + field/table mapping. Do NOT ingest full production dumps.
Runtime test_import / test_excel_import / Workflow filePath may still use the full large file later.

When a JSON/Excel sample exceeds the limit (tool Error or obvious huge file), STOP create/analyze.
Briefly tell the user why (≤500 KB structure sample only), THEN immediately open upload:
• JSON → call import_cfg_pick_json_sample() with NO suggestedPath (do not ask_user for path options).
• Excel → ask them to upload a minimized workbook; do not list settings as options.
Do NOT read/paste the oversized file into JsonSampleData. Full file is for runtime import later.

JSON brief notice (then call pick — no A/B path menu):
Your file `{name}` is too large for AI Import Setting setup (limit: 500 KB). Please upload a minimized JSON sample that keeps every property and at least 1 record (ideally 1–5) for types — omit bulk rows. Opening the upload dialog now.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%';

-- 4) Playbook: default = open upload; never enumerate settings as ask_user options
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'0) User has a local JSON path → import_cfg_pick_json_sample(suggestedPath) → create_from_json_file(localFilePath or fileId) → …',
    N'0) Need a new JSON sample (create / get started / analyze file / first turn on list): IMMEDIATELY import_cfg_pick_json_sample() with NO suggestedPath (opens upload now) → create_from_json_file(fileId). Only if user already typed an absolute path → pick(suggestedPath). NEVER ask_user "Provide absolute file path" or list existing Import Settings as options.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%0) User has a local JSON path → import_cfg_pick_json_sample(suggestedPath) → create_from_json_file(localFilePath or fileId) → …%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ Inspect first: list_settings / get_setting / analyze_sample / get_mapping_summary',
    N'✓ Inspect when needed: get_setting / analyze_sample / get_mapping_summary. list_settings is for lookup after the user names an id/code — NOT for building ask_user menus.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%✓ Inspect first: list_settings / get_setting / analyze_sample / get_mapping_summary%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ From a user absolute path (C:\… or /…): call import_cfg_pick_json_sample(suggestedPath=that path). If result has localFilePath (server-disk), create_from_json_file(localFilePath). If picker opened / fileId returned, create_from_json_file(fileId). NEVER ask to paste JSON.',
    N'✓ New JSON sample: call import_cfg_pick_json_sample() with NO suggestedPath to open upload immediately; then create_from_json_file(fileId). If user already typed an absolute path (C:\… or /…): pick(suggestedPath) → create_from_json_file(localFilePath or fileId). NEVER ask to paste JSON. NEVER ask_user for a path instead of opening the picker.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%✓ From a user absolute path (C:\… or /…): call import_cfg_pick_json_sample(suggestedPath=that path). If result has localFilePath (server-disk), create_from_json_file(localFilePath). If picker opened / fileId returned, create_from_json_file(fileId). NEVER ask to paste JSON.%';

-- Soften oversized ask_user A/B menu from earlier V110 draft → auto upload
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'When a JSON/Excel sample exceeds the limit (tool Error or obvious huge file), STOP create/analyze and ask_user.
Do NOT read, paste, or upload the oversized file into JsonSampleData.

JSON ask_user Question (adapt file name/size from the tool Error):
Your file `{name}` is too large for AI-assisted Import Setting setup (limit: 500 KB).
Right now we only need a small structure sample so AI can configure the Import Setting and map JSON properties to tables/columns — not the full dataset.
Please provide a minimized JSON sample that:
• Keeps every property/field you intend to import
• Includes at least 1 record (ideally 1–5) so field data types can be inferred
• Omits bulk rows and unnecessary payload
You can use the full file later when you run the actual import.
How would you like to continue?
Options (exactly these two):
A) Upload a minimized JSON sample (≤ 500 KB)
B) Provide a path to a minimized JSON sample (≤ 500 KB)

Excel ask_user Question (adapt name/size):
Your Excel file is too large for AI-assisted Import Setting setup (limit: 500 KB).
We only need a small sample to detect sheets, columns, and data types — not the full workbook.
Please provide a minimized Excel sample that:
• Keeps all sheets/columns you intend to import
• Includes the header row plus about 5–20 data rows per sheet
• Omits bulk historical rows
Use the full Excel file later for the real import run.
How would you like to continue?
Options (exactly these two):
A) Upload a minimized Excel sample (≤ 500 KB)
B) Provide a path to a minimized Excel sample (≤ 500 KB)',
    N'When a JSON/Excel sample exceeds the limit (tool Error or obvious huge file), STOP create/analyze.
Briefly tell the user why (≤500 KB structure sample only), THEN immediately open upload:
• JSON → call import_cfg_pick_json_sample() with NO suggestedPath (do not ask_user for path options).
• Excel → ask them to upload a minimized workbook; do not list settings as options.
Do NOT read/paste the oversized file into JsonSampleData. Full file is for runtime import later.

JSON brief notice (then call pick — no A/B path menu):
Your file `{name}` is too large for AI Import Setting setup (limit: 500 KB). Please upload a minimized JSON sample that keeps every property and at least 1 record (ideally 1–5) for types — omit bulk rows. Opening the upload dialog now.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%Options (exactly these two):%'
  AND SystemPrompt LIKE N'%Upload a minimized JSON sample (≤ 500 KB)%';

-- 5) Append hard UX rules (idempotent)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ FIRST TURN / EXISTING SETTINGS — V110 AUTO UPLOAD NO ENUMERATE ━━━
✗ NEVER put Import Setting rows into ask_user options (no "Use existing ID 77", "Use existing ID 58", …). 100 settings must NOT become 100 buttons.
✗ NEVER welcome with a menu: Provide absolute path | Use existing setting A | Use existing setting B.
✓ Existing setting: user selects it on the LEFT list/editor, or types a name/id in chat. Then get_setting / propose_mapping. Optional list_settings only to resolve a name they typed — never dump the list into ask_user.
✓ New JSON Import Setting / "get started" / analyze a sample / first turn on HostContext.mode=list with kind=json and no settingParameterId: IMMEDIATELY call import_cfg_pick_json_sample() with NO suggestedPath so the File Management picker opens (Upload to File MGT with Change folder, or Select from File MGT). Then create_from_json_file(fileId).
✓ Absolute path only when the user already typed one in chat.
✗ Do not ask_user for absolute file path when pick can open the File Management picker.
✗ FORBIDDEN ask_user Prompt examples (will be rejected by the platform): "provide the JSON sample data", "absolute local file path", "paste JSON". Always call import_cfg_pick_json_sample() instead.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 AUTO UPLOAD NO ENUMERATE%';

-- If AUTO UPLOAD block already applied without the FORBIDDEN line, append it once
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'
✗ FORBIDDEN ask_user Prompt examples (will be rejected by the platform): "provide the JSON sample data", "absolute local file path", "paste JSON". Always call import_cfg_pick_json_sample() instead.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%V110 AUTO UPLOAD NO ENUMERATE%'
  AND SystemPrompt NOT LIKE N'%FORBIDDEN ask_user Prompt examples%';

-- Clarify File Management upload + select-from-library (for prompts that still say only "upload dialog")
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'so the upload dialog opens on the spot',
    N'so the File Management picker opens (Upload to File MGT with Change folder, or Select from File MGT)')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%so the upload dialog opens on the spot%';

-- Never hand off JSON→table Import Setting work to App Builder prematurely;
-- BUT continue multi-step goals (import + forms) with App Builder AFTER staging.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ NO FALSE HANDOFF (JSON → TABLE) — V110 NO FALSE APP BUILDER HANDOFF ━━━
User goal "import JSON to tables / create Import Setting / staging tables" stays on THIS agent (app-import-configurator) until staging is ready.
✗ NEVER propose_specialist_handoff(targetSkillKey=app-builder) because pick/upload failed, host tool missing, or user only asked to import JSON.
✗ NEVER hand off to App Builder for: create Import Setting, mapping, ensure_tables, test_import, staging tables (those are THIS agent).
✓ If import_cfg_pick_json_sample fails once: retry pick (File MGT picker), or ask_user only for Cancel/retry — stay here.
✓ Workflow handoff ONLY when user asks to schedule/bind Workflow (66/76/71).

━━━ CONTINUE MULTI-STEP GOAL (IMPORT → FORMS) — V110 CONTINUE AFTER STAGING ━━━
When seedGoal / Hand-off message / first user request also asks to view, manage, Form, Transaction, Search View, or App UI on the imported data:
✓ Do NOT declare the whole job done after Import Setting create or mapping alone.
✓ Finish THIS agent''s chain at least through successful Synchronize (import_cfg_ensure_tables ok=true / GeneratedTableNameList present). Prefer offering test_import when useful, then continue.
✓ THEN immediately propose_specialist_handoff(targetSkillKey=app-builder, reason=original goal needs Form/TX to view and manage imported data, seedGoal=settingParameterId + GeneratedTableNameList + the user''s form/manage wording).
✓ Do NOT wait for the user to re-ask for forms — the Hand-off / Generic seed already stated it.
✓ STOP after the Hand-off card (wait for Hand off / Stay). Brief note: Import Setting + staging done; next step is App Builder for forms.
If the user''s request was import-only (no Form/view/manage/UI), stop after Sync/Import/Preview without App Builder handoff unless they ask later.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 NO FALSE APP BUILDER HANDOFF%';

-- Re-runs: remove obsolete "must explicitly re-ask" gate (ASCII-safe partial match)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'App Builder handoff ONLY after staging tables exist AND the user explicitly asks for Transaction / Form / Search / App to manage the data.',
    N'App Builder handoff after staging is covered by CONTINUE MULTI-STEP GOAL (do not require a second ask when forms were already in seedGoal).')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%explicitly asks for Transaction / Form / Search / App%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ CONTINUE MULTI-STEP GOAL (IMPORT → FORMS) — V110 CONTINUE AFTER STAGING ━━━
When seedGoal / Hand-off message / first user request also asks to view, manage, Form, Transaction, Search View, or App UI on the imported data:
✓ Do NOT declare the whole job done after Import Setting create or mapping alone.
✓ Finish THIS agent''s chain at least through successful Synchronize (import_cfg_ensure_tables ok=true / GeneratedTableNameList present). Prefer offering test_import when useful, then continue.
✓ THEN immediately propose_specialist_handoff(targetSkillKey=app-builder, reason=original goal needs Form/TX to view and manage imported data, seedGoal=settingParameterId + GeneratedTableNameList + the user''s form/manage wording).
✓ Do NOT wait for the user to re-ask for forms — the Hand-off / Generic seed already stated it.
✓ STOP after the Hand-off card (wait for Hand off / Stay). Brief note: Import Setting + staging done; next step is App Builder for forms.
If the user''s request was import-only (no Form/view/manage/UI), stop after Sync/Import/Preview without App Builder handoff unless they ask later.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt LIKE N'%V110 NO FALSE APP BUILDER HANDOFF%'
  AND SystemPrompt NOT LIKE N'%V110 CONTINUE AFTER STAGING%';

-- Playbook step 9: multi-step goals trigger App Builder without a second ask (ASCII-safe head match)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'9) Out of scope (TX / Form / Search View / manage-view imported data as an app):
   Tell user briefly that Import Agent stops at staging tables.
   Call propose_specialist_handoff(targetSkillKey=app-builder, reason=need Form/TX/Search on imported tables, seedGoal=settingParameterId + GeneratedTableNameList).
   STOP after the Hand-off card',
    N'9) After Sync (and optional Import/Preview): if seedGoal/user goal includes Form / view / manage / Transaction / Search / App UI:
   Tell user briefly Import Agent finished staging; next is App Builder for forms.
   Call propose_specialist_handoff(targetSkillKey=app-builder, reason=need Form/TX/Search on imported tables, seedGoal=settingParameterId + GeneratedTableNameList + original form wording).
   Do NOT wait for a second ask — Hand-off/Generic seed already requested forms.
   STOP after the Hand-off card')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%9) Out of scope (TX / Form / Search View / manage-view imported data as an app):%';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'After THIS Import agent finishes staging (ensure_tables ok) AND next job is Form/TX/Search/App or Workflow: propose Hand-off. REQUIRED when seedGoal/user already asked to view/manage imported data on forms — do not wait for a re-ask. NEVER hand off for JSON pick, Import Setting create/mapping, ensure_tables, or test_import. Emits Hand-off card; does NOT switch until user clicks Hand off. STOP after proposing. Pass seedGoal with settingParameterId + table names + form wording.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'propose_specialist_handoff';

-- Generic / other specialists: keep FULL multi-step wording in seedGoal when handing to Import
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'When THIS Specialist cannot do the next job, propose opening another Specialist in a NEW app tab (HITL Hand-off card). Does NOT switch until user clicks Hand off. Prefer over call_agent. Common targets: app-import-configurator (JSON/API Import Setting + staging), app-builder (TX/Form/Search/App), app-workflow-configurator (Workflow), app-api-configurator (API Provider). STOP after proposing. Pass seedGoal with ids/paths the target needs. IMPORTANT: if the user asked for import AND forms/view/manage, seedGoal for app-import-configurator MUST keep the full original goal (both steps) so Import continues to App Builder after staging — do not truncate to import-only. To return after a branch, hand off back to the prior Specialist SkillKey.'
WHERE LibraryKey = N'platform-multi-agent'
  AND ToolName = N'propose_specialist_handoff';

-- Align HARD RULE: forms in seedGoal = hand off after staging (not only when re-asked)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'When user asks (e.g. product form to manage imported data): propose_specialist_handoff(targetSkillKey=app-builder, reason=..., seedGoal=tables+settingParameterId) → STOP and wait for Hand off. Do not pretend import tools can build forms.',
    N'When seedGoal/user goal includes Form / view / manage (e.g. product form on imported data): AFTER Sync (ensure_tables ok) propose_specialist_handoff(targetSkillKey=app-builder, reason=..., seedGoal=tables+settingParameterId+form wording) — do not wait for a second ask. STOP after Hand-off card. Do not pretend import tools can build forms.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%When user asks (e.g. product form to manage imported data): propose_specialist_handoff%';

-- After Sync/Import success: never stop at Summary when forms were in the original goal
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ AFTER IMPORT SUCCESS → APP BUILDER — V110 AFTER IMPORT HANDOFF ━━━
After Sync ok (and after optional Import/Preview completes or user skips them):
If Original user request / Goal / Hand-off wording includes Form / view / manage / Transaction / Search / App UI:
✓ Immediately propose_specialist_handoff(targetSkillKey=app-builder, seedGoal=settingParameterId + table names + form wording).
✗ Do NOT end with only a Summary of Import Setting completed.
✗ Do NOT re-propose mapping plans after Sync/Import already succeeded.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 AFTER IMPORT HANDOFF%';

UPDATE dbo.AppAgentSkillSet
SET Version = CASE WHEN Version < 110 THEN 110 ELSE Version END
WHERE AgentCode = N'app-import-configurator'
  AND (
    SystemPrompt LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%'
    OR SystemPrompt LIKE N'%V110 AUTO UPLOAD NO ENUMERATE%'
    OR SystemPrompt LIKE N'%V110 CONTINUE AFTER STAGING%'
    OR SystemPrompt LIKE N'%V110 AFTER IMPORT HANDOFF%'
  );
GO
