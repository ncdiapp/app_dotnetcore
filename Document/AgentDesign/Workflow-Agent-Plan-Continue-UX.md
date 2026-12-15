# Workflow Agent — Plan Rail, Platform Continue, Shell-First

Status: implemented (code) · Tenant test: `TenantDB_WORKFLOW9` recommended

## Problems

1. After Hand off **Return**, chat often stalled until the user typed CONTINUE.
2. Agent plan lived only in a chat bubble — leaf windows / scrolled chat lost Current step.
3. Live-import built dependencies before a clear Workflow shell.

## Design (what we shipped)

### Platform continue (P0)

- `CreateReturnToCaller` advances `agentPlan`, stamps the return user message with `platformContinue` / `nextAction`, and returns `PlatformContinuePending` on `UniversalHandoffResult`.
- Frontend always stashes `autoContinue=true` and opens the Workflow editor dock when a Workflow id is known.
- `SharedAgentEngine` on Return / `[platform_continue]` turns calls `AgentPlanRuntimeBL.TryForceContinueAfterReturnAsync`:
  - **HandoffSpecialist** → auto-propose Hand-off card and STOP
  - **Finish** → short Done message and STOP
  - **ContinueInPlace** → inject “must act this turn” hard rules (no idle FinalResponse)
- Sticky **Resume** button when a Return still has no real tool/handoff follow-up.

### Plan Rail (P0)

- `AgentPlanRail` sticky above the chat scroll in `SharedAgentChat`.
- Canonical Current comes from latest `agentPlan` OnStep + message history (not only the first Approve bubble).
- **Orientation (agreed):** strengthen Rail (expandable full plan, Current step + **sub-step** highlight), not a flowchart side panel yet.
- `CurrentSubStepIndex` (1-based) on `AgentPlan`; pointer text e.g. `Plan 2/6 · 2.1 …`.
- Leaf docks: always-on mini Rail + **Plan** tab (force-expanded, read-only peek). Clicking a step only peeks detail — does not change Current.
- **No dual plan in Chat:** Rail/Plan tab is the only full step tree. Transcript keeps a short Approve strip (first plan, still at Step 1) or a one-line “Plan updated · pointer”; dock Chat “Plan” opens the Plan tab instead of expanding a second tree above the user message.
- **Approve persist:** `PersistAgentPlan` stores `agentPlan` JSON + a one-line “Plan approved” pointer — not a markdown dump of every step (those lists restarted at `1.` in `AgentMarkdown`).
- **PersistTurnDone:** after Approve / plan advance, do not re-append the original user request (it is already earlier in the transcript).

### Shell-first (P1)

- Live-import plan Step 0 = **Create Automation + placeholder tasks** (types/names; bindings may be empty).
- `add_task` **71** may omit `restApiDbImportSettingId` (same as 66/76 omitting `jsonImportSettingId`); bind after Import/API Setting returns.
- Contract / tool descriptions updated accordingly.

### Bug fix: Approve → immediate API Config Hand-off

**Symptom:** Plan Steps correctly listed Scaffold first, but after Approve the agent showed Hand off to API Provider instead of creating the Workflow shell.

**Cause:** Approve only injects prompt rules — it does not force `create_workflow`. `TryRecoverOutgoingSpecialistHandoff` could propose a leaf Hand-off when Current/`ownerSkillKey` looked like API. Workflow→API had **no** shell gate (unlike Workflow→Import).

**Fix:**
1. Planner `ValidateAndNormalize` forces every scaffold step `ownerSkillKey` = Workflow and starts Current on that scaffold.
2. `propose_specialist_handoff` refuses Workflow→API/Import/Forms/Search while Current is Scaffold or the Automation has no placeholder task tree.
3. Plan recover skips Hand-off when Current is Scaffold or shell is missing.
4. Hard rules explicitly forbid API Hand-off before the shell exists.

### Bug fix: Scaffold marked Done without new Workflow + duplicated subSteps

**Symptom (TenantDB_WORKFLOW9):** After Approve, Step 1 showed Done though no new Workflow was created; agent only listed/validated old **2246**. Step 2 subSteps repeated 2.1/2.2/2.3 many times.

**Cause:**
1. `AdvancePastBindFilePathStep` fell back to `match = Current` for any Workflow-owned trunk step — so Import-bind reconcile on already-complete **2246** advanced past Scaffold.
2. LLM planner emitted duplicate subSteps; load/clone could amplify them.

**Fix:**
1. Never advance past Scaffold via Import-bind / list→loop Reconcile; only `AdvancePastScaffoldStep` after apply that actually creates placeholder tasks.
2. `NormalizeSubStepsInPlace` (dedupe by title+detail, cap 8) on validate / load / clone / emit.
3. Hard rule: do not reuse an old Automation as Scaffold Done — `create_workflow` for this plan.

### Bug fix: Approve → Reuse vs Create API ask before Workflow exists

**Symptom:** After Approve, agent listed old WF/APIs, called `api_cfg_upsert_api`, and asked Reuse vs Create — still no new Workflow.

**Fix:** While Current is Scaffold, platform allowlists only shell tools (`workflow_plan_configuration` / apply / open / …), refuses `api_cfg_upsert_api`, and injects Scaffold-phase hard rules.

### Bug fix: silent reuse of old Import Setting / DataSet after shell

**Symptom:** New Workflow 2249 shell OK; first Import task auto-bound old `PLM_Material_GetAllR_ImportSetting`; Iteration proposed old DataSet without asking first.

