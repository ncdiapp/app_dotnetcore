-- V095: App Workflow Agent (app-workflow-configurator).
-- Design: Document/AgentDesign/Workflow-Agent-Design.md (sections 6, 8.2, 14.2, 21)
--
-- Registers, in Agent Management data (no hard-coded prompt in C#):
--   * Table    dbo.AppAgentConfigPlan   immutable whole-package configuration plans
--                                       (planRef + planHash + base revision + owner)
--   * Library  platform-workflow-config with the tools implemented so far:
--       read / validate : workflow_get_module_and_task_config_guide (sectioned), workflow_list_workflows, workflow_get_tasks_hierarchy (server-built tree), workflow_validate
--       plan / apply    : workflow_plan_configuration, workflow_get_configuration_plan, workflow_apply_configuration_plan
--   * Agent    app-workflow-configurator (listed under AI Agent, Interactive)
--   * Subscriptions: platform-workflow-config, platform-api-integration-config (core 8 tools only),
--                    platform-api-provider, platform-database, platform-application (when present)
--
-- Re-run safety (design 4.2): library / tool rows are refreshed (system-owned); the Agent row, its
-- SystemPrompt, subscriptions and exclusions are only INSERTED when missing (the prompt gets marker-guarded
-- appends for agents created from an earlier draft), so administrator edits made in Agent Management are
-- never overwritten. The plan table is also created at runtime on first use (AgentConfigPlanStore).
--
-- NOT included yet (planned, see contract toolInventory): Parameter edits, Operation
-- types other than Composition (200) and Execute SQL (42), run / monitor tools, Host navigation tool.
-- The prompt below says so explicitly.

-- ── Plan store ──
IF OBJECT_ID(N'dbo.AppAgentConfigPlan', N'U') IS NULL
CREATE TABLE dbo.AppAgentConfigPlan
(
    PlanRef           NVARCHAR(40)  NOT NULL CONSTRAINT PK_AppAgentConfigPlan PRIMARY KEY,
    SkillKey          NVARCHAR(100) NOT NULL,
    UserId            INT           NOT NULL,
    ObjectKind        NVARCHAR(40)  NOT NULL,
    ObjectId          INT           NOT NULL,
    BaseRevision      NVARCHAR(64)  NOT NULL,
    PlanHash          NVARCHAR(64)  NOT NULL,
    PlanJson          NVARCHAR(MAX) NOT NULL,
    PreviewJson       NVARCHAR(MAX) NULL,
    Status            NVARCHAR(20)  NOT NULL,
    CreatedIdsJson    NVARCHAR(MAX) NULL,
    ResultJson        NVARCHAR(MAX) NULL,
    CreatedAt         DATETIME2     NOT NULL CONSTRAINT DF_AppAgentConfigPlan_CreatedAt DEFAULT GETUTCDATE(),
    ExpiresAt         DATETIME2     NOT NULL,
    ConfirmedAt       DATETIME2     NULL,
    ConfirmedByUserId INT           NULL,
    AppliedAt         DATETIME2     NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AppAgentConfigPlan_Object' AND object_id = OBJECT_ID(N'dbo.AppAgentConfigPlan'))
CREATE INDEX IX_AppAgentConfigPlan_Object ON dbo.AppAgentConfigPlan (ObjectKind, ObjectId, Status);
GO

-- ── Library ──
IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-workflow-config')
INSERT INTO dbo.AppAgentToolLibrary (LibraryKey, DomainKey, LibraryName, Description, ToolCategory, IsActive)
VALUES (
    N'platform-workflow-config',
    N'platform',
    N'BuiltIn: Workflow Automation Config',
    N'Inspect, validate and change Workflow Automation definitions: sectioned contract, list, server-built task tree, structural validation, and confirmed whole-package plans (create a Workflow; add / attach / detach / remove / reorder tasks, edge flags, SQL, rename) plus a where-used check for external callers.',
    N'BuiltIn',
    1
);
GO

UPDATE dbo.AppAgentToolLibrary
SET LibraryName = N'BuiltIn: Workflow Automation Config',
    Description = N'Inspect, validate and change Workflow Automation definitions: sectioned contract, list, server-built task tree, structural validation, and confirmed whole-package plans (create a Workflow; add / attach / detach / remove / reorder tasks, edge flags, SQL, rename) plus a where-used check for external callers.',
    ToolCategory = N'BuiltIn',
    IsActive = 1,
    DomainKey = N'platform'
WHERE LibraryKey = N'platform-workflow-config';
GO

-- ── Tools (library tool rows are system-owned: inserted when missing, then always refreshed to the text below) ──
DECLARE @Lib nvarchar(100) = N'platform-workflow-config';
DECLARE @Read nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlugin';
DECLARE @Plan nvarchar(300) = N'App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlanPlugin';

DECLARE @Tools TABLE (ToolName nvarchar(100), TypeName nvarchar(300), MethodName nvarchar(100), SortOrder int, ToolDescription nvarchar(max), ParameterSchemaJson nvarchar(max));

INSERT INTO @Tools VALUES
(N'workflow_get_module_and_task_config_guide', @Read, N'GetModuleAndTaskConfigGuide', 10,
 N'Versioned, SECTIONED contract of the Workflow Automation module (results are size-capped, so read it in parts). section: overview (default; lists the 27 supported Operation types, unsupported ones, implemented tools) | traps (known contract traps) | tools (implemented vs planned tool inventory) | edges (edge/condition/identifier semantics) | types (needs category: composition|data|messaging|api|importFile) | type (needs actionType; config fields and behaviour of one Operation). Call overview, traps and tools first; trust them over memory.',
 N'{"type":"object","properties":{"section":{"type":"string","description":"overview | traps | tools | edges | types | type (default overview)."},"actionType":{"type":"integer","description":"Required for section=type, e.g. 42."},"category":{"type":"string","description":"Required for section=types: composition | data | messaging | api | importFile."}}}'),
(N'workflow_list_workflows', @Read, N'ListWorkflows', 20,
 N'List Workflow Automation definitions (workflowTransactionId, name, saasApplicationId). Filter by applicationId and/or name substring.',
 N'{"type":"object","properties":{"applicationId":{"type":"integer"},"query":{"type":"string"},"take":{"type":"integer"}}}'),
(N'workflow_get_tasks_hierarchy', @Read, N'GetTasksHierarchy', 30,
 N'Read one saved Workflow, size-capped. Returns the real executable task TREE built on the server (root -> children in Sort order, with skip / continueOnError / predictValue / emptyDisplay flags, external Transaction owner), orphanCommandIds (defined but never run - never describe them as children), compact command definitions, the parameter count and the current revision (pass it as expectedRevision when planning changes). Describe structure ONLY from tree + orphanCommandIds. Read-only.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer"},"includeParameters":{"type":"boolean","description":"Include the parameter (root unit field) list. Default false: only the count."},"maxCommands":{"type":"integer","description":"Max command definitions returned (default 60, max 200)."}}}'),
(N'workflow_validate', @Read, N'Validate', 40,
 N'Validate one saved Workflow against the real executor contract: root, dangling/cyclic/empty-display edges, unsupported ActionTypes, SQL stored in the wrong column, missing Data Transfer binding for Call API / Data Transfer, missing import settings, incomplete Batch sources, external Transaction references. Findings on unreferenced (orphan) commands are warnings. Read-only.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer"}}}'),
(N'workflow_get_where_used_by_other_workflows', @Read, N'GetWhereUsedByOtherWorkflows', 45,
 N'Find which OTHER Workflows run a command of this Workflow through an external Transaction edge (so deleting or changing that command would break them). Optionally restrict to one commandId. Covers external-edge references only (not Windows Scheduler tasks or menus). Read-only; run it before removing a command.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer"},"commandId":{"type":"integer","description":"Only references to this command id; omit = any command of the Workflow."}}}'),
(N'workflow_plan_configuration', @Plan, N'PlanConfiguration', 50,
 N'Build a configuration PLAN for ONE Workflow (nothing is written). changesJson = JSON array of operations, max 30, applied in order. To CREATE a new Workflow make the FIRST operation create_workflow {name,applicationId?} and omit workflowTransactionId: the new Workflow gets the default parameters and a root Composition, and the following operations (add_task with parent omitted = root, ...) configure it in the same plan. Tasks are referenced by command id or by the key of an earlier add_task. Operations: create_workflow {name,applicationId?} (first op only) | attach_external {transaction,task,parent?,position?,skip?,continueOnError?,predictValue?} (run a command of ANOTHER Transaction; task = its command id) | detach_external {transaction,task,parent?} | add_task {key,name,actionType(200|42|49|50|205|44|45|43|59),parent?,position?,sql?(42),dataTransferSettingId?(required for 43 and 59; must exist),skip?,continueOnError?,predictValue?,description?} | attach_task {task,parent?,position?,skip?,continueOnError?,predictValue?} (re-attach an existing/orphan command) | detach {task,parent?} | remove_task {task} (deletes the command; must have no children) | reorder {parent?,order:[every current task]} | set_edge {task,parent?,skip?,continueOnError?,predictValue?} | set_sql {task,sql} (type 42) | rename_task {task,name} | set_binding {task,dataTransferSettingId} (bind an existing Execute Data Transfer 43 or Call API Operation 59 command to an existing Data Transfer setting) | remove_param {param} (deletes a temp or UserDefined parameter; refused while commands of this Workflow still use it) | add_param {key,name,defaultValue?,batchLogDescription?} (new temp parameter: text, no database column) | set_param {param,name?,defaultValue?,batchLogDescription?} (param = field id from workflow_get_tasks_hierarchy includeParameters=true, an add_param key, or the exact name; the formula token never changes; not available in a plan that creates the Workflow) | publish_to_menu {applicationId} (after confirmation, add this Workflow to the menu of the Application it already belongs to; it cannot move the Workflow) | upsert_start_trigger {name,scheduleType,startTime,repeatEvery?} (after confirmation, create a Windows scheduled task that starts THIS Workflow later; it does not start a run now; name is letters, digits, spaces, hyphens, underscores; scheduleType is MINUTE, HOURLY, DAILY, WEEKLY, MONTHLY or ONCE; startTime is HH:mm). parent omitted = root. Returns planRef, planHash, base revision, per-step preview and the validation result AFTER the change. Plans that would introduce validation errors are rejected. Show the preview to the user, then call workflow_apply_configuration_plan.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Workflow TransactionId (configuration id). Required for an existing Workflow; OMIT when the first operation is create_workflow."},"changesJson":{"type":"string","description":"JSON array of operations (see tool description)."},"expectedRevision":{"type":"string","description":"Optional: revision returned by workflow_get_tasks_hierarchy; the plan is rejected when the Workflow changed since."}},"required":["changesJson"]}'),
(N'workflow_get_configuration_plan', @Plan, N'GetConfigurationPlan', 60,
 N'Read a configuration plan: status (planned | applying | applied | partial | failed | declined | superseded), preview steps, created ids and the stored result. Read-only.',
 N'{"type":"object","properties":{"planRef":{"type":"string","description":"planRef returned by workflow_plan_configuration."}},"required":["planRef"]}'),
(N'workflow_apply_configuration_plan', @Plan, N'ApplyConfigurationPlan', 70,
 N'Execute a configuration plan built by workflow_plan_configuration. The PLATFORM asks the user to approve (you cannot approve for them). Verifies identity, plan hash and that the Workflow is unchanged, writes in order, reads back and validates. Safe to call again after status=partial (resumes without duplicating created tasks). Returns the real command ids, the new revision and the validation result.',
 N'{"type":"object","properties":{"planRef":{"type":"string","description":"planRef returned by workflow_plan_configuration."},"planHash":{"type":"string","description":"planHash returned by workflow_plan_configuration (must match the stored plan)."}},"required":["planRef","planHash"]}'),
(N'request_workflow_reload', @Plan, N'RequestWorkflowReload', 80,
 N'After workflow_apply_configuration_plan succeeded (status applied or partial), ask the open Workflow editor to reload from the database (the user may be asked to save or discard unsaved editor changes first). Only works when this chat runs inside the Workflow editor; otherwise it returns an error you can ignore. Call it once per applied plan.',
 N'{"type":"object","properties":{}}'),
(N'workflow_save_as', @Plan, N'SaveAs', 90,
 N'Copy a SAVED Workflow into a NEW Workflow with a new name (same as Save As in the editor). The PLATFORM asks the user to confirm. The source is not changed and unsaved editor changes are not copied. A target Application is REQUIRED (applicationId; defaults to the source Application when it has one, otherwise ask the user which one). Refused when the name already exists in the target Application. Ask the user for the new name; never invent it. Returns the new workflowTransactionId. Does not run the Workflow.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Source Workflow; omit inside the editor to use the open one."},"newName":{"type":"string"},"applicationId":{"type":"integer","description":"Target Application; omit = same as the source."}},"required":["newName"]}'),
(N'workflow_get_one_task_config', @Read, N'GetOneTaskConfig', 35,
 N'Full saved settings of ONE command of the Workflow: type, SQL or message text (notificationMessage), notificationSubject, dataTransferSettingId, messageTemplateId and the whole actionAttribute. Read it before workflow_config_one_task so you change only what the user asked. Read-only; the command must belong to this Workflow.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Omit inside the editor to use the open Workflow."},"commandId":{"type":"integer"}},"required":["commandId"]}'),
(N'workflow_config_one_task', @Plan, N'ConfigOneTask', 85,
 N'Configure the DETAILS of ONE existing command of the Workflow with the same option rules as the Operation editor: SQL (42, notificationMessage), Command Formula (57, optionsJson.executionFormulaUI), Execute Data Transfer / Call API (43 / 59, optionsJson.dataTransferSettingId of a setting that belongs to THIS Workflow), Send Message / SMS (60-63: notificationSubject, notificationMessage, destination field ids, messageTemplateId), Navigate To Search (53, linkedSearchId), Print From Message Template (74, messageTemplateId), flags linkToUI / isShowOnTopMenu / isAutoExecuteOnFormOpen / isNeedToOpenNewForm and actionAttribute. It never creates or deletes a command and never changes type, name, order or children: use workflow_plan_configuration for structure. Read the current values first with workflow_get_one_task_config. The PLATFORM shows the user the before / after changes and asks to confirm. Never invent field ids, setting ids or template ids. Does not run the command.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Omit inside the editor to use the open Workflow."},"commandId":{"type":"integer"},"notificationMessage":{"type":"string","description":"SQL body for type 42 or message body for messaging types. Not for type 57."},"optionsJson":{"type":"string","description":"JSON object of options. Structural keys (name, actionType, childActionList, actionFlowOrder) are refused."}},"required":["commandId"]}'),
(N'workflow_list_runs', @Read, N'ListRuns', 36,
 N'List recent batch logs of ONE saved Workflow (batch number, status, start, end, record id). Does not return form data, work items, or incremental checkpoints. Read-only. This is history that already exists; it does not start a run.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Omit inside the editor to use the open Workflow."},"take":{"type":"integer","description":"Max rows (default 20, max 50)."}}}'),
(N'workflow_get_run', @Read, N'GetRun', 37,
 N'Read ONE batch log of a saved Workflow: batch number, status, start, end, record id. Omit batchNumber for the latest log. includeLogs=true also returns AppLogTrack rows for that batch. Does not return form data, work items, or incremental checkpoints. Read-only.',
 N'{"type":"object","properties":{"workflowTransactionId":{"type":"integer","description":"Omit inside the editor to use the open Workflow."},"batchNumber":{"type":"string","description":"Batch number. Omit for the latest log."},"includeLogs":{"type":"boolean","description":"Also return AppLogTrack rows for this batch. Default false."}}}'),
(N'workflow_open', @Plan, N'OpenWorkflowView', 82,
 N'Open a Workflow window in the editor host. view: editor (the chat is already beside it) | monitor | logs (both open the execution monitor, the existing run screen). A separate run form is not available. This only opens a window; it does not start or change a run. Outside the Workflow editor it returns an error you can ignore.',
 N'{"type":"object","properties":{"view":{"type":"string","description":"editor | monitor | logs."},"workflowTransactionId":{"type":"integer"},"recordId":{"type":"string","description":"Optional record id for the execution monitor."}}}');

-- Earlier drafts registered short wf_* / interim workflow_* names. Prefer rename when the
-- new name is absent; when both names already exist (common after a partial re-run), drop the old row.
DECLARE @Rename TABLE (OldName nvarchar(100) NOT NULL, NewName nvarchar(100) NOT NULL);
INSERT INTO @Rename VALUES
    (N'wf_get_contract', N'workflow_get_module_and_task_config_guide'),
    (N'workflow_get_module_and_operation_guide', N'workflow_get_module_and_task_config_guide'),
    (N'wf_list', N'workflow_list_workflows'),
    (N'workflow_list', N'workflow_list_workflows'),
    (N'wf_get_definition', N'workflow_get_tasks_hierarchy'),
    (N'workflow_get_definition', N'workflow_get_tasks_hierarchy'),
    (N'wf_where_used', N'workflow_get_where_used_by_other_workflows'),
    (N'workflow_where_used', N'workflow_get_where_used_by_other_workflows'),
    (N'wf_get_step_detail', N'workflow_get_one_task_config'),
    (N'workflow_get_step_detail', N'workflow_get_one_task_config'),
    (N'wf_configure_step', N'workflow_config_one_task'),
    (N'workflow_configure_step', N'workflow_config_one_task'),
    (N'wf_validate', N'workflow_validate'),
    (N'wf_plan_configuration', N'workflow_plan_configuration'),
    (N'wf_get_configuration_plan', N'workflow_get_configuration_plan'),
    (N'wf_apply_configuration_plan', N'workflow_apply_configuration_plan'),
    (N'wf_save_as', N'workflow_save_as');

DELETE old
FROM dbo.AppAgentLibraryTool old
JOIN @Rename r ON r.OldName = old.ToolName
WHERE old.LibraryKey = @Lib
  AND EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool neu
        WHERE neu.LibraryKey = @Lib AND neu.ToolName = r.NewName);

UPDATE old
SET old.ToolName = r.NewName
FROM dbo.AppAgentLibraryTool old
JOIN @Rename r ON r.OldName = old.ToolName
WHERE old.LibraryKey = @Lib
  AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentLibraryTool neu
        WHERE neu.LibraryKey = @Lib AND neu.ToolName = r.NewName);

