-- V112_Workflow_Agent_Update_xhu.sql
-- Rolling Workflow Agent / live-import trunk updates (append new blocks here for the next few days).
-- Current: Live import trunk ownership — Workflow owns sample→live import (+ optional Forms).
-- Import Setting = mapping + staging only; live JSON/Excel/API loads use Workflow Import-type tasks.
-- Also: after create_workflow apply → workflow_open editor so user sees the tree while configuring.
-- DisplayName: App Workflow Agent → Workflow Builder Agent (AgentCode unchanged).

SET NOCOUNT ON;

/* ── Workflow Agent: own live-import trunks ───────────────────────────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## LIVE IMPORT TRUNK (platform — Workflow owns)
Import Setting Configurator only configures mapping + staging tables from a sample. It does NOT run production/live bulk loads.
Live JSON / Excel / API data is imported by Workflow Import-type tasks (JSON ~66 / Excel ~76 / API ~71).
When the user has a sample (or structure) and wants configs so they can import LIVE data (and optional Forms):
1) YOU own the trunk. Confirm a short step plan (ask_user) if the UI did not already.
2) Create/open Workflow and add an Import-type task for the live path.
3) propose_specialist_handoff(targetSkillKey=app-import-configurator) for sample → mapping → ensure tables; seedGoal = remaining trunk. After Import finishes it must returnToCaller=true back to YOU.
4) Bind settingParameterId on the Import task; validate / test the live path.
5) If Forms/view/manage: propose_specialist_handoff(app-builder), then returnToCaller.
✗ Do not leave live import as "optional later" under Import Setting alone.
✗ Do not start by doing only Import Setting yourself unless the user asked mapping/staging only with no live/workflow intent.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%LIVE IMPORT TRUNK (platform — Workflow owns)%');

/* ── Import Setting Agent: redirect live trunks to Workflow ───────────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## LIVE vs SAMPLE (platform)
YOU own Import Setting mapping + staging (+ small sample/test import).
Live / production / bulk / scheduled import of JSON/Excel/API following the same structure belongs on Workflow Import-type tasks.
If the user asks for sample → configs → import LIVE data (or a configured workflow to import live data), and optional Forms:
→ Hand off to app-workflow-configurator as the trunk owner (returnToCaller when that branch needs Import Setting again).
✗ Do not invent the full live pipeline on this leaf. ✗ Do not treat "live data" as another sample-only Import Setting job.'
WHERE AgentCode = N'app-import-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%LIVE vs SAMPLE (platform)%');

/* ── App Builder: same redirect hint ─────────────────────────────────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## LIVE IMPORT ROUTING (platform)
If the user wants sample/structure → live JSON/Excel/API import via workflow (+ Forms): hand off app-workflow-configurator as trunk owner first. Forms come after Import Setting exists and/or Workflow returns with tables.'
WHERE AgentCode = N'app-builder'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%LIVE IMPORT ROUTING (platform)%');

/* ── After create: open Workflow editor beside chat ───────────────────────── */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Open the Workflow Automation editor (or monitor/logs) so the user can see the task tree while you keep configuring. view: editor (preferred right after create_workflow/apply) | monitor | logs. From Agent Management chat, view=editor opens the editor tab and continues this chat in the Configurator dock. Inside the editor, view=editor is already open (no-op). Pass workflowTransactionId when opening from Agent chat. Does not start a run.'
WHERE LibraryKey = N'platform-workflow-config'
  AND ToolName = N'workflow_open';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## OPEN WORKFLOW EDITOR AFTER CREATE (platform)
After workflow_apply_configuration_plan succeeds with createdWorkflow=true (or you just created a new Workflow id):
→ IMMEDIATELY call workflow_open(view=editor, workflowTransactionId=<new id>) so the Workflow editor opens and this chat continues in the Configurator dock beside the task tree.
✗ Do not jump to propose_specialist_handoff (Import Setting / App Builder) before workflow_open.
✗ Do not only report the id in chat text — the user should see the Workflow visually while you continue.
If already inside the Workflow editor (HostContext surface=workflow-automation): call request_workflow_reload after apply instead of workflow_open.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%OPEN WORKFLOW EDITOR AFTER CREATE (platform)%');