**Fix (`WorkflowFillReuseGateBL`):**
1. Binding Import Setting / Iteration DataSet not trusted for this chat → ask **Reuse vs Create**.
2. Auto-apply bind only for trusted settings (created/returned this session or user chose Reuse).
3. Refuse Iteration config while plan Current is still list/API fill (recursive step order).
4. Fill-phase hard rule: one Current task at a time.

### Bug fix: Reuse Import Setting → still Hand off API + re-Approve on leaf

**Symptom (WF 2250):** User Reused Import Settings for both Type 71 tasks; platform still auto Hand off to API Provider (plan Current owner=`app-api-configurator`), leaf showed trunk Plan / Approve again, then `platform_continue` bounced back with Current stuck.

**Cause:** After bind, `AdvanceAfterImportBoundAsync` → `ApplyNextAction` treated Current owner as mandatory Hand off. Reuse does not move the pointer past an API Specialist step; hardcoded path ignored chat evidence (parent API already on the setting).

**Fix (LLM-driven advance — V118):**
1. Tool **`agent_plan_advance`** — model advances Current with reason/evidence; platform persists only.
2. Bind / scaffold apply: **`autoProposeHandoff=false`** → EvaluateCurrent note (advance vs Hand off), not auto card.
3. No API Hand-off recover; Workflow→API refused when REST Import tasks already have setting ids (steer to `agent_plan_advance`).
4. Fill-phase hard rule: Reuse Import Setting ⇒ skip API Hand off; never re-Approve trunk on a leaf.

### List → loop → detail plan (Workflow-tree-led)

Old plan was capability-ordered (Connect APIs → Import list → Prepare detail → then “Automate” / build Workflow last). That hid which Automation task each step was finishing.

Pattern template `BuildWorkflowApiListLoopDetailPlan` (fallback when LLM planner fails):

1. **Create Automation + placeholder tasks** (`Import all reference IDs` → `Iterate each reference ID` → `Import detail for one ID`)
2. **Fill task: Import all reference IDs** — substeps API → Import Setting → bind onto that task
3. **Configure task: Iterate each reference ID** — Iteration KEY = list ID column
4. **Fill task: Import detail for one ID** — substeps API → Import Setting → bind + param→loop KEY
5. Optional Forms → Done

Model fields: `TaskKey` / `TaskName` / `WorkflowKey` / `RepeatFor` / `SubSteps` on `AgentPlanStep`. UI shows nested `2.1` / `2.2`. Reconcile advances Current from the real Workflow tree (including unbound 71 shell).

### Workflow-led LLM planner (primary)

`AgentPlanPlannerBL.BuildWorkflowLedPlanAsync`:

- LLM writes a construction plan sized to **this** user request (3–20+ steps).
- Platform **ValidateAndNormalize** enforces shell-first (auto-inserts scaffold per `workflowKey` if missing; rejects UI-before-scaffold).
- Fixed templates remain **fallback** only when LLM/validate fails.
- Complex goals (PLM template, many tabs, Form Group, nested WFs, entity/image, linked search…) also open the Approve-plan gate via `LooksNeedsWorkflowConstructionPlan`.
- `TemplateKey = workflow_led_construction`, `FromPlanner = true`.

### Bugfix: Approve then jump to Done

**Symptom:** User Approves a fresh list→loop plan; agent does no scaffold/fill work; Steps Current jumps to Done.

**Cause:** After Approve, the same/next turn ran `ReconcileApiListLoopDetailAsync`. If the **host Workflow editor** already had a complete list→Iteration→detail tree from an earlier build, suggest logic set Current → finish and the engine short-circuited with “already configured”.

**Fix:** Reconcile advances at most **one** step per call; never moves to Done unless Current is already on/after the last work step; engine skips early Done exit when Current is still early.

### Bugfix: Plan invents two Workflows for list→loop

**Cause:** Planner prompt examples (`wf_list` / `wf_detail`) + shell-first validator (one scaffold **per** `workflowKey`) made the LLM split a normal list→Iteration→detail into two `create_workflow`s.

**Fix:** Default = **one** Automation; `workflowKey` only when user asks for nested/multiple WFs. list→loop / live-import runs `CollapseToSingleWorkflow` (clear keys, drop duplicate scaffolds).

## Key files

| Area | Path |
|------|------|
| Return + result flags | `APP.BL/.../UniversalAgentWorkflowBL.cs` |
| Force next action | `APP.BL/.../AgentPlanRuntimeBL.cs` |
| Engine hard rules | `APP.BL/.../SharedAgentEngine.cs` |
| Plan template | `APP.BL/.../AgentPlanBL.cs` |
| LLM plan advance | `APP.BL/.../Plugins/AgentPlanAdvancePlugin.cs` + `V118__Agent_Plan_Advance_Tool_xhu.sql` |
| 71 optional bind | `APP.BL/.../WorkflowConfig/WorkflowChangeSet.cs` |
| Plan Rail + Resume | `AppReact/.../AgentPlanRail.tsx`, `SharedAgentChat.tsx` |
| Dock auto-continue | `ConfiguratorAgentDock.tsx`, `WorkflowConfiguratorDock.tsx` |

## Smoke checklist

1. Approve live-import plan → shell Workflow + Import task appears (setting id may be 0).
2. Hand off Import Setting → finish branch → **Return** → Workflow dock auto-starts without typing CONTINUE.
3. Plan Rail shows Current on Bind / FilePath; after bind, advances.
4. If auto-continue fails, **Resume** appears and continues the trunk.
5. Scaffold API Import (71) without `restApiDbImportSettingId`, then bind later.