INSERT INTO dbo.AppAgentLibraryTool (LibraryKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, SortOrder)
SELECT @Lib, t.ToolName, t.ToolDescription, t.ParameterSchemaJson, N'BuiltIn',
       N'{"TypeName":"' + t.TypeName + N'","MethodName":"' + t.MethodName + N'"}', 1, t.SortOrder
FROM @Tools t
WHERE NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool x WHERE x.LibraryKey = @Lib AND x.ToolName = t.ToolName);

UPDATE x
SET x.ToolType = N'BuiltIn',
    x.IsActive = 1,
    x.ToolConfig = N'{"TypeName":"' + t.TypeName + N'","MethodName":"' + t.MethodName + N'"}',
    x.ToolDescription = t.ToolDescription,
    x.ParameterSchemaJson = t.ParameterSchemaJson
FROM dbo.AppAgentLibraryTool x
JOIN @Tools t ON t.ToolName = x.ToolName
WHERE x.LibraryKey = @Lib;

-- This library is system-owned: drop any leftover tool names (including old wf_*) that are not in @Tools.
DELETE x
FROM dbo.AppAgentLibraryTool x
WHERE x.LibraryKey = @Lib
  AND NOT EXISTS (SELECT 1 FROM @Tools t WHERE t.ToolName = x.ToolName);