/* ── Import Setting: when Workflow hands you the branch, DO the work ─────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## WORKFLOW BRANCH — DO NOT BOUNCE (platform)
If the first user message is Transferred from Workflow Builder Agent / App Workflow Agent (or says THIS Specialist is one branch / returnToCaller):
YOU must run Import Setting tools now (pick sample → create/propose mapping → ensure tables).
✗ Do NOT ask_user to Approve a live-import plan or Hand off to Workflow again until you have settingParameterId + staging outcomes.
✓ When mapping/staging is done: propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId + tables + remaining trunk).'
WHERE AgentCode = N'app-import-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%WORKFLOW BRANCH — DO NOT BOUNCE (platform)%');

/* ── Soften older LIVE IMPORT TRUNK "Confirm … if UI did not already" ─────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'1) YOU own the trunk. Confirm a short step plan (ask_user) if the UI did not already.
2) Create/open Workflow and add an Import-type task for the live path.
3) propose_specialist_handoff(targetSkillKey=app-import-configurator) for sample → mapping → ensure tables; seedGoal = remaining trunk. After Import finishes it must returnToCaller=true back to YOU.',
    N'1) YOU own the trunk. If the platform flowchart already got Approve — do NOT ask_user again for the same plan.
2) Create/open Workflow AND add an Import-type task (66/76/71) under the root (Tasks must not stay empty/root-only) before any Import Setting handoff.
3) Only then propose_specialist_handoff(targetSkillKey=app-import-configurator) for sample → mapping → ensure tables; seedGoal = remaining trunk. After Import finishes it must returnToCaller=true back to YOU.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%Confirm a short step plan (ask_user) if the UI did not already%';

/* ── No duplicate plan ask + Import task before Import handoff ───────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## NO DUPLICATE TRUNK ASK + IMPORT TASK FIRST (platform)
If the platform already showed the live-import flowchart and the user clicked Approve plan — continue in Workflow Agent:
✗ Do NOT ask_user again with the same plan / ""Approve Plan & Start"" / Modify Plan.
✓ Immediately: create_workflow (if needed) AND add_task Import-type (JSON 66 / Excel 76 / API 71) under the root so the Tasks tree is not empty (root Composition alone is NOT done for Step 1).
✓ Then workflow_open or request_workflow_reload so the left Tasks list shows the Import task.
✗ Do NOT propose_specialist_handoff(app-import-configurator) until that Import-type task exists on the Workflow.
Step 1 Done when: Workflow shell + Import-type child task exist (visible in Tasks).'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NO DUPLICATE TRUNK ASK + IMPORT TASK FIRST (platform)%');

/* ── Display name only (AgentCode stays app-workflow-configurator) ────────── */
UPDATE dbo.AppAgentSkillSet
SET DisplayName = N'Workflow Builder Agent'
WHERE AgentCode = N'app-workflow-configurator'
  AND (DisplayName IS NULL OR DisplayName <> N'Workflow Builder Agent');

/* ── Import FilePath gate: mandatory interactive source type → path/picker ─── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

## IMPORT FILEPATH GATE (platform — REQUIRED for Import file tasks 66/67/76/77)
Import Setting sample ≠ live FilePath. You MUST configure ActionAttribute.FilePath via user interaction before claiming the Import task is done.
✗ Do NOT invent FilePath, reuse the sample path, leave FilePath empty, or skip ask_user.
Step A — ask_user(mode=single_choice, contextKey=import_filepath_source_type, ui=button_group). Plain display text only (no **bold**). Options:
  server_folder | Server folder path
  server_file | Server file path
  file_url | File URL (http/https)
  ftp_folder | FTP folder path
  ftp_file | FTP file path
  app_file_mgt_folder | App File Management folder
  app_file_mgt_file | App File Management file
Step B — after the answer:
  disk/URL/FTP → ask_user(mode=text) for the path (FTP: also user/password).
  app_file_mgt_file → workflow_pick_live_import_source(mode=file).
  app_file_mgt_folder → workflow_pick_live_import_source(mode=folder) or ask_user for folderId.
Step C — workflow_config_one_task optionsJson filePath (+ jsonImportSettingId/excelImportSettingId) → Apply → request_workflow_reload.
API Import (71) skips this FilePath gate.'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%IMPORT FILEPATH GATE (platform — REQUIRED%');

/* ── Register workflow_pick_live_import_source ─────────────────────────────── */
IF OBJECT_ID(N'dbo.AppAgentLibraryTool', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-workflow-config')
   AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool
        WHERE LibraryKey = N'platform-workflow-config' AND ToolName = N'workflow_pick_live_import_source')
BEGIN
    INSERT INTO dbo.AppAgentLibraryTool
        (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
    VALUES
        (N'platform-workflow-config',
         N'workflow_pick_live_import_source',
         N'After ask_user chose App File MGT file/folder for live Import FilePath: open App File Management picker. mode=file returns filePath=appfile:{fileId}; mode=folder asks for folderId → appfilefolder:{folderId}. Then workflow_config_one_task optionsJson.filePath. For disk/URL/FTP use ask_user(text) instead.',
         N'{"type":"object","properties":{"mode":{"type":"string","description":"file | folder (default file)."}}}',
         N'BuiltIn',
         N'{"TypeName":"App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlanPlugin","MethodName":"PickLiveImportSource"}',
         1,
         83);
END
GO

