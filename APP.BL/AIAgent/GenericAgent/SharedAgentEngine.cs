#pragma warning disable SKEXP0001, SKEXP0010, SKEXP0070, SKEXP0110
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using App.BL.AIAgent.AiSkill;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.Memory;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.DbGenie;
using App.BL.GenericAgent;
using App.BL.TenantBusiness;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Plugin;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel.Agents;
using Microsoft.SemanticKernel.ChatCompletion;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using TbSkillBL = App.BL.AIAgent.AiSkill.AppAgentSkillSetBL;
using TbToolBL  = App.BL.TenantBusiness.AppAgentToolRegisterBL;
using TbMcpBL   = App.BL.TenantBusiness.AppAgentMcpServerBL;
using TbToolDto = App.BL.TenantBusiness.AppAgentToolRegisterDto;
using TbMcpDto  = App.BL.TenantBusiness.AppAgentMcpServerDto;
using TbSkillSetDto = App.BL.AIAgent.AiSkill.AppAgentSkillSetDto;
using SkillLib  = App.BL.AppMgr.AiSkill.AppAISkillBL;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Semantic Kernel–based agentic loop for the generic agent framework.
    /// Uses ChatCompletionAgent + InvokeStreamingAsync; SK handles all provider
    /// format differences (Anthropic/OpenAI/Gemini) internally.
    ///
    /// Registered tools (AppAgentToolRegister) are wrapped as KernelFunctions via
    /// KernelFunctionFactory.CreateFromMethod and dispatched through AppAgentToolEngine.
    /// MCP servers are connected via McpClient + HttpClientTransport (StreamableHttp);
    /// tools are wrapped manually — NOT via AsKernelFunction() which causes
    /// MissingMethodException due to Microsoft.Extensions.AI version mismatch.
    /// </summary>
    public static class SharedAgentEngine
    {
        private static readonly HttpClient McpHttpClient = McpConnectionHelper.CreateHttpClient();
        private const int DefaultMaxToolResultChars = 32000;
        /// <summary>Large PLM list tools (hundreds of wide rows) often exceed 30s; fail-closed cancel looked like “empty/partial” tool results.</summary>
        private const int McpToolCallTimeoutSeconds  = 180;

        /// <summary>Capability marker tool in library data-analyze. Presence (subscribed, not excluded) enables followups inject.</summary>
        private const string DataAnalyzeToolName = "data_analyze";
        private const string PromptHintToolType = "PromptHint";
        private const string UniversalBasePrompt = @"

## General Agent
You are General Agent, the built-in general work agent for this application — like a family clinic: triage first, then treat only if no specialist fits.
Understand the user's goal. Skills are reusable operating instructions for this chat run. Follow them when relevant, but do not claim a skill was used unless it was actually loaded.
Ask the user concise questions when required inputs are missing.
Do not call call_agent. Nothing switches until the user confirms the hand-off card. Do not claim the chat was switched.";

        /// <summary>
        /// Appended only in General mode, after Tools Prefer, so specialist triage wins
        /// when a configured Specialist also matches the task.
        /// </summary>
        private static readonly string UniversalHandoffPreferHardRule = @"

## Specialist hand-off (platform hard rule — General Agent only)
For multi-step goals the platform shows an agent plan first (flowchart steps). After the user approves, it offers Hand-off for Step 1 only.
Live import (sample/structure → configure → import live JSON/Excel/API, often with Forms): Workflow Agent owns the trunk.
Import Setting Configurator only does mapping + staging tables; live loads use Workflow Import-type tasks. Hand off Workflow first — do not start with Import Setting or App Builder.
If the user stayed in this chat, complete the request with tools. Do not call propose_specialist_handoff or call_agent.";

        /// <summary>
        /// Generic hierarchical Workflow construction (loop→child, multi-task pipelines, …) — not Import-only.
        /// </summary>
        private static readonly string WorkflowConstructionShellFirstHardRule = @"

## Workflow construction trunk (platform hard rule)
Complex / hierarchical Workflow builds use agent-plan Steps first — not only Import trunks.
Order (shell-first — do not reorder):
1) If the platform already showed the Steps card and the user clicked Approve plan — do NOT ask_user again for the same plan.
2) Create Automation + placeholder tasks first: create_workflow (if needed) + add_task types/names and/or attach_external edges. Omit setting ids, Iteration DataSet SQL, LLM prompts, and KEY maps until fill steps.
3) workflow_open / request_workflow_reload so the left tree shows the empty shell.
4) Only THEN fill Current tasks (Iteration DataSet/KEY, batchLoopKeyMap, API/DT, Prompt LLM, Execute SQL, or Hand off leaf specialists when the plan says so).
Loop table → call existing child Workflow:
Resolve the exact requested child name and real root command before attaching it. If missing or ambiguous, ask the user; never substitute a similar Workflow. Preserve the requested parent name and source table. A missing source table also requires clarification; do not silently switch tables or restrict an each-row loop.
✓ Shell = NEW parent create_workflow + add_task {key:'iterate_each_row',name:'Iteration Loop',actionType:200} + attach_external {parent:'iterate_each_row',transaction:<child Workflow id>,task:<child root Composition id>}. Required tree: Workflow root -> independent Iteration Loop -> external child Workflow. Keep Iteration off on the Workflow root. Do NOT copy child tasks into the parent.
✓ Fill after shell: enable Iteration on the independent loop task with a real DataSet KEY column; map KEY → child Level-1 field (batchLoopKeyMapToFieldId).
For continue-on-child-failure, update the parent's external edge with set_edge {parent:<loop command>,transaction:<child Workflow id>,task:<child root id>,continueOnError:true}. peerKeyMap only maps the KEY. Configure child logging with workflow_config_one_task scoped to the parent Workflow and commandId=<child root>, actionAttribute.IsLogCommandStartEnd=true and IsLogErrorDetails=true. Validate the parent with expected child, input field, KEY and requireContinueOnError=true before claiming completion.
✗ Forbidden: skip Approve; configure Iteration/DataSet before the placeholder tree; invent a second create_workflow for an existing child.";

        private static readonly string WorkflowOwnedLiveImportHardRule = @"

## Live import trunk (platform hard rule)
Import Setting = mapping + staging tables from a sample. It does NOT run production/live bulk loads.
Live JSON / Excel / API import runs through Workflow Import-type tasks (e.g. 66 / 76 / 71).
When the user wants sample → configs → live import (and optional Forms): YOU (Workflow Agent) own the trunk.
Order (shell-first — do not reorder):
1) If the platform already showed the trunk flowchart and the user clicked Approve plan — do NOT ask_user again for the same plan (no second ""Approve Plan & Start"").
2) Create Automation + placeholder tasks first: create_workflow (if needed) + add_task for the full Import/live task tree (types + names under the root). Omit jsonImportSettingId (66/76) and restApiDbImportSettingId (71) until API/Import configuration is ready; never invent IDs.
3) workflow_open (or request_workflow_reload inside the editor) so the user sees the empty-but-typed task tree on the left.
4) Only THEN configure provider/API, capture the real sample, and create/modify Import Setting mapping/staging using local api_cfg_* / import_cfg_* tools. Workflow owns this work. Resolve create vs modify explicitly; never infer IDs from unrelated settings.
5) After Import Setting is ready: BIND setting ids onto the scaffolded tasks; then MANDATORY interactive live FilePath gate for JSON/Excel (see Import FilePath gate below). API 71 skips FilePath. Never invent a path.
6) After bind+FilePath: follow the agent plan Current step (finish, Hand off that step's Specialist — App Builder/Forms/Search is only when the plan lists it — or Workflow-owned work like schedule).
✗ Forbidden: hand off to API Provider / Import Setting / Forms while Current is Create Automation + placeholder tasks or the Workflow still has only an empty root Composition / no placeholder child tasks. Platform REFUSES those Hand-offs.
✗ Forbidden: invent JsonFileTableImportSetting / sample JSON / fields / mappings before a real user sample file exists.
✗ Forbidden after Import Setting return: hand off Import Setting again instead of bind + FilePath gate.";

        /// <summary>
        /// Import Setting Agent: sample schema must come from user file upload / server path — never invented JSON.
        /// </summary>
        private static readonly string ImportSampleMustComeFromFileHardRule = @"

## Import Setting create vs modify (platform hard rule — Workflow decides)
Workflow owns the decision. Read the handoff Goal / seedGoal / reason:
✓ CREATE NEW (no settingParameterId, or mode=create / ""create new""): first durable write is import_cfg_create_from_api (API) or pick_json_sample → create_from_json_file (JSON). Do NOT finish on a leftover listed id.
✓ MODIFY existing (Workflow named settingParameterId=N / mode=modify / Reuse / load & edit): get_setting / open that id → mapping / ensure_tables — do NOT create a duplicate.
✓ import_cfg_list_settings is optional context only — never invent create vs modify from the list alone.
✗ FORBIDDEN: STOP the branch, FinalResponse with Error Encountered, or returnToCaller solely because an OLD Import Setting will not open (on CREATE: CONTINUE create_from_api / create_from_json_file on a live ApiOperation).
✗ FORBIDDEN: on a CREATE handoff, ensure_tables / returnToCaller on a leftover listed id.
✗ FORBIDDEN: skip create_from_api / capture_sample on CREATE because a handoff said ""Do NOT call APIs"" (export rule does not apply on Import Setting leaves).
✓ If parent ApiOperation was deleted on CREATE: recreate/upsert the API, then import_cfg_create_from_api — do not insist on repairing an orphan Import Setting first.

## Import CREATE — resolve ApiOperation by user/handoff URL (platform)
On CREATE Import Setting, find a LIVE ApiOperation using the API URL from the user request / handoff (API_URL_HINT lines).
✓ REQUIRED first: import_cfg_resolve_api_for_create(apiUrl=…) or api_cfg_list_apis(urlContains=…) → import_cfg_create_from_api(apiOperationId=… or apiUrl=…).
✓ create_from_api AUTO live-captures sample (same as Send Request) when JsonSampleData is empty — do not ask rebuild-vs-use first.
✓ If auto-capture / URL resolve fails: platform ask_user Create new API vs Open existing API editor (api_cfg_open). Follow that choice.
✓ create_from_api preview → ask_user Confirm create Import Setting only (not rebuild API).
✗ FORBIDDEN on CREATE before a NEW trusted Import Setting: list/get/ensure/mapping tools against leftover Import Settings.
✗ FORBIDDEN: import_cfg_list_settings → take ParentOperationId / old Import Setting id as apiOperationId (often deleted).
✗ FORBIDDEN ask_user: ""rebuild/recreate API vs use the one I found"" before trying auto-capture — platform offers Create-new vs Open-API only after simple fix fails.
✗ FORBIDDEN: stop / FinalResponse / returnToCaller after create_from_api fails — follow tool next and retry create.

## JSON sample source (platform hard rule — cannot invent schema)
For a NEW JsonFileTableImportSetting (or replacing JSON File sample) — only when the user asked to create/get started, or Workflow handed you this branch:
1) Call import_cfg_pick_json_sample() with NO suggestedPath (opens File MGT Upload / Select). Only if the user already typed an absolute path → pick(suggestedPath).
2) IMMEDIATELY import_cfg_create_from_json_file(fileId=…) or create_from_json_file(localFilePath=…) — platform creates now (no Confirm card). Do NOT ask_user Confirm & Start Creating.
3) After create (JSON or API): PLATFORM asks GATE — Open Import Setting Editor vs Auto-suggest (create_from_api / propose_mapping enforce this; do not invent mapping silently).
4) If Auto-suggest → IMMEDIATELY import_cfg_propose_mapping — platform AUTO-APPLIES recommended mapping (no second ask for Open UI). Then ensure_tables → test_import.
5) If Open Editor → editor opens; propose_mapping returns plans — REQUIRED ask_user for tables/columns/Logical Keys; wait so the user can correct before apply.
✗ FORBIDDEN: API or JSON mapping auto-apply without that GATE.
✗ FORBIDDEN: after Auto-suggest, ask_user again for plan_full/plan_core / Open Editor vs follow suggestions.
✗ FORBIDDEN: create_from_json_file(sampleJson=…) / update_sample(sampleJson=…) with model-authored or pasted JSON.
✗ FORBIDDEN: show Open Editor vs Auto-suggest BEFORE create_from_json_file succeeds (no setting yet).
✗ FORBIDDEN: invent JSON fields, table columns, SchemaDataSetMapping, or logical keys without a real user sample file.
✗ FORBIDDEN: create an empty Import Setting shell and guess the structure.
✗ FORBIDDEN: on mere open of JSON Import Management (welcome / session_start / no create request) — do NOT auto-call pick_json_sample or open the upload popup.
If pick/upload is cancelled: stop and wait — do not invent a sample to continue.

## Post-mapping when editor is NOT open (platform)
After Auto-suggest GATE (or apply_mapping_patch) with no left Import Setting UI:
User already chose the recommended path — finish it: ensure_tables → test_import (use each tool's HITL confirm).
✗ FORBIDDEN: ask_user for left-editor Review, Open Editor, plan_full vs configure-myself, or Sync/Stop forks that pause the recommended path.
✓ Only ask_user if ensure/test fails or inspect requires Drop|Modify|Leave on existing tables.
Then returnToCaller when this is a Workflow branch.";

        /// <summary>Injected after the platform trunk-plan Approve so the model does not re-ask.</summary>
        private static readonly string AgentPlanAlreadyApprovedHardRule = @"

## Agent plan already approved (platform)
The user already approved the agent plan in the platform Steps UI (Approve plan). Keep building automatically — do not pause for another plan card.
✗ FORBIDDEN ask_user for: ""Approve Plan & Start Import"", ""Approve this plan"", ""proposed automated import plan"", Path B / Style 2 checklists, or contextKey confirm_agent_plan / approve_plan. The platform REFUSES those (PLAN_ALREADY_APPROVED) — treat the error as a signal to call write tools immediately.
✓ Immediately continue Current Step with tools (no second Approve).
✓ When Current is Create Automation + placeholder tasks: THIS TURN call workflow_plan_configuration with create_workflow + add_task placeholders, then apply/open. Do NOT only list/validate an older Workflow and claim that step Done.
✗ FORBIDDEN: reuse an existing Automation (e.g. list workflows → get_tasks on an old id) as Create Automation completion. Create a NEW Workflow for this approved plan unless the user explicitly asked to reopen that id.
✗ FORBIDDEN: api_cfg_upsert_api / Reuse-vs-Create-API ask_user / import_cfg_* / Forms while Current is Create Automation + placeholder tasks — platform removes those tools and REFUSES them.
✗ FORBIDDEN: propose_specialist_handoff to app-api-configurator / app-import-configurator / app-builder while Current is Create Automation + placeholder tasks — platform REFUSES until the new shell exists.
✓ List→loop→detail: Step 1 = Create Automation + placeholder tasks (list 71 → Iteration → detail 71, omit setting ids). Later steps fill each named Workflow task (API → Import Setting → bind). Then Iteration KEY + detail param→-1.
✓ Loop table → call existing child Workflow: Step 1 = create_workflow + add_task(actionType:200, name:'Iteration Loop', key:'iterate_each_row') + attach_external(parent:'iterate_each_row', child transaction/root). Later steps fill that independent loop's Iteration DataSet/KEY, then the child's input mapping. Keep the Workflow root outside Iteration. Do NOT copy child tasks into the parent.
✓ For JSON/Excel/API live-import trunk: workflow_plan_configuration (create_workflow + Import-type task tree 66/76/71) then apply (AUTO-APPLIES); omit jsonImportSettingId / restApiDbImportSettingId until Import Setting returns — shell-first, bind later; then FilePath gate for 66/76 only.
✗ Do NOT invent samples / skip the approved order of Steps. ✗ Do NOT Hand off to API Config before the Workflow placeholder task tree exists.";

        /// <summary>Mandatory interactive FilePath for Import JSON/Excel file tasks (66/67/76/77).</summary>
        private static readonly string ImportFilePathInteractiveHardRule = @"

## Import FilePath gate (platform — REQUIRED for Import file tasks 66/67/76/77)
Import Setting sample ≠ live load path. ActionAttribute.FilePath MUST be set via user interaction before you claim the Import task is complete.
✗ Do NOT invent FilePath, reuse the sample path, leave FilePath empty, or skip ask_user.
✗ Do NOT put all source types only in chat prose — use ask_user controls.

Step A — ask_user(mode=single_choice, contextKey=import_filepath_source_type, ui=button_group). optionsJson display text must be plain (no **bold**). Use EXACTLY these id|display pairs:
  server_folder | Server folder path (all files in a disk folder)
  server_file | Server file path (one disk file)
  file_url | File URL (http/https one file)
  ftp_folder | FTP folder path
  ftp_file | FTP file path
  app_file_mgt_folder | App File Management folder
  app_file_mgt_file | App File Management file

Step B — ONLY after Step A answer:
  • server_folder / server_file / file_url / ftp_folder / ftp_file → ask_user(mode=text, contextKey=import_filepath_value) with a short prompt + 1–2 examples for that type. For ftp_* also ask FtpUserName / FtpPassword (same ask or follow-up) before apply.
  • app_file_mgt_file → call workflow_pick_live_import_source(mode=file); set FilePath to appfile:{fileId} from the result. Do NOT ask the user to type a file id when the picker can open.
  • app_file_mgt_folder → call workflow_pick_live_import_source(mode=folder); set FilePath to appfilefolder:{folderId}. If picker unavailable, ask_user(mode=text) for numeric folderId only.

Step C — workflow_config_one_task optionsJson: { filePath, ftpUserName?, ftpPassword? } — platform AUTO-APPLIES (no Apply card) → request_workflow_reload.
Done only when Import task has setting id (66/67) AND non-empty FilePath. API Import (71) skips this FilePath gate.";

        private static readonly string AfterImportSettingReturnHardRule = @"

## After Import Setting return (platform — continue trunk)
Import Setting just returned with settingParameterId (+ staging tables). YOU are the Workflow trunk owner again.
Follow the Remaining agent plan Current step — do NOT assume FilePath is always next.
1) request_workflow_reload so the left editor shows any platform auto-bind (restApiDbImportSettingId / jsonImportSettingId / excelImportSettingId).
2) If Current/Bind still has Import Setting id 0 on THAT task: workflow_config_one_task with the Returned id (AUTO-APPLIES).
3) FilePath gate ONLY for JSON/Excel (66/76) when FilePath is still empty. ✗ FORBIDDEN inventing FilePath for API Import (71).
4) list→loop→detail: if Current is Configure Iteration / Loop and list Import is already bound: configure IsBatchCommand + Iteration DataSet/KEY on the Loop Composition THIS TURN. Do NOT re-Hand off Import for the list task. Do NOT stall on FilePath.
5) After Iteration is ON, if Current is Detail Import Setting: Hand off Import Setting (mode=create) for the detail child under the loop.
6) Publish: platform may auto Add To Main Menu under Workflow Automation; if missing workflow_publish_to_main_menu. Say only ""Added Workflow to Workflow Automation menu (Add To Main Menu)"".
✗ FORBIDDEN: describe Add To Main Menu as Created Search View for imported table data.
✗ FORBIDDEN: propose returnToCaller — you ARE the trunk.
✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again for an already-bound list Import task.
✗ FORBIDDEN: FinalResponse-only / ask the user to type CONTINUE — call tools THIS TURN.
✗ This rule applies ONLY when the latest return is from Import Setting — NOT after Returned from App Builder.";

        private static readonly string AfterSpecialistBranchReturnHardRule = @"