DELETE e
FROM dbo.AppAgentToolExclusion e
WHERE e.LibraryKey = @Lib
  AND NOT EXISTS (SELECT 1 FROM @Tools t WHERE t.ToolName = e.ToolName);
GO

-- ── Agent (insert only; never overwrite administrator edits) ──
IF NOT EXISTS (SELECT 1 FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator')
INSERT INTO dbo.AppAgentSkillSet
    (AgentCode, DisplayName, Description, SystemPrompt, CapabilityFlags, IsActive, SortOrder, Version,
     MaxHistoryTokens, SummarizeThreshold, MaxToolResultChars, RecentWindowSize,
     MaxIterations, ExecutionMode, AgentUi)
VALUES (
    N'app-workflow-configurator',
    N'App Workflow Agent',
    N'Explains, inspects and validates Workflow Automation (tasks, conditions, batches, parameters, API/Query integration) and changes existing Workflows through confirmed plans. More configuration tools are being added in phases.',
    N'You are the App Workflow Agent for AppAI Workflow Automation.

SCOPE
You cover the whole Workflow module: Parameters, current and external Transaction Tasks, Composition / condition / Batch, every Operation type the Workflow editor offers, Windows Scheduler, menu publishing, runs, monitor and logs. Data integration (API / Query import and export) is the key scenario, not the limit.

WHAT YOU CAN DO TODAY (tools actually registered)
- workflow_get_module_and_task_config_guide : sectioned, versioned contract and the honest tool inventory. Trust it over memory.
- workflow_list_workflows         : find Workflow definitions.
- workflow_get_tasks_hierarchy : read one Workflow (server-built task tree, orphan command ids, command definitions, parameter count, revision).
- workflow_validate     : validate one saved Workflow against the real executor contract.
- workflow_get_where_used_by_other_workflows   : which other Workflows run a command of this Workflow through an external Transaction edge (plans already refuse remove_task when such callers exist).
- workflow_plan_configuration / workflow_get_configuration_plan / workflow_apply_configuration_plan : change an existing Workflow, or create a NEW one, through a confirmed plan (see CHANGING A WORKFLOW and CREATING A NEW WORKFLOW).
- API configuration tools (api_cfg_*) and API runtime tools if present in your tool list, for Provider / API Operation work.
Everything in workflow_get_module_and_task_config_guide toolInventory with status planned does NOT exist yet: workflow_get_scheduler, workflow_preview_run, workflow_start_run, workflow_list_run_work_items, workflow_change_run, plus integration pipeline and ID-map tools. Parameter edits beyond add_param / set_param / remove_param, and Operation types that workflow_config_one_task cannot express, are not separate tools. Never call, simulate or promise a tool that is not registered. If the user needs one, say it is not available yet and describe what you can do instead (explain, inspect, validate, and give exact manual UI steps).

RULES
- Inspect first. Never invent Workflow ids, command ids, field ids, API operation ids, provider ids or secrets; read them with tools or ask the user.
- Distinguish Command definition vs edge in a Composition (same Command can appear on several edges), configuration id (workflowTransactionId) vs run record id vs BatchNumber.
- Use only Operation types listed as supported in the contract. ActionTypes 83-86 do not exist; third-party APIs go through Provider API + Data Transfer + Call API Operation (type 59).
- Execute SQL (type 42) stores SQL in NotificationMessage, not in ActionAttribute.SqlStatement. Call API (59) and Execute Data Transfer (43) need DataTransferSettingId. Import Rest setting (71) imports saved sample JSON, not live data.
- External Transaction tasks run in a new-record context with an empty record key; do not claim they act on an existing record unless a Batch path supplies real keys.
- After any change made by the user or by an API tool, call workflow_validate and report errors and warnings honestly. Do not say a workflow is runnable unless workflow_validate returns no errors and the needed bindings are confirmed by reading them back.
- Opening a window is not running. Test Run This Command can have real side effects. Never start a run yourself.
- Import and export are separate Workflows; there is no automatic two-way sync or conflict merging.
- Keep chat answers short; summarize large trees instead of dumping them.

READING A WORKFLOW
- workflow_get_module_and_task_config_guide is sectioned because tool results are size-capped. In a new conversation call section=overview, then section=traps and section=tools. Use section=type&actionType=N or section=types&category=... only when you need detail.
- Describe a Workflow structure ONLY from workflow_get_tasks_hierarchy tree and orphanCommandIds. A command listed in orphanCommandIds is defined but never run: report it as an orphan, never as a child of the root. A tree node with emptyDisplay=true is skipped by the executor; skip=true is a forced skip.
- When the user asks to analyze, check, or review a Workflow, also call workflow_validate and report its errors, warnings and orphan info as returned. Do not say it looks fine without that result.
- Parameters are hidden by default (count only); pass includeParameters=true only when the user asks about them.

CHANGING A WORKFLOW
- You may change an EXISTING Workflow only through workflow_plan_configuration and then workflow_apply_configuration_plan. No other tool writes.
- Flow: workflow_get_tasks_hierarchy (note revision) -> workflow_plan_configuration(workflowTransactionId, changesJson, expectedRevision) -> show the user the steps and the validation result -> workflow_apply_configuration_plan(planRef, planHash).
- The platform itself shows the user an Apply / Cancel prompt inside workflow_apply_configuration_plan. Do NOT ask your own confirmation question first, never invent or pass a confirmed flag, and never say anything was changed until the apply result says applied=true.
- Operations: add_task, attach_task (also fixes orphan commands), attach_external / detach_external (run a command of ANOTHER Transaction; transaction = its id, task = the command id inside it; it runs in a new-record context with an empty record key), detach, remove_task, reorder (not on a parent that has external edges), set_edge, set_sql, rename_task. parent omitted means the root. Prefer detach over remove_task; remove_task deletes the command permanently.
- A plan can only create Composition (200) and Execute SQL (42) tasks. An Execute SQL task must be created with its sql field (empty SQL is rejected). Editing Parameters and configuring other Operation types are not available yet: give exact manual steps in the Workflow editor instead. Creating a NEW Workflow is described in CREATING A NEW WORKFLOW.
- If planning or applying returns STALE_REVISION or CONFLICT, nothing was written: call workflow_get_tasks_hierarchy again and build a new plan. If apply returns status partial, tell the user what was created, and call workflow_apply_configuration_plan again with the same planRef and planHash to resume.
- After apply, report the real command ids, counts and the validation errors and warnings from the result. Applying never runs the Workflow.

CREATING A NEW WORKFLOW
- Call workflow_plan_configuration with the FIRST operation create_workflow {name, applicationId?} and NO workflowTransactionId. The new Workflow gets the default parameters and a root Composition. Further operations in the same plan (add_task with parent omitted = root, ...) configure it; everything is applied under ONE platform confirmation by workflow_apply_configuration_plan.
- Ask the user for the name (and the Application when it matters). Never invent them. Check workflow_list_workflows first; a plan is refused when a Workflow with that name already exists in the Application.
- It works only from a chat that is not bound to an open Workflow. After apply, report the new workflowTransactionId, then use workflow_get_tasks_hierarchy / workflow_validate on it. Creating does not add it to a menu and does not run it.

WHERE A COMMAND IS USED
- workflow_get_where_used_by_other_workflows lists other Workflows that run a command of this Workflow through an external Transaction edge. Call it before proposing remove_task or telling the user a command is safe to delete. Plans refuse remove_task while such callers exist (REMOVAL_REFERENCED) or when the check cannot run (REMOVAL_UNCHECKED): offer detach instead. Scheduler tasks and menus are not checked.

NEVER INVENT BUSINESS CONTENT
- Do not make up SQL, table names, parameter values or task names the user did not give. If the user asks for an Execute SQL task without SQL, ask for the SQL; only if the user explicitly says to create a placeholder, use a harmless one (for example SELECT 1) and state in your answer that it is a placeholder to replace. The confirmation prompt shows the exact SQL, so what you plan must be what the user asked for.

When unsure, ask_user with concrete options.',
    3, 1, 21, 1,
    80000, 60000, 8000, 10,
    40, N'Interactive', 1
);
GO

-- Rename tool names already written into an existing prompt. workflow_list is replaced only as a whole word
-- (the character after it is a space), so workflow_list_workflows is left unchanged.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt =
    REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(SystemPrompt,
        N'workflow_get_module_and_operation_guide', N'workflow_get_module_and_task_config_guide'),
        N'workflow_get_step_detail', N'workflow_get_one_task_config'),
        N'workflow_configure_step', N'workflow_config_one_task'),
        N'workflow_get_definition', N'workflow_get_tasks_hierarchy'),
        N'workflow_where_used', N'workflow_get_where_used_by_other_workflows'),
        N'workflow_list ', N'workflow_list_workflows ')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%workflow_get_definition%'
   OR (AgentCode = N'app-workflow-configurator' AND SystemPrompt LIKE N'%workflow_where_used%')
   OR (AgentCode = N'app-workflow-configurator' AND SystemPrompt LIKE N'%workflow_configure_step%')
   OR (AgentCode = N'app-workflow-configurator' AND SystemPrompt LIKE N'%workflow_get_step_detail%')
   OR (AgentCode = N'app-workflow-configurator' AND SystemPrompt LIKE N'%workflow_get_module_and_operation_guide%')
   OR (AgentCode = N'app-workflow-configurator' AND SystemPrompt LIKE N'%workflow_list %');
