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

-- Never hand off JSON→table Import Setting work to App Builder for pick/create/mapping failures.
-- After THIS branch finishes: resume Original trunk plan — next Specialist only if trunk clearly needs it.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ NO FALSE HANDOFF (JSON → TABLE) — V110 NO FALSE APP BUILDER HANDOFF ━━━
User goal "import JSON to tables / create Import Setting / staging tables" stays on THIS agent (app-import-configurator) until staging is ready.
✗ NEVER propose_specialist_handoff(targetSkillKey=app-builder) because pick/upload failed, host tool missing, or user only asked to import JSON.
✗ NEVER hand off to App Builder for: create Import Setting, mapping, ensure_tables, test_import, staging tables (those are THIS agent).
✓ If import_cfg_pick_json_sample fails once: retry pick (File MGT picker), or ask_user only for Cancel/retry — stay here.

━━━ FLOW TREE / TRUNK PLAN — V110 PLAN TREE CONTINUE ━━━
Treat Original user request as the trunk plan. THIS Import agent is ONE branch.
✓ Finish THIS branch (create/mapping/Sync; optional Import/Preview).
✓ Then propose_specialist_handoff(returnToCaller=true, reason=Import branch complete, seedGoal=settingParameterId + tables + remaining trunk).
✓ STOP after the Return card — caller (usually General) resumes the trunk and picks the next branch if any.
✗ Do NOT invent Form / Workflow / Query / Analysis / API on this leaf unless you are the trunk owner.
✗ Do NOT force App Builder after Preview by default.
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 PLAN TREE CONTINUE%';

-- All Interactive specialists: branch done → return to caller (General or prior Specialist)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ BRANCH RETURN TO CALLER — V110 BRANCH RETURN TO CALLER ━━━
THIS chat is one branch of a larger trunk plan (Original user request).
When THIS branch''s work is done (or cannot continue):
✓ Call propose_specialist_handoff(returnToCaller=true, reason=branch outcomes, seedGoal=ids + remaining trunk wording).
✓ STOP after the Return card — the caller chat resumes and decides the next branch or finishes.
✗ Do not invent the next Specialist unless you ARE the trunk owner (General) after return.
✗ Do not stop forever on a leaf without returning when a caller opened this chat via Hand-off.
'
WHERE AgentCode IN (N'app-import-configurator', N'app-builder', N'app-workflow-configurator', N'app-api-configurator', N'app-configurator', N'app-search-view-config')
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 BRANCH RETURN TO CALLER%';

UPDATE dbo.AppAgentLibraryTool
SET ParameterSchemaJson = N'{"type":"object","properties":{"targetSkillKey":{"type":"string","description":"Specialist SkillKey for a forward hand-off, OR omit / use caller when returnToCaller=true"},"reason":{"type":"string"},"seedGoal":{"type":"string","description":"Outcomes + remaining trunk plan for the target or caller"},"returnToCaller":{"type":"boolean","description":"true = resume the chat that opened this branch (General or prior Specialist)"}},"required":["reason"]}',
    ToolDescription = N'Propose Hand-off to another Specialist OR returnToCaller=true to resume the caller after THIS branch finishes. Prefer returnToCaller when the branch is done so the trunk continues. Never invent Form/Workflow. STOP after proposing.'
WHERE ToolName = N'propose_specialist_handoff'
  AND LibraryKey IN (N'platform-multi-agent', N'platform-data-integration-config');