## After Specialist branch return (platform — continue trunk)
A Specialist just returned (branch complete). YOU are the Workflow trunk owner again.
✓ Follow the Remaining agent plan (plan-driven): Done → finish; next Specialist → Hand off that ownerSkillKey; Workflow-owned → do it here.
✗ FORBIDDEN: propose_specialist_handoff to the SAME Specialist that just returned (empty Hand off ping-pong — platform REFUSES).
✗ FORBIDDEN: propose_specialist_handoff(app-import-configurator) again unless Current is Import Setting.
✗ FORBIDDEN: re-run FilePath gate / bind Import Setting as if Import just returned (unless Current is still Bind).
✗ FORBIDDEN: invent App Builder / Forms / Search unless the plan Current step asks for it (or the user explicitly asks).
✓ If the user asks to create/change a schedule, frequency, auto-run, or Run Now: do that NOW with workflow_get_scheduler / workflow_setup_scheduler / workflow_set_scheduler_status / workflow_run_scheduler_now — do NOT re-show the live-import Agent plan.";

        /// <summary>
        /// Injected on every platform auto-continue / Return turn so the model cannot idle-exit.
        /// </summary>
        private static readonly string PlatformContinueMustActHardRule = @"

## Platform continue (hard rule — this turn)
This turn was started by the platform after Hand off Return (or Resume trunk) — NOT by a casual user chat.
✓ You MUST call tools this turn: agent_plan_advance when evidence already satisfied Current, and/or propose_specialist_handoff only if Specialist work is still missing, and/or Workflow fill tools.
✗ FORBIDDEN: FinalResponse-only summary with no tool calls when Current still has work (Bind, FilePath, Hand off, schedule, scaffold, …).
✗ FORBIDDEN: ask the user to type CONTINUE / say you are waiting — keep working, advance the plan, or show the Hand-off card.
";

        private static readonly string WorkflowSchedulerRequestHardRule = @"

## Scheduler request (platform hard rule — this turn)
The user asked to create or change a BACKEND schedule (frequency / schedule job / auto-run / Run Now).
✓ Do THAT now with: workflow_get_scheduler → workflow_setup_scheduler (Preview → ask_user → confirmed=true) → ask activateNow / workflow_set_scheduler_status → optional workflow_run_scheduler_now.
✓ Target the Workflow open in this editor (omit workflowTransactionId) unless they named another id.
✗ FORBIDDEN this turn: re-emit or re-approve the Live import / list→loop Agent plan Steps card.
✗ FORBIDDEN: propose_specialist_handoff, create_workflow, or Import Setting work unless the user also asked for those.
✗ FORBIDDEN: invent schtasks / Windows Task Scheduler / AppWinSchedule.exe — use AppWorkflowScheduleJob tools only.";

        private static readonly string StuckAfterImportBoundContinueTrunkHardRule = @"

## Bind+FilePath done — continue trunk (platform — LLM decides)
Import Setting is bound and live FilePath is set (menu may already be published). Leave Bind; decide next from evidence.
✓ If Current looks like API/Import but user already Reused Import Settings (parent APIs exist): agent_plan_advance — do NOT Hand off API Provider.
✓ If Current is a Specialist step AND that work is still missing: propose_specialist_handoff(targetSkillKey=<ownerSkillKey>, returnToCaller=false).
✓ If Current is Done/finish: summarize and finish.
✓ If Current is Workflow-owned (Iteration, schedule, more tasks, …): do that work here.
✗ FORBIDDEN: hard-wire App Builder / Forms / API Hand off when evidence already satisfied the step.
✗ FORBIDDEN: re-open Import Setting.";
        private static readonly string RedirectLiveImportToWorkflowHardRule = @"

## Live import routing (platform hard rule)
This request needs live/production import via Workflow Import tasks. Import Setting alone is only mapping/staging.
Hand off to app-workflow-configurator (Workflow Agent) as the trunk owner. Do not invent the full live pipeline here.
After Workflow returns, continue only if asked.";

        /// <summary>
        /// Workflow already handed this specialist the Import/Forms branch. Do the leaf work; do not bounce to Workflow.
        /// </summary>
        private static readonly string LiveImportBranchLeafHardRule = @"

## Live import BRANCH (platform hard rule — you are the leaf, not the trunk)
The Workflow Agent already owns the live-import trunk and handed this branch to YOU.
Do your specialist work now for THIS branch only — follow handoff seedGoal (create vs modify). App Builder/Forms is only when that leaf was handed.
Import Setting CREATE (JSON): import_cfg_pick_json_sample() → create_from_json_file — never invent sampleJson/fields/columns/mappings.
Import Setting CREATE (API): import_cfg_resolve_api_for_create(apiUrl=API_URL_HINT) → capture_sample if needed → create_from_api. ✗ FORBIDDEN: ParentOperationId from old Import Settings. If create fails: follow tool next and retry — never stop or return on a leftover Import Setting.
Import Setting MODIFY: load the Workflow-named settingParameterId → mapping / ensure_tables — do not create a duplicate.
After create (JSON or API): PLATFORM GATE Open Editor vs Auto-suggest — Open → mapping plans + user can correct; Auto → propose_mapping auto-applies. Never silent-apply API mapping without GATE.
✗ FORBIDDEN: propose_specialist_handoff(returnToCaller=true) as the FIRST action after Hand off — do create/mapping/ensure work THIS turn first.
✗ FORBIDDEN: returnToCaller with a leftover LIST Import Setting id (already on the Workflow) when IMPORT_BRANCH_MODE=create — create a NEW setting for THIS branch.
✗ FORBIDDEN: propose_specialist_handoff(returnToCaller=true) while the branch is unfinished (no settingParameterId, empty SchemaDataSetMapping, or no GeneratedTableNameList). The platform will REFUSE early Return.
✗ FORBIDDEN: FinalResponse / stop the branch solely because Return was refused — CONTINUE the missing step, then retry returnToCaller.
✗ Do NOT ask the user to Approve a live-import plan again until YOUR branch outcomes exist.
✓ Only after settingParameterId + SchemaDataSetMapping + staging tables: propose_specialist_handoff(returnToCaller=true, seedGoal=settingParameterId=<id> + tables + remaining trunk).";
        /// <summary>
        /// Platform hard rule — always appended to Instructions. Not stored in AppAgentSkillSet;
        /// admins cannot turn it off. Prefer tools over model-invented data/UI/files.
        /// </summary>
        private const string ToolsPreferHardRule = @"

## Tools Prefer (platform hard rule — cannot be disabled)
For ANY task, if a registered or built-in tool can do the work, you MUST call that tool. Never do the work only inside the model when a tool exists.
This applies to every capability that has a tool, including but not limited to:
- Fetch / query data (SQL, API, search)
- Large/unbounded row fetches → execute_sql (COUNT first; ≤250 rows auto-shows all unless user asked for N or SQL has hard TOP N; larger → confirm_row_limit). When user wants N rows: TOP N / SP args / render_interactive limit=N; FinalResponse must match display_rows/RowCount.
- Aggregations and analysis (GROUP BY, SUM, count, distribution, ranges, breakdowns) → ask_user(confirm_kpi_dashboard) then data_analyze and/or SQL — never FinalResponse-only tables
- Result UI (KPI, chart, dashboard, grid) → render_interactive / render_none_interactive
- Card/table field selection → prepare_ui_render_polish (templates + ≤10 sample rows) then cache_ui_render_polish with AiPolishedRenderSpec (structure only). Never merge Result rows into HTML in the model; GENERATE binds all N rows.
- Exports and documents (CSV, Excel, Word, PDF, PPTX) → export_* / document tools
- Any other subscribed or built-in tool that matches the user intent
FinalResponse may briefly explain outcomes and point to Result / files. It must NOT invent numeric tables, HTML dashboards, or file contents that a tool should produce.
If several tools could work, choose the most specific and call it. If no suitable tool is available, say that clearly — do not fake the output.";

        /// <summary>
        /// Injected when data_analyze is subscribed. Biases multi-part analysis asks toward
        /// ask_user(KPI) + data_analyze + render — not LLM-only markdown tables.
        /// </summary>
        private const string AnalysisPathHardRule = @"

## Analysis path (platform hard rule — when data_analyze is available)
Treat as analysis-like ONLY when the user asks to analyze / group by / break down / distribution / ranges / buckets / KPI / metrics / how many / count by / multi-part insight lists.
Do NOT treat plain ""show / display / grid view / card view"" as analysis — no ask_user KPI gate for those.

### Large data / row limit (Interactive — always)
For detail SELECT: execute_sql COUNTs first; may ask confirm_row_limit.
- User asked for N (e.g. 10 latest): TOP N, SP args (top/limit), render_interactive limit=N.
- Hard TOP N honored when total ≤ 250; else turn intent caps fetch/render.
- If counted rows ≤ 250 and no specific N: may fetch all without ask.
- If larger: TOP N (from user intent when set) / TOP 100 / TOP 1000 / All N.
- Stored procedures: pass row-limit args when the register supports them.
- Scalar COUNT(*) / GROUP BY skip this gate.

### Show grid + card on ONE Result page (not analysis)
When the user asks to show both grid and card (or table + cards) without analysis:
- Call render_interactive ONCE with layout=page, dataset_name, and specJson including views + sectionTitles.
- sectionTitles (required when stacking): short, user-facing labels derived from the user's question — NOT literal ""Grid""/""Cards""/""Table"". Example: {""views"":[""table"",""cards""],""cardsPerRow"":3,""sectionTitles"":{""table"":""Body parts — table"",""cards"":""Body parts — cards""}}.
- Result shows BOTH views stacked on one page (collapse/expand sections). There is NO view toggle or view selector — do not claim one in FinalResponse.
- Do NOT emit three separate Results (dashboard + grid + card).
- Do NOT call ask_user(confirm_kpi_dashboard) just for multi-view show.
- Prefer render_interactive; for row volume use confirm_row_limit (above), not a silent full fetch.

### Analysis-like asks (Interactive mode)
1. Call ask_user FIRST — contextKey=confirm_kpi_dashboard, mode=single_choice (kpi_dashboard vs fetch_display). Bias kpi_dashboard.
2. After kpi_dashboard: cache rows → data_analyze → render_interactive layout=dashboard (one Result).
3. After fetch_display: fetch + render_interactive table and/or layout=page — no data_analyze.
4. Forbidden: FinalResponse-only numeric tables when data_analyze/render tools exist.
If kpi_dashboard already confirmed this chat, do not re-ask.";

        private const string FollowupsPromptHint = @"