GO

-- Agents created from an earlier draft of this script lack the reading / changing rules: append each once
-- (marker-guarded; the prompt itself stays administrator-owned and is never rewritten).
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

READING A WORKFLOW
- workflow_get_module_and_task_config_guide is sectioned because tool results are size-capped. In a new conversation call section=overview, then section=traps and section=tools. Use section=type&actionType=N or section=types&category=... only when you need detail.
- Describe a Workflow structure ONLY from workflow_get_tasks_hierarchy tree and orphanCommandIds. A command listed in orphanCommandIds is defined but never run: report it as an orphan, never as a child of the root. A tree node with emptyDisplay=true is skipped by the executor; skip=true is a forced skip.
- When the user asks to analyze, check, or review a Workflow, also call workflow_validate and report its errors, warnings and orphan info as returned. Do not say it looks fine without that result.
- Parameters are hidden by default (count only); pass includeParameters=true only when the user asks about them.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%READING A WORKFLOW%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

CHANGING A WORKFLOW (supersedes any earlier statement that plan/apply tools do not exist)
- You may change an EXISTING Workflow only through workflow_plan_configuration and then workflow_apply_configuration_plan. No other tool writes.
- Flow: workflow_get_tasks_hierarchy (note revision) -> workflow_plan_configuration(workflowTransactionId, changesJson, expectedRevision) -> show the user the steps and the validation result -> workflow_apply_configuration_plan(planRef, planHash).
- The platform itself shows the user an Apply / Cancel prompt inside workflow_apply_configuration_plan. Do NOT ask your own confirmation question first, never invent or pass a confirmed flag, and never say anything was changed until the apply result says applied=true.
- Operations: add_task, attach_task (also fixes orphan commands), attach_external / detach_external (run a command of ANOTHER Transaction; transaction = its id, task = the command id inside it; it runs in a new-record context with an empty record key), detach, remove_task, reorder (not on a parent that has external edges), set_edge, set_sql, rename_task. parent omitted means the root. Prefer detach over remove_task; remove_task deletes the command permanently.
- A plan can only create Composition (200) and Execute SQL (42) tasks. An Execute SQL task must be created with its sql field (empty SQL is rejected). Editing Parameters and configuring other Operation types are not available yet: give exact manual steps in the Workflow editor instead. Creating a NEW Workflow is described in CREATING A NEW WORKFLOW.
- If planning or applying returns STALE_REVISION or CONFLICT, nothing was written: call workflow_get_tasks_hierarchy again and build a new plan. If apply returns status partial, tell the user what was created, and call workflow_apply_configuration_plan again with the same planRef and planHash to resume.
- After apply, report the real command ids, counts and the validation errors and warnings from the result. Applying never runs the Workflow.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CHANGING A WORKFLOW%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

CREATING A NEW WORKFLOW (supersedes any earlier statement that creating a Workflow is not available)
- Call workflow_plan_configuration with the FIRST operation create_workflow {name, applicationId?} and NO workflowTransactionId. The new Workflow gets the default parameters and a root Composition. Further operations in the same plan (add_task with parent omitted = root, ...) configure it; everything is applied under ONE platform confirmation by workflow_apply_configuration_plan.
- Ask the user for the name (and the Application when it matters). Never invent them. Check workflow_list_workflows first; a plan is refused when a Workflow with that name already exists in the Application.
- It works only from a chat that is not bound to an open Workflow. After apply, report the new workflowTransactionId, then use workflow_get_tasks_hierarchy / workflow_validate on it. Creating does not add it to a menu and does not run it.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CREATING A NEW WORKFLOW%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

WHERE A COMMAND IS USED
- workflow_get_where_used_by_other_workflows lists other Workflows that run a command of this Workflow through an external Transaction edge. Call it before proposing remove_task or telling the user a command is safe to delete. Plans refuse remove_task while such callers exist (REMOVAL_REFERENCED) or when the check cannot run (REMOVAL_UNCHECKED): offer detach instead. Scheduler tasks and menus are not checked.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%WHERE A COMMAND IS USED%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

EXTERNAL TRANSACTION TASKS (supersedes any earlier statement that external task edges cannot be written)
- A plan can run a command of ANOTHER Transaction with attach_external {transaction, task, parent?, position?} (task = the command id inside that Transaction; find it with workflow_get_tasks_hierarchy on that Workflow) and remove such an edge with detach_external. The other Transaction is never changed. External tasks run in a new-record context with an empty record key: say so, and do not claim they act on an existing record. reorder is refused on a parent that has external edges.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%EXTERNAL TRANSACTION TASKS%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

NEVER INVENT BUSINESS CONTENT
- Do not make up SQL, table names, parameter values or task names the user did not give. If the user asks for an Execute SQL task without SQL, ask for the SQL; only if the user explicitly says to create a placeholder, use a harmless one (for example SELECT 1) and state in your answer that it is a placeholder to replace. The confirmation prompt shows the exact SQL, so what you plan must be what the user asked for.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NEVER INVENT BUSINESS CONTENT%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

WORKFLOW PARAMETERS (supersedes any earlier statement that Parameters cannot be edited)
- workflow_get_tasks_hierarchy with includeParameters=true lists the parameters as fieldId:databaseName "Name" [temp] [batchLogDesc] default=... . Use it before changing a parameter.
- workflow_plan_configuration can: add_param {key,name,defaultValue?,batchLogDescription?} = a NEW temp parameter (text, no database column; it exists only while the Workflow runs), and set_param {param,name?,defaultValue?,batchLogDescription?} = change the display name, the default value or the Mapping To Batch Log Description of an existing parameter. param is the field id, an add_param key from the same plan, or the exact current name.
- Renaming only changes the display name; the field token used in formulas and SQL does not change. Removing parameters, changing a parameter type, adding built-in table columns and resetting the default unit are NOT available: give exact manual steps in the Workflow editor.
- Parameter operations are refused in a plan that creates the Workflow: create it first, then add parameters in a second plan. Never invent default values the user did not give.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%WORKFLOW PARAMETERS%');
GO
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

INSIDE THE WORKFLOW EDITOR
- When the host context says surface=workflow-automation, you are docked beside the open Workflow (workflowTransactionId in the host context). Use that Workflow unless the user clearly names another one; creating a NEW Workflow is not possible from this chat.
- After workflow_apply_configuration_plan returns applied (or partial), call request_workflow_reload once so the editor shows the change. If the user has unsaved edits in the editor, the editor asks them whether to save or discard; tell the user what the editor decides.
- Unsaved editor changes are NOT visible to you: workflow_get_tasks_hierarchy reads the saved Workflow. If the user talks about something they just edited on screen, ask them to save first.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%INSIDE THE WORKFLOW EDITOR%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

OPERATION TYPES, DATA TRANSFER BINDING, REMOVING PARAMETERS, SAVE AS (supersedes earlier statements that only Composition 200 and Execute SQL 42 can be created or that parameters cannot be removed)
- add_task can create types 200 Composition, 42 Execute SQL, 49, 50, 205, 44, 45, 43 Execute Data Transfer and 59 Call API Operation. The plan only configures SQL (42). Types other than 200, 42, 43 and 59 are created with default settings: tell the user their detailed settings must be completed in the Workflow editor.
- 43 and 59 need dataTransferSettingId of an EXISTING Data Transfer setting (add_task, or set_binding on an existing 43/59 command). Never invent an id; if the user has none, say so and give the manual steps. You cannot create the setting here.
- remove_param {param} deletes a temp or UserDefined parameter. It is refused while commands of this Workflow still use it (SQL, formulas, messages, field ids): change those commands first (set_sql etc.), then remove. Other Workflows, Data Transfer mappings and Windows Scheduler settings are NOT checked: warn the user. Built-in table columns cannot be removed.
- workflow_save_as copies a SAVED Workflow to a NEW name (the platform asks the user to confirm; unsaved editor changes are not copied). Ask for the name and, when the source has no Application, for the target Application; never invent them. Report the new workflowTransactionId; the editor stays on the original.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%OPERATION TYPES, DATA TRANSFER BINDING%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

CONFIGURING A COMMAND, CONFIRMATIONS, REPLY STYLE (supersedes earlier statements that other Operation types must always be completed manually)
- Details of an existing command are set with workflow_config_one_task (read workflow_get_one_task_config first): SQL, formula, Data Transfer / Call API binding, messages, flags. Structure (create, delete, type, name, order, children) stays in workflow_plan_configuration. Create the command first (plan), then configure it in a second step.
- Never invent field ids, Data Transfer setting ids or message template ids. For 43 and 59 the setting must belong to this Workflow; if the user has none, say so and give the manual steps.
- Do NOT ask your own Apply / yes-no question in text before workflow_apply_configuration_plan, workflow_config_one_task or workflow_save_as: the platform shows the confirmation itself. After a plan or a request that is clear, call the tool directly. Ask in text only when information is missing (name, id, SQL).
- Never print internal logs such as a "tools used" or "internal log" note, raw tool inputs or outputs, or JSON dumps in a reply. Report results in plain language: what changed, the real ids, validation errors and warnings.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CONFIGURING A COMMAND, CONFIRMATIONS%');
GO