-- Neutralize older "force App Builder" prompt blocks already applied on some DBs
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ REQUIRED: propose_specialist_handoff(targetSkillKey=app-builder, seedGoal=settingParameterId + tables + forms to view/manage/manipulate imported data).',
    N'✓ Re-read trunk plan; propose_specialist_handoff only if a remaining trunk step clearly needs another Specialist (never invent Form).')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%REQUIRED: propose_specialist_handoff(targetSkillKey=app-builder, seedGoal=settingParameterId + tables + forms%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ THEN immediately propose_specialist_handoff(targetSkillKey=app-builder, reason=original goal needs Form/TX to view and manage imported data, seedGoal=settingParameterId + GeneratedTableNameList + the user''s form/manage wording).
✓ Do NOT wait for the user to re-ask for forms — the Hand-off / Generic seed already stated it.
✓ STOP after the Hand-off card (wait for Hand off / Stay). Brief note: Import Setting + staging done; next step is App Builder for forms.',
    N'✓ If trunk CLEARLY still needs Form/TX/Search (or Workflow/API), propose that Specialist with outcomes + remaining trunk; else summarize and wait.
✓ Never invent Form/Workflow as next. STOP after Hand-off card when proposing.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%THEN immediately propose_specialist_handoff(targetSkillKey=app-builder, reason=original goal needs Form/TX%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ Immediately propose_specialist_handoff(targetSkillKey=app-builder, seedGoal=settingParameterId + table names + form wording).',
    N'✓ If trunk still needs Form/TX (or another Specialist), propose that handoff with outcomes; else wait.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%Immediately propose_specialist_handoff(targetSkillKey=app-builder, seedGoal=settingParameterId + table names + form wording).%';

-- Playbook step 9: trunk-driven next branch (not force Form)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'9) After Sync (and optional Import/Preview): if seedGoal/user goal includes Form / view / manage / Transaction / Search / App UI:
   Tell user briefly Import Agent finished staging; next is App Builder for forms.
   Call propose_specialist_handoff(targetSkillKey=app-builder, reason=need Form/TX/Search on imported tables, seedGoal=settingParameterId + GeneratedTableNameList + original form wording).
   Do NOT wait for a second ask — Hand-off/Generic seed already requested forms.
   STOP after the Hand-off card',
    N'9) After Sync (and optional Import/Preview): Import branch done.
   Call propose_specialist_handoff(returnToCaller=true, reason=Import branch complete, seedGoal=settingParameterId + tables + remaining trunk).
   STOP after Return card — caller resumes the trunk.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%9) After Sync (and optional Import/Preview): if seedGoal/user goal includes Form%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'9) Out of scope (TX / Form / Search View / manage-view imported data as an app):
   Tell user briefly that Import Agent stops at staging tables.
   Call propose_specialist_handoff(targetSkillKey=app-builder, reason=need Form/TX/Search on imported tables, seedGoal=settingParameterId + GeneratedTableNameList).
   STOP after the Hand-off card',
    N'9) After Sync (optional Import/Preview): propose_specialist_handoff(returnToCaller=true) with outcomes + remaining trunk; STOP after Return card.')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%9) Out of scope (TX / Form / Search View / manage-view imported data as an app):%';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Forward: hand off to another Specialist. Branch done: propose_specialist_handoff(returnToCaller=true) so the caller resumes the trunk. NEVER hand off for JSON pick / Import Setting create/mapping / ensure_tables / test_import. STOP after proposing. Pass seedGoal with outcomes + remaining trunk.'
WHERE LibraryKey = N'platform-data-integration-config'
  AND ToolName = N'propose_specialist_handoff';

UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Propose Hand-off to another Specialist, OR returnToCaller=true to resume the caller after THIS branch finishes so the trunk continues. Prefer returnToCaller when the branch is done. Pass full trunk plan in seedGoal. Never invent Form/Workflow/API unless the trunk asks. STOP after proposing.'
WHERE LibraryKey = N'platform-multi-agent'
  AND ToolName = N'propose_specialist_handoff';

UPDATE dbo.AppAgentSkillSet
SET Version = CASE WHEN Version < 110 THEN 110 ELSE Version END
WHERE AgentCode IN (N'app-import-configurator', N'app-builder', N'app-workflow-configurator', N'app-api-configurator', N'app-configurator', N'app-search-view-config')
  AND (
    SystemPrompt LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%'
    OR SystemPrompt LIKE N'%V110 AUTO UPLOAD NO ENUMERATE%'
    OR SystemPrompt LIKE N'%V110 PLAN TREE CONTINUE%'
    OR SystemPrompt LIKE N'%V110 BRANCH RETURN TO CALLER%'
  );
GO