## Follow-up suggestions (soft chips)
Only after this turn used data_analyze (or a confirmed KPI/dashboard analysis path). Never after show/search/fetch_display/render-only answers.
When allowed: if there are natural next questions, end your FinalResponse with a fenced code block whose language tag is followups, containing a JSON array of 2–3 short, specific questions (under ~12 words each). Example: [""Break this down by region"",""Which styles have negative margin?""].
Skip the block for yes/no, finished answers, or any turn that did not call data_analyze. Chips are non-blocking suggestions for the *user* to click (not ask_user). Do not call data_analyze (or any tool) because of chips — only if the user later asks. Do NOT put chart/dashboard/visualize render requests in chips — use render_none_interactive when the user asks for visuals. Keep ask_user for required Gate/confirmations only.";

        public static async Task RunAsync(
            string                skillKey,
            string                userMessage,
            List<JObject>         chatHistory,
            GenericAgentCallbacks callbacks,
            AppClientIdentity?    identity,
            CancellationToken     ct,
            string                workflowId = null,
            string                chatSessionKey = null,
            string                hostContextJson = null)
        {
            var log = NLog.LogManager.GetCurrentClassLogger();
            var runSw = System.Diagnostics.Stopwatch.StartNew();
            var previousHitl = AgentHitlBridge.Current;
            AgentHitlBridge.Current = callbacks;
            string boundChatKey = null;
            IDisposable agentLoopScope = null;
            try
            {
                var dsId = identity.HasValue ? identity.Value.DataSourceId : 0;
                var isUniversal = GeneralAgentConstants.IsGeneralAgentKey(skillKey);

                var skillSet = isUniversal
                    ? BuildUniversalSkillSet()
                    : (dsId > 0
                        ? TbSkillBL.GetByKey(skillKey, dsId)
                        : TbSkillBL.GetByKey(skillKey));
                if (skillSet == null)
                {
                    AgentLoopLog.Write("RUN_ERROR", "Skill key not found: " + skillKey);
                    await Safe(callbacks?.OnError, $"Skill key not found: {skillKey}").ConfigureAwait(false);
                    return;
                }

                // Hard rule: always inject (not editable via SkillSet UI / migrations).
                var systemPrompt = (skillSet.SystemPrompt ?? "") + ToolsPreferHardRule;
                var hasFormHost = !string.IsNullOrWhiteSpace(hostContextJson);
                if (hasFormHost)
                {
                    var isConfigurator = false;
                    var isAppBuilderHost = false;
                    int? hostSaasAppId = null;
                    string hostAppName = null;
                    try
                    {
                        var hostObj = Newtonsoft.Json.Linq.JObject.Parse(hostContextJson.Trim());
                        var mode = hostObj["mode"]?.ToString();
                        isConfigurator = string.Equals(mode, "configurator", StringComparison.OrdinalIgnoreCase);
                        hostSaasAppId = (hostObj["saasApplicationId"] ?? hostObj["SaasApplicationId"])?.Value<int?>();
                        hostAppName = (hostObj["applicationName"] ?? hostObj["ApplicationName"])?.Value<string>();
                        var surface = hostObj["surface"]?.ToString();
                        isAppBuilderHost =
                            string.Equals(mode, "appBuilder", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(surface, "myApplicationEditor", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { /* treat as form-data host */ }

                    // My Application Editor: never create a sibling SaasApplication package.
                    if (isAppBuilderHost && hostSaasAppId.HasValue && hostSaasAppId.Value > 0)
                    {
                        systemPrompt += $@"

## Current application (HostContext) — MANDATORY
You are inside My Application Editor for SaasApplicationId={hostSaasAppId.Value}"
                            + (string.IsNullOrWhiteSpace(hostAppName) ? "" : $" ({hostAppName})")
                            + $@".
✗ Do NOT call create_app_package to make a new application — it will only return this same Id.
✓ Pass saasApplicationId={hostSaasAppId.Value} to execute_approved_schema, create_entity_*, create_search*, add_*_to_menu.
✓ ""New transaction"" means a new Transaction under THIS application, not a new Application package.

";
                    }

                    if (isConfigurator)
                    {
                        systemPrompt += @"

## Open form Configurator
You configure durable metadata for the open Form/Search (fields, visibility, entities, commands listing). HostContextJson below is the config catalog — not business FormData.
Do NOT fill business field values. For FormData edits, tell the user to use the Assistant tab (App Form Agent).
Do NOT create applications, propose/execute schemas, create_hierarchy, or delete the open transaction/application.
Workflow: find_fields(name) → ask_user(mode=single_choice, optionsJson Yes/No buttons) → mutate with fieldId → request_form_reload.
Entity dropdowns: list_entity_data_sources / create_entity_simple_list / create_entity_from_table (saasApplicationId from HostContext) → set_field_entity → request_form_reload.
Never use ask_user mode=text for write confirms (that shows a free-text Submit box). Always pass optionsJson [{id,display}].
If HostContext.multiTransaction=true, find_fields groups by transaction then unit; writes resolve from fieldId — never tell the user to leave multi-form mode. Soft-hide preferred.

" + hostContextJson.Trim();
                    }
                    else
                    {
                        systemPrompt += @"

## Open transaction form
The user is editing an open transaction form. The JSON below is a catalog of units and fields (db + label), not live values. Call get_form_state with unitId and fields (JSON array of the db names or labels you need). Do not request the whole unit. Do not assume grid rows are in this JSON.
Do not call ask_user with contextKey confirm_kpi_dashboard. If the user asked to compare, rank, chart, or pick the best rows, call data_analyze and render_interactive. If they only asked to show data, use a table or cards.
HostContextJson may list more than one form (HEADER and MAIN in a transaction form group). set_fields writes matching one-to-one fields on every listed form unless the user named one form. update_grid applies only to the form that owns that unitId; a form without that grid is skipped and is not a failure. If the tool returns ok=true, the write succeeded — do not retry, do not add then delete the same rows.
Whenever you are unsure what to do — which form, which field, which action, or what the user meant — call ask_user with mode=single_choice or multi_choice and concrete optionsJson as [{id,display}]. Do not guess. Do not put the choices only in prompt text.
Field and grid writes use set_fields and update_grid. They appear on the form immediately and are not saved. units[].level is 1 header/sibling (set_fields), 2 child grid (update_grid), 3 sub-grid (update_grid with parentRowKey). Address a grid by unitId or unit path/name. To change EVERY row, call update_grid ONCE: op=update, omit rowKey, omit match, fieldsJson is one object (example Type=Bras). To change a subset, call once with match. Never loop update_grid per rowKey for the same column change. For add, call ONCE with fieldsJson as a JSON array of every new row. Dropdown/date/file values may be display text; the server coerces them. If the top-level ok is false, do not claim the grid changed. If ok is true, ignore skipped forms. Do not save unless the user asked to save, and then confirm with ask_user first. Save, delete, and server commands use run_command only after that confirmation. Refresh may use run_command without asking.
Linked Search and Link Target open the existing popup via open_linked_search and open_link_target. Wait for the user to confirm. Do not invent rows that the popup did not return.
A render button click arrives as a user message. If the user picked a row or a file, write it onto the form with set_fields or update_grid.

" + hostContextJson.Trim();
                    }
                }

                var userId    = identity.HasValue && identity.Value.UserId != null                      ? Convert.ToInt32(identity.Value.UserId)                      : 0;
                var companyId = identity.HasValue && identity.Value.CurrentWorkingCompanyId != null     ? Convert.ToInt32(identity.Value.CurrentWorkingCompanyId)      : 0;
                var resolvedChatKey = string.IsNullOrWhiteSpace(chatSessionKey)
                    ? (userId > 0 ? AppGenericAgentSessionBL.MakeFixedKey(skillKey, userId) : "")
                    : chatSessionKey.Trim();
                // Session fallback when tool dispatch loses AsyncLocal (row-limit ask_user).
                boundChatKey = resolvedChatKey;
                AgentHitlBridge.BindSession(boundChatKey, callbacks);
                if (hasFormHost)
                    FormHostContextStore.Set(boundChatKey, hostContextJson);
                var context   = new AgentToolContext
                {
                    ConnectionString = identity.HasValue ? identity.Value.CurrentUserDbConnectionString ?? "" : "",
                    DatabaseName     = identity.HasValue ? identity.Value.CurrentUserDataBaseName      ?? "" : "",
                    SessionId        = Guid.NewGuid().ToString("N"),
                    UserSessionId    = identity.HasValue ? identity.Value.SessionId?.ToString() ?? "" : "",
                    SkillKey         = skillKey,
                    UserId           = userId,
                    CompanyId        = companyId,
                    DataSourceId     = dsId,
                    LoginUserType    = identity.HasValue ? identity.Value.CurrentLoginUserType : 0,
                    IsDeterministic  = BackgroundAgentExecution.Current == null && string.Equals(skillSet.ExecutionMode, "Deterministic", StringComparison.OrdinalIgnoreCase),
                    WorkflowId       = string.IsNullOrEmpty(workflowId) ? Guid.NewGuid().ToString("N") : workflowId,
                    ChatSessionKey   = resolvedChatKey,
                    // Capture before tools run on Task.Run (HttpContext cleared). Prefer HostContext.serverRoot.
                    AppBaseUrl       = ResolveAgentAppBaseUrl(hostContextJson)
                };
                agentLoopScope = AgentLoopLog.Begin(context.SessionId, skillKey, resolvedChatKey);
                AgentLoopLog.Write("RUN_START", "");

                if (BackgroundAgentExecution.Current == null && !context.IsDeterministic && userId > 0 && dsId > 0)
                {
                    var saved = AppGenericAgentSessionBL.LoadBySessionKey(resolvedChatKey, skillKey, userId, dsId);
                    chatHistory = AgentConversationContextBL.ResolveRunHistory(saved?.Messages, chatHistory, userMessage);
                    AppGenericAgentSessionBL.PersistTurnStarted(skillKey, userId, dsId, resolvedChatKey, userMessage);
                }

                if (companyId > 0 && !string.IsNullOrWhiteSpace(resolvedChatKey))
                {
                    try { GenericAgentFileBL.EnsureRoot(resolvedChatKey, companyId, skillKey); }
                    catch (Exception swallowed) { SwallowLog.Write(swallowed, "official source seed must not fail the run"); }

                    try
                    {
                        var catalog = GenericAgentFileCatalogBL.LoadChatSourceCatalog(resolvedChatKey, companyId);
                        if (catalog?.Files == null || catalog.Files.Count == 0)
                            catalog = GenericAgentFileCatalogBL.LoadStarterCatalog(skillKey, companyId);
                        var catalogSummary = GenericAgentFileCatalogBL.BuildPromptSummary(catalog, "source/");
                        if (!string.IsNullOrWhiteSpace(catalogSummary))
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + catalogSummary;
                    }
                    catch (Exception swallowed) { SwallowLog.Write(swallowed, "catalog inject must not fail the run"); }
                }

                // If this chat already fetched get_database_schema for a DS, tell the model not to re-call.
                if (!string.IsNullOrWhiteSpace(resolvedChatKey))
                {
                    try
                    {
                        var schemaHint = AgentSchemaCacheBL.BuildSessionPromptHint(resolvedChatKey);
                        if (!string.IsNullOrWhiteSpace(schemaHint))
                            systemPrompt = (systemPrompt ?? "") + schemaHint;
                    }
                    catch (Exception swallowed) { SwallowLog.Write(swallowed, "schema session hint must not fail the run"); }
                }

                // Per-session instance pool keeps stateful plugin instances (e.g. SchemaDesignerPlugin)
                // alive across multiple tool calls within the same agent run.
                var instancePool = new Dictionary<string, object>(StringComparer.Ordinal);

                var enableThinkMode = skillSet.EnableThinkMode;

                // Build SK kernel from tenant Application Settings default provider
                var kernel = KernelFactory.Build(identity);
                kernel.FunctionInvocationFilters.Add(new AgentStepFilter(callbacks, enableThinkMode));
                var invocationFilter = new GenericAgentPruneFilter(BackgroundAgentExecution.Current?.Setting.MaxSteps ?? skillSet.MaxIterations, skillSet.MaxHistoryTokens, resolvedChatKey);
                kernel.AutoFunctionInvocationFilters.Add(invocationFilter);
                if (!string.IsNullOrWhiteSpace(resolvedChatKey) && !hasFormHost)
                {
                    try
                    {
                        await Documents.AgentDisplayRowLimitBL.ResolveTurnRowIntentAsync(
                            resolvedChatKey, userMessage, kernel, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception swallowed)
                    {
                        SwallowLog.Write(swallowed, "TOP N intent parse must not fail the run");
                        Documents.AgentDisplayRowLimitBL.SetTurnRowIntent(
                            resolvedChatKey,
                            Documents.AgentDisplayRowLimitBL.TryParseFromUserMessage(userMessage));
                    }
                }

                var isWorkflowSkill = string.Equals(skillKey, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase);
                var workflowIntent = isWorkflowSkill && BackgroundAgentExecution.Current == null && !context.IsDeterministic
                    ? await WorkflowTurnIntent.ClassifyAsync(userMessage, chatHistory, kernel, ct).ConfigureAwait(false)
                    : null;
                if (workflowIntent?.ClassificationFailed == true)
                {
                    AgentLoopLog.Write("RUN_STOP", "reason=workflow-intent-classification-unavailable");
                    await Safe(callbacks?.OnDone,
                        "Workflow request classification is unavailable after retry. This turn did not configure or run a Workflow. Please retry the request.").ConfigureAwait(false);
                    return;
                }
                var readOnlyWorkflowTurn = workflowIntent?.ReadOnly == true;
                // A new creation goal needs fresh approval; only explicit continuation recovers an old plan.
                var workflowPlanTurn = isWorkflowSkill && (workflowIntent == null || workflowIntent.UsesConstructionPlan);
                var workflowPlanRecoveryTurn = isWorkflowSkill
                    && (workflowIntent == null || workflowIntent.Kind == WorkflowIntentKind.Continue);
                if (workflowIntent != null)
                    AgentLoopLog.Write("WORKFLOW_INTENT", "intent=" + workflowIntent.Kind
                        + " readOnly=" + readOnlyWorkflowTurn + " constructionPlan=" + workflowPlanTurn);
                if (BackgroundAgentExecution.Current == null && !readOnlyWorkflowTurn
                    && (workflowIntent == null || workflowIntent.Kind == WorkflowIntentKind.OtherAction))
                {
                    var transactionHandoff = await StandaloneTransactionRequest.TryRouteAsync(userMessage, chatHistory, context,
                        goal => SpecialistHandoffPlugin.ProposeSpecialistHandoff(AppBuilderEditorConstants.SkillKey,
                            "The current request creates a business transaction and its command; App Builder owns this standalone work.",
                            seedGoal: goal, context: context)).ConfigureAwait(false);
                    if (transactionHandoff != null)
                    {
                        var result = JObject.Parse(transactionHandoff);
                        var reply = result.Value<bool?>("ok") == true && result.Value<bool?>("proposed") == true
                            ? "" : "Transaction handoff could not be opened: " + result.Value<string>("error");
                        runSw.Stop();
                        AgentLoopLog.Write("RUN_DONE", "ms=" + runSw.ElapsedMilliseconds + " reason=standalone-transaction-handoff");
                        await Safe(callbacks?.OnDone, reply).ConfigureAwait(false);
                        return;
                    }
                }
                if (string.Equals(skillKey, AppBuilderEditorConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                    systemPrompt += StandaloneTransactionRequest.BuilderInstructions;
                if (isWorkflowSkill && !readOnlyWorkflowTurn) systemPrompt += WorkflowPipelineAgentRules.Instructions;
                // Chat-plan recovery and UI handoff cards do not drive a background command.
                if (BackgroundAgentExecution.Current == null && !readOnlyWorkflowTurn)
                {
                    var schedulerRequest = workflowIntent != null
                        ? workflowIntent.Kind == WorkflowIntentKind.Schedule
                        : AgentPlanBL.LooksLikeSchedulerRequest(userMessage);
                    var workflowOwnedLive = !schedulerRequest && (workflowIntent == null || workflowPlanTurn)
                        && AgentPlanBL.LooksWorkflowOwnedLiveImport(userMessage, chatHistory);
                    var needsWorkflowConstructionPlan = !schedulerRequest
                        && (workflowIntent != null ? workflowPlanTurn
                            : AgentPlanPlannerBL.LooksNeedsWorkflowConstructionPlan(userMessage, chatHistory));
                    var isImportSkill = string.Equals(
                        skillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase);

                    // Always for Import Setting Agent: schema from user file only — never invent sampleJson.
                    if (isImportSkill)
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + ImportSampleMustComeFromFileHardRule;

                    // CREATE branch: block leftover Import Setting tools even if the model still calls them.
                    if (isImportSkill
                        && ImportCreateBranchGateBL.IsImportCreateMode(new AgentToolContext
                        {
                            ChatSessionKey = resolvedChatKey,
                            SkillKey = skillKey,
                            UserId = userId,
                            DataSourceId = dsId
                        }))
                    {
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + ImportCreatePhaseOnlyHardRule;
                        kernel.AutoFunctionInvocationFilters.Add(
                            new ImportCreatePhaseToolGateFilter(resolvedChatKey, skillKey, userId, dsId));
                    }

                    // Schedule create/change must bypass live-import Steps gate (history often still looks like import).
                    if (isWorkflowSkill && schedulerRequest)
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + WorkflowSchedulerRequestHardRule;

                    if (isUniversal)
                    {
                        var skillPrompt = await BuildUniversalSkillPromptAsync(
                            dsId, userMessage, chatHistory, kernel, callbacks, ct).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(skillPrompt))
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + skillPrompt;
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + UniversalHandoffPreferHardRule;
                        var stayHere = await OfferSpecialistHandoffAsync(
                            dsId, userMessage, chatHistory, kernel, callbacks, ct,
                            resolvedChatKey, userId).ConfigureAwait(false);
                        if (!stayHere)
                        {
                            runSw.Stop();
                            AgentLoopLog.Write("RUN_DONE", "ms=" + runSw.ElapsedMilliseconds + " reason=handoff-skip");
                            await Safe(callbacks?.OnDone, "").ConfigureAwait(false);
                            return;
                        }
                    }
                    else if (isWorkflowSkill && schedulerRequest)
                    {
                        // Already injected WorkflowSchedulerRequestHardRule — skip import trunk / return branches.
                    }
                    else if (workflowPlanRecoveryTurn && LooksLikeNonImportSpecialistBranchReturn(userMessage, chatHistory))
                    {
                        // Forms/App Builder (or other Specialist) returned — force-advance if pointer lagged,
                        // then platform-drive next action (Hand off / Finish / ContinueInPlace).
                        var returnedSkill = InferReturnedSpecialistSkillKey(
                            LatestReturnedFromStamp(userMessage, chatHistory));
                        try
                        {
                            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                                resolvedChatKey, skillKey, userId, dsId);
                            var plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                            if (!string.IsNullOrWhiteSpace(returnedSkill)
                                && !AgentPlanBL.SpecialistBranchAlreadyCompleted(plan, returnedSkill))
                            {
                                plan = AgentPlanRuntimeBL.AdvanceAfterBranchReturn(plan, returnedSkill);
                                await AgentPlanRuntimeBL.EmitAndPersistAsync(
                                    context,
                                    skillKey,
                                    plan,
                                    "Agent plan advanced after return from " + returnedSkill + ".")
                                    .ConfigureAwait(false);
                            }

                            var forced = await AgentPlanRuntimeBL.TryForceContinueAfterReturnAsync(
                                    context, 0, returnedSkill)
                                .ConfigureAwait(false);
                            if (forced != null && forced.Value<bool?>("specialistHandoffProposed") == true)
                            {
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds
                                    + " reason=specialist-return-force-handoff");
                                await Safe(callbacks?.OnDone, "").ConfigureAwait(false);
                                return;
                            }
                            var specialistSaysDone = forced != null
                                && (forced.Value<bool?>("agentPlanFinished") == true
                                    || string.Equals(forced.Value<string>("nextAction"), "Finish",
                                        StringComparison.OrdinalIgnoreCase)
                                    || AgentPlanBL.IsPlanCompleteOrFinish(plan));
                            var trunkBindStillNeeded = false;
                            if (specialistSaysDone)
                            {
                                try
                                {
                                    trunkBindStillNeeded =
                                        AgentPlanRuntimeBL.WorkflowImportBindStillNeeded(0, context);
                                }
                                catch { /* non-blocking */ }
                            }
                            if (specialistSaysDone && !trunkBindStillNeeded)
                            {
                                var doneMsg =
                                    "Specialist branch returned and the remaining agent plan is Done. "
                                    + "Workflow trunk is complete unless you ask for more "
                                    + "(schedule, extra tasks, etc.).";
                                await Safe(callbacks?.OnToken, doneMsg).ConfigureAwait(false);
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds + " reason=specialist-return-plan-done");
                                await Safe(callbacks?.OnDone, doneMsg).ConfigureAwait(false);
                                return;
                            }
                            if (forced != null || trunkBindStillNeeded)
                            {
                                systemPrompt = (systemPrompt ?? "") + "\n\n"
                                    + "## Platform continue after Return (must act this turn)\n"
                                    + (trunkBindStillNeeded
                                        ? "Plan pointer may say Done, but list→loop→detail / Import bind is still incomplete "
                                          + "(Iteration Main Loop, detail Import Setting, or KEY map). "
                                          + "Do NOT summarize Done. Configure loop + detail THIS TURN "
                                          + "(or Hand off Import Setting for the unbound detail task).\n"
                                        : "")
                                    + (forced != null
                                        ? AgentPlanRuntimeBL.FormatNextAfterContinue(forced)
                                        : "Continue remaining Workflow trunk work NOW.")
                                    + "\n✗ FORBIDDEN: FinalResponse-only / idle end. Call tools or propose Hand off NOW.";
                            }
                        }
                        catch (Exception swallowed)
                        {
                            SwallowLog.Write(swallowed, "specialist-return plan-done short-circuit must not fail the run");
                        }
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + AfterSpecialistBranchReturnHardRule;
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + PlatformContinueMustActHardRule;
                    }
                    else if (workflowPlanRecoveryTurn && LooksLikeImportSettingBranchReturn(userMessage, chatHistory))
                    {
                        // Import Setting returned → usually ContinueInPlace (Bind + FilePath). Still force
                        // Hand off / Finish when the plan pointer already moved past Bind.
                        try
                        {
                            var forcedImport = await AgentPlanRuntimeBL.TryForceContinueAfterReturnAsync(
                                    context, 0, AgentPlanBL.ImportSkillKey)
                                .ConfigureAwait(false);
                            if (forcedImport != null
                                && forcedImport.Value<bool?>("specialistHandoffProposed") == true)
                            {
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds
                                    + " reason=import-return-force-handoff");
                                await Safe(callbacks?.OnDone, "").ConfigureAwait(false);
                                return;
                            }
                            var importPlanSaysDone = forcedImport != null
                                && (forcedImport.Value<bool?>("agentPlanFinished") == true
                                    || string.Equals(forcedImport.Value<string>("nextAction"), "Finish",
                                        StringComparison.OrdinalIgnoreCase));
                            // Plan pointer often jumps to Done too early (LLM plan missing Bind, or
                            // list→loop shell). If Import tasks still need bind/FilePath, keep going.
                            var importBindStillNeeded = false;
                            if (importPlanSaysDone)
                            {
                                try
                                {
                                    importBindStillNeeded =
                                        AgentPlanRuntimeBL.WorkflowImportBindStillNeeded(0, context);
                                }
                                catch { /* non-blocking */ }
                            }
                            if (importPlanSaysDone && !importBindStillNeeded)
                            {
                                var doneMsg =
                                    "Import Setting returned and the remaining agent plan is Done. "
                                    + "Tell me if you want schedule, validation, or more tasks.";
                                await Safe(callbacks?.OnToken, doneMsg).ConfigureAwait(false);
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds + " reason=import-return-plan-done");
                                await Safe(callbacks?.OnDone, doneMsg).ConfigureAwait(false);
                                return;
                            }
                            var needsIteration = false;
                            try
                            {
                                needsIteration =
                                    AgentPlanRuntimeBL.WorkflowNeedsIterationBeforeDetailImport(0, context);
                            }
                            catch { /* non-blocking */ }

                            if (forcedImport != null || importBindStillNeeded || needsIteration)
                            {
                                systemPrompt = (systemPrompt ?? "") + "\n\n"
                                    + "## Platform continue after Import Return (must act this turn)\n"
                                    + (importBindStillNeeded
                                        ? "Import Setting returned but Workflow Import tasks still need "
                                          + "bind (restApiDbImportSettingId / jsonImportSettingId / "
                                          + "excelImportSettingId) and/or FilePath for 66/76 only. "
                                          + "Do NOT summarize Done. Call request_workflow_reload + bind/"
                                          + "FilePath (66/76) THIS TURN, then continue list→loop→detail.\n"
                                        : "")
                                    + (needsIteration
                                        ? "List Import is bound but Loop still has IsBatchCommand OFF. "
                                          + "REQUIRED THIS TURN: configure Iteration Main Loop "
                                          + "(IsBatchCommand + Iteration DataSet/KEY from list staging). "
                                          + "✗ FORBIDDEN: FilePath gate for API (71). ✗ FORBIDDEN: Hand off "
                                          + "detail Import Setting before Iteration is ON.\n"
                                        : "")
                                    + (forcedImport != null
                                        ? AgentPlanRuntimeBL.FormatNextAfterContinue(forcedImport)
                                        : "Continue Workflow trunk Current step NOW.");
                            }
                        }
                        catch (Exception swallowed)
                        {
                            SwallowLog.Write(swallowed, "import-return force-continue must not fail the run");
                        }
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + WorkflowOwnedLiveImportHardRule;
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + ImportFilePathInteractiveHardRule;
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + AfterImportSettingReturnHardRule;
                        // Steps already approved earlier — refuse a second plan ask_user and keep building.
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + AgentPlanAlreadyApprovedHardRule;
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + PlatformContinueMustActHardRule;
                    }
                    else if (workflowPlanRecoveryTurn && LooksLikePlatformContinueResume(userMessage, chatHistory))
                    {
                        // Explicit Resume / [platform_continue] after a stalled Return.
                        try
                        {
                            var forcedResume = await AgentPlanRuntimeBL.TryForceContinueAfterReturnAsync(
                                    context, 0, null)
                                .ConfigureAwait(false);
                            if (forcedResume != null
                                && forcedResume.Value<bool?>("specialistHandoffProposed") == true)
                            {
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds
                                    + " reason=platform-continue-force-handoff");
                                await Safe(callbacks?.OnDone, "").ConfigureAwait(false);
                                return;
                            }
                            if (forcedResume != null
                                && (forcedResume.Value<bool?>("agentPlanFinished") == true
                                    || string.Equals(forcedResume.Value<string>("nextAction"), "Finish",
                                        StringComparison.OrdinalIgnoreCase)))
                            {
                                var doneMsg =
                                    "Remaining agent plan is Done. Tell me if you want schedule, validation, or more tasks.";
                                await Safe(callbacks?.OnToken, doneMsg).ConfigureAwait(false);
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds + " reason=platform-continue-plan-done");
                                await Safe(callbacks?.OnDone, doneMsg).ConfigureAwait(false);
                                return;
                            }
                            if (forcedResume != null)
                            {
                                systemPrompt = (systemPrompt ?? "") + "\n\n"
                                    + "## Platform Resume trunk (must act this turn)\n"
                                    + AgentPlanRuntimeBL.FormatNextAfterContinue(forcedResume);
                            }
                        }
                        catch (Exception swallowed)
                        {
                            SwallowLog.Write(swallowed, "platform-continue resume must not fail the run");
                        }
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + PlatformContinueMustActHardRule;
                        // If history still looks like Import return, keep bind/FilePath rules.
                        if (LooksLikeImportSettingBranchReturn(userMessage, chatHistory)
                            || RecentPlainForReturn(chatHistory, 4).IndexOf(
                                "import setting", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + AfterImportSettingReturnHardRule;
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + ImportFilePathInteractiveHardRule;
                        }
                        else
                        {
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + AfterSpecialistBranchReturnHardRule;
                        }
                    }
                    else if (workflowPlanRecoveryTurn && LooksLikeStuckAfterImportBoundBeforeForms(userMessage, chatHistory))
                    {
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + StuckAfterImportBoundContinueTrunkHardRule;
                    }
                    else if (workflowPlanTurn && (workflowOwnedLive || needsWorkflowConstructionPlan))
                    {
                        if (workflowOwnedLive)
                        {
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + WorkflowOwnedLiveImportHardRule;
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + ImportFilePathInteractiveHardRule;
                        }
                        else
                        {
                            // Hierarchical construction (loop→child, multi-task, …) — same Plan→shell→fill gate.
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + WorkflowConstructionShellFirstHardRule;
                        }
                        var trunkApproved = await OfferWorkflowOwnedAgentPlanAsync(
                            userMessage, chatHistory, callbacks, resolvedChatKey, userId, dsId, kernel, ct,
                            reuseExisting: workflowIntent?.Kind != WorkflowIntentKind.Create)
                            .ConfigureAwait(false);
                        if (!trunkApproved)
                        {
                            // Plan Steps shown (or user chose Stay/Revise) — do NOT start tools until Approve.
                            var waitMsg =
                                "Waiting for you to approve the plan before we start. "
                                + "Click Approve on the Steps card, or tell me what to revise.";
                            runSw.Stop();
                            AgentLoopLog.Write("RUN_DONE",
                                "ms=" + runSw.ElapsedMilliseconds + " reason=agent-plan-awaiting-approve");
                            await Safe(callbacks?.OnDone, waitMsg).ConfigureAwait(false);
                            return;
                        }
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + AgentPlanAlreadyApprovedHardRule;
                    }
                    else if (isWorkflowSkill)
                    {
                        // Any Workflow session that may touch Import JSON/Excel file tasks.
                        systemPrompt = (systemPrompt ?? "") + "\n\n" + ImportFilePathInteractiveHardRule;
                    }

                    // List→loop→detail: Workflow tree may already be complete while Steps stuck on Automate.
                    // Always reconcile for Workflow skill (not only when the latest user text still looks "live").
                    // Skip early "plan Done" exit when the user explicitly asked to schedule this turn.
                    if (workflowPlanTurn && !schedulerRequest)
                    {
                        try
                        {
                            var reconciled = await AgentPlanRuntimeBL.ReconcileApiListLoopDetailAsync(context, 0)
                                .ConfigureAwait(false);
                            if (reconciled != null
                                && (reconciled.Value<bool?>("agentPlanFinished") == true
                                    || string.Equals(reconciled.Value<string>("nextAction"), "Finish",
                                        StringComparison.OrdinalIgnoreCase)))
                            {
                                // Only short-circuit when the plan pointer was already on/near Done
                                // before this turn. A fresh Approve must not exit as Done because an
                                // older host Workflow tree already looks complete.
                                var planNow = AgentPlanBL.TryFindLatest(
                                    AppGenericAgentSessionBL.LoadBySessionKey(
                                        resolvedChatKey, skillKey, userId, dsId)?.Messages);
                                var cur = planNow != null ? Math.Max(0, planNow.CurrentStepIndex) : 0;
                                var stepCount = planNow?.Steps?.Count ?? 0;
                                var onOrPastLastWork = stepCount > 0 && cur >= Math.Max(0, stepCount - 2);
                                if (onOrPastLastWork)
                                {
                                    var doneMsg =
                                        "List→loop→detail is already configured on the Workflow. "
                                        + "Agent plan Steps are Done — you can run or schedule this Workflow. "
                                        + "Tell me if you want anything else (screens, schedule, validation).";
                                    await Safe(callbacks?.OnToken, doneMsg).ConfigureAwait(false);
                                    runSw.Stop();
                                    AgentLoopLog.Write("RUN_DONE",
                                        "ms=" + runSw.ElapsedMilliseconds + " reason=list-loop-plan-reconciled-done");
                                    await Safe(callbacks?.OnDone, doneMsg).ConfigureAwait(false);
                                    return;
                                }
                                AgentLoopLog.Write("PLAN",
                                    "skip early Done exit after reconcile (currentStepIndex=" + cur
                                    + " steps=" + stepCount + ") — continue Current work");
                            }
                            if (reconciled != null
                                && reconciled.Value<bool?>("agentPlanAdvanced") == true)
                            {
                                systemPrompt = (systemPrompt ?? "") + "\n\n"
                                    + "Agent plan Steps were advanced to match the Workflow tree. "
                                    + AgentPlanRuntimeBL.FormatNextAfterContinue(reconciled)
                                    + "\nContinue the Current step with tools — do not skip to Done.";
                            }
                        }
                        catch (Exception swallowed)
                        {
                            SwallowLog.Write(swallowed, "list-loop plan reconcile must not fail the run");
                        }
                    }

                    // Plan Current already on Forms/App Builder (or another Specialist) but Hand-off card missing:
                    // platform re-proposes and STOPs — do not leave the LLM to invent Done while Current stays on Forms.
                    if (workflowPlanTurn
                        && !LooksLikeAppBuilderBranchReturn(userMessage, chatHistory)
                        && !LooksLikeNonImportSpecialistBranchReturn(userMessage, chatHistory))
                    {
                        try
                        {
                            var recovered = await AgentPlanRuntimeBL.TryRecoverOutgoingSpecialistHandoffAsync(context)
                                .ConfigureAwait(false);
                            if (recovered)
                            {
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE",
                                    "ms=" + runSw.ElapsedMilliseconds + " reason=plan-specialist-handoff-recover");
                                await Safe(callbacks?.OnDone, "").ConfigureAwait(false);
                                return;
                            }
                        }
                        catch (Exception swallowed)
                        {
                            SwallowLog.Write(swallowed, "plan specialist handoff recover must not fail the run");
                        }
                    }

                    if (workflowOwnedLive && !isWorkflowSkill)
                    {
                        // Workflow already handed Import/App Builder this branch — do leaf work; do not bounce back.
                        if (AgentPlanBL.IsLiveImportSpecialistBranch(skillKey, userMessage, chatHistory))
                        {
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + LiveImportBranchLeafHardRule;
                        }
                        else
                        {
                            // Cold start on a non-Workflow specialist with live-import intent → Workflow owns trunk.
                            systemPrompt = (systemPrompt ?? "") + "\n\n" + RedirectLiveImportToWorkflowHardRule;
                            var stayHere = await OfferForcedWorkflowTrunkHandoffAsync(
                                userMessage, chatHistory, callbacks, resolvedChatKey, userId, dsId, ct)
                                .ConfigureAwait(false);
                            if (!stayHere)
                            {
                                runSw.Stop();
                                AgentLoopLog.Write("RUN_DONE", "ms=" + runSw.ElapsedMilliseconds + " reason=workflow-trunk-handoff");
                                await Safe(callbacks?.OnDone, "").ConfigureAwait(false);
                                return;
                            }
                        }
                    }

                }

                // Wrap AppAgentToolRegister rows as KernelFunctions (agent-owned + subscribed library tools).
                // PromptHint rows gate prompt inject only — not registered as callable KernelFunctions.
                HashSet<string> generalAllow = null;
                if (isUniversal && dsId > 0)
                    generalAllow = App.BL.TenantBusiness.AppGeneralAgentToolBL.TryLoadKeySet(dsId);

                var toolRows = isUniversal
                    ? (dsId > 0 ? TbToolBL.GetAllActiveLibraryTools(dsId) : TbToolBL.GetAllActiveLibraryTools())
                    : (dsId > 0 ? TbToolBL.GetBySkillKeyWithLibraries(skillKey, dsId) : TbToolBL.GetBySkillKeyWithLibraries(skillKey));
                toolRows = toolRows ?? new List<TbToolDto>();
                if (isUniversal)
                {
                    // call_agent would invoke a Specialist without the confirmed hand-off chat.
                    toolRows = toolRows
                        .Where(r => r != null && !string.Equals(r.ToolName, "call_agent", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (generalAllow != null)
                    {
                        toolRows = toolRows
                            .Where(r => generalAllow.Contains(App.BL.TenantBusiness.AppGeneralAgentToolBL.Key(r.SkillKey, r.ToolName)))
                            .ToList();
                    }
                }
                if (!hasFormHost && HasNamedTool(toolRows, DataAnalyzeToolName))
                {
                    if (systemPrompt.IndexOf("## Analysis path (platform hard rule", StringComparison.OrdinalIgnoreCase) < 0)
                        systemPrompt += AnalysisPathHardRule;
                    if (systemPrompt.IndexOf("Follow-up suggestions (soft chips)", StringComparison.OrdinalIgnoreCase) < 0)
                        systemPrompt += FollowupsPromptHint;
                }
                // Layer 2/3 memory: saved facts and similar past conversations.
                if (identity.HasValue && userId > 0
                    && (AgentMemoryInjector.IsEnabled(skillSet.CapabilityFlags) || AgentMemoryInjector.HasMemoryTools(toolRows.Select(r => r.ToolName))))
                {
                    try
                    {
                        systemPrompt += await AgentMemoryInjector.BuildAsync(
                            identity.Value, skillKey, userId, dsId, userMessage, chatHistory, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception swallowed) { SwallowLog.Write(swallowed, "memory inject must not fail the run"); }
                }
                var callableTools = toolRows
                    .Where(r => !IsPromptHintTool(r) && !IsBrokenBuiltInTool(r))
                    .ToList();
                if (readOnlyWorkflowTurn)
                    callableTools = callableTools.Where(r => WorkflowReadOnlyTools.IsAllowed(r.ToolType, r.ToolConfig)).ToList();
                var readOnlyFunctions = new HashSet<KernelFunction>();
                // Approve + Scaffold Current: only shell tools — blocks api_cfg_upsert Reuse/Create ask
                // and exploring old Workflow 2246 before create_workflow.
                var scaffoldPhase = BackgroundAgentExecution.Current == null && workflowPlanTurn
                    && AgentPlanBL.SessionCurrentIsScaffold(
                        resolvedChatKey, skillKey, userId, dsId);
                AgentPlan toolGatePlan = null;
                if (scaffoldPhase)
                {
                    callableTools = callableTools
                        .Where(r => r != null && AgentPlanBL.IsScaffoldPhaseToolAllowed(r.ToolName))
                        .ToList();
                    systemPrompt = (systemPrompt ?? "") + "\n\n" + ScaffoldPhaseOnlyHardRule;
                    kernel.AutoFunctionInvocationFilters.Add(
                        new ScaffoldPhaseToolGateFilter(resolvedChatKey, skillKey, userId, dsId));
                }
                else if (BackgroundAgentExecution.Current == null && workflowPlanTurn
                         && AgentPlanBL.SessionHasApprovedWorkflowAgentPlan(
                             resolvedChatKey, skillKey, userId, dsId)
                         && !AgentPlanBL.SessionCurrentIsScaffold(
                             resolvedChatKey, skillKey, userId, dsId))
                {
                    var fillPlan = AgentPlanBL.TryFindLatest(
                        AppGenericAgentSessionBL.LoadBySessionKey(
                            resolvedChatKey, skillKey, userId, dsId)?.Messages);
                    toolGatePlan = fillPlan;
                    callableTools = callableTools
                        .Where(r => r != null && AgentPlanBL.IsFillPhaseToolAllowed(r.ToolName, fillPlan))
                        .ToList();
                    systemPrompt = (systemPrompt ?? "") + "\n\n" + FillPhaseRecursiveHardRule;
                    kernel.AutoFunctionInvocationFilters.Add(
                        new FillPhaseToolGateFilter(resolvedChatKey, skillKey, userId, dsId));
                }
                if (callableTools.Count > 0)
                {
                    var functions = callableTools.Select(r => WrapRegisteredTool(r, context,
                        skillSet.MaxToolResultChars, instancePool, readOnlyWorkflowTurn)).ToArray();
                    kernel.Plugins.AddFromFunctions("tools", functions);
                    readOnlyFunctions.UnionWith(kernel.Plugins["tools"]);
                }

                // Interactive: ensure ask_user is always available (even if not subscribed via library).
                // Deterministic: never inject — ask_user returns error if somehow invoked.
                if (!context.IsDeterministic
                    && !KernelHasFunction(kernel, "ask_user"))
                {
                    kernel.Plugins.AddFromFunctions("hitl", new[] { CreateAskUserKernelFunction(context) });
                    readOnlyFunctions.UnionWith(kernel.Plugins["hitl"]);
                }

                if (!readOnlyWorkflowTurn)
                    AgentCapabilityRoutingBL.EnsureInteractiveHandoffTool(kernel, context, scaffoldPhase);
                if (!context.IsDeterministic && !readOnlyWorkflowTurn)
                {
                    if (isWorkflowSkill)
                        systemPrompt += AgentCapabilityRoutingBL.WorkflowIntegrationInstructions;
                    systemPrompt += AgentCapabilityRoutingBL.CapabilityRecoveryInstructions;
                    if (isWorkflowSkill || string.Equals(skillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                        || ApiProviderConfigConstants.IsApiProviderConfigKey(skillKey))
                        systemPrompt += AgentConversationContextBL.SuppliedInputsInstructions;
                }

                if (BackgroundAgentExecution.Current != null)
                {
                    if (!KernelHasFunction(kernel, "propose_specialist_handoff"))
                        kernel.Plugins.AddFromFunctions("background_handoff", new[] {
                            KernelFunctionFactory.CreateFromMethod(
                                async (string targetSkillKey, string reason, string seedGoal = null, bool returnToCaller = false) =>
                                    await BackgroundAgentExecution.Current.HandoffAsync(targetSkillKey,
                                        seedGoal ?? reason, returnToCaller).ConfigureAwait(false),
                                "propose_specialist_handoff", "Execute another registered specialist in the background and return its result; returnToCaller completes this branch.")
                        });
                }

                // Connect MCP servers (agent-owned + subscribed library MCP servers)
                var mcpClients = new List<McpClient>();
                var mcpServers = isUniversal
                    ? (dsId > 0 ? TbMcpBL.GetAllActiveLibraryServers(dsId) : TbMcpBL.GetAllActiveLibraryServers())
                    : (dsId > 0 ? TbMcpBL.GetBySkillKeyWithLibraries(skillKey, dsId) : TbMcpBL.GetBySkillKeyWithLibraries(skillKey));
                mcpServers = mcpServers ?? new List<TbMcpDto>();
                List<App.BL.TenantBusiness.AppAgentToolExclusionDto> exclusions = new List<App.BL.TenantBusiness.AppAgentToolExclusionDto>();
                if (!isUniversal)
                {
                try
                {
                    exclusions = dsId > 0
                        ? App.BL.TenantBusiness.AppAgentToolExclusionBL.GetBySkillKey(skillKey, dsId)
                        : App.BL.TenantBusiness.AppAgentToolExclusionBL.GetBySkillKey(skillKey);
                }
                catch (Exception ex)
                {
                    log.Warn(ex, "Tool exclusions not loaded — using all tools");
                    exclusions = new List<App.BL.TenantBusiness.AppAgentToolExclusionDto>();
                }
                }

                foreach (var srv in mcpServers)
                {
                    // Remote tool names/descriptions do not establish a read-only execution contract.
                    if (readOnlyWorkflowTurn) continue;
                    if (!string.Equals(srv.ServerType, "streamable-http", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(srv.ServerUrl)) continue;
                    try
                    {
                        var excludedMcp = App.BL.TenantBusiness.AppAgentToolExclusionBL.ExcludedNamesForLibrary(exclusions, srv.SkillKey);
                        HashSet<string> allowedMcp = null;
                        if (isUniversal)
                        {
                            excludedMcp.Add("call_agent");
                            if (generalAllow != null)
                            {
                                allowedMcp = NamesForLibrary(generalAllow, srv.SkillKey);
                                if (allowedMcp.Count == 0) continue;
                            }
                        }
                        var (client, plugin) = await CreateMcpPluginAsync(srv, skillSet.MaxToolResultChars, excludedMcp, context, ct, allowedMcp).ConfigureAwait(false);
                        mcpClients.Add(client);
                        var allowedPlugin = isWorkflowSkill && BackgroundAgentExecution.Current == null
                            ? AgentCapabilityRoutingBL.FilterPluginForWorkflowPhase(plugin, toolGatePlan, scaffoldPhase)
                            : plugin;
                        if (allowedPlugin.Any()) kernel.Plugins.Add(allowedPlugin);
                    }
                    catch (Exception ex) { log.Warn(ex, $"MCP server {srv.ServerUrl} skipped"); }
                }

                if (readOnlyWorkflowTurn)
                {
                    WorkflowReadOnlyTools.RestrictKernel(kernel, readOnlyFunctions);
                    systemPrompt += WorkflowTurnIntent.ReadOnlyInstructions;
                    if (workflowIntent.Kind == WorkflowIntentKind.Unclear)
                        systemPrompt += "\nThe intent could not be established reliably. Do not claim a build is authorized; clarify the requested action if needed.";
                }
                else if (workflowIntent?.Kind == WorkflowIntentKind.Modify)
                    systemPrompt += WorkflowTurnIntent.ModifyInstructions;

                context.AvailableToolNames.Clear();
                context.AvailableToolNames.UnionWith(kernel.Plugins.SelectMany(p => p).Select(f => f.Name));

                try
                {
                    var canPersistSummary = userId > 0 && !string.IsNullOrWhiteSpace(resolvedChatKey);
                    var storedSummary = canPersistSummary
                        ? AgentSessionSummaryBL.Load(resolvedChatKey, skillKey, userId, dsId)
                        : null;
                    var history = await ChatHistoryBuilder.BuildAsync(
                        chatHistory, skillSet.RecentWindowSize, skillSet.SummarizeThreshold, kernel,
                        storedSummary,
                        canPersistSummary ? s => AgentSessionSummaryBL.Save(resolvedChatKey, skillKey, userId, dsId, s) : null)
                        .ConfigureAwait(false);
                    history.AddUserMessage(userMessage);
                    AgentLoopLog.Write("LLM_IN",
                        "user=\"" + AgentLoopLog.OneLine(userMessage, 500) + "\""
                        + " hist=" + history.Count
                        + " promptChars=" + (systemPrompt?.Length ?? 0)
                        + " tools=" + AgentLoopLog.OneLine(ListKernelToolNames(kernel), 1500)
                        + " promptHead=\"" + AgentLoopLog.OneLine(systemPrompt, 400) + "\"");

                    // Only enable auto tool calling when tools are actually registered;
                    // Gemini (and some other APIs) reject an empty tools array.
                    var hasTools = kernel.Plugins.Any(p => p.Any());
                    var execSettings = new PromptExecutionSettings();
                    if (hasTools) execSettings.FunctionChoiceBehavior = FunctionChoiceBehavior.Auto();

                    if (BackgroundAgentExecution.Current != null)
                        systemPrompt += "\n\n" + BackgroundAgentExecution.SystemInstructions
                            + "\nDecision instructions:\n" + BackgroundAgentExecution.Current.Setting.DecisionInstructions;
                    var agent = new ChatCompletionAgent
                    {
                        Kernel       = kernel,
                        Name         = "Assistant",
                        Instructions = systemPrompt,
                        Arguments    = new KernelArguments(execSettings)
                    };

                    if (enableThinkMode)
                    {
                        var opening = AgentThinkNarrator.Opening(userMessage);
                        if (!string.IsNullOrWhiteSpace(opening))
                        {
                            await Safe(callbacks?.OnStep, new AgentStepEvent
                            {
                                Type = "thinking",
                                Description = opening,
                                IsSuccess = true
                            }).ConfigureAwait(false);
                        }
                    }

                    var fullResponse = new StringBuilder();
                    var thread = new ChatHistoryAgentThread(history);
                    // Capture model prose that accompanies tool rounds as Think Mode (not the final answer).
                    var invokeOptions = new AgentInvokeOptions
                    {
                        OnIntermediateMessage = async msg =>
                        {
                            if (msg == null) return;
                            var hasTool = MessageHasFunctionCall(msg);
                            // Tool decisions are logged in GenericAgentPruneFilter BEFORE the tool runs.
                            // This callback often fires after TOOL_OUT — only log prose here.
                            if (!hasTool)
                                AgentLoopLog.Write("LLM_OUT", FormatLlmIntermediate(msg));

                            if (!enableThinkMode) return;
                            var prose = (msg.Content ?? "").Trim();
                            if (string.IsNullOrEmpty(prose)) return;
                            if (!hasTool) return;
                            await Safe(callbacks?.OnStep, new AgentStepEvent
                            {
                                Type = "thinking",
                                Description = TruncateThink(prose, 2000),
                                IsSuccess = true
                            }).ConfigureAwait(false);
                        }
                    };
                    for (var retry = 0; retry <= WorkflowConfig.WorkflowTurnRecovery.MaxProgressContinuations; retry++)
                    {
                        var writesBefore = invocationFilter.CompletedConfigurationWrites;
                        await foreach (var chunk in agent.InvokeStreamingAsync(thread, invokeOptions, cancellationToken: ct).ConfigureAwait(false))
                        {
                            var text = chunk.Message.Content ?? "";
                            if (!string.IsNullOrEmpty(text))
                            {
                                fullResponse.Append(text);
                                await Safe(callbacks?.OnToken, text).ConfigureAwait(false);
                            }
                        }
                        var unfinishedPlan = workflowPlanTurn
                            ? WorkflowConfig.WorkflowBuildApproval.Load(context) : null;
                        var madeProgress = invocationFilter.CompletedConfigurationWrites > writesBefore;
                        var builderCheck = BuilderCommandCompletion.Check(skillKey,
                            (chatHistory ?? new List<JObject>()).Concat(new[] { new JObject { ["role"] = "user", ["content"] = userMessage } }), context);
                        if (builderCheck.Error != null && !invocationFilter.StoppedForUserInteraction
                            && BackgroundAgentExecution.Current == null
                            && retry < WorkflowConfig.WorkflowTurnRecovery.MaxProgressContinuations)
                        {
                            fullResponse.Clear();
                            thread.ChatHistory.AddUserMessage("[platform_continue] Transaction branch is incomplete: " + builderCheck.Error);
                            continue;
                        }
                        if (!WorkflowConfig.WorkflowTurnRecovery.ShouldRetry(unfinishedPlan, fullResponse.ToString(),
                            invocationFilter.StoppedForUserInteraction, BackgroundAgentExecution.Current != null, retry, madeProgress))
                        {
                            if (retry > 0 && (string.IsNullOrWhiteSpace(fullResponse.ToString())
                                    || (madeProgress && retry == WorkflowConfig.WorkflowTurnRecovery.MaxProgressContinuations))
                                && !invocationFilter.StoppedForUserInteraction
                                && WorkflowConfig.WorkflowBuildApproval.Covers(unfinishedPlan, unfinishedPlan?.ScaffoldWorkflowTransactionId ?? 0))
                            {
                                var incomplete = "Workflow " + unfinishedPlan.ScaffoldWorkflowTransactionId
                                    + " configuration remains incomplete after bounded automatic continuation. Current step: "
                                    + AgentPlanBL.GetCurrentStep(unfinishedPlan)?.Title + ".";
                                fullResponse.Clear();
                                fullResponse.Append(incomplete);
                                await Safe(callbacks?.OnToken, incomplete).ConfigureAwait(false);
                            }
                            break;
                        }
                        AgentLoopLog.Write("RUN_CONTINUE", "reason=unfinished-workflow retry=" + (retry + 1));
                        fullResponse.Clear();
                        thread.ChatHistory.AddUserMessage(WorkflowConfig.WorkflowTurnRecovery.Instruction(unfinishedPlan));
                    }

                    var completedBuilder = BuilderCommandCompletion.Check(skillKey,
                        (chatHistory ?? new List<JObject>()).Concat(new[] { new JObject { ["role"] = "user", ["content"] = userMessage } }), context);
                    if (completedBuilder.Request != null && completedBuilder.Error == null && completedBuilder.Transaction != null)
                        await Safe(callbacks?.OnStep, new AgentStepEvent
                        {
                            Type = "builder_transaction_ready", IsSuccess = true,
                            Details = JObject.FromObject(new {
                                transactionId = completedBuilder.Transaction.Id,
                                name = completedBuilder.Transaction.TransactionName,
                                commandName = completedBuilder.Request.CommandName
                            }).ToString()
                        }).ConfigureAwait(false);
                    else if (completedBuilder.Error != null && !invocationFilter.StoppedForUserInteraction)
                    {
                        fullResponse.Clear();
                        fullResponse.Append("Transaction/command configuration remains incomplete: " + completedBuilder.Error);
                    }

                    runSw.Stop();
                    AgentLoopLog.Write("LLM_OUT", "next=FINAL text=" + AgentLoopLog.OneLine(fullResponse.ToString()));
                    AgentLoopLog.Write("RUN_DONE", "ms=" + runSw.ElapsedMilliseconds);
                    await Safe(callbacks?.OnDone, fullResponse.ToString()).ConfigureAwait(false);
                }
                finally
                {
                    foreach (var c in mcpClients)
                        try
                        {
                            if (c is IAsyncDisposable d) await d.DisposeAsync().ConfigureAwait(false);
                            else if (c is IDisposable s) s.Dispose();
                        }
                        catch (Exception swallowed) { SwallowLog.Write(swallowed); }
                }
            }
            catch (OperationCanceledException)
            {
                runSw.Stop();
                AgentLoopLog.Write("RUN_STOP", "ms=" + runSw.ElapsedMilliseconds);
                if (BackgroundAgentExecution.Current != null)
                    await Safe(callbacks?.OnError, ct.IsCancellationRequested ? "Agent cancelled or timed out." : "Agent execution limit reached.").ConfigureAwait(false);
                else await Safe(callbacks?.OnDone, "Stopped by user.").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested
                    || ex is OperationCanceledException
                    || ex.GetBaseException() is OperationCanceledException)
                {
                    runSw.Stop();
                    AgentLoopLog.Write("RUN_STOP", "ms=" + runSw.ElapsedMilliseconds);
                    if (BackgroundAgentExecution.Current != null)
                        await Safe(callbacks?.OnError, ct.IsCancellationRequested ? "Agent cancelled or timed out." : "Agent execution limit reached.").ConfigureAwait(false);
                    else await Safe(callbacks?.OnDone, "Stopped by user.").ConfigureAwait(false);
                    return;
                }
                log.Error(ex, $"SharedAgentEngine [{skillKey}]");
                var msg = ex.Message;
                // SK's HttpOperationException carries the raw response body in ResponseContent
                if (ex is HttpOperationException httpOpEx && !string.IsNullOrWhiteSpace(httpOpEx.ResponseContent))
                    msg += " | " + httpOpEx.ResponseContent;
                else if (ex.InnerException != null && ex.InnerException.Message != ex.Message)
                    msg += " — " + ex.InnerException.Message;
                AgentLoopLog.Write("RUN_ERROR", AgentLoopLog.OneLine(msg));
                await Safe(callbacks?.OnError, "Agent error: " + msg).ConfigureAwait(false);
            }
            finally
            {
                agentLoopScope?.Dispose();
                FormHostContextStore.Clear(boundChatKey);
                AgentHitlBridge.UnbindSession(boundChatKey);
                AgentHitlBridge.Current = previousHitl;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // General Agent helpers
        // ─────────────────────────────────────────────────────────────────────

        private static TbSkillSetDto BuildUniversalSkillSet() =>
            new TbSkillSetDto(
                AgentId: 0,
                SkillKey: GeneralAgentConstants.SkillKey,
                DisplayName: "General Agent",
                Description: "Built-in general agent",
                SystemPrompt: UniversalBasePrompt,
                CapabilityFlags: 0,
                IsActive: true,
                SortOrder: 0,
                Version: 1,
                MaxHistoryTokens: 80000,
                SummarizeThreshold: 60000,
                MaxToolResultChars: 4000,
                RecentWindowSize: 10,
                MaxIterations: 40,
                ExecutionMode: "Interactive",
                AgentUi: 1,
                AllowAgentFirstTurn: false,
                EnableThinkMode: false);

        private static async Task<string> BuildUniversalSkillPromptAsync(
            int dataSourceId,
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            GenericAgentCallbacks callbacks,
            CancellationToken ct)
        {
            if (dataSourceId <= 0) return "";

            List<AppAISkillDto> catalog;
            try
            {
                catalog = SkillLib.GetActiveSkillCatalog(dataSourceId) ?? new List<AppAISkillDto>();
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal skill catalog load failed");
                return "";
            }
            if (catalog.Count == 0) return "";

            var selectedIds = await SelectUniversalSkillIdsAsync(catalog, userMessage, chatHistory, kernel, ct).ConfigureAwait(false);
            if (selectedIds.Count == 0) return "";

            var selected = catalog
                .Where(s => selectedIds.Contains(s.SkillId))
                .Take(GeneralAgentConstants.MaxSelectedSkills)
                .ToList();
            if (selected.Count == 0) return "";

            var sb = new StringBuilder();
            var loaded = new List<AppAISkillDto>();
            sb.AppendLine("## Loaded Skills");
            sb.AppendLine("The following reusable skills were selected from the current General Agent context. Follow them when relevant.");
            foreach (var skill in selected)
            {
                var content = "";
                try
                {
                    content = SkillLib.GetComposedSkillPrompt(dataSourceId, skill.SkillId, skipUnderscoreRefs: true) ?? "";
                }
                catch (Exception ex)
                {
                    SwallowLog.Write(ex, "Universal skill compose failed");
                }
                if (string.IsNullOrWhiteSpace(content)) continue;

                loaded.Add(skill);
                sb.AppendLine();
                sb.AppendLine($"### Skill: {skill.Name}");
                if (!string.IsNullOrWhiteSpace(skill.Description))
                    sb.AppendLine(skill.Description.Trim());
                sb.AppendLine();
                sb.AppendLine(content.Trim());
            }

            if (loaded.Count == 0) return "";

            if (sb.Length > 0)
            {
                await Safe(callbacks?.OnStep, new AgentStepEvent
                {
                    Type = "thinking",
                    ToolName = "skill_selection",
                    Description = "Loaded skills: " + string.Join(", ", loaded.Select(s => s.Name)),
                    Details = string.Join("\n", loaded.Select(s => $"{s.SkillId}: {s.Name}")),
                    IsSuccess = true
                }).ConfigureAwait(false);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Non-Workflow Specialist: show Workflow-owned plan + Hand-off to Workflow only.
        /// Returns false when the user hands off (skip this agent's tool loop).
        /// </summary>
        private static async Task<bool> OfferForcedWorkflowTrunkHandoffAsync(
            string userMessage,
            List<JObject> chatHistory,
            GenericAgentCallbacks callbacks,
            string chatSessionKey,
            int userId,
            int dataSourceId,
            CancellationToken ct)
        {
            var includeForms = false;
            try
            {
                var hay = (userMessage ?? "") + " " + string.Join(" ",
                    (chatHistory ?? new List<JObject>()).TakeLast(2).Select(m => m?["content"]?.ToString() ?? ""));
                includeForms = hay.IndexOf("form", StringComparison.OrdinalIgnoreCase) >= 0
                    || hay.IndexOf("manage", StringComparison.OrdinalIgnoreCase) >= 0
                    || hay.IndexOf("manipulate", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { /* ignore */ }

            // Detailed Workflow-owned steps (Import Setting is a branch under Workflow).
            var plan = AgentPlanBL.BuildWorkflowInternalLiveImportPlan(includeForms);
            await EmitAgentPlanAsync(plan, callbacks).ConfigureAwait(false);

            var onAsk = callbacks?.OnAskUser;
            if (onAsk == null)
            {
                await EmitHandoffShortlistAsync(new List<SpecialistHandoffCandidate>
                {
                    new SpecialistHandoffCandidate
                    {
                        SkillKey = AgentPlanBL.WorkflowSkillKey,
                        Name = WorkflowConfigConstants.DisplayName,
                        Description = "Owns live import trunk.",
                        Reason = "Live loads use Workflow Import tasks; Import Setting is mapping/staging only.",
                        Score = 96,
                        ModelScore = 96
                    }
                }, callbacks).ConfigureAwait(false);
                return true;
            }

            AgentAskUserResponse planResponse;
            try
            {
                planResponse = await onAsk(new AgentAskUserEvent
                {
                    Prompt = "Approve this live-import plan and hand off to Workflow Builder Agent (trunk owner), or stay here.",
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = AgentPlanBL.PlanContextKey,
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = AgentPlanBL.ApproveMarker,
                            Display = "Approve plan — start Workflow Builder Agent"
                        },
                        new LookupItemDto
                        {
                            Id = GeneralAgentConstants.StayInGeneralMarker,
                            Display = "Stay in this chat (discuss or revise)"
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Forced workflow agent plan HITL must not fail the run");
                return true;
            }

            if (IsStayInGeneralChoice(planResponse) || !AgentPlanBL.IsApproveChoice(planResponse))
                return true;

            PersistAgentPlan(chatSessionKey, userId, dataSourceId, plan, skillKey: null);

            var shortlist = new List<SpecialistHandoffCandidate>
            {
                new SpecialistHandoffCandidate
                {
                    SkillKey = AgentPlanBL.WorkflowSkillKey,
                    Name = WorkflowConfigConstants.DisplayName,
                    Description = "Owns live import trunk.",
                    Reason = "Live loads use Workflow Import tasks; Import Setting is mapping/staging only.",
                    Score = 96,
                    ModelScore = 96
                }
            };
            await EmitHandoffShortlistAsync(shortlist, callbacks, GeneralAgentConstants.SkillKey)
                .ConfigureAwait(false);

            AgentAskUserResponse response;
            try
            {
                // Required trunk handoff — Hand off only (no Stay/Continue alternate).
                response = await onAsk(new AgentAskUserEvent
                {
                    Prompt = "Start Workflow Builder Agent as trunk owner — Hand off required.",
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = GeneralAgentConstants.HandoffConfirmContextKey,
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = AgentPlanBL.WorkflowSkillKey,
                            Display = "Hand off — " + WorkflowConfigConstants.DisplayName
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Forced workflow handoff HITL must not fail the run");
                return true;
            }

            return IsStayInGeneralChoice(response);
        }

        /// <summary>
        /// Workflow Agent: show agent-plan Steps UI first; persist only on Approve.
        /// Returns true only when the plan is already approved (prior Persist) or Approve this turn.
        /// Returns false when Stay/Revise or HITL unavailable — caller MUST stop the turn (no tools yet).
        /// </summary>
        private static async Task<bool> OfferWorkflowOwnedAgentPlanAsync(
            string userMessage,
            List<JObject> chatHistory,
            GenericAgentCallbacks callbacks,
            string chatSessionKey,
            int userId,
            int dataSourceId,
            Kernel kernel,
            CancellationToken ct,
            bool reuseExisting = true)
        {
            try
            {
                if (reuseExisting && !string.IsNullOrWhiteSpace(chatSessionKey) && userId > 0)
                {
                    var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                        chatSessionKey, AgentPlanBL.WorkflowSkillKey, userId, dataSourceId);
                    // PersistAgentPlan only runs after Approve — so a stored agentPlan means consent already given.
                    var existing = AgentPlanBL.TryFindLatest(detail?.Messages);
                    if (AgentPlanBL.IsWorkflowTrunkPlan(existing))
                        return true;
                }
            }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Load prior workflow agent plan must not fail the run");
            }

            // LLM assembles steps from this request (shell-first validated); fixed templates are fallback only.
            var plan = await AgentPlanPlannerBL.BuildWorkflowLedPlanAsync(
                    userMessage, chatHistory, kernel, ct)
                .ConfigureAwait(false);
            if (plan == null)
            {
                if (AgentPlanBL.LooksApiListLoopDetail(userMessage, chatHistory))
                    plan = AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(HasFormsWord(userMessage));
                else if (AgentPlanBL.LooksLoopCallChildWorkflow(userMessage, chatHistory))
                    plan = AgentPlanBL.BuildWorkflowLoopCallChildPlan();
                else if (AgentPlanBL.LooksWorkflowOwnedLiveImport(userMessage, chatHistory))
                    plan = AgentPlanBL.BuildWorkflowInternalLiveImportPlan(HasFormsWord(userMessage));
                else
                    plan = AgentPlanBL.BuildWorkflowGenericShellFirstPlan();
            }
            await EmitAgentPlanAsync(plan, callbacks).ConfigureAwait(false);

            var onAsk = callbacks?.OnAskUser;
            if (onAsk == null)
            {
                // No interactive consent channel — show Steps only; do not treat as approved / do not start.
                return false;
            }

            var fromPlanner = plan.FromPlanner
                || string.Equals(plan.TemplateKey, AgentPlanBL.TemplateWorkflowLedConstruction,
                    StringComparison.OrdinalIgnoreCase);
            var shellFirstApprove =
                fromPlanner
                || string.Equals(plan.TemplateKey, AgentPlanBL.TemplateWorkflowApiListLoopDetail,
                    StringComparison.OrdinalIgnoreCase)
                || string.Equals(plan.TemplateKey, AgentPlanBL.TemplateWorkflowLoopCallChild,
                    StringComparison.OrdinalIgnoreCase)
                || AgentPlanBL.IsWorkflowTrunkPlan(plan);
            var approvePrompt = shellFirstApprove
                ? "Review the Steps. Approve to create, configure, validate, save and add the new Workflow to the Workflow Automation menu, including loop/input bindings and logging. Iteration uses all DataSet rows unless you request a limit. Routine configuration and menu publication after successful validation continue automatically. Running, scheduling, deletion or changes to existing child task logic require separate approval."
                : "Review the Steps above. Approve to continue in Workflow Builder, or stay to revise first.";
            var approveDisplay = shellFirstApprove
                ? "Approve — build, save and add Workflow to menu"
                : "Approve plan — continue in Workflow Builder Agent";

            try
            {
                var planResponse = await onAsk(new AgentAskUserEvent
                {
                    Prompt = approvePrompt,
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = AgentPlanBL.PlanContextKey,
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = AgentPlanBL.ApproveMarker,
                            Display = approveDisplay
                        },
                        new LookupItemDto
                        {
                            Id = GeneralAgentConstants.StayInGeneralMarker,
                            Display = "Stay / revise before starting"
                        }
                    }
                }).ConfigureAwait(false);

                if (AgentPlanBL.IsApproveChoice(planResponse))
                {
                    PersistAgentPlan(chatSessionKey, userId, dataSourceId, plan, AgentPlanBL.WorkflowSkillKey);
                    return true;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Workflow agent plan HITL must not fail the run");
            }
            return false;
        }

        /// <returns>True to run this General turn; false if the user handed off or the wait was cancelled.</returns>
        private static async Task<bool> OfferSpecialistHandoffAsync(
            int dataSourceId,
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            GenericAgentCallbacks callbacks,
            CancellationToken ct,
            string chatSessionKey = null,
            int userId = 0)
        {
            List<SpecialistHandoffCandidate> shortlist;
            try
            {
                shortlist = await UniversalHandoffScoring.SelectAsync(
                    dataSourceId, userMessage, chatHistory, kernel, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Universal specialist scoring must not fail the run");
                return true;
            }
            if (shortlist == null || shortlist.Count == 0) return true;

            AgentPlan plan = null;
            try
            {
                plan = await AgentPlanBL.TryBuildAsync(
                    userMessage, chatHistory, shortlist, kernel, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Universal agent plan build must not fail the run");
            }

            var onAsk = callbacks?.OnAskUser;
            if (onAsk == null)
            {
                await EmitHandoffShortlistAsync(shortlist, callbacks).ConfigureAwait(false);
                return true;
            }

            var planApproved = false;
            // Multi-step: show agent plan first; only after Approve emit Step-1 hand-off.
            if (AgentPlanBL.ShouldShowPlanGate(plan, shortlist))
            {
                await EmitAgentPlanAsync(plan, callbacks).ConfigureAwait(false);

                AgentAskUserResponse planResponse;
                try
                {
                    var step1Name = plan.Step1Specialist?.OwnerName
                        ?? plan.Steps.FirstOrDefault()?.Title
                        ?? "Step 1";
                    planResponse = await onAsk(new AgentAskUserEvent
                    {
                        Prompt = "Review the plan above. Approve to start Step 1 (" + step1Name + "), or stay here to discuss.",
                        Mode = "single_choice",
                        Ui = "button_group",
                        ContextKey = AgentPlanBL.PlanContextKey,
                        Options = new List<LookupItemDto>
                        {
                            new LookupItemDto
                            {
                                Id = AgentPlanBL.ApproveMarker,
                                Display = "Approve plan — start Step 1: " + step1Name
                            },
                            new LookupItemDto
                            {
                                Id = GeneralAgentConstants.StayInGeneralMarker,
                                Display = "Stay in this chat (discuss or revise)"
                            }
                        }
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception swallowed)
                {
                    SwallowLog.Write(swallowed, "Agent plan HITL wait must not fail the run");
                    return true;
                }

                if (IsStayInGeneralChoice(planResponse) || !AgentPlanBL.IsApproveChoice(planResponse))
                    return true;

                planApproved = true;
                PersistAgentPlan(chatSessionKey, userId, dataSourceId, plan);
                shortlist = AgentPlanBL.FilterShortlistToStep1(shortlist, plan);
            }

            if (shortlist == null || shortlist.Count == 0) return true;

            await EmitHandoffShortlistAsync(shortlist, callbacks).ConfigureAwait(false);

            var stepLabel = shortlist[0].Name;
            if (string.IsNullOrWhiteSpace(stepLabel)) stepLabel = shortlist[0].SkillKey;

            // Only offer Stay when at least one shortlist target can be skipped (optional handoff).
            var requiredOnly = shortlist.All(c =>
                SpecialistHandoffPlugin.IsRequiredSpecialistHandoff(GeneralAgentConstants.SkillKey, c.SkillKey));

            AgentAskUserResponse response;
            try
            {
                var options = new List<LookupItemDto>();
                foreach (var c in shortlist)
                {
                    options.Add(new LookupItemDto
                    {
                        Id = c.SkillKey,
                        Display = (requiredOnly ? "Hand off — " : "")
                            + (string.IsNullOrWhiteSpace(c.Name) ? c.SkillKey : c.Name)
                    });
                }
                if (!requiredOnly)
                {
                    options.Add(new LookupItemDto
                    {
                        Id = GeneralAgentConstants.StayInGeneralMarker,
                        Display = "Stay in this chat"
                    });
                }

                response = await onAsk(new AgentAskUserEvent
                {
                    Prompt = requiredOnly
                        ? (planApproved
                            ? "Start Step 1: " + stepLabel + " — Hand off required."
                            : "Hand off to a Specialist required.")
                        : (planApproved
                            ? "Start Step 1: " + stepLabel + " — Hand off, or stay in General Agent?"
                            : "Hand off to a Specialist, or stay in General Agent?"),
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = GeneralAgentConstants.HandoffConfirmContextKey,
                    Options = options
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Handoff HITL wait must not fail the run");
                return true;
            }

            return IsStayInGeneralChoice(response);
        }

        private static async Task EmitAgentPlanAsync(AgentPlan plan, GenericAgentCallbacks callbacks)
        {
            if (plan == null || callbacks?.OnStep == null) return;
            await Safe(callbacks.OnStep, new AgentStepEvent
            {
                Type = AgentPlanBL.StepEventType,
                ToolName = "agent_plan",
                Description = string.IsNullOrWhiteSpace(plan.Title) ? "Agent plan" : plan.Title.Trim(),
                Details = AgentPlanBL.ToStepEventJson(plan),
                IsSuccess = true
            }).ConfigureAwait(false);
        }

        private static void PersistAgentPlan(
            string chatSessionKey,
            int userId,
            int dataSourceId,
            AgentPlan plan,
            string skillKey = null)
        {
            if (plan == null || userId <= 0 || string.IsNullOrWhiteSpace(chatSessionKey)) return;
            try
            {
                // Do not dump the full step list into chat — Plan Rail / Plan tab is canonical.
                // A short confirm keeps transcript readable; agentPlan JSON feeds the rail.
                var title = string.IsNullOrWhiteSpace(plan.Title) ? "Plan" : plan.Title.Trim();
                var pointer = AgentPlanBL.FormatCurrentPointer(plan);
                var content = string.IsNullOrWhiteSpace(pointer)
                    ? "_Plan approved. Follow Current in the Plan rail._"
                    : "_Plan approved._ " + pointer;

                var persistSkill = string.IsNullOrWhiteSpace(skillKey)
                    ? GeneralAgentConstants.SkillKey
                    : skillKey.Trim();

                AppGenericAgentSessionBL.AppendMessage(
                    chatSessionKey.Trim(),
                    persistSkill,
                    userId,
                    dataSourceId,
                    new JObject
                    {
                        ["role"] = "assistant",
                        ["content"] = content,
                        ["agentPlan"] = JObject.FromObject(plan),
                        ["title"] = title
                    });
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Persist agent plan must not fail the run");
            }
        }

        /// <summary>True for explicit platform Resume / auto-continue markers (not a casual user chat).</summary>
        private static bool HasFormsWord(string userMessage)
        {
            var n = (userMessage ?? "").ToLowerInvariant();
            return n.IndexOf("form", StringComparison.Ordinal) >= 0
                   || n.IndexOf("manage", StringComparison.Ordinal) >= 0
                   || n.IndexOf("manipulate", StringComparison.Ordinal) >= 0
                   || n.IndexOf("search", StringComparison.Ordinal) >= 0;
        }

        private static bool LooksLikePlatformContinueResume(string userMessage, List<JObject> chatHistory)
        {
            var msg = (userMessage ?? "").Trim();
            if (msg.StartsWith("[platform_continue]", StringComparison.OrdinalIgnoreCase))
                return true;
            if (msg.IndexOf("[platform_continue]", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            // Resume button / dock autoContinue often still embeds Returned-from context.
            var hay = (msg + " " + RecentPlainForReturn(chatHistory, 2)).ToLowerInvariant();
            return hay.IndexOf("resume the workflow trunk", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("platform continue", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// True when the Workflow trunk is resuming after Import Setting clicked Return.
        /// Must NOT match App Builder return turns (or auto-continue text that still mentions Import).
        /// </summary>
        private static bool LooksLikeImportSettingBranchReturn(string userMessage, List<JObject> chatHistory)
        {
            if (AgentCapabilityRoutingBL.IsPrerequisiteReturnStamp(LatestReturnedFromStamp(userMessage, chatHistory)))
                return false;
            if (LooksLikeAppBuilderBranchReturn(userMessage, chatHistory))
                return false;

            var latest = LatestReturnedFromStamp(userMessage, chatHistory);
            if (!string.IsNullOrWhiteSpace(latest))
            {
                if (StampIsAppBuilderReturn(latest)) return false;
                if (StampIsImportSettingReturn(latest)) return true;
            }

            var hay = ((userMessage ?? "") + " " + RecentPlainForReturn(chatHistory, 3)).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("returned from", StringComparison.Ordinal) < 0) return false;
            if (StampIsAppBuilderReturn(hay)) return false;
            return hay.IndexOf("import setting", StringComparison.Ordinal) >= 0
                || hay.IndexOf("app-import-configurator", StringComparison.Ordinal) >= 0
                || hay.IndexOf("settingparameterid", StringComparison.Ordinal) >= 0;
        }

        /// <summary>True when Workflow is resuming after a non-Import Specialist Return (App Builder, Search, …).</summary>
        private static bool LooksLikeNonImportSpecialistBranchReturn(string userMessage, List<JObject> chatHistory)
        {
            if (LooksLikeImportSettingBranchReturn(userMessage, chatHistory)) return false;
            var latest = LatestReturnedFromStamp(userMessage, chatHistory);
            if (string.IsNullOrWhiteSpace(latest)) return false;
            if (StampIsImportSettingReturn(latest)) return false;
            return latest.IndexOf("Returned from", StringComparison.OrdinalIgnoreCase) >= 0
                   && latest.IndexOf("(branch complete)", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Legacy name — App Builder Forms return (subset of specialist returns).</summary>
        private static bool LooksLikeAppBuilderBranchReturn(string userMessage, List<JObject> chatHistory)
        {
            var latest = LatestReturnedFromStamp(userMessage, chatHistory);
            if (AgentCapabilityRoutingBL.IsPrerequisiteReturnStamp(latest)) return false;
            if (!string.IsNullOrWhiteSpace(latest))
                return StampIsAppBuilderReturn(latest);

            var hay = ((userMessage ?? "") + " " + RecentPlainForReturn(chatHistory, 3)).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("returned from", StringComparison.Ordinal) < 0) return false;
            return StampIsAppBuilderReturn(hay);
        }

        /// <summary>
        /// Bind+FilePath(+publish/validate) already done in chat — continue remaining trunk (plan-driven).
        /// </summary>
        private static bool LooksLikeStuckAfterImportBoundBeforeForms(string userMessage, List<JObject> chatHistory)
        {
            if (AgentCapabilityRoutingBL.IsPrerequisiteReturnStamp(LatestReturnedFromStamp(userMessage, chatHistory)))
                return false;
            if (LooksLikeNonImportSpecialistBranchReturn(userMessage, chatHistory)) return false;
            if (LooksLikeAppBuilderBranchReturn(userMessage, chatHistory)) return false;
            var hay = ((userMessage ?? "") + " " + RecentPlainForReturn(chatHistory, 8)).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("returned from app builder", StringComparison.Ordinal) >= 0) return false;
            var bound = hay.IndexOf("filepath", StringComparison.Ordinal) >= 0
                        || hay.IndexOf("appfile:", StringComparison.Ordinal) >= 0
                        || hay.IndexOf("jsonimportsettingid", StringComparison.Ordinal) >= 0
                        || hay.IndexOf("fully bound", StringComparison.Ordinal) >= 0
                        || hay.IndexOf("live file path", StringComparison.Ordinal) >= 0;
            if (!bound) return false;
            return hay.IndexOf("publish", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("workflow automation", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("bind import", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("remaining trunk", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("agent plan", StringComparison.Ordinal) >= 0;
        }

        private static string LatestReturnedFromStamp(string userMessage, List<JObject> chatHistory)
        {
            var um = (userMessage ?? "").Trim();
            if (um.IndexOf("Returned from", StringComparison.OrdinalIgnoreCase) >= 0)
                return um;

            if (chatHistory == null || chatHistory.Count == 0) return null;
            for (var i = chatHistory.Count - 1; i >= 0 && i >= chatHistory.Count - 12; i--)
            {
                var m = chatHistory[i];
                if (m == null) continue;
                var c = (m.Value<string>("content") ?? m.Value<string>("Content") ?? "").Trim();
                if (c.IndexOf("Returned from", StringComparison.OrdinalIgnoreCase) >= 0)
                    return c;
            }
            return null;
        }

        private static bool StampIsAppBuilderReturn(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var lower = text.ToLowerInvariant();
            var idx = lower.IndexOf("returned from", StringComparison.Ordinal);
            if (idx < 0) return false;
            var window = lower.Substring(idx, Math.Min(80, lower.Length - idx));
            return window.IndexOf("app builder", StringComparison.Ordinal) >= 0
                || window.IndexOf("app-builder", StringComparison.Ordinal) >= 0;
        }

        /// <summary>Map "Returned from … (branch complete)" stamp to Specialist SkillKey.</summary>
        private static string InferReturnedSpecialistSkillKey(string stamp)
        {
            if (string.IsNullOrWhiteSpace(stamp)) return null;
            if (StampIsAppBuilderReturn(stamp)) return "app-builder";
            if (StampIsImportSettingReturn(stamp)) return AgentPlanBL.ImportSkillKey;
            var lower = stamp.ToLowerInvariant();
            var idx = lower.IndexOf("returned from", StringComparison.Ordinal);
            if (idx < 0) return null;
            var window = lower.Substring(idx, Math.Min(120, lower.Length - idx));
            if (window.IndexOf("search", StringComparison.Ordinal) >= 0)
                return "app-search-view-config";
            if (window.IndexOf("api provider", StringComparison.Ordinal) >= 0
                || window.IndexOf("app-api-configurator", StringComparison.Ordinal) >= 0)
                return "app-api-configurator";
            return null;
        }

        private static bool StampIsImportSettingReturn(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var lower = text.ToLowerInvariant();
            var idx = lower.IndexOf("returned from", StringComparison.Ordinal);
            if (idx < 0) return false;
            var window = lower.Substring(idx, Math.Min(100, lower.Length - idx));
            return window.IndexOf("import setting", StringComparison.Ordinal) >= 0
                || window.IndexOf("app-import-configurator", StringComparison.Ordinal) >= 0;
        }

        private static string RecentPlainForReturn(List<JObject> chatHistory, int take)
        {
            if (chatHistory == null || chatHistory.Count == 0 || take <= 0) return "";
            var parts = new List<string>();
            for (var i = chatHistory.Count - 1; i >= 0 && parts.Count < take; i--)
            {
                var m = chatHistory[i];
                if (m == null) continue;
                var c = (m.Value<string>("content") ?? m.Value<string>("Content") ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(c)) parts.Add(c);
            }
            parts.Reverse();
            return string.Join(" ", parts);
        }

        private static bool IsStayInGeneralChoice(AgentAskUserResponse response)
        {
            if (response == null || response.Cancelled) return false;
            if (response.SelectedIds != null)
            {
                foreach (var id in response.SelectedIds)
                {
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    if (id.IndexOf("stay_in_general", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (id.Equals("stay", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            var text = response.FreeText ?? "";
            if (text.IndexOf("stay_in_general", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (text.IndexOf("stay in this chat", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        private static async Task EmitHandoffShortlistAsync(
            List<SpecialistHandoffCandidate> shortlist,
            GenericAgentCallbacks callbacks,
            string callerSkillKey = null)
        {
            if (shortlist == null || shortlist.Count == 0 || callbacks?.OnStep == null) return;
            var caller = string.IsNullOrWhiteSpace(callerSkillKey)
                ? GeneralAgentConstants.SkillKey
                : callerSkillKey.Trim();
            var summary = string.Join(", ", shortlist.Select(c => c.Name + " " + c.Score));
            await Safe(callbacks.OnStep, new AgentStepEvent
            {
                Type = "thinking",
                ToolName = "specialist_match",
                Description = "Specialist match: " + summary,
                Details = "minScore=" + GeneralAgentConstants.HandoffMinScore
                    + " max=" + GeneralAgentConstants.HandoffMaxSuggestions + "\n"
                    + string.Join("\n", shortlist.Select(c =>
                        c.SkillKey + " score=" + c.Score
                        + " lex=" + c.LexicalScore
                        + " phrase=" + c.PhraseScore
                        + " model=" + c.ModelScore)),
                IsSuccess = true
            }).ConfigureAwait(false);
            foreach (var c in shortlist)
            {
                await Safe(callbacks.OnStep, new AgentStepEvent
                {
                    Type = "handoff_proposal",
                    Description = "Handoff proposed: " + c.Name + " (" + c.Score + ")",
                    Details = UniversalHandoffScoring.ToProposalPayload(c, caller)
                        .ToString(Newtonsoft.Json.Formatting.None),
                    IsSuccess = true
                }).ConfigureAwait(false);
            }
        }

        private static string BuildUniversalSpecialistPrompt(List<SpecialistHandoffCandidate> shortlist)
        {
            var sb = new StringBuilder();
            sb.AppendLine("## Specialist match shortlist");
            sb.AppendLine("Threshold: score >= " + GeneralAgentConstants.HandoffMinScore
                + ". Suggest at most " + GeneralAgentConstants.HandoffMaxSuggestions + ".");
            if (shortlist == null || shortlist.Count == 0)
            {
                sb.AppendLine("No Specialist reached the threshold. Do the work with library tools.");
                return sb.ToString();
            }
            sb.AppendLine("Hand-off cards already shown for:");
            foreach (var c in shortlist)
                sb.AppendLine("- " + c.Name + " (" + c.SkillKey + ") score=" + c.Score + ": " + c.Reason);
            sb.AppendLine("Do not call propose_specialist_handoff again unless the user asks for a different Specialist from this shortlist.");
            return sb.ToString();
        }

        private static async Task<HashSet<int>> SelectUniversalSkillIdsAsync(
            List<AppAISkillDto> catalog,
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            CancellationToken ct)
        {
            HashSet<int> Fallback() => SelectUniversalSkillIdsByKeyword(catalog, userMessage, chatHistory);
            try
            {
                var chat = kernel.GetRequiredService<IChatCompletionService>();
                var prompt = new ChatHistory();
                prompt.AddSystemMessage(
                    "Select up to 3 relevant skills for the user's current task. " +
                    "Return only JSON like {\"skillIds\":[1,2]}. Return an empty array when no skill is relevant.");
                var catalogText = string.Join("\n", catalog.Select(s =>
                    $"- {s.SkillId}: {s.Name} - {s.Description}"));
                prompt.AddUserMessage(
                    "Skill catalog:\n" + catalogText +
                    "\n\nRecent chat:\n" + BuildRecentPlainChat(chatHistory, 6) +
                    "\n\nCurrent user message:\n" + (userMessage ?? ""));
                var result = await chat.GetChatMessageContentAsync(prompt, cancellationToken: ct).ConfigureAwait(false);
                if (TryParseSkillSelection(result?.Content, catalog, out var ids))
                    return ids;
                return new HashSet<int>();
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal skill model selection failed");
                return Fallback();
            }
        }

        /// <summary>
        /// True when the model returned a skillIds JSON object, including an empty array.
        /// Keyword fallback is only for a failed model call, not for an explicit empty selection.
        /// </summary>
        private static bool TryParseSkillSelection(string text, List<AppAISkillDto> catalog, out HashSet<int> ids)
        {
            ids = new HashSet<int>();
            if (string.IsNullOrWhiteSpace(text)) return false;
            var raw = text.Trim();
            var fence = Regex.Match(raw, @"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase);
            if (fence.Success) raw = fence.Groups[1].Value.Trim();
            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return false;
            try
            {
                var obj = JObject.Parse(raw.Substring(start, end - start + 1));
                var arr = obj["skillIds"] as JArray ?? obj["SkillIds"] as JArray;
                if (arr == null) return true;
                var allowed = new HashSet<int>(catalog.Select(s => s.SkillId));
                foreach (var token in arr)
                {
                    if (ids.Count >= GeneralAgentConstants.MaxSelectedSkills) break;
                    if (int.TryParse(token?.ToString(), out var id) && allowed.Contains(id))
                        ids.Add(id);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static HashSet<int> SelectUniversalSkillIdsByKeyword(
            List<AppAISkillDto> catalog,
            string userMessage,
            List<JObject> chatHistory)
        {
            var hay = ((userMessage ?? "") + "\n" + BuildRecentPlainChat(chatHistory, 4)).ToLowerInvariant();
            var scored = catalog
                .Select(s => new
                {
                    Skill = s,
                    Score = ScoreSkill(hay, ((s.Name ?? "") + " " + (s.Description ?? "")).ToLowerInvariant())
                })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Skill.Name)
                .Take(GeneralAgentConstants.MaxSelectedSkills)
                .Select(x => x.Skill.SkillId);
            return new HashSet<int>(scored);
        }

        private static int ScoreSkill(string hay, string needleText)
        {
            if (string.IsNullOrWhiteSpace(hay) || string.IsNullOrWhiteSpace(needleText)) return 0;
            var score = 0;
            foreach (Match m in Regex.Matches(needleText, @"[a-zA-Z0-9_]{3,}"))
            {
                if (hay.Contains(m.Value.ToLowerInvariant()))
                    score++;
            }
            return score;
        }

        private static string BuildRecentPlainChat(List<JObject> chatHistory, int take)
        {
            if (chatHistory == null || chatHistory.Count == 0) return "";
            var rows = chatHistory
                .Where(m => m != null)
                .Skip(Math.Max(0, chatHistory.Count - Math.Max(1, take)))
                .Select(m => $"{m.Value<string>("role")}: {ExtractContentText(m["content"])}");
            return string.Join("\n", rows);
        }

        private static string ExtractContentText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type == JTokenType.String) return token.ToString();
            if (token.Type == JTokenType.Array)
                return string.Join(" ", token.Select(ExtractContentText));
            if (token.Type == JTokenType.Object)
                return token["text"]?.ToString() ?? token["content"]?.ToString() ?? token.ToString(Newtonsoft.Json.Formatting.None);
            return token.ToString();
        }

        public static async Task<string> CompleteOnceAsync(
            AppClientIdentity? identity,
            string systemPrompt,
            string userPrompt,
            CancellationToken ct)
        {
            var kernel = KernelFactory.Build(identity);
            var chat = kernel.GetRequiredService<IChatCompletionService>();
            var history = new ChatHistory();
            if (!string.IsNullOrWhiteSpace(systemPrompt))
                history.AddSystemMessage(systemPrompt);
            history.AddUserMessage(userPrompt ?? "");
            var result = await chat.GetChatMessageContentAsync(history, cancellationToken: ct).ConfigureAwait(false);
            return result?.Content ?? "";
        }

        private static KernelFunction CreateHandoffProposalKernelFunction(
            int dataSourceId,
            GenericAgentCallbacks callbacks,
            List<SpecialistHandoffCandidate> shortlist)
        {
            var allowed = new HashSet<string>(
                (shortlist ?? new List<SpecialistHandoffCandidate>()).Select(c => c.SkillKey),
                StringComparer.OrdinalIgnoreCase);
            var byKey = (shortlist ?? new List<SpecialistHandoffCandidate>())
                .ToDictionary(c => c.SkillKey, c => c, StringComparer.OrdinalIgnoreCase);

            var parameters = new List<KernelParameterMetadata>
            {
                new("targetSkillKey")
                {
                    Description = "SkillKey from the scored Specialist shortlist only.",
                    IsRequired = true,
                    ParameterType = typeof(string)
                },
                new("reason")
                {
                    Description = "One or two sentences explaining why this Specialist is the better next step.",
                    IsRequired = true,
                    ParameterType = typeof(string)
                }
            };

            return KernelFunctionFactory.CreateFromMethod(
                async (KernelArguments args, CancellationToken ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    string Arg(string name) =>
                        args.TryGetValue(name, out var v) && v != null ? v.ToString() : "";

                    var target = (Arg("targetSkillKey") ?? "").Trim();
                    var reason = (Arg("reason") ?? "").Trim();
                    if (allowed.Count == 0)
                        return "Handoff was not shown. No Specialist reached score "
                            + GeneralAgentConstants.HandoffMinScore + ".";
                    if (!allowed.Contains(target))
                        return "Handoff was not shown. targetSkillKey is not in the scored shortlist.";

                    var agent = UniversalAgentWorkflowBL.FindActiveSpecialist(dataSourceId, target);
                    if (agent == null)
                        return "Handoff was not shown. targetSkillKey is not an active Specialist.";

                    byKey.TryGetValue(agent.SkillKey, out var scored);
                    var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
                    if (string.IsNullOrWhiteSpace(reason))
                        reason = scored != null ? scored.Reason : (name + " is a better fit for the next step.");

                    var payload = scored != null
                        ? UniversalHandoffScoring.ToProposalPayload(scored, GeneralAgentConstants.SkillKey)
                        : new JObject
                        {
                            ["targetSkillKey"] = agent.SkillKey,
                            ["name"] = name,
                            ["reason"] = reason.Length > 500 ? reason.Substring(0, 500) : reason,
                            ["description"] = agent.Description ?? "",
                            ["stayAsCancel"] = SpecialistHandoffPlugin.IsRequiredSpecialistHandoff(
                                GeneralAgentConstants.SkillKey, agent.SkillKey)
                        };
                    if (!string.IsNullOrWhiteSpace(reason))
                        payload["reason"] = reason.Length > 500 ? reason.Substring(0, 500) : reason;
                    if (payload["stayAsCancel"] == null)
                        payload["stayAsCancel"] = SpecialistHandoffPlugin.IsRequiredSpecialistHandoff(
                            GeneralAgentConstants.SkillKey, agent.SkillKey);

                    if (callbacks?.OnStep != null)
                    {
                        await callbacks.OnStep(new AgentStepEvent
                        {
                            Type = "handoff_proposal",
                            Description = "Handoff proposed: " + name
                                + (scored != null ? " (" + scored.Score + ")" : ""),
                            Details = payload.ToString(Newtonsoft.Json.Formatting.None),
                            IsSuccess = true
                        }).ConfigureAwait(false);
                    }

                    return "Shown a handoff card for " + name + " (" + agent.SkillKey + "). "
                        + "The user has not confirmed. Stay in General Agent and do not claim the chat was switched.";
                },
                functionName: "propose_specialist_handoff",
                description: "Propose a Specialist from the scored shortlist only (score >= "
                    + GeneralAgentConstants.HandoffMinScore + ", max "
                    + GeneralAgentConstants.HandoffMaxSuggestions
                    + "). Cards for the shortlist are usually already shown. Does not open a Specialist chat.",
                parameters: parameters);
        }

        // ─────────────────────────────────────────────────────────────────────
        // Registered tool wrapper (AppAgentToolEngine → KernelFunction)
        // ─────────────────────────────────────────────────────────────────────

        private static KernelFunction WrapRegisteredTool(TbToolDto row, AgentToolContext context, int maxChars,
            Dictionary<string, object>? instancePool = null, bool readOnly = false)
        {
            var parameters = ParseKernelParameters(row.ParameterSchemaJson);
            var cap        = maxChars > 0 ? maxChars : DefaultMaxToolResultChars;
            var toolType   = row.ToolType;
            var toolConfig = row.ToolConfig;
            var callNotes  = row.CallNotes;

            return KernelFunctionFactory.CreateFromMethod(
                async (KernelArguments args, CancellationToken ct) =>
                {
                    var strArgs = args
                        .Where(kv => kv.Value != null)
                        .ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? "");
                    if (readOnly)
                    {
                        var error = WorkflowReadOnlyTools.ValidateArguments(toolConfig, strArgs);
                        if (error != null)
                            return JObject.FromObject(new { IsSuccess = false, Error = error }).ToString();
                    }
                    var result = await AppAgentToolEngine.Dispatch(toolType, toolConfig, strArgs, context, ct, instancePool, row.ToolName)
                                                         .ConfigureAwait(false);
                    result = DataAnalyze.AgentDataAnalyzeHook.MaybeCacheAndRewrite(context, toolType, row.ToolName, result, strArgs);
                    return AttachCallNotes(CapResultForTool(row.ToolName, result, cap, context), callNotes);
                },
                functionName: SanitizeName(row.ToolName),
                description:  row.Description ?? row.ToolName,
                parameters:   parameters);
        }

        private static bool KernelHasFunction(Kernel kernel, string functionName)
        {
            if (kernel == null || string.IsNullOrWhiteSpace(functionName)) return false;
            return kernel.Plugins
                .SelectMany(p => p)
                .Any(f => string.Equals(f.Name, functionName, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(f.Name, SanitizeName(functionName), StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsPromptHintTool(TbToolDto row) =>
            row != null
            && string.Equals(row.ToolType, PromptHintToolType, StringComparison.OrdinalIgnoreCase);

        private static bool HasNamedTool(IEnumerable<TbToolDto> tools, string toolName) =>
            tools != null
            && tools.Any(t => string.Equals(t?.ToolName, toolName, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Auto-injected ask_user for Interactive agents when the library tool is not subscribed.
        /// AgentToolContext is closed over — not exposed as an LLM parameter.
        /// </summary>
        private static KernelFunction CreateAskUserKernelFunction(AgentToolContext context)
        {
            var parameters = new List<KernelParameterMetadata>
            {
                new("prompt")
                {
                    Description = "Question shown to the user",
                    IsRequired = true,
                    ParameterType = typeof(string)
                },
                new("mode")
                {
                    Description = "text | single_choice | multi_choice",
                    IsRequired = false,
                    ParameterType = typeof(string),
                    DefaultValue = "text"
                },
                new("fieldsJson")
                {
                    Description =
                        "JSON array of {name,label,required?,type?,options?} — type=text|select|radio. "
                        + "select=HTML dropdown, radio=radio buttons; both require options [{id,display}].",
                    IsRequired = false,
                    ParameterType = typeof(string)
                },
                new("optionsJson")
                {
                    Description = "REQUIRED for single_choice/multi_choice: JSON array LookupItemDto [{id,display}]. Empty/missing = no choice UI (do not list choices in prompt instead).",
                    IsRequired = false,
                    ParameterType = typeof(string)
                },
                new("contextKey")
                {
                    Description = "Optional shared-context key to merge answers into",
                    IsRequired = false,
                    ParameterType = typeof(string)
                },
                new("ui")
                {
                    Description =
                        "single_choice UI: button_group (default menus) | radio | dropdown. "
                        + "Synonyms for dropdown: ddl, drop down, combobox, option list, select. "
                        + "If the user/system prompt says ddl/dropdown/combobox, set ui=dropdown.",
                    IsRequired = false,
                    ParameterType = typeof(string)
                },
                new("layout")
                {
                    Description = "button_group layout: vertical (default) | horizontal",
                    IsRequired = false,
                    ParameterType = typeof(string),
                    DefaultValue = "vertical"
                }
            };

            var plugin = new AgentAskUserPlugin();
            return KernelFunctionFactory.CreateFromMethod(
                async (KernelArguments args, CancellationToken ct) =>
                {
                    string Arg(string name, string fallback = null) =>
                        args.TryGetValue(name, out var v) && v != null ? v.ToString() : fallback;

                    var asked = await plugin.AskUser(
                        prompt: Arg("prompt", "") ?? "",
                        context: context,
                        mode: Arg("mode", "text"),
                        fieldsJson: Arg("fieldsJson"),
                        optionsJson: Arg("optionsJson"),
                        contextKey: Arg("contextKey"),
                        ui: Arg("ui"), // null → plugin defaults / infers from prompt keywords
                        layout: Arg("layout", "vertical")).ConfigureAwait(false);
                    return AttachCallNotes(asked, AskUserCallNotes);
                },
                functionName: "ask_user",
                description:
                    "Ask the user a question and wait. mode=text|single_choice|multi_choice. "
                    + "Choices require optionsJson [{id,display}] and optional ui=button_group|radio|dropdown. "
                    + "Do not list choices only in prompt text.",
                parameters: parameters);
        }

        // ─────────────────────────────────────────────────────────────────────
        // MCP plugin factory (McpClient + StreamableHttp → KernelPlugin)
        // ─────────────────────────────────────────────────────────────────────

        private static HashSet<string> NamesForLibrary(HashSet<string> allow, string libraryKey)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var prefix = App.BL.TenantBusiness.AppGeneralAgentToolBL.Key(libraryKey, "");
            foreach (var k in allow)
            {
                if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    names.Add(k.Substring(prefix.Length));
            }
            return names;
        }

        private static async Task<(McpClient Client, KernelPlugin Plugin)> CreateMcpPluginAsync(
            TbMcpDto server, int maxChars, HashSet<string> excludedTools, AgentToolContext context, CancellationToken ct,
            HashSet<string> allowedTools = null)
        {
            McpConnectionHelper.EnsureAllowed(server);
            // The in-house gateway is called as the signed-in user, never with a shared stored credential.
            var userToken = McpConnectionHelper.RequiresUserToken(server.ServerUrl)
                ? McpConnectionHelper.GetUserToken(server, context.UserId, context.CompanyId)
                : null;
            var transportOptions = McpConnectionHelper.BuildTransportOptions(server, userToken: userToken);
            var transport = new HttpClientTransport(transportOptions, McpHttpClient, NullLoggerFactory.Instance, ownsHttpClient: false);
            var client    = await McpClient.CreateAsync(transport, cancellationToken: ct).ConfigureAwait(false);
            var tools     = await client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);

            var cap       = maxChars > 0 ? maxChars : DefaultMaxToolResultChars;
            var functions = tools
                .Where(t => allowedTools == null || allowedTools.Contains(t.Name))
                .Where(t => excludedTools == null || !excludedTools.Contains(t.Name))
                .Select(t => BuildMcpKernelFunction(client, t, cap, context)).ToArray();
            var plugin    = KernelPluginFactory.CreateFromFunctions(McpPluginName(server.ServerName), functions);
            return (client, plugin);
        }

        // Plugin names must contain no "_" — SK's Gemini connector calls tools as "plugin_function" and
        // splits at the FIRST "_", so "mcp_plm_Tool" would resolve to plugin "mcp" and never be found.
        // Kept short because providers cap the combined "plugin_function" name at 64 chars.
        private static string McpPluginName(string? serverName)
        {
            var alnum = Regex.Replace(serverName ?? "", @"[^a-zA-Z0-9]", "");
            if (alnum.Length > 16) alnum = alnum.Substring(0, 16);
            return "mcp" + (alnum.Length > 0 ? alnum : "server");
        }

        private static KernelFunction BuildMcpKernelFunction(McpClient client, McpClientTool tool, int cap, AgentToolContext context)
        {
            var toolName    = tool.Name;
            var description = tool.Description ?? toolName;
            var parameters  = new List<KernelParameterMetadata>();

            if (tool.JsonSchema is JsonElement schema && schema.TryGetProperty("properties", out var props))
            {
                var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (schema.TryGetProperty("required", out var req))
                    foreach (var r in req.EnumerateArray())
                        if (r.GetString() is string s) required.Add(s);

                foreach (var prop in props.EnumerateObject())
                {
                    var paramDesc  = prop.Value.TryGetProperty("description", out var d) ? d.GetString() : null;
                    var schemaJson = JsonSerializer.Serialize(prop.Value);
                    parameters.Add(new KernelParameterMetadata(prop.Name)
                    {
                        Description = paramDesc,
                        IsRequired  = required.Contains(prop.Name),
                        Schema      = KernelJsonSchema.Parse(schemaJson)
                    });
                }
            }

            var returnParameter = new KernelReturnParameterMetadata
            {
                Schema = KernelJsonSchema.Parse("{\"type\":\"string\"}")
            };

            return KernelFunctionFactory.CreateFromMethod(
                async (KernelArguments args, CancellationToken ct) =>
                {
                    // SK/Gemini often pass JsonElement / objects; gateway tools (queryParamsJson) need
                    // real JSON strings, and typed MCP params need objects — normalize both.
                    var mcpArgs = NormalizeMcpArgs(args);

                    using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    callCts.CancelAfter(TimeSpan.FromSeconds(McpToolCallTimeoutSeconds));

                    try
                    {
                        var result = await client.CallToolAsync(
                            toolName,
                            mcpArgs,
                            cancellationToken: callCts.Token).ConfigureAwait(false);

                        var text = string.Join("\n", result.Content
                            .OfType<TextContentBlock>()
                            .Select(c => c.Text ?? ""));

                        // Cache full payload before CapResult — char cap must never shrink dataset_cached rows.
                        text = DataAnalyze.AgentDataAnalyzeHook.MaybeCacheAndRewrite(context, "MCP", toolName, text);
                        return CapResult(text, cap);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        return JsonSerializer.Serialize(new
                        {
                            Error = $"MCP tool '{toolName}' timed out after {McpToolCallTimeoutSeconds}s. Retry or narrow filters."
                        });
                    }
                },
                functionName:    SanitizeName(toolName),
                description:     description,
                parameters:      parameters,
                returnParameter: returnParameter);
        }

        /// <summary>
        /// Convert SK KernelArguments into MCP JSON-RPC argument values.
        /// JsonElement/JToken → CLR primitives or parsed JSON; keep objects for typed schemas;
        /// string-named *Json params that arrive as objects are serialized to JSON text.
        /// </summary>
        private static IReadOnlyDictionary<string, object?> NormalizeMcpArgs(KernelArguments args)
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (args == null) return dict;
            foreach (var kv in args)
            {
                if (kv.Value == null) continue;
                dict[kv.Key] = NormalizeMcpArgValue(kv.Key, kv.Value);
            }
            return dict;
        }

        private static object? NormalizeMcpArgValue(string name, object value)
        {
            var wantsJsonString = name != null
                && (name.EndsWith("Json", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("_json", StringComparison.OrdinalIgnoreCase));

            switch (value)
            {
                case string s:
                    return s;
                case JsonElement je:
                    if (wantsJsonString)
                        return je.ValueKind == JsonValueKind.String ? je.GetString() : je.GetRawText();
                    return JsonElementToMcpValue(je);
                case JToken jt:
                    if (wantsJsonString)
                        return jt.Type == JTokenType.String ? jt.ToString() : jt.ToString(Newtonsoft.Json.Formatting.None);
                    if (jt.Type == JTokenType.String) return jt.ToString();
                    if (jt.Type == JTokenType.Integer) return jt.Value<long>();
                    if (jt.Type == JTokenType.Float) return jt.Value<double>();
                    if (jt.Type == JTokenType.Boolean) return jt.Value<bool>();
                    if (jt.Type == JTokenType.Null) return null;
                    return JsonSerializer.Deserialize<object>(jt.ToString(Newtonsoft.Json.Formatting.None));
                case bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    return value;
                default:
                    if (wantsJsonString)
                    {
                        try { return JsonSerializer.Serialize(value); }
                        catch { return value.ToString(); }
                    }
                    return value;
            }
        }

        private static object? JsonElementToMcpValue(JsonElement je)
        {
            switch (je.ValueKind)
            {
                case JsonValueKind.String: return je.GetString();
                case JsonValueKind.Number:
                    if (je.TryGetInt64(out var l)) return l;
                    if (je.TryGetDouble(out var d)) return d;
                    return je.GetRawText();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Null:
                case JsonValueKind.Undefined: return null;
                default:
                    // Object / Array — keep as parsed structure for typed MCP schemas.
                    return JsonSerializer.Deserialize<object>(je.GetRawText());
            }
        }

        private static bool IsBrokenBuiltInTool(TbToolDto row)
        {
            if (row == null) return true;
            if (!string.Equals(row.ToolType, "BuiltIn", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(row.ToolType))
                return false;
            try
            {
                var obj = JObject.Parse(string.IsNullOrWhiteSpace(row.ToolConfig) ? "{}" : row.ToolConfig);
                var typeName = (obj["TypeName"] ?? obj["typeName"])?.ToString()?.Trim();
                var methodName = (obj["MethodName"] ?? obj["methodName"])?.ToString()?.Trim();
                return string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(methodName);
            }
            catch
            {
                return true;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────

        private static List<KernelParameterMetadata> ParseKernelParameters(string? schemaJson)
        {
            var result = new List<KernelParameterMetadata>();
            if (string.IsNullOrWhiteSpace(schemaJson)) return result;
            try
            {
                var schema = JObject.Parse(schemaJson);

                // Standard JSON Schema: {"properties":{...}, "required":[...]}
                var props = schema["properties"] as JObject;
                if (props != null)
                {
                    var required = new HashSet<string>(
                        (schema["required"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>(),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in props.Properties())
                    {
                        var desc     = prop.Value["description"]?.ToString();
                        var propJson = prop.Value.ToString(Newtonsoft.Json.Formatting.None);
                        KernelJsonSchema? ks = null;
                        try { ks = KernelJsonSchema.Parse(propJson); } catch (Exception swallowed) { SwallowLog.Write(swallowed); }
                        result.Add(new KernelParameterMetadata(prop.Name)
                        {
                            Description   = desc,
                            IsRequired    = required.Contains(prop.Name),
                            ParameterType = typeof(string),
                            Schema        = ks
                        });
                    }
                    return result;
                }

                // Flat format: {"paramName":{"type":"string","description":"...","required":true}, ...}
                // Top-level keys are parameter names; each value is a parameter definition object.
                // This is the format stored in AppAgentToolRegister.ParameterSchemaJson.
                foreach (var prop in schema.Properties())
                {
                    if (prop.Value is not JObject def) continue;
                    var desc       = def["description"]?.ToString();
                    var isRequired = def["required"]?.Value<bool>() ?? false;
                    // Remove the non-standard "required" key before sending to the LLM schema
                    var cleanDef = new JObject(def.Properties().Where(p => p.Name != "required"));
                    var propJson = cleanDef.ToString(Newtonsoft.Json.Formatting.None);
                    KernelJsonSchema? ks = null;
                    try { ks = KernelJsonSchema.Parse(propJson); } catch (Exception swallowed) { SwallowLog.Write(swallowed); }
                    result.Add(new KernelParameterMetadata(prop.Name)
                    {
                        Description   = desc,
                        IsRequired    = isRequired,
                        ParameterType = typeof(string),
                        Schema        = ks
                    });
                }
            }
            catch (Exception swallowed) { SwallowLog.Write(swallowed); }
            return result;
        }

        private static string SanitizeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "tool";
            var s = Regex.Replace(name, @"[^a-zA-Z0-9_]", "_");
            // Gemini requires function names to start with a letter or underscore
            if (s.Length > 0 && char.IsDigit(s[0])) s = "_" + s;
            return s;
        }

        const string AskUserCallNotes =
            "Choices need optionsJson [{id,display}] (never only in prompt). "
            + "ui=button_group|radio|dropdown. "
            + "Large row fetches: if execute_sql returns need_ask_user, retry with that prompt/optionsJson and contextKey=confirm_row_limit. "
            + "Analysis-like asks: contextKey=confirm_kpi_dashboard, mode=single_choice, options kpi_dashboard vs fetch_display, before data_analyze.";

        /// <summary>CallNotes stay off the tool card; attach only when the call failed or was skipped.</summary>
        static string AttachCallNotes(string result, string callNotes)
        {
            if (string.IsNullOrWhiteSpace(callNotes) || string.IsNullOrWhiteSpace(result)) return result ?? "";
            try
            {
                var token = JToken.Parse(result);
                if (token is JObject obj)
                {
                    var failed = obj["ok"]?.Type == JTokenType.Boolean && obj["ok"].Value<bool>() == false
                        || obj["skipped"]?.Type == JTokenType.Boolean && obj["skipped"].Value<bool>();
                    if (!failed) return result;
                    if (obj["callNotes"] == null) obj["callNotes"] = callNotes;
                    return obj.ToString(Newtonsoft.Json.Formatting.None);
                }
            }
            catch { /* not JSON */ }
            return result;
        }

        /// <summary>
        /// Prefer HostContext.serverRoot / appBaseUrl from the SPA; else capture current HTTP request
        /// authority (scheme://host:port) while still on the request thread.
        /// </summary>
        private static string ResolveAgentAppBaseUrl(string hostContextJson)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hostContextJson))
                {
                    var root = JObject.Parse(hostContextJson);
                    foreach (var key in new[] { "serverRoot", "ServerRoot", "appBaseUrl", "AppBaseUrl" })
                    {
                        var t = root[key];
                        if (t == null || t.Type == JTokenType.Null) continue;
                        var s = t.ToString()?.Trim().TrimEnd('/');
                        if (!string.IsNullOrWhiteSpace(s)
                            && Uri.TryCreate(s, UriKind.Absolute, out var hostUri)
                            && hostUri.IsAbsoluteUri
                            && !string.IsNullOrWhiteSpace(hostUri.Host))
                        {
                            // Prefer authority when SPA sent a full URL; keep as-is if already authority-like
                            return hostUri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
                        }
                    }
                }
            }
            catch { /* ignore bad host JSON */ }

            try
            {
                var requestRoot = ServerContext.CurrentRequestRoot;
                if (!string.IsNullOrWhiteSpace(requestRoot)
                    && Uri.TryCreate(requestRoot, UriKind.Absolute, out var reqUri))
                    return reqUri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            }
            catch { /* no HTTP context */ }

            return "";
        }

        private static string CapResult(string? s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            var preview = s.Substring(0, max);
            var omitted = s.Length - max;
            var trimmed  = s.TrimStart();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
                return $"{{\"note\":\"Result truncated ({omitted} chars omitted)\",\"preview\":{Newtonsoft.Json.JsonConvert.ToString(preview)}}}";
            return preview + $"… [{omitted} chars truncated]";
        }

        /// <summary>
        /// Caps tool results, but never clips a full <c>commands-knowledge.md</c> <c>file_read</c>
        /// body (agent MaxToolResultChars is often 4–8K; KB is ~60K). If a KB body is still clipped
        /// by a future change, clear AlreadyLoaded so the next read can retry.
        /// </summary>
        private static string CapResultForTool(string toolName, string? result, int max, AgentToolContext context)
        {
            if (AgentCommandsKbSessionStore.LooksLikeFullKbFileReadResult(toolName, result))
                return result ?? "";

            var capped = CapResult(result, max);
            if (!string.IsNullOrEmpty(result)
                && capped.Length < result.Length
                && result.IndexOf(AgentCommandsKbSessionStore.KbFileName, StringComparison.OrdinalIgnoreCase) >= 0
                && context != null
                && !string.IsNullOrWhiteSpace(context.ChatSessionKey))
            {
                AgentCommandsKbSessionStore.Clear(context.ChatSessionKey);
            }
            return capped;
        }

        private static bool MessageHasFunctionCall(ChatMessageContent msg)
        {
            if (msg?.Items == null) return false;
            foreach (var item in msg.Items)
            {
                if (item is FunctionCallContent) return true;
            }
            return false;
        }

        private static string FormatLlmIntermediate(ChatMessageContent msg)
        {
            var names = new List<string>();
            var argsSb = new StringBuilder();
            if (msg.Items != null)
            {
                foreach (var item in msg.Items)
                {
                    if (item is not FunctionCallContent fc) continue;
                    var name = fc.FunctionName ?? "";
                    names.Add(name);
                    if (argsSb.Length > 0) argsSb.Append(' ');
                    argsSb.Append(name).Append('=');
                    argsSb.Append(AgentLoopLog.OneLine(SerializeKernelArgs(fc.Arguments), 1500));
                }
            }

            var next = names.Count > 0
                ? "next=TOOL name=" + string.Join(",", names)
                : "next=TEXT";
            return next
                + " args=" + AgentLoopLog.OneLine(argsSb.ToString(), 2500)
                + " content=" + AgentLoopLog.OneLine(msg.Content, 1500);
        }

        private static string SerializeKernelArgs(KernelArguments args)
        {
            if (args == null || args.Count == 0) return "{}";
            try
            {
                var jo = new JObject();
                foreach (var kv in args)
                    jo[kv.Key] = ToolIoFormatter.ToJToken(kv.Value);
                return jo.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch
            {
                return args.ToString() ?? "{}";
            }
        }

        private static string TruncateThink(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max) + "…";
        }

        private static async Task Safe<T>(Func<T, Task>? callback, T arg)
        {
            if (callback == null) return;
            try { await callback(arg).ConfigureAwait(false); } catch (Exception swallowed) { SwallowLog.Write(swallowed); }
        }

        private static string ListKernelToolNames(Kernel kernel)
        {
            if (kernel?.Plugins == null) return "";
            var names = new List<string>();
            foreach (var plugin in kernel.Plugins)
            {
                foreach (var fn in plugin)
                {
                    if (fn?.Name != null && names.IndexOf(fn.Name) < 0)
                        names.Add(fn.Name);
                }
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join(",", names);
        }

        /// <summary>Injected when agent-plan Current is Scaffold — only shell write tools.</summary>
        private static readonly string ScaffoldPhaseOnlyHardRule = @"

## Create Automation + placeholder tasks only (platform)
Agent-plan Current is Create Automation + placeholder tasks. Available tools this turn: workflow_plan_configuration, workflow_apply_configuration_plan, workflow_open, request_workflow_reload, workflow_list_workflows and workflow_get_tasks_hierarchy (read-only), ask_user (Application / Workflow name or missing child target identity), explore_platform.
✗ FORBIDDEN: api_cfg_*, import_cfg_*, workflow_list/validate/config_one_task/get_one_task_config on any Workflow, get_existing_transactions, propose_specialist_handoff, Reuse vs Create API questions. ✗ FORBIDDEN this turn: Iteration DataSet SQL, batchLoopKeyMap, LLM prompts, binding setting ids.
✓ Step 1 (always): workflow_plan_configuration with create_workflow as the FIRST op (omit workflowTransactionId) → platform auto-applies after Approve → this creates the NEW parent Workflow of this plan.
✓ Then, on THAT new parent only (workflowTransactionId = the id returned by apply): add_task placeholders using REAL operation types (59 Call API, 49 Save, 88 Prompt AI LLM, 42 Execute SQL, Import types, or Composition) and/or attach_external to an existing child Workflow; omit setting ids, llmPrompt and sql until fill. Never replace API tasks with Composition or SQL with SELECT 1.
✓ Child specified by name? First workflow_list_workflows query=the name, then workflow_get_tasks_hierarchy on its real ID (read-only). explore_platform is not a Workflow directory. Ask only if that dedicated lookup finds no exact match or multiple exact matches. Do NOT plan changes on the child and do NOT workflow_open the child.
✗ FORBIDDEN: changing or opening an existing Workflow (e.g. the child 2246, or any Workflow id you were not given by this plan's apply) while Current is Scaffold — the platform refuses it.
✓ Loop→child shell: create_workflow + independent Iteration Loop add_task (200) + attach_external under that loop. Keep the Workflow root outside Iteration; child tasks stay in the child Workflow.";

        /// <summary>After shell exists: fill Current task only; ask before reusing old Import Setting / DataSet.</summary>
        private static readonly string FillPhaseRecursiveHardRule = @"

## Fill phase (platform tool gate active)
Scaffold is done. Available tools depend on agent-plan Current:
• Workflow-owned Current: workflow_*, api_cfg_*, import_cfg_* (configure/sample/map/stage/test/bind), get_data_transfers / get_data_transfer_detail / upsert_data_transfer (Call API task mapping), agent_plan_advance, propose_specialist_handoff, ask_user.
• Specialist-owned Current: only propose_specialist_handoff / agent_plan_advance / ask_user — do leaf work after Hand off.
✓ Reuse Import Setting ⇒ parent API done ⇒ agent_plan_advance (do NOT Hand off API Provider).
✓ Platform asks Reuse vs Create before binding leftover Import Setting / DataSet.
✗ No Forms/Search leaf tools on trunk; no re-Approve trunk plan; Iteration before detail Import Hand off.";

        // ─────────────────────────────────────────────────────────────────────
        // Auto-function invocation filter: context pruning + iteration cap
        // Mirrors AppBuilderAgentBL.PruneMessages() — runs before every LLM
        // call inside SK's agentic loop so the context window never overflows.
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>Blocks non-shell tools if the model still tries them during Scaffold Current.</summary>
        private sealed class ScaffoldPhaseToolGateFilter : IAutoFunctionInvocationFilter
        {
            private readonly string _chatSessionKey;
            private readonly string _skillKey;
            private readonly int _userId;
            private readonly int _dataSourceId;

            public ScaffoldPhaseToolGateFilter(
                string chatSessionKey, string skillKey, int userId, int dataSourceId)
            {
                _chatSessionKey = (chatSessionKey ?? "").Trim();
                _skillKey = (skillKey ?? "").Trim();
                _userId = userId;
                _dataSourceId = dataSourceId;
            }

            public async Task OnAutoFunctionInvocationAsync(
                AutoFunctionInvocationContext ctx, Func<AutoFunctionInvocationContext, Task> next)
            {
                var name = ctx.Function?.Name ?? "";
                if (!AgentPlanBL.IsScaffoldPhaseToolAllowed(name)
                    && AgentPlanBL.SessionCurrentIsScaffold(
                        _chatSessionKey, _skillKey, _userId, _dataSourceId))
                {
                    ctx.Result = new FunctionResult(
                        ctx.Function,
                        AgentPlanBL.ScaffoldPhaseToolRefuseMessage(name));
                    return;
                }
                await next(ctx).ConfigureAwait(false);
            }
        }

        /// <summary>Blocks out-of-phase tools during Fill (past Scaffold, approved plan).</summary>
        private sealed class FillPhaseToolGateFilter : IAutoFunctionInvocationFilter
        {
            private readonly string _chatSessionKey;
            private readonly string _skillKey;
            private readonly int _userId;
            private readonly int _dataSourceId;

            public FillPhaseToolGateFilter(
                string chatSessionKey, string skillKey, int userId, int dataSourceId)
            {
                _chatSessionKey = (chatSessionKey ?? "").Trim();
                _skillKey = (skillKey ?? "").Trim();
                _userId = userId;
                _dataSourceId = dataSourceId;
            }

            public async Task OnAutoFunctionInvocationAsync(
                AutoFunctionInvocationContext ctx, Func<AutoFunctionInvocationContext, Task> next)
            {
                var name = ctx.Function?.Name ?? "";
                AgentPlan plan = null;
                try
                {
                    var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                        _chatSessionKey, _skillKey, _userId, _dataSourceId);
                    plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                }
                catch { /* non-blocking */ }

                if (plan != null
                    && !AgentPlanBL.IsCurrentStepScaffold(plan)
                    && !AgentPlanBL.IsFillPhaseToolAllowed(name, plan))
                {
                    ctx.Result = new FunctionResult(
                        ctx.Function,
                        AgentPlanBL.FillPhaseToolRefuseMessage(name, plan));
                    return;
                }
                await next(ctx).ConfigureAwait(false);
            }
        }

        private static readonly string ImportCreatePhaseOnlyHardRule = @"
## IMPORT_BRANCH_MODE=create — leftover tools blocked (platform)
✗ Do NOT call import_cfg_list_settings / get_setting / ensure_tables / mapping tools on old Import Settings.
✓ Resolve LIVE ApiOperation by URL → import_cfg_create_from_api (auto live-captures sample when empty).
✓ If auto-fix fails: follow ask_user Create new API vs Open existing API editor.
";

        /// <summary>Blocks leftover Import Setting tools during IMPORT_BRANCH_MODE=create.</summary>
        private sealed class ImportCreatePhaseToolGateFilter : IAutoFunctionInvocationFilter
        {
            private readonly AgentToolContext _gateContext;

            public ImportCreatePhaseToolGateFilter(
                string chatSessionKey, string skillKey, int userId, int dataSourceId)
            {
                _gateContext = new AgentToolContext
                {
                    ChatSessionKey = (chatSessionKey ?? "").Trim(),
                    SkillKey = (skillKey ?? "").Trim(),
                    UserId = userId,
                    DataSourceId = dataSourceId
                };
            }

            public async Task OnAutoFunctionInvocationAsync(
                AutoFunctionInvocationContext ctx, Func<AutoFunctionInvocationContext, Task> next)
            {
                var name = ctx.Function?.Name ?? "";
                int? sid = null;
                try
                {
                    if (ctx.Arguments != null
                        && ctx.Arguments.TryGetValue("settingParameterId", out var raw)
                        && raw != null
                        && int.TryParse(raw.ToString(), out var parsed)
                        && parsed > 0)
                        sid = parsed;
                }
                catch { /* ignore */ }

                var refuse = ImportCreateBranchGateBL.TryRefuseLeftoverImportTool(
                    _gateContext, name, sid);
                if (refuse != null)
                {
                    ctx.Result = new FunctionResult(ctx.Function, refuse);
                    return;
                }
                await next(ctx).ConfigureAwait(false);
            }
        }

        private sealed class GenericAgentPruneFilter : IAutoFunctionInvocationFilter
        {
            private readonly int _tokenBudget;
            private readonly int _maxIterations;
            private readonly string _chatSessionKey;
            public bool StoppedForUserInteraction { get; private set; }
            public int CompletedConfigurationWrites { get; private set; }

            public GenericAgentPruneFilter(int maxIterations, int tokenBudget = 0, string chatSessionKey = null)
            {
                _maxIterations = maxIterations > 0 ? maxIterations : 40;
                _tokenBudget   = tokenBudget   > 0 ? tokenBudget   : 120_000;
                _chatSessionKey = (chatSessionKey ?? "").Trim();
            }

            public async Task OnAutoFunctionInvocationAsync(AutoFunctionInvocationContext ctx, Func<AutoFunctionInvocationContext, Task> next)
            {
                BackgroundAgentExecution.Current?.Step("tool_step", new { tool = ctx.Function?.Name });
                // RequestSequenceIndex is 0-based; cap at _maxIterations rounds
                if (ctx.RequestSequenceIndex >= _maxIterations)
                    throw new OperationCanceledException($"Agent stopped: reached {_maxIterations} tool-call iterations.");

                PruneHistory(ctx.ChatHistory, _tokenBudget);
                AgentLoopLog.SetSeq(ctx.RequestSequenceIndex);
                var toolName = ctx.Function?.Name ?? "";
                AgentLoopLog.Write("LLM_OUT",
                    "next=TOOL name=" + toolName
                    + " args=" + ToolIoFormatter.ArgsAsOneLine(ctx.Arguments));
                await next(ctx).ConfigureAwait(false);
                string resultText = null;
                try { resultText = ctx.Result?.GetValue<string>(); } catch { /* Non-text tool result. */ }
                if (WorkflowConfig.WorkflowTurnRecovery.IsConfigurationWrite(toolName, resultText)) CompletedConfigurationWrites++;

                // Hand-off / Return card (or bind that already proposed one): stop the loop —
                // otherwise the LLM may keep "Reasoning…" forever after the card is on screen.
                if (BackgroundAgentExecution.Current == null && (AgentHitlBridge.ConsumeEndTurn(_chatSessionKey) || LooksLikeStopAfterTool(toolName, ctx.Result)))
                {
                    StoppedForUserInteraction = true;
                    ctx.Terminate = true;
                    AgentLoopLog.Write("LLM_OUT", "terminate=true after=" + toolName);
                }
            }

            static bool LooksLikeStopAfterTool(string toolName, FunctionResult result)
            {
                string text = null;
                try { text = result?.GetValue<string>(); } catch { /* ignore */ }
                if (string.IsNullOrWhiteSpace(text))
                {
                    try { text = result?.ToString(); } catch { /* ignore */ }
                }
                return AgentToolTurnBoundary.ShouldStop(toolName, text);
            }

            private static void PruneHistory(ChatHistory? history, int tokenBudget)
            {
                if (history == null || history.Count < 4) return;
                var total = history.Sum(EstimateLen);
                if (total / 4 < tokenBudget) return;

                // Drop oldest messages (keep index 0 = original user message, keep last 2)
                for (int i = 1; i < history.Count - 2 && total / 4 >= tokenBudget; i++)
                {
                    total -= EstimateLen(history[i]);
                    history.RemoveAt(i);
                    i--;
                }
            }

            private static int EstimateLen(ChatMessageContent m) =>
                (m.Content?.Length ?? 0) + m.Items.Sum(item => (item as TextContent)?.Text?.Length ?? 0) + 50;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Gemini HTTP fix handler
        //   Workaround for SK Connectors.Google 1.74.0-alpha bug:
        //   the connector sends tool results with role "function", but the
        //   Gemini API only accepts "user" for that turn. We patch the role
        //   in every outgoing request body before the bytes leave the process.
        // ─────────────────────────────────────────────────────────────────────

        internal sealed class GeminiRoleFixHandler : DelegatingHandler
        {
            private static readonly NLog.Logger DiagLog = NLog.LogManager.GetCurrentClassLogger();

            public GeminiRoleFixHandler() : base(new HttpClientHandler()) { }

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.Content != null)
                {
                    var body    = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    var patched = PatchFunctionRole(body);
                    request.Content = new StringContent(patched, Encoding.UTF8, "application/json");
                    AgentLoopLog.Write("LLM_HTTP",
                        "bytes=" + patched.Length + " body=" + AgentLoopLog.OneLine(patched));
                }

                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    // Read body NOW — SK's ResponseHeadersRead streaming never reads it
                    var errBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    AgentLoopLog.Write("LLM_HTTP",
                        "status=" + (int)response.StatusCode + " body=" + AgentLoopLog.OneLine(errBody));
                    DiagLog.Error($"Gemini {(int)response.StatusCode}: {errBody}");
                    response.Content = new StringContent(errBody, Encoding.UTF8, "application/json");
                }

                return response;
            }

            // Targets only contents[].role — safe against "function" appearing in other values
            private static string PatchFunctionRole(string json)
            {
                try
                {
                    var j = JObject.Parse(json);
                    if (j["contents"] is JArray contents)
                        foreach (var item in contents)
                            if (item["role"]?.ToString() == "function")
                                item["role"] = "user";
                    return j.ToString(Newtonsoft.Json.Formatting.None);
                }
                catch (Exception swallowed) { SwallowLog.Write(swallowed); return json; }
            }
        }
    }
}