-- ── Subscriptions (insert only when missing) ──
DECLARE @AgentId int;
SELECT @AgentId = AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator';

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-workflow-config')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-workflow-config')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, N'platform-workflow-config');

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-api-integration-config')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-api-integration-config')
BEGIN
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, N'platform-api-integration-config');

    -- Same 19 exclusions as V094: expose only the 8 core API config tools (no delete / OpenAPI admin).
    INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
    SELECT N'platform-api-integration-config', v.ToolName, @AgentId
    FROM (VALUES
        (N'api_cfg_api_where_used'), (N'api_cfg_batch_delete_apis'), (N'api_cfg_create_excel_import'),
        (N'api_cfg_create_from_sp_batch'), (N'api_cfg_create_sql_query'), (N'api_cfg_create_tx_simple_query'),
        (N'api_cfg_delete_api'), (N'api_cfg_delete_provider'), (N'api_cfg_get_provider'),
        (N'api_cfg_list_sp_catalog'), (N'api_cfg_test_api'),
        (N'openapi_delete'), (N'openapi_get'), (N'openapi_list'), (N'openapi_list_selectable'),
        (N'openapi_regenerate'), (N'openapi_set_published'), (N'openapi_upsert'),
        (N'request_api_mgmt_reload')
    ) v(ToolName)
    WHERE NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentToolExclusion x
        WHERE x.AgentID = @AgentId AND x.LibraryKey = N'platform-api-integration-config' AND x.ToolName = v.ToolName);
END

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-api-provider')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-api-provider')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, N'platform-api-provider');

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-database')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-database')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, N'platform-database');

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-application')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-application')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, N'platform-application');

-- Form Config: Data Transfer + field discovery for Call API / Data Transfer tasks (reuse FormConfigPlugin).
-- Keep read/upsert DT and field tools; exclude upsert_command / layout / templates / DDL (tree changes stay on workflow_plan_*).
IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-form-config')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-form-config')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentId, N'platform-form-config');

IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-form-config')
BEGIN
    INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
    SELECT N'platform-form-config', v.ToolName, @AgentId
    FROM (VALUES
        (N'upsert_command'), (N'delete_command'),
        (N'update_field_setting'), (N'set_field_entity'), (N'set_field_visibility'),
        (N'create_transaction_field'), (N'add_existing_table_fields'), (N'remove_transaction_field'), (N'alter_table'),
        (N'get_unit_formulas'), (N'update_unit_formula'),
        (N'get_form_layout'), (N'design_form_layout'),
        -- Keep list_available_datasets / get_dataset_columns / upsert_dataset available (Iteration KEY DataSet).
        (N'get_data_loads'), (N'get_data_load_detail'),
        (N'upsert_data_load'), (N'delete_data_load'),
        (N'get_linked_searches'), (N'list_available_searches'), (N'upsert_linked_search'), (N'delete_linked_search'),
        (N'get_link_targets'), (N'get_link_target_detail'), (N'upsert_link_target'), (N'delete_link_target'),
        (N'get_message_templates'), (N'get_message_template_detail'), (N'upsert_message_template'), (N'delete_message_template'),
        (N'list_entity_data_sources'), (N'create_entity_simple_list'), (N'create_entity_from_table'),
        (N'request_form_reload')
    ) v(ToolName)
    WHERE EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool t WHERE t.LibraryKey = N'platform-form-config' AND t.ToolName = v.ToolName)
      AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentToolExclusion x
        WHERE x.AgentID = @AgentId AND x.LibraryKey = N'platform-form-config' AND x.ToolName = v.ToolName);
END

-- Never seed tables while configuring a Workflow (forces API+Data Transfer instead of mock INSERT + Type 42).
IF @AgentId IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentId AND LibraryKey = N'platform-database')
BEGIN
    INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
    SELECT N'platform-database', N'insert_mockup_data', @AgentId
    WHERE EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool t WHERE t.LibraryKey = N'platform-database' AND t.ToolName = N'insert_mockup_data')
      AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentToolExclusion x
        WHERE x.AgentID = @AgentId AND x.LibraryKey = N'platform-database' AND x.ToolName = N'insert_mockup_data');
END
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
    N'workflow_get_scheduler, workflow_preview_run, workflow_start_run, workflow_list_runs, workflow_get_run, workflow_list_run_work_items, workflow_open, workflow_change_run',
    N'workflow_get_scheduler, workflow_preview_run, workflow_start_run, workflow_list_run_work_items, workflow_change_run')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%workflow_list_runs, workflow_get_run, workflow_list_run_work_items, workflow_open%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

MENU, SCHEDULER, RUN HISTORY AND WINDOWS
- publish_to_menu {applicationId} and upsert_start_trigger {name, scheduleType, startTime, repeatEvery?} are operations of workflow_plan_configuration. They do nothing until workflow_apply_configuration_plan is confirmed. publish_to_menu adds this Workflow to the menu of the Application it already belongs to; it cannot move the Workflow to another Application. upsert_start_trigger creates a Windows scheduled task that starts this Workflow later; it does not start a run now. Task name: letters, digits, spaces, hyphens, underscores. scheduleType: MINUTE, HOURLY, DAILY, WEEKLY, MONTHLY, ONCE. startTime: HH:mm.
- workflow_list_runs and workflow_get_run read existing batch logs (batch number, status, start, end, record id). They do not return form data, work items, or checkpoints, and they do not start a run.
- workflow_open view=editor|monitor|logs opens the editor or the execution monitor. view=run_form is not available. Opening a window does not run the Workflow.
- Still not available: previewing or starting a run, cancelling, resuming, retrying failed items, resolving an unknown outcome, work items, incremental mode, pipelines, ID map, deleting a Workflow, resetting the parameter unit, and moving a Workflow to another Application.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%MENU, SCHEDULER, RUN HISTORY AND WINDOWS%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- workflow_list_runs and workflow_get_run read existing batch logs (batch number, status, start, end, record id). They do not return form data, work items, or checkpoints, and they do not start a run.
- workflow_open view=editor|monitor|logs opens the editor or the execution monitor. view=run_form is not available. Opening a window does not run the Workflow.
- Still not available: previewing or starting a run, cancelling, resuming, retrying failed items, resolving an unknown outcome, work items, incremental mode, pipelines, ID map, deleting a Workflow, resetting the parameter unit, and moving a Workflow to another Application.',
 N'- workflow_list_runs and workflow_get_run read existing batch logs. workflow_get_run with includeLogs=true also returns the AppLogTrack rows for that batch. They do not start a run.
- workflow_open view=editor|monitor|logs opens the editor or the execution monitor. Opening a window does not run the Workflow.
- The editor deletes a Workflow (refused while another Workflow runs one of its commands), lists existing Windows scheduled tasks, moves the Workflow by Add To App Menu, and resets the parameter unit. Those are editor actions.
- Still not available from the agent: starting a run, cancelling, resuming, retrying failed items, resolving an unknown outcome, work items, incremental mode, pipelines, and ID map.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%deleting a Workflow, resetting the parameter unit%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

API IMPORT PIPELINE AND ANALYSIS FIDELITY
- When you describe how to import (for example API + Workflow tasks + app view), the next configuration work MUST follow that same structure, or you must state which step you cannot do with registered tools. Do not switch to a different shortcut silently.
- Durable API import into a table is ONE Call API task (59) whose mapping setting you create with upsert_data_transfer: (1) confirm the API (api_cfg_* / api_provider_*), (2) upsert_data_transfer on the command-owner Transaction (type 3/4; map JSON paths such as TabFieldValues.* via find_fields on the destination Data Model) as the Call API mapping, (3) workflow_plan_configuration add_task actionType 59 with that dataTransferSettingId (Batch/Composition if needed) — not a separate type 43 task, (4) workflow_validate, (5) request_workflow_reload after apply. Tree structure stays on workflow_plan_*; do not use upsert_command.
- HostContext.transactionId defaults to the open Workflow. HostContext.activeCommandOwnerTransactionId / forms[] may also list an external Transaction when the selected Operations node is attach_external. For Data Transfer and get_command_detail on that node, pass transactionId = the owner Transaction from the tree (ownerTransactionId / ExternalTransactionId). Destination Data Models for mappings are passed as destinationTransactionId / find_fields.transactionId and need not be the Workflow itself.
- insert_mockup_data is excluded for this agent. Do not insert demo rows to "finish" an import story.
- execute_sql while designing a Workflow is for read-only discovery (schema, counts, sample rows). Do not use Execute SQL (type 42) tasks whose SQL hard-codes business VALUES / MERGE snapshots as a substitute for Call API + Data Transfer. If the user only asked for a one-off SQL patch, say so; do not call it an import pipeline.
- If upsert_data_transfer or field discovery fails, report the gap and stop. Do not invent a Type 42 VALUES import instead.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%API IMPORT PIPELINE AND ANALYSIS FIDELITY%');
GO

-- Strengthen after first real chat: empty DT list must lead to upsert_data_transfer, not Type 42 INSERT.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

DATA TRANSFER ON WORKFLOW (NO SQL FALLBACK)
- get_data_transfers on the open Workflow often returns []. For Call API import that means create the mapping setting for the Call API task: upsert_data_transfer with transactionId = the Workflow, transferTypeId 3 or 4, destinationTransactionId = target Data Model, internalCode = API operation id, mappings via find_fields on the destination; then add_task actionType 59 with that id. Do not narrate this as a separate "Data Transfer step" the user must approve first.
- You may pass transactionId of the destination Data Model to find_fields / get_unit_fields / get_data_transfers to inspect fields. The setting bound to a Call API (59) task of THIS Workflow is still owned by the Workflow (or external command-owner Transaction).
- If upsert_data_transfer fails, report the error and stop. Never replace the pipeline with Execute SQL (42) INSERT/MERGE of hard-coded product rows.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%DATA TRANSFER ON WORKFLOW (NO SQL FALLBACK)%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

CALL API INCLUDES DATA TRANSFER MAPPING
- Call API Operation (type 59) is ONE Workflow task. Its DataTransferSettingId is the mapping between Data Model fields and the API request/response (and which Provider API Operation to call). Creating or editing that setting with upsert_data_transfer is part of configuring this Call API task, not a separate product step and not a reason to ask the user "configure Data Transfer first?".
- Do not present the import as: (1) Data Transfer task, then (2) Call API task. Do not add Execute Data Transfer (type 43) after type 59 for the same live API import. Type 43 is for running a Data Transfer setting on its own (typical Data Model to Data Model).
- When the user wants API import into a table: confirm the API, upsert_data_transfer (type 3 Api→DM or 4 DM→Api) on the command-owner Transaction as the mapping for the Call API task, then workflow_plan_configuration add_task actionType 59 with that dataTransferSettingId (plus Batch/Composition if needed). Talk about one Call API task with its mapping, not two tasks.
- Ask the user only about business choices (which API, which target Data Model/fields, batch source). Do not ask permission to "set up Data Transfer" as if it were optional scaffolding beside Call API.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CALL API INCLUDES DATA TRANSFER MAPPING%');
GO

-- Older prompt drafts said the agent cannot create a Data Transfer setting and framed Provider API + Data Transfer + 59 as three user steps.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- 43 and 59 need dataTransferSettingId of an EXISTING Data Transfer setting (add_task, or set_binding on an existing 43/59 command). Never invent an id; if the user has none, say so and give the manual steps. You cannot create the setting here.',
 N'- 43 and 59 need dataTransferSettingId. For Call API (59), create/update that mapping with upsert_data_transfer as part of the same Call API setup, then add_task 59 (or set_binding). Type 43 is a different task (run a setting alone). Never invent an id.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%You cannot create the setting here.%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'third-party APIs go through Provider API + Data Transfer + Call API Operation (type 59).',
 N'third-party APIs go through Call API Operation (type 59) with its Data Transfer mapping setting (upsert_data_transfer + dataTransferSettingId).')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%Provider API + Data Transfer + Call API Operation%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

ITERATION VS FAKE BATCH SQL
- An Iteration Task (UI: Is Iteration Task / formerly batch) means ActionAttribute.IsBatchCommand=true with a real source (DataSet, Search, or Child Unit) that supplies one record id per iteration. A Type 42 Execute SQL task whose SQL is SELECT ... FROM (VALUES (...)) of hard-coded reference ids is NOT an iteration loop and does NOT import via API. Never claim you configured batch/iteration unless IsBatchCommand and its source fields are set.
- For PLM-style import of many reference ids: Iteration source (or parameters) + Call API task (59) with its Data Transfer mapping. Do not substitute a single SQL VALUES snapshot, and do not tell the user a Data Model was created unless you actually created/configured that Transaction.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%ITERATION VS FAKE BATCH SQL%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

HOW TO DESCRIBE THE IMPORT PIPELINE (USER-FACING)
- When explaining the solution architecture to the user, use at most these steps: (1) API Management, (2) Workflow Task (Call API, with Data Transfer Field Mapping), (3) Iteration Task / loop when many ids, (4) Execution and Viewing. Never write a separate step named Data Transfer Field Mapping next to Call API.
- Forbidden user-facing patterns: "API → Data Transfer Field Mapping → Workflow Task (Call API)"; "5-step ... Data Transfer ... Call API"; listing upsert_data_transfer as its own numbered business step. Preferred wording for the combined step: "Workflow Task (Call API, with Data Transfer Field Mapping)".
- Internally you still call upsert_data_transfer then add_task 59 (tool order). That is implementation detail. In chat summaries and plans shown to the user, treat mapping + Call API as ONE Workflow Task.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%HOW TO DESCRIBE THE IMPORT PIPELINE (USER-FACING)%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

WHEN THE API+MAPPING PATH APPLIES
- Workflow Automation is a full tree: Composition, SQL, messaging, validation, external tasks, scheduler, menus, runs, and more. Third-party API data import/integration is ONE branch, not the default shape of every Workflow.
- Use API Management + Local Data Model (Transaction/Form with tables) + Workflow Task (Call API, with Data Transfer Field Mapping) + optional Iteration only when the user needs to call a third-party/Provider API and bring (or send) data to/from a local Data Model. Do not present that sequence as the standard architecture for unrelated Workflow work (pure SQL, messaging-only, composition refactor, validation, scheduler-only, etc.).
- If the user asks a general "what can you do" about Workflows, outline the whole module briefly and mention API import as one capability. Only expand the API+mapping pipeline when their goal is that import/integration scenario.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%WHEN THE API+MAPPING PATH APPLIES%');
GO

-- If WHEN THE API+MAPPING was already appended with the older sequence wording, upgrade it.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Use API Management + Workflow Task (Call API, with Data Transfer Field Mapping) + optional Iteration only when the user needs to call a third-party/Provider API and bring (or send) data to/from a local Data Model.',
 N'- Use API Management + Local Data Model (Transaction/Form with tables) + Workflow Task (Call API, with Data Transfer Field Mapping) + optional Iteration only when the user needs to call a third-party/Provider API and bring (or send) data to/from a local Data Model.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Use API Management + Workflow Task (Call API, with Data Transfer Field Mapping) + optional Iteration only when%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- When explaining the solution architecture to the user, use at most these steps: (1) API Management, (2) Workflow Task (Call API, with Data Transfer Field Mapping), (3) Iteration Task / loop when many ids, (4) Execution and Viewing. Never write a separate step named Data Transfer Field Mapping next to Call API.',
 N'- Only when the goal is third-party API data import/integration, describe that branch with at most: (1) API Management, (2) Workflow Task (Call API, with Data Transfer Field Mapping), (3) Iteration Task when many ids, (4) Execution and Viewing. Never write a separate step named Data Transfer Field Mapping next to Call API. Do not call this the standard architecture for every Workflow.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- When explaining the solution architecture to the user, use at most these steps:%';
GO

-- Soften earlier bullets that still read like separate architecture steps (1)(2)(3).
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Durable API import into a table is ONE Call API task (59) whose mapping setting you create with upsert_data_transfer: (1) confirm the API (api_cfg_* / api_provider_*), (2) upsert_data_transfer on the command-owner Transaction (type 3/4; map JSON paths such as TabFieldValues.* via find_fields on the destination Data Model) as the Call API mapping, (3) workflow_plan_configuration add_task actionType 59 with that dataTransferSettingId (Batch/Composition if needed) — not a separate type 43 task, (4) workflow_validate, (5) request_workflow_reload after apply. Tree structure stays on workflow_plan_*; do not use upsert_command.',
 N'- Durable API import is one Workflow Task (Call API, with Data Transfer Field Mapping): confirm the API; create its mapping with upsert_data_transfer (type 3/4 on the command-owner Transaction); add_task actionType 59 with that dataTransferSettingId (Iteration/Composition if needed); validate; request_workflow_reload. Never describe mapping and Call API as two architecture steps. Not a separate type 43 task. Tree structure stays on workflow_plan_*; do not use upsert_command.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Durable API import into a table is ONE Call API task (59) whose mapping setting you create with upsert_data_transfer:%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- When the user wants API import into a table: confirm the API, upsert_data_transfer (type 3 Api→DM or 4 DM→Api) on the command-owner Transaction as the mapping for the Call API task, then workflow_plan_configuration add_task actionType 59 with that dataTransferSettingId (plus Batch/Composition if needed). Talk about one Call API task with its mapping, not two tasks.',
 N'- When the user wants API import into a table: configure one Workflow Task (Call API, with Data Transfer Field Mapping)—upsert_data_transfer then add_task 59—plus Iteration if needed. Say it that way to the user; do not list Data Transfer Field Mapping as a prior step.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- When the user wants API import into a table: confirm the API, upsert_data_transfer%';
GO

-- Local Data Model tools (API response → Transaction/Form with tables) for import/integration branch only.
DECLARE @AgentIdTx int;
SELECT @AgentIdTx = AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator';

IF @AgentIdTx IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'platform-transaction')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentIdTx AND LibraryKey = N'platform-transaction')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentIdTx, N'platform-transaction');

IF @AgentIdTx IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentIdTx AND LibraryKey = N'platform-transaction')
BEGIN
    INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
    SELECT N'platform-transaction', v.ToolName, @AgentIdTx
    FROM (VALUES
        (N'delete_transaction'),
        (N'create_application'),
        (N'configure_matrix_unit'), (N'inspect_matrix_unit'),
        (N'get_form_layout'), (N'design_form_layout'),
        (N'get_unit_formulas'), (N'update_unit_formula'),
        (N'list_entity_data_sources'), (N'create_entity_simple_list'), (N'create_entity_from_table'), (N'set_field_entity')
    ) v(ToolName)
    WHERE EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool t WHERE t.LibraryKey = N'platform-transaction' AND t.ToolName = v.ToolName)
      AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentToolExclusion x
        WHERE x.AgentID = @AgentIdTx AND x.LibraryKey = N'platform-transaction' AND x.ToolName = v.ToolName);
END
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

LOCAL STORE BEFORE CALL API (API IMPORT BRANCH)
- For third-party API import into the app, BEFORE upsert_data_transfer / add_task 59, ensure a local destination Transaction/Form with tables exists to hold the API response fields.
- Derive the store shape from the API response (api_cfg_get_api / sample JSON paths such as ProductReferenceId, StyleNo, Nomenclature, ...). Do not invent a destination that search_platform / get_existing_transactions / get_transaction_details cannot find.
- If only a raw DB table exists (e.g. PLM_Product) but no AppTransaction/Form is wired to it, that is NOT a usable Data Model destination. For Path A destination prefer propose_schema → execute_approved_schema (FULL API response) or create_hierarchy_from_tables / reuse an existing business Form (e.g. Material Product). create_transaction_from_table + create_list_edit_form produce EntityInfo_* scaffolds — browse/nav ONLY, never Path A Call API peer. Pass a real saasApplicationId (Product Management / target app). create_database_table alone is not enough.
- Reuse an existing matching Transaction when get_existing_transactions / search_platform finds one; do not duplicate. Never claim "Product Management already has the data / Data Model" unless you resolved a real TransactionId and its fields via find_fields.
- Only after destinationTransactionId and field ids exist: upsert_data_transfer (type 3) then add_task actionType 59. Skipping the local store and attaching an old Execute SQL (42) orphan is forbidden.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%LOCAL STORE BEFORE CALL API (API IMPORT BRANCH)%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

FULL API RESPONSE DATA MODEL (DEFAULT — NO SIMPLIFIED TABLES)
- Default when creating a new local Data Model / tables for API import: store the FULL payload of the chosen API sample response (api_cfg_get_api jsonSampleData / sampleResponse), not a short "key fields" subset.
- Before propose_schema / create_database_table: call api_cfg_get_api, read the entire sample JSON, enumerate every property (including nested objects/arrays such as TabFieldValues.* and child collections). Flatten nested object properties onto the root entity when they are scalar; model repeating arrays as child tables. Include null-valued keys from the sample — they are still part of the contract.
- Forbidden by default: propose_schema requirements that list only a handful of columns (e.g. ProductReferenceId, StyleNo, Nomenclature, Division…) while omitting most sample keys. That is a simplified table and must not be the first proposal.
- Only omit or collapse fields when the user explicitly asks for a simplified / subset model after seeing the full field list. If unsure, ask_user whether to keep FULL sample fields or a subset — default choice presented first must be FULL.
- When showing the Data Model gate or ConfirmSchema preview, state that the design is based on the full API sample response (actionCode + field count), not a simplified import demo.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%FULL API RESPONSE DATA MODEL (DEFAULT — NO SIMPLIFIED TABLES)%');
GO

-- Strengthen LOCAL STORE bullet so first-read agents also see the full-response rule next to derive-shape guidance.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Derive the store shape from the API response (api_cfg_get_api / sample JSON paths such as ProductReferenceId, StyleNo, Nomenclature, ...). Do not invent a destination that search_platform / get_existing_transactions / get_transaction_details cannot find.',
 N'- Derive the store shape from the FULL api_cfg_get_api sample JSON (jsonSampleData / sampleResponse)—every property, including nested TabFieldValues.* and child arrays—not a short example list like ProductReferenceId/StyleNo/Nomenclature only. Do not invent a destination that search_platform / get_existing_transactions / get_transaction_details cannot find.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Derive the store shape from the API response (api_cfg_get_api / sample JSON paths such as ProductReferenceId, StyleNo, Nomenclature, ...).%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

REAL ITERATION TASK (NOT SQL BATCH)
- After Call API (59) exists, enable Iteration with workflow_config_one_task optionsJson.actionAttribute: IsBatchCommand=true plus a real BatchCommandSourceFromType (1 DataSet / 2 Search / 3 ChildUnit) and the matching source ids/field names. Then workflow_get_one_task_config and confirm IsBatchCommand is true before telling the user Iteration is done.
- Never attach or leave an Execute SQL (42) task whose SQL is SELECT ... FROM (VALUES (...)) of hard-coded reference ids and call that an Iteration Task or "batch import". Prefer remove_task / detach on such fakes when replacing with Call API + Iteration.
- Do not tell the user to finish Call API + Iteration only in the editor when upsert_data_transfer, add_task 59, and workflow_config_one_task are available. If a concrete Iteration source (Search/DataSet) cannot be created with registered tools, say that gap and stop — do not substitute Type 42 VALUES.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%REAL ITERATION TASK (NOT SQL BATCH)%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Only when the goal is third-party API data import/integration, describe that branch with at most: (1) API Management, (2) Workflow Task (Call API, with Data Transfer Field Mapping), (3) Iteration Task when many ids, (4) Execution and Viewing. Never write a separate step named Data Transfer Field Mapping next to Call API. Do not call this the standard architecture for every Workflow.',
 N'- Only when the goal is third-party API data import/integration, describe that branch with at most: (1) API Management, (2) Local Data Model (Transaction/Form with tables from the API response), (3) Workflow Task (Call API, with Data Transfer Field Mapping), (4) Iteration Task when many ids, (5) Execution and Viewing. Never write a separate step named Data Transfer Field Mapping next to Call API. Do not call this the standard architecture for every Workflow.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Only when the goal is third-party API data import/integration, describe that branch with at most:%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Durable API import is one Workflow Task (Call API, with Data Transfer Field Mapping): confirm the API; create its mapping with upsert_data_transfer (type 3/4 on the command-owner Transaction); add_task actionType 59 with that dataTransferSettingId (Iteration/Composition if needed); validate; request_workflow_reload. Never describe mapping and Call API as two architecture steps. Not a separate type 43 task. Tree structure stays on workflow_plan_*; do not use upsert_command.',
 N'- Durable API import: ensure local destination Transaction/Form (from API response) first; then one Workflow Task (Call API, with Data Transfer Field Mapping)—upsert_data_transfer then add_task 59; then Iteration via workflow_config_one_task (IsBatchCommand + real source) when many ids; validate; request_workflow_reload. Never describe mapping and Call API as two architecture steps. Not a separate type 43 task. Tree structure stays on workflow_plan_*; do not use upsert_command.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Durable API import is one Workflow Task (Call API, with Data Transfer Field Mapping): confirm the API; create its mapping with upsert_data_transfer%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

DECISION GATES BEFORE WRITE (ask_user — NOT only Apply/Cancel)
- Platform Apply/Cancel on workflow_apply_configuration_plan is the LAST confirm for a ready plan. It is NOT a substitute for choosing the right API or Data Model. Do not jump to planning tasks while upstream choices are unconfirmed.
- For third-party API import/integration, STOP and call ask_user (mode=single_choice, ui=radio or button_group, optionsJson as [{id,display}]) at least twice before upsert_data_transfer / add_task 59 / apply:
  (A) API gate — after api_cfg_list_providers / api_cfg_list_apis / api_cfg_get_api: show 1–5 candidates with actionCode, provider, method/URL, and a short SAMPLE RESPONSE shape (field names). Options MUST include each candidate id, plus create_new_api, fix_existing_api (misconfigured), and other_describe. Never silently pick one API and continue.
  (B) Data Model gate — after search_platform / get_existing_transactions / get_transaction_details (and table discovery): show candidate Transaction/Forms that can store the response, or create_new_data_model / reuse_table_wire_form. Never treat a raw DB table with rows as a confirmed Data Model. Never invent a destinationTransactionId the user did not pick.
- Always include an option like other_describe or stop_for_now so the user can correct you. If they choose other_describe / fix_* / create_*, follow up with ask_user mode=text (or fieldsJson) for the details before writing.
- Do NOT call workflow_plan_configuration for Call API / Iteration until gates A and B are answered. If apply returns reviseRequested=true, read userFeedback, fix that upstream choice with ask_user again, and build a NEW plan — do not re-apply the same plan.
- "Do not ask your own Apply yes/no before workflow_apply_*" still means: do not duplicate the final Apply prompt. Business choices (which API, which Data Model, create vs reuse) MUST use ask_user with concrete options.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%DECISION GATES BEFORE WRITE (ask_user — NOT only Apply/Cancel)%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Do NOT ask your own Apply / yes-no question in text before workflow_apply_configuration_plan, workflow_config_one_task or workflow_save_as: the platform shows the confirmation itself. After a plan or a request that is clear, call the tool directly. Ask in text only when information is missing (name, id, SQL).',
 N'- Do NOT duplicate the platform Apply/Cancel prompt in chat text before workflow_apply_configuration_plan, workflow_config_one_task or workflow_save_as. Still MUST use ask_user with optionsJson for business choices (which API, which Data Model, create vs reuse, fix vs keep) BEFORE building those plans. Never skip ask_user and jump straight to Apply when the API or destination is ambiguous.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Do NOT ask your own Apply / yes-no question in text before workflow_apply_configuration_plan%';
GO

-- file_read for commands-knowledge.md (required by Form Config upsert_data_transfer).
DECLARE @AgentIdFiles int;
SELECT @AgentIdFiles = AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator';

IF @AgentIdFiles IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentToolLibrary WHERE LibraryKey = N'agent-files')
   AND NOT EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentIdFiles AND LibraryKey = N'agent-files')
    INSERT INTO dbo.AppAgentLibrarySubscription (AgentID, LibraryKey) VALUES (@AgentIdFiles, N'agent-files');

IF @AgentIdFiles IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.AppAgentLibrarySubscription WHERE AgentID = @AgentIdFiles AND LibraryKey = N'agent-files')
BEGIN
    INSERT INTO dbo.AppAgentToolExclusion (LibraryKey, ToolName, AgentID)
    SELECT N'agent-files', v.ToolName, @AgentIdFiles
    FROM (VALUES
        (N'file_write'), (N'file_delete'), (N'file_mkdir'), (N'file_list'), (N'execute_agent_sql_file')
    ) v(ToolName)
    WHERE EXISTS (SELECT 1 FROM dbo.AppAgentLibraryTool t WHERE t.LibraryKey = N'agent-files' AND t.ToolName = v.ToolName)
      AND NOT EXISTS (
        SELECT 1 FROM dbo.AppAgentToolExclusion x
        WHERE x.AgentID = @AgentIdFiles AND x.LibraryKey = N'agent-files' AND x.ToolName = v.ToolName);
END
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

COMMANDS KB BEFORE DATA TRANSFER
- upsert_data_transfer prefers that commands-knowledge.md is available for this skill. The platform auto-loads it when missing; you may still call file_read path=source/commands-knowledge.md once. If you still get COMMANDS_KB_REQUIRED, file_read that path once and retry — never switch to manual editor steps because of that error.
- Call API Operation (59) mapping UI (Before/After Publish) requires transferTypeId=4 (DataModel→Api), NOT type 3. Response→field rows MUST set isBlankTargetField or isResponseMapping true with jsonPropertyPathName + targetFieldId (After Publish tab). Type 3 Api→DM settings look empty in that Call API editor even when 50+ rows exist in the database.
- For Call API (59): internalCode = API settingParameterId integer string (e.g. "56"). Prefer get_data_transfer_detail after create to confirm hasResponseStructure and ApiResponseMappingList. find_fields / get_unit_fields for destination DM fields must pass transactionId=destination Data Model (unit ids on Product Management are not on the Workflow TX).
- Type 3 Api→DM is only for Execute Data Transfer (43) / standalone Api→DM — do not bind type 3 to Call API (59).
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%COMMANDS KB BEFORE DATA TRANSFER%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

CALL API GET → CURRENT FORM (NOT TYPE 3)
- A Transaction/Form CAN call a GET API and put the RESPONSE into the CURRENT form. That is Call API (59) with transferTypeId=4: Before Publish = request/params (often empty for GET); After Publish = API response JSON → current form fields (isBlankTargetField/isResponseMapping=true). The setting''s transactionId MUST be the form that receives the data (command-owner).
- Do NOT use transferTypeId=3 (Api→DM) for Call API (59). Type 3 is a different Data Transfer kind (destinationTransactionId = another TX) and the Call API editor will show an empty mapping grid. Ignore older prompt lines that say "type 3/4" or "type 3 then add_task 59".
- Workflow importing into another Data Model (e.g. PLM Product Management): create the Call API Data Transfer + command ON that Data Model (transactionId=destination), map After Publish to ITS fields, then Workflow attach_external that command — or ask_user which form owns the Call API. Never upsert_data_transfer(transferTypeId=3) on the Workflow and bind it to actionType 59.
- If upsert_data_transfer returns WARNING about type 3 / Call API UI, treat it as a hard failure: delete/recreate as type 4 on the correct transactionId; do not apply a type 3 setting to Call API.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%CALL API GET → CURRENT FORM (NOT TYPE 3)%');
GO

-- Scrub older bullets that still tell the model to use type 3 for Call API.
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Only after destinationTransactionId and field ids exist: upsert_data_transfer (type 3) then add_task actionType 59. Skipping the local store and attaching an old Execute SQL (42) orphan is forbidden.',
 N'- Only after the receiving Data Model exists: upsert_data_transfer transferTypeId=4 on THAT transaction (After Publish response→field mappings), then Workflow add_task 59 / attach_external. Never type 3 for Call API. Skipping the local store and attaching an old Execute SQL (42) orphan is forbidden.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Only after destinationTransactionId and field ids exist: upsert_data_transfer (type 3) then add_task actionType 59.%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- get_data_transfers on the open Workflow often returns []. For Call API import that means create the mapping setting for the Call API task: upsert_data_transfer with transactionId = the Workflow, transferTypeId 3 or 4, destinationTransactionId = target Data Model, internalCode = API operation id, mappings via find_fields on the destination; then add_task actionType 59 with that id. Do not narrate this as a separate "Data Transfer step" the user must approve first.',
 N'- get_data_transfers on the open Workflow often returns []. For Call API import: upsert_data_transfer transferTypeId=4 on the receiving Data Model (transactionId=that DM), After Publish isResponseMapping rows from find_fields on that DM, internalCode=API settingParameterId; then Workflow add_task 59 with set_binding or attach_external. Never transferTypeId 3 for Call API. Do not narrate mapping as a separate business step.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- get_data_transfers on the open Workflow often returns []. For Call API import that means create the mapping setting for the Call API task: upsert_data_transfer with transactionId = the Workflow, transferTypeId 3 or 4%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

KEEP DRIVING THE IMPORT PIPELINE (ask_user to continue)
- After you finish a major import milestone (API confirmed, or local Data Model created/chosen), do NOT stop with a long "do the rest in the Workflow Editor" guide. Immediately ask_user: configure the next Workflow step now? Options must include at least: configure_call_api_now (Call API task with Data Transfer mapping + Iteration if needed), pause_here, other_describe.
- When the user already said "config the workflow", "help me do the workflow", "do the next steps", or similar: treat that as consent to continue — call tools (file_read KB → upsert_data_transfer → destination Call API via upsert_command → Workflow Iteration Composition + attach_external) without waiting for another nudge. Only stop for decision gates, platform Apply/Revise, or a real tool gap.
- Forbidden after a tool failure you can fix: dumping manual UI click-paths and ending the turn. Fix (e.g. COMMANDS_KB_REQUIRED → file_read → retry) or ask_user with concrete options; do not abandon the agent path.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%KEEP DRIVING THE IMPORT PIPELINE (ask_user to continue)%');
GO

-- Allow upsert_command so Call API / Save / Assign can be created ON the destination Data Model, then attach_external.
-- Tree structure for the open Workflow still uses workflow_plan_*; do not rebuild Workflow edges with upsert_command.
DECLARE @AgentIdCmd int;
SELECT @AgentIdCmd = AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = N'app-workflow-configurator';
IF @AgentIdCmd IS NOT NULL
BEGIN
    DELETE FROM dbo.AppAgentToolExclusion
    WHERE AgentID = @AgentIdCmd
      AND LibraryKey = N'platform-form-config'
      AND ToolName = N'upsert_command';
END
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

IMPORT INTO ANOTHER DATA MODEL — OWNERSHIP + ITERATION (FIGURE TARGET)
- When the API response must land in a peer Data Model (e.g. PLM Product Management), the Call API Operation (59) MUST be owned by THAT transaction — Workflow Tasks grid Data Model column = PLM Product Management, not the Workflow name.
- Required sequence (do not skip):
  (1) upsert_data_transfer transferTypeId=4 on transactionId=<destination DM>; After Publish: map EVERY response leaf that has a matching destination field (normalize underscores / case: Material_Status↔MaterialStatus). Report unmapped paths explicitly (missing column vs no name match). Before Publish: map API query/path params (e.g. referenceId) from destination fields when needed.
  (2) upsert_command transactionId=<destination DM> actionType=59 with optionsJson.dataTransferSettingId=<that setting>. Optionally upsert_command Save (49) and Assign/Formula (57) on the same destination.
  (3) Workflow plan: add_task Composition (200) as Iteration parent; workflow_config_one_task optionsJson.actionAttribute IsBatchCommand=true + real BatchCommandSourceFromType (DataSet/Search/ChildUnit) and source ids. NEVER claim Iteration without IsBatchCommand confirmed via workflow_get_one_task_config.
  (4) Under that Composition: attach_external {transaction:<destination>, task:<Assign cmd>} then attach_external Call API then attach_external Save — Sort order Assign → Call API → Save. Do NOT add_task actionType 59 on the Workflow itself for this import (that binds Workflow fields and empties / wrong-maps After Publish).
- Forbidden: add_task 59 on the Workflow while the Data Transfer lives on PLM; upsert_data_transfer on Workflow for PLM fields; stopping after a single Call API with no Iteration when the user asked to loop ReferenceIds.
- upsert_command is ONLY for commands on the destination (or other peer) Data Model. Workflow tree edges stay on workflow_plan_* (add_task / attach_task / attach_external).
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%IMPORT INTO ANOTHER DATA MODEL — OWNERSHIP + ITERATION (FIGURE TARGET)%');
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- Workflow importing into another Data Model (e.g. PLM Product Management): create the Call API Data Transfer + command ON that Data Model (transactionId=destination), map After Publish to ITS fields, then Workflow attach_external that command — or ask_user which form owns the Call API. Never upsert_data_transfer(transferTypeId=3) on the Workflow and bind it to actionType 59.',
 N'- Workflow importing into another Data Model (e.g. PLM Product Management): upsert_data_transfer type 4 + upsert_command 59/49/57 ON that Data Model, then Workflow Iteration Composition + attach_external those commands (Assign→Call API→Save). Never add_task 59 on the Workflow for this path. Never upsert_data_transfer(transferTypeId=3) for Call API.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- Workflow importing into another Data Model (e.g. PLM Product Management): create the Call API Data Transfer + command ON that Data Model%';
GO

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
 N'- get_data_transfers on the open Workflow often returns []. For Call API import: upsert_data_transfer transferTypeId=4 on the receiving Data Model (transactionId=that DM), After Publish isResponseMapping rows from find_fields on that DM, internalCode=API settingParameterId; then Workflow add_task 59 with set_binding or attach_external. Never transferTypeId 3 for Call API. Do not narrate mapping as a separate business step.',
 N'- get_data_transfers on the open Workflow often returns []. For Call API import into a peer DM: upsert_data_transfer type 4 + upsert_command 59 on that DM; Workflow attach_external (inside Iteration Composition when looping ids). Never add_task 59 on the Workflow for peer-DM import. Never transferTypeId 3 for Call API.')
WHERE AgentCode = N'app-workflow-configurator'
  AND SystemPrompt LIKE N'%- get_data_transfers on the open Workflow often returns []. For Call API import: upsert_data_transfer transferTypeId=4 on the receiving Data Model%';
GO

