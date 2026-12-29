using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>Nested checklist under a trunk step (e.g. 2.1 register API, 2.2 Import Setting).</summary>
    internal sealed class AgentPlanSubStep
    {
        public int Index { get; set; }
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public string DoneWhen { get; set; } = "";
    }

    internal sealed class AgentPlanStep
    {
        public int Index { get; set; }
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        /// <summary>Specialist SkillKey, __general_agent__, or empty for passive steps (return/finish).</summary>
        public string OwnerSkillKey { get; set; } = "";
        public string OwnerName { get; set; } = "";
        public string DoneWhen { get; set; } = "";
        /// <summary>return | specialist | finish | trunk</summary>
        public string Kind { get; set; } = "specialist";
        /// <summary>Workflow task key this step fills (placeholder in the Automation tree), e.g. import_list_ids.</summary>
        public string TaskKey { get; set; } = "";
        /// <summary>Workflow task display name as it appears (or will appear) in the editor tree.</summary>
        public string TaskName { get; set; } = "";
        /// <summary>
        /// Which Workflow this step belongs to when the outcome splits into multiple Automations
        /// (e.g. wf_list, wf_detail_loop, wf_ui). Empty = single/default Workflow.
        /// </summary>
        public string WorkflowKey { get; set; } = "";
        /// <summary>Optional display name for <see cref="WorkflowKey"/>.</summary>
        public string WorkflowName { get; set; } = "";
        /// <summary>
        /// When set (e.g. "each tab in template"), UI may fold repeated fills; executor expands per item.
        /// </summary>
        public string RepeatFor { get; set; } = "";
        /// <summary>Optional nested sub-steps (2.1 / 2.2 …) for fill/bind work under this trunk step.</summary>
        public List<AgentPlanSubStep> SubSteps { get; set; }
    }

    internal sealed class AgentPlan
    {
        public string Title { get; set; } = "Plan";
        public string Summary { get; set; } = "";
        public int CurrentStepIndex { get; set; }
        /// <summary>
        /// 1-based index into the Current step's <see cref="AgentPlanStep.SubSteps"/>;
        /// 0 = whole step / no sub-focus.
        /// </summary>
        public int CurrentSubStepIndex { get; set; }
        /// <summary>e.g. workflow_owned_live_import — drives routing / plan-gate rules.</summary>
        public string TemplateKey { get; set; } = "";
        /// <summary>True when the plan was produced by the Workflow-led LLM planner (not a fixed pattern-only template).</summary>
        public bool FromPlanner { get; set; }
        /// <summary>
        /// TransactionId of the NEW parent Workflow created by this plan's Create Automation step (0 = not created yet).
        /// Scaffold may only plan / open / advance this Workflow — never an existing child or unrelated Workflow.
        /// </summary>
        public int ScaffoldWorkflowTransactionId { get; set; }
        public List<AgentPlanStep> Steps { get; set; } = new List<AgentPlanStep>();

        public AgentPlanStep Step1Specialist =>
            Steps?.FirstOrDefault(s =>
                string.Equals(s.Kind, "specialist", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(s.OwnerSkillKey)
                && !GeneralAgentConstants.IsGeneralAgentKey(s.OwnerSkillKey));
    }

    /// <summary>
    /// Agent plan model, templates, and pure pointer math (Advance* / FormatRemaining / Resolve Current).
    /// Runtime orchestration (emit/persist, auto Hand off, resume after Return) lives in
    /// <see cref="AgentPlanRuntimeBL"/>.
    /// Known templates (e.g. Workflow-owned live import) are deterministic; other multi-step asks may use a short LLM call.
    /// </summary>
    internal static class AgentPlanBL
    {
        public const string ApproveMarker = "[approve_agent_plan]";
        public const string PlanContextKey = "confirm_agent_plan";
        public const string StepEventType = "agent_plan";

        public const string WorkflowSkillKey = "app-workflow-configurator";
        public const string ImportSkillKey = "app-import-configurator";
        public const string TemplateWorkflowOwnedLiveImport = "workflow_owned_live_import";
        /// <summary>API list/all-IDs → loop → get-one detail (Path B style); Steps UI, mostly Workflow-owned.</summary>
        public const string TemplateWorkflowApiListLoopDetail = "workflow_api_list_loop_detail";
        /// <summary>Loop table/DataSet rows → attach_external existing child Workflow (shell-first).</summary>
        public const string TemplateWorkflowLoopCallChild = "workflow_loop_call_child";
        /// <summary>LLM-assembled Workflow construction plan (shell-first; step count follows the user goal).</summary>
        public const string TemplateWorkflowLedConstruction = "workflow_led_construction";

        /// <summary>True when a persisted plan is a Workflow trunk plan (templates or planner).</summary>
        public static bool IsWorkflowTrunkPlan(AgentPlan plan)
        {
            if (plan == null) return false;
            var key = (plan.TemplateKey ?? "").Trim();
            if (string.Equals(key, TemplateWorkflowOwnedLiveImport, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(key, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(key, TemplateWorkflowLoopCallChild, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(key, TemplateWorkflowLedConstruction, StringComparison.OrdinalIgnoreCase))
                return true;
            return plan.FromPlanner;
        }

        public static bool LooksMultiStep(string userMessage, List<JObject> chatHistory = null)
        {
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (IsApiListLoopDetailImport(hay)) return true;
            if (IsWorkflowOwnedLiveImport(hay)) return true;
            if (IsImportThenForms(hay)) return true;
            if (IsImportThenWorkflow(hay)) return true;
            // Generic: two distinct capability verbs
            var n = 0;
            if (HasImportSignal(hay)) n++;
            if (HasFormsSignal(hay)) n++;
            if (HasWorkflowSignal(hay)) n++;
            if (HasApiProviderSignal(hay)) n++;
            return n >= 2;
        }

        /// <summary>
        /// User is asking about backend schedule jobs (create/change frequency / Run Now / auto-run).
        /// Uses the CURRENT message only — must not be drowned out by prior live-import chat history.
        /// </summary>
        public static bool LooksLikeSchedulerRequest(string userMessage)
        {
            var hay = Normalize(userMessage ?? "");
            if (string.IsNullOrWhiteSpace(hay)) return false;

            if (hay.IndexOf("scheduler", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("schedule job", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("scheduled job", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("setup job", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("run now", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("auto run", StringComparison.Ordinal) >= 0
                || hay.IndexOf("autorun", StringComparison.Ordinal) >= 0)
                return true;

            var hasScheduleWord =
                hay.IndexOf("schedule", StringComparison.Ordinal) >= 0
                || hay.IndexOf("frequency", StringComparison.Ordinal) >= 0;
            var hasCadence =
                hay.IndexOf("every", StringComparison.Ordinal) >= 0
                || hay.IndexOf("hourly", StringComparison.Ordinal) >= 0
                || hay.IndexOf("daily", StringComparison.Ordinal) >= 0
                || hay.IndexOf("weekly", StringComparison.Ordinal) >= 0
                || hay.IndexOf("monthly", StringComparison.Ordinal) >= 0
                || hay.IndexOf("minute", StringComparison.Ordinal) >= 0
                || hay.IndexOf("hour", StringComparison.Ordinal) >= 0
                || hay.IndexOf("cron", StringComparison.Ordinal) >= 0;
            if (hasScheduleWord && hasCadence) return true;

            // "change the frequency to every one hour" / "every 30 minutes" without the word schedule
            if (hay.IndexOf("frequency", StringComparison.Ordinal) >= 0 && hasCadence) return true;
            if (hay.IndexOf("every", StringComparison.Ordinal) >= 0
                && (hay.IndexOf("minute", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("hour", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("day", StringComparison.Ordinal) >= 0)
                && (hay.IndexOf("job", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("run", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("trigger", StringComparison.Ordinal) >= 0))
                return true;

            return false;
        }

        /// <summary>
        /// Sample/structure → configure Import Setting → live load via Workflow Import tasks (+ optional Forms).
        /// Workflow Agent owns the trunk; Import Setting is a branch for mapping/staging only.
        /// </summary>
        public static bool LooksWorkflowOwnedLiveImport(string userMessage, List<JObject> chatHistory = null)
        {
            // Explicit schedule work must not re-open the live-import Steps UI from chat history.
            if (LooksLikeSchedulerRequest(userMessage)) return false;

            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            // API list→loop→detail is also a Workflow-owned trunk (show Steps UI on Workflow Agent).
            return IsApiListLoopDetailImport(hay) || IsWorkflowOwnedLiveImport(hay);
        }

        /// <summary>User describes list/all-IDs API + get-one-by-id API (or clear loop-by-id import).</summary>
        public static bool LooksApiListLoopDetail(string userMessage, List<JObject> chatHistory = null)
        {
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            return IsApiListLoopDetailImport(hay);
        }

        /// <summary>
        /// New parent Automation that loops table/DataSet rows and calls an existing child Workflow
        /// (attach_external) — not Import-only; still shell-first Plan → Approve → empty tasks → fill.
        /// </summary>
        public static bool LooksLoopCallChildWorkflow(string userMessage, List<JObject> chatHistory = null)
        {
            if (LooksLikeSchedulerRequest(userMessage)) return false;
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            return IsLoopCallChildWorkflow(hay);
        }

        /// <summary>
        /// User wants the business command on a Transaction built on a table ("transaction command",
        /// "master detail transaction created based on the table X") — attach_external, not a Workflow-owned task.
        /// </summary>
        public static bool LooksPeerTransactionCommand(string userMessage, List<JObject> chatHistory = null)
        {
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("transaction command", StringComparison.Ordinal) >= 0) return true;
            var mentionsMasterDetail =
                hay.IndexOf("master detail", StringComparison.Ordinal) >= 0
                || hay.IndexOf("master-detail", StringComparison.Ordinal) >= 0;
            var mentionsTxOnTable =
                hay.IndexOf("transaction", StringComparison.Ordinal) >= 0
                && hay.IndexOf("table", StringComparison.Ordinal) >= 0
                && (hay.IndexOf("based on", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("created on", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("built on", StringComparison.Ordinal) >= 0);
            // Also covers "create a master detail transaction ... use table X as root unit".
            return mentionsMasterDetail && (mentionsTxOnTable
                || (hay.IndexOf("transaction", StringComparison.Ordinal) >= 0
                    && hay.IndexOf("table", StringComparison.Ordinal) >= 0));
        }

        /// <summary>
        /// Hierarchical Workflow construction that should show Approve Steps (Import is only one pattern).
        /// Create/new + layered structure (loop/child/attach or multi-task pipeline).
        /// </summary>
        public static bool LooksHierarchicalWorkflowConstruction(string userMessage, List<JObject> chatHistory = null)
        {
            if (LooksLikeSchedulerRequest(userMessage)) return false;
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 6));
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (IsLoopCallChildWorkflow(hay)) return true;

            var hasCreate =
                hay.IndexOf("create", StringComparison.Ordinal) >= 0
                || hay.IndexOf("new workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("build workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("build a workflow", StringComparison.Ordinal) >= 0;
            if (!hasCreate || !HasWorkflowSignal(hay)) return false;

            if (hay.IndexOf("loop", StringComparison.Ordinal) >= 0
                || hay.IndexOf("iteration", StringComparison.Ordinal) >= 0
                || hay.IndexOf("attach_external", StringComparison.Ordinal) >= 0
                || hay.IndexOf("attach external", StringComparison.Ordinal) >= 0
                || hay.IndexOf("child workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("nested workflow", StringComparison.Ordinal) >= 0)
                return true;

            // Multi-task pipeline under a new Workflow (e.g. Call API → Prompt LLM → Execute SQL).
            var layers = 0;
            if (hay.IndexOf("call api", StringComparison.Ordinal) >= 0
                || hay.IndexOf(" type 59", StringComparison.Ordinal) >= 0
                || (hay.IndexOf("api", StringComparison.Ordinal) >= 0
                    && hay.IndexOf("json", StringComparison.Ordinal) >= 0))
                layers++;
            if (hay.IndexOf("prompt ai", StringComparison.Ordinal) >= 0
                || hay.IndexOf("prompt llm", StringComparison.Ordinal) >= 0
                || hay.IndexOf(" type 88", StringComparison.Ordinal) >= 0
                || hay.IndexOf("llm", StringComparison.Ordinal) >= 0)
                layers++;
            if (hay.IndexOf("execute sql", StringComparison.Ordinal) >= 0
                || hay.IndexOf(" type 42", StringComparison.Ordinal) >= 0)
                layers++;
            if (hay.IndexOf("import", StringComparison.Ordinal) >= 0
                && (hay.IndexOf(" type 71", StringComparison.Ordinal) >= 0
                    || hay.IndexOf(" type 66", StringComparison.Ordinal) >= 0
                    || hay.IndexOf(" type 76", StringComparison.Ordinal) >= 0))
                layers++;
            return layers >= 2;
        }

        /// <summary>
        /// True when Import Setting / App Builder was opened as a specialist BRANCH under a Workflow-owned
        /// live-import trunk (handoff seed), so the platform must NOT force-redirect back to Workflow.
        /// </summary>
        public static bool IsLiveImportSpecialistBranch(
            string skillKey,
            string userMessage,
            List<JObject> chatHistory = null)
        {
            if (string.IsNullOrWhiteSpace(skillKey)) return false;
            var isImport = string.Equals(skillKey, ImportSkillKey, StringComparison.OrdinalIgnoreCase);
            var isBuilder = string.Equals(skillKey, "app-builder", StringComparison.OrdinalIgnoreCase);
            if (!isImport && !isBuilder) return false;

            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 6));
            if (string.IsNullOrWhiteSpace(hay)) return false;

            // Explicit branch seed from UniversalAgentWorkflowBL.BuildBranchGoalBlock / handoff summary.
            // hay is Normalize()'d (lowercased, punctuation → spaces).
            if (hay.IndexOf("this specialist is one branch", StringComparison.Ordinal) >= 0)
                return true;
            if (hay.IndexOf("returntocaller", StringComparison.Ordinal) >= 0)
                return true;
            if (hay.IndexOf("transferred from", StringComparison.Ordinal) >= 0
                && (hay.IndexOf("workflow", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("app workflow configurator", StringComparison.Ordinal) >= 0))
                return true;

            // Seed that names this leaf's job under a live trunk (mapping/staging / forms).
            if (isImport
                && (hay.IndexOf("import setting", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("mapping", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("staging", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("settingparameterid", StringComparison.Ordinal) >= 0)
                && (hay.IndexOf("branch", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("hand off", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("handoff", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("transferred from", StringComparison.Ordinal) >= 0))
                return true;

            return false;
        }

        public static async Task<AgentPlan> TryBuildAsync(
            string userMessage,
            List<JObject> chatHistory,
            List<SpecialistHandoffCandidate> shortlist,
            Kernel kernel,
            CancellationToken ct)
        {
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            // API list → loop → detail: Steps UI (plain language); stay on Workflow for most steps.
            if (IsApiListLoopDetailImport(hay))
                return BuildWorkflowApiListLoopDetailPlan(includeForms: HasFormsSignal(hay));
            // Live import via Workflow Import tasks — Workflow owns the trunk (not Import-first).
            // Show the detailed Workflow-owned steps on Generic so Approve → Hand off Step 1 (Workflow).
            if (IsWorkflowOwnedLiveImport(hay))
                return BuildWorkflowInternalLiveImportPlan(includeForms: HasFormsSignal(hay));
            // Mapping/staging only (+ forms), no live/workflow intent → Import Setting first.
            if (IsImportThenForms(hay))
                return BuildImportThenFormsPlan();
            if (IsImportThenWorkflow(hay))
                return BuildImportThenWorkflowPlan();

            if (!LooksMultiStep(userMessage, chatHistory))
                return null;

            var fromLlm = await TryBuildWithLlmAsync(userMessage, chatHistory, shortlist, kernel, ct)
                .ConfigureAwait(false);
            if (fromLlm != null && fromLlm.Steps != null && fromLlm.Steps.Count >= 2)
                return fromLlm;

            // Fallback: shortlist step1 + return + optional later from signals
            if (shortlist == null || shortlist.Count == 0) return null;
            var first = shortlist[0];
            var plan = new AgentPlan
            {
                Title = "Proposed plan",
                Summary = "Do the next Specialist step first, then return here to continue.",
                CurrentStepIndex = 0
            };
            plan.Steps.Add(new AgentPlanStep
            {
                Index = 0,
                Title = first.Name,
                Detail = first.Reason ?? first.Description ?? "",
                OwnerSkillKey = first.SkillKey,
                OwnerName = first.Name,
                DoneWhen = "Specialist branch finishes and returns.",
                Kind = "specialist"
            });
            plan.Steps.Add(new AgentPlanStep
            {
                Index = 1,
                Title = "Return to General Agent",
                Detail = "Bring back outcomes; resume the agent plan.",
                OwnerSkillKey = GeneralAgentConstants.SkillKey,
                OwnerName = "General Agent",
                DoneWhen = "Caller chat resumes.",
                Kind = "return"
            });
            if (HasFormsSignal(hay))
            {
                plan.Steps.Add(new AgentPlanStep
                {
                    Index = 2,
                    Title = "App Builder — Forms",
                    Detail = "View / manage data on Transaction / Form / Search.",
                    OwnerSkillKey = "app-builder",
                    OwnerName = "App Builder Agent",
                    DoneWhen = "Forms ready for the imported (or existing) data.",
                    Kind = "specialist"
                });
            }
            Renumber(plan);
            return plan.Steps.Count >= 2 ? plan : null;
        }

        public static bool ShouldShowPlanGate(AgentPlan plan, List<SpecialistHandoffCandidate> shortlist)
        {
            if (plan?.Steps == null || plan.Steps.Count < 1) return false;
            if (string.Equals(plan.TemplateKey, TemplateWorkflowOwnedLiveImport, StringComparison.OrdinalIgnoreCase)
                || string.Equals(plan.TemplateKey, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase)
                || string.Equals(plan.TemplateKey, TemplateWorkflowLoopCallChild, StringComparison.OrdinalIgnoreCase)
                || string.Equals(plan.TemplateKey, TemplateWorkflowLedConstruction, StringComparison.OrdinalIgnoreCase))
                return true;
            if (plan.Steps.Count < 2) return false;
            // Single specialist and no later specialist/return beyond one leaf → skip
            var specialistSteps = plan.Steps.Count(s =>
                string.Equals(s.Kind, "specialist", StringComparison.OrdinalIgnoreCase));
            if (specialistSteps >= 2) return true;
            if (plan.Steps.Any(s => string.Equals(s.Kind, "return", StringComparison.OrdinalIgnoreCase))
                && specialistSteps >= 1)
                return true;
            return false;
        }

        /// <summary>
        /// Plain-language Steps UI for API list/all-IDs → loop → get-one detail.
        /// Most steps are Workflow-owned (Kind=trunk) — no Specialist jump required until optional Forms.
        /// </summary>
        /// <summary>
        /// Workflow-tree-first plan: Step 1 scaffolds the Automation task shell; later steps
        /// fill each placeholder task (API → Import Setting → bind). SubSteps show 2.1 / 2.2 …
        /// Task names are defaults — agent may rename to match the user's domain (materials, orders, …).
        /// </summary>
        public static AgentPlan BuildWorkflowApiListLoopDetailPlan(bool includeForms)
        {
            const string listTaskKey = "import_list_ids";
            const string listTaskName = "Import all reference IDs";
            const string loopTaskKey = "iterate_each_id";
            const string loopTaskName = "Iterate each reference ID";
            const string detailTaskKey = "import_one_detail";
            const string detailTaskName = "Import detail for one ID";

            var plan = new AgentPlan
            {
                Title = "Workflow: list → loop → detail",
                Summary =
                    "Build and fill the Automation task tree (list → Iteration → detail). " +
                    "Rename tasks to match the user's APIs when known. Browse screens optional at the end.",
                TemplateKey = TemplateWorkflowApiListLoopDetail,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Create Automation + placeholder tasks",
                        Detail =
                            "Confirm Application if unclear. create_workflow, then add_task placeholders only " +
                            "(types + names; leave restApiDbImportSettingId empty): " +
                            "(1) '" + listTaskName + "' (Import Rest 71) under root — loads all reference IDs; " +
                            "(2) '" + loopTaskName + "' (Composition with Iteration / IsBatchCommand) — walks each ID; " +
                            "(3) '" + detailTaskName + "' (Import Rest 71) under the Iteration — loads one detail per ID. " +
                            "workflow_open / reload so the left tree shows the empty shell. Do NOT invent API samples yet.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "Workflow exists with named placeholder tasks: list Import (71) → Iteration → detail Import (71). Bindings may be empty.",
                        Kind = "trunk",
                        TaskKey = "",
                        TaskName = "",
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "Create / open Workflow",
                                Detail = "create_workflow (or open existing) under the chosen Application.",
                                DoneWhen = "Workflow TransactionId known and editor open."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 2,
                                Title = "Add placeholder tasks",
                                Detail =
                                    "add_task '" + listTaskName + "' (71), Iteration parent '" + loopTaskName + "', " +
                                    "child '" + detailTaskName + "' (71). Omit setting ids.",
                                DoneWhen = "Task tree visible with correct types and names."
                            }
                        }
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Fill task: " + listTaskName,
                        Detail =
                            "Complete Workflow task '" + listTaskName + "' (" + listTaskKey + "): " +
                            "register/connect the list/all-IDs API (provider + token if needed), create its Import Setting, " +
                            "sync uniquely named staging tables, test import once, then bind restApiDbImportSettingId onto this task.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "Task '" + listTaskName + "' bound to list Import Setting; staging tables exist; test import OK.",
                        Kind = "trunk",
                        TaskKey = listTaskKey,
                        TaskName = listTaskName,
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "API: retrieve all reference IDs",
                                Detail =
                                    "Provider + list/all-IDs API (shared header token when required). " +
                                    "api_cfg_capture_sample — never invent response JSON.",
                                DoneWhen = "List API saved with sample (and required headers)."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 2,
                                Title = "Import Setting + staging tables",
                                Detail =
                                    "import_cfg_create_from_api for the list API; uniquely named tables " +
                                    "(from that API — not a shared RootObject); test import once.",
                                DoneWhen = "List Import Setting + unique tables + successful test import."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 3,
                                Title = "Bind onto Workflow task '" + listTaskName + "'",
                                Detail =
                                    "workflow_config_one_task / set_binding: restApiDbImportSettingId on task '" +
                                    listTaskName + "'. request_workflow_reload.",
                                DoneWhen = "Left tree shows this task bound to the list Import Setting."
                            }
                        }
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Configure task: " + loopTaskName,
                        Detail =
                            "Complete Workflow Iteration task '" + loopTaskName + "' (" + loopTaskKey + "): " +
                            "set batch source to the list staging table / reference-ID column produced by '" +
                            listTaskName + "'. Prefer Workflow shell Iteration (IsBatchCommand) so each KEY " +
                            "is passed as RID to the detail child.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "Task '" + loopTaskName + "' Iteration sources the reference-ID column from the list import tables.",
                        Kind = "trunk",
                        TaskKey = loopTaskKey,
                        TaskName = loopTaskName,
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "Point Iteration at list ID column",
                                Detail =
                                    "DataSet/Search (or equivalent) yields reference IDs from '" + listTaskName +
                                    "' staging tables. IsBatchCommand on this Composition.",
                                DoneWhen = "Iteration KEY = reference ID column."
                            }
                        }
                    },
                    new AgentPlanStep
                    {
                        Index = 3,
                        Title = "Fill task: " + detailTaskName,
                        Detail =
                            "Complete Workflow task '" + detailTaskName + "' (" + detailTaskKey + ") under the Iteration: " +
                            "register the get-one-by-id API, create its Import Setting + tables, test with one sample id, " +
                            "bind onto this task, map the API id parameter to Iteration KEY (-1).",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "Task '" + detailTaskName + "' bound; detail Import Setting ready; API param mapped to loop KEY.",
                        Kind = "trunk",
                        TaskKey = detailTaskKey,
                        TaskName = detailTaskName,
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "API: retrieve one detail by ID",
                                Detail =
                                    "get-one-by-id (or equivalent) API under the same provider when possible. " +
                                    "api_cfg_capture_sample with one sample id.",
                                DoneWhen = "Detail API saved with sample."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 2,
                                Title = "Import Setting + tables + sample import",
                                Detail =
                                    "import_cfg_create_from_api for the detail API; unique table names; " +
                                    "test import with one sample id.",
                                DoneWhen = "Detail Import Setting + tables + successful sample import."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 3,
                                Title = "Bind onto task '" + detailTaskName + "' + map loop KEY",
                                Detail =
                                    "Bind restApiDbImportSettingId on '" + detailTaskName + "'. " +
                                    "query/path param → field id -1 (Iteration KEY). request_workflow_reload.",
                                DoneWhen = "Detail task bound and parameterized by the loop KEY."
                            }
                        }
                    }
                }
            };
            if (includeForms)
            {
                plan.Steps.Add(new AgentPlanStep
                {
                    Index = 4,
                    Title = "Screens to browse imported data",
                    Detail =
                        "Optional: hand off App Builder for Transaction / Form / Search on the imported tables " +
                        "(after the Workflow task tree above is bound and runnable).",
                    OwnerSkillKey = "app-builder",
                    OwnerName = "App Builder Agent",
                    DoneWhen = "Browse/edit screens ready (or user skipped).",
                    Kind = "specialist"
                });
            }
            plan.Steps.Add(new AgentPlanStep
            {
                Index = plan.Steps.Count,
                Title = "Done",
                Detail =
                    "Workflow task tree is complete: '" + listTaskName + "' → '" + loopTaskName + "' → '" +
                    detailTaskName + "'. Run or schedule as needed.",
                OwnerSkillKey = "",
                OwnerName = "",
                DoneWhen = "User is satisfied.",
                Kind = "finish"
            });
            Renumber(plan);
            return plan;
        }

        /// <summary>
        /// Loop table/DataSet KEY rows → attach_external an existing child Workflow.
        /// Shell-first: create parent Automation + loop task + external edge; DataSet/KEY map are fill steps.
        /// </summary>
        public static AgentPlan BuildWorkflowLoopCallChildPlan()
        {
            const string loopTaskKey = "iterate_each_row";
            const string loopTaskName = "Iteration Loop";
            const string childEdgeKey = "call_child_workflow";
            const string childEdgeName = "Call child Workflow";

            var plan = new AgentPlan
            {
                Title = "Workflow: loop rows → call child Workflow",
                Summary =
                    "Create a parent Automation shell (Iteration + attach existing child), then fill Iteration DataSet/KEY and child KEY map.",
                TemplateKey = TemplateWorkflowLoopCallChild,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Create Automation + placeholder tasks",
                        Detail =
                            "Confirm Application if unclear. create_workflow (NEW parent only), then add_task {key:'" + loopTaskKey + "',name:'" + loopTaskName + "',actionType:200} under the root. " +
                            "attach_external {parent:'" + loopTaskKey + "',transaction:<existing child Workflow id>,task:<child root Composition command id>}. " +
                            "Required tree: Workflow root -> independent Iteration Loop -> external child. Keep Iteration off on the Workflow root. " +
                            "Do NOT copy Call API / Prompt LLM / Execute SQL tasks into the parent — those stay in the child. " +
                            "workflow_open / reload so the left tree shows Iteration-ready shell + External child. " +
                            "Omit Iteration DataSet / KEY / batchLoopKeyMap until later fill steps.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "New parent Workflow has an independent Iteration Loop task containing the named external child Workflow (bindings may be empty).",
                        Kind = "trunk",
                        TaskKey = "",
                        TaskName = "",
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "Create parent Workflow",
                                Detail = "create_workflow under the chosen Application (do not reuse an unrelated old Automation).",
                                DoneWhen = "Parent Workflow TransactionId known and editor open."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 2,
                                Title = "Attach child Workflow (placeholder edge)",
                                Detail =
                                    "add_task an independent Composition named Iteration Loop under the Workflow root; " +
                                    "attach_external the existing child Workflow root with parent='" + loopTaskKey + "'. " +
                                    "Parent tree: Workflow root -> Iteration Loop -> External: <child>. No setting ids yet.",
                                DoneWhen = "Left tree shows an independent Iteration Loop task containing the external child."
                            }
                        }
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Configure task: " + loopTaskName,
                        Detail =
                            "Enable Iteration Main Loop on the independent loop task ('" + loopTaskName + "' / " + loopTaskKey + "'), not the Workflow root: " +
                            "optionsJson.iteration={enabled:true, sourceType:'dataset', dataSetId, keyFieldName} on a real DataSet " +
                            "that SELECTs the KEY column from the user table. NEVER leave Iteration off; NEVER use the auto stub " +
                            "DataSet that only lists AppWorkflowAutomation. upsert_dataset + get_dataset_columns if needed.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "Independent Iteration Loop task has Iteration enabled with a usable DataSet and KEY column; Workflow root is not a loop.",
                        Kind = "trunk",
                        TaskKey = loopTaskKey,
                        TaskName = loopTaskName,
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "Point Iteration at table KEY column",
                                Detail =
                                    "Real DataSet SQL for the user's table (KEY column). workflow_config_one_task optionsJson.iteration.",
                                DoneWhen = "Iteration KEY column resolves; no BATCH_DATASET_UNUSABLE."
                            }
                        }
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Configure edge: " + childEdgeName,
                        Detail =
                            "Complete attach_external peer ('" + childEdgeName + "' / " + childEdgeKey + "): " +
                            "batchLoopKeyMapToFieldId (or field name) = child Workflow Level-1 input field that receives each KEY " +
                            "(e.g. EntityId). Set continueOnError / IsGoToNextCommandWithError=true only when requested. Enable command start/end + error logging and per-key Iteration Result outcomes.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen =
                            "Child edge maps Iteration KEY → child input field; error continue/logging set as requested.",
                        Kind = "trunk",
                        TaskKey = childEdgeKey,
                        TaskName = childEdgeName,
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "Map Iteration KEY → child field",
                                Detail =
                                    "workflow_config_one_task on the attach_external peer: batchLoopKeyMapToFieldId / peerKeyMap.",
                                DoneWhen = "KEY maps to the child Level-1 field (not stub / not wrong field)."
                            }
                        }
                    }
                }
            };
            plan.Steps.Add(new AgentPlanStep
            {
                Index = plan.Steps.Count,
                Title = "Done",
                Detail =
                    "Read back root -> Iteration Loop -> external child and validate the expected child/input/key/error policy. Save without running unless execution was explicitly requested.",
                OwnerSkillKey = "",
                OwnerName = "",
                DoneWhen = "User is satisfied.",
                Kind = "finish"
            });
            Renumber(plan);
            return plan;
        }

        /// <summary>
        /// Generic shell-first construction when detectors say hierarchical but no Import/list-loop/loop-child template fits.
        /// </summary>
        public static AgentPlan BuildWorkflowGenericShellFirstPlan()
        {
            var plan = new AgentPlan
            {
                Title = "Workflow construction plan",
                Summary =
                    "Create Automation + placeholder task tree first, then fill each task. Not limited to Import.",
                TemplateKey = TemplateWorkflowLedConstruction,
                FromPlanner = false,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Create Automation + placeholder tasks",
                        Detail =
                            "create_workflow (if needed) + add_task / attach_external for the full task tree " +
                            "(types + names / external edges only; omit setting ids, DataSet SQL, LLM prompts until fill). " +
                            "workflow_open / reload so the left tree shows the empty shell before configuring leaves.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Workflow shell and placeholder tasks/edges exist (bindings may be empty).",
                        Kind = "trunk",
                        SubSteps = new List<AgentPlanSubStep>
                        {
                            new AgentPlanSubStep
                            {
                                Index = 1,
                                Title = "Create / open Workflow",
                                DoneWhen = "Workflow TransactionId known."
                            },
                            new AgentPlanSubStep
                            {
                                Index = 2,
                                Title = "Add placeholder tasks / edges",
                                DoneWhen = "Task tree visible with types and names (or External child edges)."
                            }
                        }
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Fill each Workflow task",
                        Detail =
                            "Configure Current tasks one by one (API/DT, Prompt LLM, Execute SQL, Iteration DataSet, binds). " +
                            "Follow agent-plan Current; do not skip ahead or re-Approve the trunk plan.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Named tasks are configured and validate cleanly (or user stopped).",
                        Kind = "trunk"
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Done",
                        Detail = "Construction complete; run, validate, or schedule as needed.",
                        OwnerSkillKey = "",
                        OwnerName = "",
                        DoneWhen = "User is satisfied.",
                        Kind = "finish"
                    }
                }
            };
            Renumber(plan);
            return plan;
        }

        /// <summary>Detailed plan Workflow Agent shows when it owns the live-import trunk.</summary>
        public static AgentPlan BuildWorkflowInternalLiveImportPlan(bool includeForms)
        {
            var plan = new AgentPlan
            {
                Title = "Live import via Workflow",
                Summary =
                    "Shell-first: create the Workflow + Import-type task tree first (types and names; setting ids may be empty). " +
                    "Then fill dependent leaves (Import Setting / API Setting / tables), bind them onto tasks, " +
                    "and only then add Forms / Search. Workflow Agent owns the trunk.",
                TemplateKey = TemplateWorkflowOwnedLiveImport,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Create Automation + placeholder tasks",
                        Detail =
                            "create_workflow (if needed) then add_task for the full Import/live tree " +
                            "(Composition + Import-type 66/76/71, and any named sibling tasks). " +
                            "Omit jsonImportSettingId / restApiDbImportSettingId until API/Import configuration is ready — bind later.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Workflow exists with Import-type task(s) named and typed (bindings may still be empty).",
                        Kind = "specialist"
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Fill Import / API Setting (mapping / staging)",
                        Detail =
                            "Configure provider/API, capture the live sample, create Import Setting, map and ensure tables " +
                            "in this Workflow chat using api_cfg_* / import_cfg_*; keep the returned settingParameterId for binding.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "settingParameterId + staging tables (or API setting) ready.",
                        Kind = "trunk"
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Bind settings + live FilePath + publish menu",
                        Detail =
                            "Bind settingParameterId / restApiDbImportSettingId on the scaffolded Import task(s); " +
                            "then mandatory FilePath gate for JSON/Excel (66/76): " +
                            "ask_user source type (server folder/file, URL, FTP folder/file, App File MGT folder/file) → " +
                            "pick App File/Folder or type path/URL → workflow_config_one_task filePath; " +
                            "API Import (71) skips FilePath. Platform auto-publishes Add To Main Menu under Workflow Automation.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Import task(s) bound (+ FilePath for 66/76); Workflow published under Workflow Automation menu.",
                        // Kind=trunk (NOT return): AdvanceAfterBranchReturn must LAND here after Import Setting returns.
                        // Kind=return was auto-skipped and jumped straight to Forms / App Builder.
                        Kind = "trunk"
                    }
                }
            };
            if (includeForms)
            {
                plan.Steps.Add(new AgentPlanStep
                {
                    Index = 3,
                    Title = "Forms / Search / Transaction leaves",
                    Detail =
                        "Hand off App Builder (or Search View) for Transaction / Form / Search on imported tables; return when done. " +
                        "Do not invent these leaves before the Workflow shell + bind steps.",
                    OwnerSkillKey = "app-builder",
                    OwnerName = "App Builder Agent",
                    DoneWhen = "Forms / Search ready on imported tables.",
                    Kind = "specialist"
                });
            }
            plan.Steps.Add(new AgentPlanStep
            {
                Index = plan.Steps.Count,
                Title = "Done",
                Detail = "Workflow owns live import; optional schedule / more tasks / validate as needed.",
                OwnerSkillKey = "",
                OwnerName = "",
                DoneWhen = "User is satisfied.",
                Kind = "finish"
            });
            Renumber(plan);
            return plan;
        }

        public static List<SpecialistHandoffCandidate> FilterShortlistToStep1(
            List<SpecialistHandoffCandidate> shortlist,
            AgentPlan plan)
        {
            var step1 = plan?.Step1Specialist;
            if (step1 == null || string.IsNullOrWhiteSpace(step1.OwnerSkillKey))
                return shortlist ?? new List<SpecialistHandoffCandidate>();
            var key = step1.OwnerSkillKey.Trim();
            var hit = (shortlist ?? new List<SpecialistHandoffCandidate>())
                .Where(c => c != null && string.Equals(c.SkillKey, key, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (hit.Count > 0) return hit;
            return new List<SpecialistHandoffCandidate>
            {
                new SpecialistHandoffCandidate
                {
                    SkillKey = key,
                    Name = string.IsNullOrWhiteSpace(step1.OwnerName) ? key : step1.OwnerName,
                    Description = step1.Detail ?? "",
                    Reason = step1.Detail ?? "Step 1 of the approved agent plan.",
                    Score = 95,
                    ModelScore = 95
                }
            };
        }

        public static string ToStepEventJson(AgentPlan plan)
        {
            return JsonConvert.SerializeObject(plan, new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore
            });
        }

        public static AgentPlan TryParse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonConvert.DeserializeObject<AgentPlan>(json);
            }
            catch
            {
                return null;
            }
        }

        public static bool IsApproveChoice(AgentAskUserResponse response)
        {
            if (response == null || response.Cancelled) return false;
            if (response.SelectedIds != null)
            {
                foreach (var id in response.SelectedIds)
                {
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    if (id.IndexOf("approve_agent_plan", StringComparison.OrdinalIgnoreCase) >= 0
                        || id.IndexOf("approve_trunk_plan", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (id.Equals("approve", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            var text = response.FreeText ?? "";
            return text.IndexOf("approve_agent_plan", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("approve_trunk_plan", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("approve plan", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// True when this chat already Persist'd an approved Workflow-owned agent plan
        /// (Steps UI Approve). Used to refuse a second ask_user plan card.
        /// </summary>
        public static bool SessionHasApprovedWorkflowAgentPlan(
            string chatSessionKey,
            string skillKey,
            int userId,
            int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || userId <= 0) return false;
            try
            {
                var sk = string.IsNullOrWhiteSpace(skillKey) ? WorkflowSkillKey : skillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    chatSessionKey.Trim(), sk, userId, dataSourceId);
                var plan = TryFindLatest(detail?.Messages);
                if (plan == null) return false;
                return IsWorkflowTrunkPlan(plan);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Latest agentPlan attached to any message in the General (caller) session.</summary>
        public static AgentPlan TryFindLatest(IEnumerable<JObject> messages)
        {
            AgentPlan latest = null;
            if (messages == null) return null;
            foreach (var m in messages)
            {
                if (m == null) continue;
                // Prefer agentPlan; keep reading legacy trunkPlan from older sessions.
                var token = m["agentPlan"] ?? m["AgentPlan"] ?? m["trunkPlan"] ?? m["TrunkPlan"];
                if (token == null || token.Type == JTokenType.Null) continue;
                try
                {
                    var plan = token.ToObject<AgentPlan>();
                    if (plan?.Steps != null && plan.Steps.Count > 0)
                    {
                        NormalizeSubStepsInPlace(plan);
                        latest = plan;
                    }
                }
                catch
                {
                    // ignore corrupt plan blobs
                }
            }
            return latest;
        }

        /// <summary>
        /// After a Specialist returns: advance past the completed specialist (+ following return node).
        /// </summary>
        /// <summary>
        /// How far a Path B Workflow has progressed through <see cref="TemplateWorkflowApiListLoopDetail"/> Steps.
        /// Returns the index the Current pointer should move TO (never decreases); null if not applicable.
        /// </summary>
        public static int? SuggestApiListLoopDetailCurrentIndex(
            AgentPlan plan,
            IReadOnlyList<AppProjectWorkFlowActionExDto> commands)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return null;
            if (!string.Equals(plan.TemplateKey, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase))
                return null;
            if (commands == null || commands.Count == 0) return null;

            // Scaffold completion is owned by AdvancePastScaffoldStep after create_workflow/add_task apply.
            // Do not leap past Scaffold just because some other/old Workflow on the host already has type-71 tasks.
            if (IsCurrentStepScaffold(plan))
                return null;

            var finishIdx = -1;
            var scaffoldIdx = -1;
            var listIdx = -1;
            var iterIdx = -1;
            var detailIdx = -1;
            // Legacy title matches (older sessions before Workflow-tree-first rename).
            var automateIdx = -1;
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var s = plan.Steps[i];
                if (s == null) continue;
                if (string.Equals(s.Kind, "finish", StringComparison.OrdinalIgnoreCase)
                    || ((s.Title ?? "").IndexOf("Done", StringComparison.OrdinalIgnoreCase) >= 0
                        && string.IsNullOrWhiteSpace(s.OwnerSkillKey)))
                    finishIdx = i;
                var title = (s.Title ?? "") + " " + (s.Detail ?? "") + " " + (s.TaskKey ?? "") + " " + (s.TaskName ?? "");
                if (title.IndexOf("Scaffold", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Create Automation", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("placeholder", StringComparison.OrdinalIgnoreCase) >= 0)
                    scaffoldIdx = i;
                if (title.IndexOf("import_list_ids", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Import all reference", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("ID / list", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("list API", StringComparison.OrdinalIgnoreCase) >= 0)
                    listIdx = i;
                if (title.IndexOf("iterate_each", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Iterate each", StringComparison.OrdinalIgnoreCase) >= 0
                    || (title.IndexOf("Iteration", StringComparison.OrdinalIgnoreCase) >= 0
                        && title.IndexOf("Configure task", StringComparison.OrdinalIgnoreCase) >= 0))
                    iterIdx = i;
                if (title.IndexOf("import_one_detail", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Import detail for one", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("detail API", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Prepare the detail", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Fill task: Import detail", StringComparison.OrdinalIgnoreCase) >= 0)
                    detailIdx = i;
                if (title.IndexOf("Automate", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("loop details", StringComparison.OrdinalIgnoreCase) >= 0)
                    automateIdx = i;
            }

            var type71Any = commands
                .Where(c => c != null
                            && c.ActionType == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType)
                .ToList();
            var type71Bound = type71Any
                .Where(c => c.ActionAttribute?.RestApiDbImportSettingId > 0)
                .ToList();

            var outsideLoopBound = type71Bound
                .Where(c => !WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                    commands, Convert.ToInt32(c.Id)))
                .ToList();
            var insideLoopBound = type71Bound
                .Where(c => WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                    commands, Convert.ToInt32(c.Id)))
                .ToList();
            var insideLoopAny = type71Any
                .Where(c => WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                    commands, Convert.ToInt32(c.Id)))
                .ToList();
            var hasIteration = commands.Any(c => c?.ActionAttribute?.IsBatchCommand == true);
            var detailKeyMapped = insideLoopBound.Any(WorkflowConfig.WorkflowValidator.UsesIterationKeyParam);

            // Last actionable work step (never treat Done as "work"). Used to prevent
            // freshly approved plans from leaping to Done just because an older Workflow
            // tree on the host already looks complete.
            var lastWorkIdx = -1;
            if (detailIdx >= 0) lastWorkIdx = detailIdx;
            else if (automateIdx >= 0) lastWorkIdx = automateIdx;
            else if (iterIdx >= 0) lastWorkIdx = iterIdx;
            else if (listIdx >= 0) lastWorkIdx = listIdx;
            else if (scaffoldIdx >= 0) lastWorkIdx = scaffoldIdx;
            if (lastWorkIdx < 0)
                lastWorkIdx = Math.Max(0, plan.Steps.Count - 2);

            int target;
            var treeLooksComplete = hasIteration && insideLoopBound.Count > 0 && detailKeyMapped
                                    && (outsideLoopBound.Count > 0 || type71Bound.Count >= 2);
            if (treeLooksComplete)
            {
                // Only mark Done when Current is already on/after the last work step.
                // Otherwise land on last work (or +1) so Approve → reconcile cannot no-op the plan.
                if (plan.CurrentStepIndex >= lastWorkIdx && finishIdx >= 0)
                    target = finishIdx;
                else
                    target = lastWorkIdx;
            }
            else if (outsideLoopBound.Count > 0 && !hasIteration)
            {
                // List bound but Iteration Main Loop (IsBatchCommand) still off — configure Loop FIRST.
                // Do NOT jump to detail Import Setting while the loop Composition is unconfigured.
                target = iterIdx >= 0
                    ? iterIdx
                    : (detailIdx >= 0 ? detailIdx : (listIdx >= 0 ? listIdx + 1 : plan.CurrentStepIndex));
            }
            else if (outsideLoopBound.Count > 0 && insideLoopBound.Count > 0 && !detailKeyMapped)
            {
                // Detail setting bound under loop but KEY map still missing → stay on detail fill
                target = detailIdx >= 0 ? detailIdx : (automateIdx >= 0 ? automateIdx : plan.CurrentStepIndex);
            }
            else if (outsideLoopBound.Count > 0 && (hasIteration || insideLoopAny.Count > 0))
            {
                // Iteration enabled + list bound → fill detail task (not Done)
                target = detailIdx >= 0
                    ? detailIdx
                    : (automateIdx >= 0 ? automateIdx : lastWorkIdx);
            }
            else if (outsideLoopBound.Count > 0)
            {
                // List import bound, no loop shell — next fill / legacy detail
                target = iterIdx >= 0
                    ? iterIdx
                    : (detailIdx >= 0 ? detailIdx : (listIdx >= 0 ? listIdx + 1 : plan.CurrentStepIndex));
            }
            else if (type71Any.Count > 0)
            {
                // Shell scaffolded (even unbound 71s) → fill list task
                target = listIdx >= 0
                    ? listIdx
                    : (scaffoldIdx >= 0 ? scaffoldIdx + 1 : Math.Max(1, plan.CurrentStepIndex));
            }
            else
                return null;

            if (target < 0) return null;
            if (target > plan.Steps.Count) target = plan.Steps.Count;

            // Never skip multiple steps in one reconcile (Approve + existing tree used to jump 0→Done).
            if (target > plan.CurrentStepIndex + 1)
                target = plan.CurrentStepIndex + 1;
            // And never land on Done unless Current already reached last work.
            if (finishIdx >= 0 && target >= finishIdx && plan.CurrentStepIndex < lastWorkIdx)
                target = Math.Min(plan.CurrentStepIndex + 1, lastWorkIdx);

            if (target <= plan.CurrentStepIndex) return null;
            return target;
        }

        /// <summary>Clone plan and move Current to <paramref name="newIndex"/> (forward only).</summary>
        public static AgentPlan AdvanceToStepIndex(AgentPlan plan, int newIndex)
        {
            if (plan?.Steps == null) return plan;
            var clone = Clone(plan);
            var cur = Math.Max(0, clone.CurrentStepIndex);
            if (newIndex <= cur) return clone;
            if (newIndex > clone.Steps.Count) newIndex = clone.Steps.Count;
            clone.CurrentStepIndex = newIndex;
            ResetSubStepForCurrent(clone);
            return clone;
        }

        public static bool IsApiListLoopDetailPlan(AgentPlan plan) =>
            plan != null
            && string.Equals(plan.TemplateKey, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// After Workflow bind + FilePath (+ publish): advance past the trunk bind step
        /// onto Forms (app-builder) or Done so the UI Current marker moves and handoff can fire.
        /// No-op for list→loop→detail plans — those advance via <see cref="SuggestApiListLoopDetailCurrentIndex"/>.
        /// Never advances Scaffold — an older host Workflow being "fully bound" must not mark shell Done.
        /// </summary>
        public static AgentPlan AdvancePastBindFilePathStep(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return plan;
            // List→loop→detail: do NOT bump Current past Automate just because Rest API settings are bound.
            if (IsApiListLoopDetailPlan(plan)) return plan;
            // Still on Scaffold: Import-bind reconcile of an existing WF must not skip create_workflow.
            if (IsCurrentStepScaffold(plan)) return plan;

            var clone = Clone(plan);
            NormalizeSubStepsInPlace(clone);
            var cur = Math.Max(0, clone.CurrentStepIndex);
            var match = -1;
            for (var i = cur; i < clone.Steps.Count; i++)
            {
                var s = clone.Steps[i];
                if (s == null) continue;
                if (IsScaffoldStep(s)) continue;
                if (!string.Equals(s.Kind, "trunk", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(s.OwnerSkillKey, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                var title = (s.Title ?? "") + " " + (s.Detail ?? "");
                if (title.IndexOf("FilePath", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Bind Import", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("publish menu", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("bind setting", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    match = i;
                    break;
                }
            }
            // Do NOT fall back to match=cur — that treated Scaffold / any Workflow trunk as bind-done
            // and marked Step 1 Done when an old Workflow (e.g. 2246) was already fully bound.
            if (match < 0) return clone;

            var next = match + 1;
            if (next > clone.Steps.Count) next = clone.Steps.Count;
            clone.CurrentStepIndex = next;
            ResetSubStepForCurrent(clone);
            return clone;
        }

        /// <summary>
        /// After scaffold tools succeed (create_workflow + placeholder add_task applied), move Current
        /// off the Scaffold step onto the next fill step.
        /// </summary>
        public static AgentPlan AdvancePastScaffoldStep(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return plan;
            if (!IsCurrentStepScaffold(plan)) return plan;
            var clone = Clone(plan);
            NormalizeSubStepsInPlace(clone);
            var next = Math.Max(0, clone.CurrentStepIndex) + 1;
            if (next > clone.Steps.Count) next = clone.Steps.Count;
            clone.CurrentStepIndex = next;
            ResetSubStepForCurrent(clone);
            return clone;
        }

        /// <summary>
        /// Deduplicate repeated subSteps (LLM often emits 2.1/2.2/2.3 twice) and cap count.
        /// Also collapses camelCase+PascalCase deserialize doubling when both arrays were stored.
        /// </summary>
        public static void NormalizeSubStepsInPlace(AgentPlan plan, int maxPerStep = 8)
        {
            if (plan?.Steps == null) return;
            if (maxPerStep < 1) maxPerStep = 8;
            foreach (var step in plan.Steps)
            {
                if (step?.SubSteps == null || step.SubSteps.Count == 0) continue;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var kept = new List<AgentPlanSubStep>();
                foreach (var sub in step.SubSteps)
                {
                    if (sub == null) continue;
                    var title = (sub.Title ?? "").Trim();
                    var detail = (sub.Detail ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(detail))
                        continue;
                    var key = title + "\n" + detail;
                    if (!seen.Add(key)) continue;
                    kept.Add(sub);
                    if (kept.Count >= maxPerStep) break;
                }
                for (var i = 0; i < kept.Count; i++)
                    kept[i].Index = i + 1;
                step.SubSteps = kept.Count > 0 ? kept : null;
            }
        }

        /// <summary>True when the current (or next) step is App Builder Forms.</summary>
        public static bool NextStepIsAppBuilderForms(AgentPlan plan)
        {
            var s = GetCurrentStep(plan);
            return s != null
                && string.Equals(s.OwnerSkillKey, "app-builder", StringComparison.OrdinalIgnoreCase);
        }

        public static AgentPlanStep GetCurrentStep(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return null;
            var cur = Math.Max(0, plan.CurrentStepIndex);
            if (cur >= plan.Steps.Count) return null;
            return plan.Steps[cur];
        }

        /// <summary>
        /// True when a step is the Workflow shell scaffold (create_workflow + placeholder tasks).
        /// Used to block Specialist Hand off until the Automation tree exists.
        /// </summary>
        public static bool IsScaffoldStep(AgentPlanStep s)
        {
            if (s == null) return false;
            // Fill/repair instructions may mention placeholders without creating a new shell.
            var title = (s.Title ?? "").Trim().ToLowerInvariant();
            if (Regex.IsMatch(title, @"^(configure|fill|bind|validate|publish|repair|attach)\b")
                && !Regex.IsMatch(title, @"\b(scaffold|shell)\b")) return false;
            var hay = ((s.Title ?? "") + " " + (s.Detail ?? "") + " " + (s.DoneWhen ?? "")).ToLowerInvariant();
            // "Bind settings on scaffolded tasks" is fill work, not a request to create the shell.
            return Regex.IsMatch(hay, @"\bscaffold\b")
                   || hay.IndexOf("create automation", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("placeholder", StringComparison.Ordinal) >= 0
                   || (hay.IndexOf("create_workflow", StringComparison.Ordinal) >= 0
                       && hay.IndexOf("add_task", StringComparison.Ordinal) >= 0)
                   || (hay.IndexOf("create workflow", StringComparison.Ordinal) >= 0
                       && hay.IndexOf("task", StringComparison.Ordinal) >= 0
                       && hay.IndexOf("tree", StringComparison.Ordinal) >= 0);
        }

        /// <summary>True when agent-plan Current is still the Workflow shell scaffold step.</summary>
        public static bool IsCurrentStepScaffold(AgentPlan plan) =>
            IsScaffoldStep(GetCurrentStep(plan));

        /// <summary>
        /// After moving Current to a new major step, point sub-focus at the first sub-step (or 0).
        /// </summary>
        public static void ResetSubStepForCurrent(AgentPlan plan)
        {
            if (plan == null) return;
            var cur = GetCurrentStep(plan);
            if (cur?.SubSteps == null || cur.SubSteps.Count == 0)
            {
                plan.CurrentSubStepIndex = 0;
                return;
            }
            var first = cur.SubSteps.FirstOrDefault(s => s != null);
            plan.CurrentSubStepIndex = first != null && first.Index > 0 ? first.Index : 1;
        }

        /// <summary>Human pointer for UI / tool echo: "Plan 2/6 · 2.1 Configure API".</summary>
        public static string FormatCurrentPointer(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return "";
            var total = plan.Steps.Count;
            var cur = Math.Max(0, plan.CurrentStepIndex);
            if (cur >= total)
                return "Plan Done (" + total + "/" + total + ")";
            var step = plan.Steps[cur];
            var title = string.IsNullOrWhiteSpace(step?.Title) ? ("Step " + (cur + 1)) : step.Title.Trim();
            var sb = new StringBuilder();
            sb.Append("Plan ").Append(cur + 1).Append('/').Append(total).Append(" · ").Append(title);
            if (step?.SubSteps != null && step.SubSteps.Count > 0 && plan.CurrentSubStepIndex > 0)
            {
                var sub = step.SubSteps.FirstOrDefault(s =>
                    s != null && s.Index == plan.CurrentSubStepIndex)
                    ?? step.SubSteps.FirstOrDefault(s => s != null);
                if (sub != null)
                {
                    var subTitle = string.IsNullOrWhiteSpace(sub.Title)
                        ? ("Sub-step " + sub.Index)
                        : sub.Title.Trim();
                    sb.Append(" · ").Append(cur + 1).Append('.').Append(sub.Index > 0 ? sub.Index : plan.CurrentSubStepIndex)
                        .Append(' ').Append(subTitle);
                }
            }
            return sb.ToString();
        }

        /// <summary>Load latest plan for a Workflow chat and test Scaffold Current.</summary>
        public static bool SessionCurrentIsScaffold(
            string chatSessionKey,
            string skillKey,
            int userId,
            int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || userId <= 0) return false;
            try
            {
                var skill = string.IsNullOrWhiteSpace(skillKey) ? WorkflowSkillKey : skillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    chatSessionKey.Trim(), skill, userId, dataSourceId);
                return IsCurrentStepScaffold(TryFindLatest(detail?.Messages));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Tools allowed while agent-plan Current is Scaffold. Everything else (API upsert, Import,
        /// Forms, inspecting an old Workflow) is blocked so Approve cannot drift into Reuse-vs-Create API.
        /// </summary>
        public static bool IsScaffoldPhaseToolAllowed(string toolName)
        {
            var n = (toolName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(n)) return false;
            if (n.Equals("workflow_plan_configuration", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("workflow_apply_configuration_plan", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("workflow_open", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("request_workflow_reload", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("ask_user", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("explore_platform", StringComparison.OrdinalIgnoreCase)) return true;
            // Read-only: root command id of an EXISTING child Workflow (attach_external). Writes stay blocked.
            if (n.Equals("workflow_get_tasks_hierarchy", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("workflow_list_workflows", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// Latest Workflow agent plan when agent-plan Current is Create Automation + placeholder tasks; otherwise null.
        /// </summary>
        public static AgentPlan TryGetScaffoldPlan(string chatSessionKey, string skillKey, int userId, int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(chatSessionKey) || userId <= 0) return null;
            try
            {
                var skill = string.IsNullOrWhiteSpace(skillKey) ? WorkflowSkillKey : skillKey.Trim();
                var key = chatSessionKey.Trim();
                var plan = TryFindLatest(AppGenericAgentSessionBL.LoadBySessionKey(key, skill, userId, dataSourceId)?.Messages);
                if (IsCurrentStepScaffold(plan)) return plan;

                // After workflow_open the chat moves to the editor key (workflow-config:{user}:{tid}:…).
                // The plan lives on the Workflow list chat: reuse it only when this editor is bound to the
                // Workflow that plan created (its shell id). Other editors stay unaffected.
                var listKey = WorkflowConfigConstants.MakeChatKey(userId, 0, "workflow:list");
                if (string.Equals(key, listKey, StringComparison.OrdinalIgnoreCase)) return null;
                var parts = key.Split(':');
                if (parts.Length < 3 || !int.TryParse(parts[2], out var boundTid) || boundTid <= 0) return null;
                var listPlan = TryFindLatest(AppGenericAgentSessionBL.LoadBySessionKey(listKey, skill, userId, dataSourceId)?.Messages);
                if (listPlan != null
                    && listPlan.ScaffoldWorkflowTransactionId == boundTid
                    && IsCurrentStepScaffold(listPlan))
                    return listPlan;
                return null;
            }
            catch
            {
                return null;
            }
        }

        public static string ScaffoldPhaseToolRefuseMessage(string toolName) =>
            "REFUSED: agent-plan Current is still Create Automation + placeholder tasks. "
            + "Do NOT call " + ((toolName ?? "").Trim()) + " yet — and do NOT ask Reuse vs Create API. "
            + "THIS TURN: workflow_plan_configuration (create_workflow + add_task / attach_external placeholders; omit setting ids) "
            + "then workflow_apply_configuration_plan / auto-apply, then workflow_open. "
            + "API / Import / Forms come only after the new Workflow task tree exists.";

        /// <summary>
        /// Why the plan pointer is moving — all pointer writes should go through
        /// <see cref="TrySyncPlanPointer"/> so AdvancePast* / reconcile / model advance share one path.
        /// </summary>
        public enum PlanSyncReason
        {
            ScaffoldApplied = 1,
            ImportBindComplete = 2,
            BranchReturn = 3,
            ListLoopReconcile = 4,
            ModelAdvance = 5,
            ClampPrematureDone = 6
        }

        /// <summary>Evidence for <see cref="TrySyncPlanPointer"/>.</summary>
        public sealed class PlanSyncEvidence
        {
            public IReadOnlyList<AppProjectWorkFlowActionExDto> Commands { get; set; }
            public string CompletedBranchSkillKey { get; set; }
            public int? ToStepIndex { get; set; }
            public bool BindStillNeeded { get; set; }
            /// <summary>When true, ModelAdvance may jump more than +1 (caller already validated evidence).</summary>
            public bool AllowMultiStepJump { get; set; }
        }

        /// <summary>
        /// Single write path for agent-plan Current. Returns false when nothing changed
        /// (or reconcile found no forward step). <paramref name="updated"/> is never null when plan was non-null —
        /// on no-op it is the original plan reference.
        /// </summary>
        public static bool TrySyncPlanPointer(
            AgentPlan plan,
            PlanSyncReason reason,
            PlanSyncEvidence evidence,
            out AgentPlan updated)
        {
            updated = plan;
            if (plan?.Steps == null || plan.Steps.Count == 0) return false;
            evidence ??= new PlanSyncEvidence();

            switch (reason)
            {
                case PlanSyncReason.ScaffoldApplied:
                {
                    var next = AdvancePastScaffoldStep(plan);
                    if (ReferenceEquals(next, plan)
                        || next.CurrentStepIndex == plan.CurrentStepIndex)
                        return false;
                    updated = next;
                    return true;
                }
                case PlanSyncReason.ImportBindComplete:
                {
                    var next = AdvancePastBindFilePathStep(plan);
                    if (ReferenceEquals(next, plan)
                        || next.CurrentStepIndex == plan.CurrentStepIndex)
                        return false;
                    updated = next;
                    return true;
                }
                case PlanSyncReason.BranchReturn:
                {
                    var next = AdvanceAfterBranchReturn(plan, evidence.CompletedBranchSkillKey);
                    if (next == null) return false;
                    if (next.CurrentStepIndex == plan.CurrentStepIndex
                        && next.CurrentSubStepIndex == plan.CurrentSubStepIndex)
                        return false;
                    updated = next;
                    return true;
                }
                case PlanSyncReason.ListLoopReconcile:
                {
                    var suggested = SuggestApiListLoopDetailCurrentIndex(plan, evidence.Commands);
                    if (suggested == null) return false;
                    var next = AdvanceToStepIndex(plan, suggested.Value);
                    if (next.CurrentStepIndex == plan.CurrentStepIndex) return false;
                    updated = next;
                    return true;
                }
                case PlanSyncReason.ModelAdvance:
                {
                    var cur = Math.Max(0, plan.CurrentStepIndex);
                    var target = evidence.ToStepIndex ?? (cur + 1);
                    if (target <= cur) return false;
                    if (target > plan.Steps.Count) target = plan.Steps.Count;
                    if (!evidence.AllowMultiStepJump && target > cur + 1)
                        target = cur + 1;
                    var next = AdvanceToStepIndex(plan, target);
                    if (next.CurrentStepIndex == plan.CurrentStepIndex) return false;
                    updated = next;
                    return true;
                }
                case PlanSyncReason.ClampPrematureDone:
                {
                    var next = ClampAwayFromPrematureDone(plan, evidence.BindStillNeeded);
                    if (ReferenceEquals(next, plan)
                        || next.CurrentStepIndex == plan.CurrentStepIndex)
                        return false;
                    updated = next;
                    return true;
                }
                default:
                    return false;
            }
        }

        /// <summary>
        /// If pointer landed on Done/finish but bind work remains, pull Current back onto
        /// the last Workflow-owned work step.
        /// </summary>
        public static AgentPlan ClampAwayFromPrematureDone(AgentPlan plan, bool bindStillNeeded)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0 || !bindStillNeeded)
                return plan;
            if (!IsPlanCompleteOrFinish(plan))
                return plan;

            var lastWork = -1;
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var s = plan.Steps[i];
                if (s == null) continue;
                if (string.Equals(s.Kind, "finish", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(s.OwnerSkillKey)
                    && ((s.Title ?? "").IndexOf("Done", StringComparison.OrdinalIgnoreCase) >= 0
                        || string.Equals(s.Kind, "done", StringComparison.OrdinalIgnoreCase)))
                    continue;
                lastWork = i;
            }
            if (lastWork < 0) return plan;
            if (Math.Max(0, plan.CurrentStepIndex) <= lastWork) return plan;
            var clone = Clone(plan) ?? plan;
            clone.CurrentStepIndex = lastWork;
            ResetSubStepForCurrent(clone);
            return clone;
        }

        /// <summary>
        /// Fill phase (approved plan, past Scaffold): when Current is Workflow-owned, allow
        /// Workflow / list-evidence / plan tools. When Current is a Specialist owner, trunk may
        /// only Hand off / advance / ask — not do leaf specialist work in-place.
        /// </summary>
        public static bool IsFillPhaseToolAllowed(string toolName, AgentPlan plan)
        {
            var n = (toolName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(n)) return false;

            // Always available during Fill.
            if (n.Equals("ask_user", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("explore_platform", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("agent_plan_advance", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("propose_specialist_handoff", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("approve_agent_plan", StringComparison.OrdinalIgnoreCase)) return false;

            if (plan == null || IsPlanCompleteOrFinish(plan))
                return true;

            if (IsCurrentStepScaffold(plan))
                return IsScaffoldPhaseToolAllowed(n);

            var cur = GetCurrentStep(plan);
            var owner = (cur?.OwnerSkillKey ?? "").Trim();
            var workflowOwned = string.IsNullOrWhiteSpace(owner)
                || string.Equals(owner, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(owner, "__general_agent__", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cur?.Kind, "trunk", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cur?.Kind, "return", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cur?.Kind, "finish", StringComparison.OrdinalIgnoreCase);

            if (!workflowOwned)
            {
                // Specialist Current on the trunk: Hand off or advance only.
                return false;
            }

            // Workflow-owned Current: Workflow + evidence tools (list/get), not Forms/Search leaf tools.
            if (n.StartsWith("workflow_", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("request_workflow_reload", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.StartsWith("api_cfg_", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.StartsWith("import_cfg_", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.StartsWith("schedule_", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("get_existing_transactions", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("open_transaction", StringComparison.OrdinalIgnoreCase)) return true;
            // Iteration DataSet fill and peer-Transaction commands (attach_external) are Workflow-owned steps.
            if (n.Equals("list_available_datasets", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("get_dataset_columns", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("upsert_dataset", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("upsert_command", StringComparison.OrdinalIgnoreCase)) return true;
            // Call API (59) executes a type-4 mapping owned by the command's transaction.
            // These are task configuration tools, including when the owner is the Workflow itself.
            if (n.Equals("get_data_transfers", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("get_data_transfer_detail", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("upsert_data_transfer", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("get_command_detail", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("find_fields", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.Equals("get_unit_fields", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string FillPhaseToolRefuseMessage(string toolName, AgentPlan plan)
        {
            var n = (toolName ?? "").Trim();
            var cur = GetCurrentStep(plan);
            var owner = (cur?.OwnerSkillKey ?? "").Trim();
            var title = string.IsNullOrWhiteSpace(cur?.Title) ? "Current" : cur.Title.Trim();
            if (!string.IsNullOrWhiteSpace(owner)
                && !string.Equals(owner, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(owner, "__general_agent__", StringComparison.OrdinalIgnoreCase))
            {
                return "REFUSED: agent-plan Current is '" + title + "' (owner=" + owner + "). "
                       + "Do NOT call " + n + " on the Workflow trunk. "
                       + "Decide from evidence: agent_plan_advance if already satisfied, else "
                       + "propose_specialist_handoff(targetSkillKey=" + owner + "). "
                       + "Do NOT re-Approve the trunk plan.";
            }
            return "REFUSED: Fill-phase tool gate blocked " + n + " while Current is '" + title + "'. "
                   + "Use Workflow / api_cfg_* / import_cfg_* / Data Transfer configuration tools, agent_plan_advance, or "
                   + "propose_specialist_handoff — not Forms/Search leaf tools before data tasks are done.";
        }

        /// <summary>True when Current is past the last step, or on a finish/Done marker with no owner.</summary>
        public static bool IsPlanCompleteOrFinish(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return true;
            var cur = Math.Max(0, plan.CurrentStepIndex);
            if (cur >= plan.Steps.Count) return true;
            var s = plan.Steps[cur];
            if (s == null) return true;
            if (string.Equals(s.Kind, "finish", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrWhiteSpace(s.OwnerSkillKey)
                && ((s.Title ?? "").IndexOf("Done", StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(s.Kind, "done", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        /// <summary>
        /// After bind: if Current is a specialist branch (not Workflow trunk work, not finish),
        /// return that skill for Hand off. App Builder is only one possible owner among many.
        /// </summary>
        public static bool TryGetOutgoingSpecialist(
            AgentPlan plan,
            out string skillKey,
            out AgentPlanStep step)
        {
            skillKey = null;
            step = GetCurrentStep(plan);
            if (step == null || IsPlanCompleteOrFinish(plan)) return false;
            var owner = (step.OwnerSkillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(owner)) return false;
            if (string.Equals(owner, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                return false;
            if (GeneralAgentConstants.IsGeneralAgentKey(owner)) return false;
            skillKey = owner;
            return true;
        }

        /// <summary>
        /// True when the trunk already advanced past the last step owned by <paramref name="skillKey"/>.
        /// Used to refuse empty re-handoff to a Specialist whose branch already returned.
        /// </summary>
        public static bool SpecialistBranchAlreadyCompleted(AgentPlan plan, string skillKey)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return false;
            var key = (skillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key)) return false;
            var last = -1;
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var s = plan.Steps[i];
                if (s == null) continue;
                if (!string.Equals(s.OwnerSkillKey, key, StringComparison.OrdinalIgnoreCase))
                    continue;
                last = i;
            }
            if (last < 0) return false;
            return Math.Max(0, plan.CurrentStepIndex) > last;
        }

        /// <summary>App Builder Forms branch already past Current — refuse empty re-handoff.</summary>
        public static bool AppBuilderFormsAlreadyCompleted(AgentPlan plan) =>
            SpecialistBranchAlreadyCompleted(plan, "app-builder");

        /// <summary>Short hint for refuse / NextStep: finish, hand off Current specialist, or Workflow work.</summary>
        public static string FormatPlanDrivenNextHint(AgentPlan plan)
        {
            if (IsPlanCompleteOrFinish(plan))
                return "Remaining agent plan is Done — summarize and finish unless the user asks for more.";
            if (TryGetOutgoingSpecialist(plan, out var skill, out var step))
            {
                var title = string.IsNullOrWhiteSpace(step?.Title) ? skill : step.Title.Trim();
                return "Next agent-plan step is '" + title + "' (owner=" + skill + "). "
                       + "Decide from THIS chat evidence: if already satisfied (e.g. user Reused Import Setting "
                       + "with parent API), call agent_plan_advance(reason=…). "
                       + "Only propose_specialist_handoff(targetSkillKey=" + skill
                       + ") if that Specialist work is still missing. Do not invent a different Specialist.";
            }
            var cur = GetCurrentStep(plan);
            if (cur != null
                && string.Equals(cur.OwnerSkillKey, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var title = string.IsNullOrWhiteSpace(cur.Title) ? "Workflow-owned step" : cur.Title.Trim();
                return "Next is Workflow-owned '" + title + "' — continue in this chat (schedule / more tasks / etc.).";
            }
            return "Follow the Remaining agent plan steps (plan-driven).";
        }

        public static AgentPlan AdvanceAfterBranchReturn(AgentPlan plan, string completedBranchSkillKey)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return plan;
            var clone = Clone(plan);
            var key = (completedBranchSkillKey ?? "").Trim();
            var start = Math.Max(0, clone.CurrentStepIndex);
            var match = -1;
            for (var i = start; i < clone.Steps.Count; i++)
            {
                var s = clone.Steps[i];
                if (!string.Equals(s.Kind, "specialist", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(key)
                    || string.Equals(s.OwnerSkillKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    match = i;
                    break;
                }
            }
            if (match < 0)
            {
                // Already past this branch — keep pointer; still skip a pending return after current
                match = start - 1;
            }

            var next = match + 1;
            // Skip only passive "resume caller" markers (General Agent return).
            // Do NOT skip Workflow-owned trunk work disguised as Kind=return (bind setting + FilePath).
            if (next < clone.Steps.Count
                && string.Equals(clone.Steps[next].Kind, "return", StringComparison.OrdinalIgnoreCase)
                && IsPassiveReturnMarker(clone.Steps[next]))
                next++;
            if (next > clone.Steps.Count) next = clone.Steps.Count;
            clone.CurrentStepIndex = next;
            ResetSubStepForCurrent(clone);
            return clone;
        }

        /// <summary>
        /// True for "Return to General Agent" style markers that have no trunk work of their own.
        /// False when Workflow (or another specialist) must still execute bind/FilePath/etc. on that step.
        /// </summary>
        static bool IsPassiveReturnMarker(AgentPlanStep step)
        {
            if (step == null) return true;
            var hay = ((step.Title ?? "") + " " + (step.Detail ?? "")).Trim();
            // Bind / FilePath / live-import trunk work must never be skipped after Import Return
            // even when Kind=return and OwnerSkillKey was left empty by the LLM planner.
            if (hay.IndexOf("FilePath", StringComparison.OrdinalIgnoreCase) >= 0
                || hay.IndexOf("bind", StringComparison.OrdinalIgnoreCase) >= 0
                || hay.IndexOf("Import Setting", StringComparison.OrdinalIgnoreCase) >= 0
                || hay.IndexOf("publish menu", StringComparison.OrdinalIgnoreCase) >= 0
                || hay.IndexOf("restApiDbImportSettingId", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            var owner = (step.OwnerSkillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(owner)) return true;
            if (string.Equals(owner, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(owner, ImportSkillKey, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(owner, "app-builder", StringComparison.OrdinalIgnoreCase))
                return false;
            return GeneralAgentConstants.IsGeneralAgentKey(owner);
        }

        public static string FormatRemaining(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return "";
            var sb = new StringBuilder();
            var pointer = FormatCurrentPointer(plan);
            if (!string.IsNullOrWhiteSpace(pointer))
                sb.AppendLine("Current: " + pointer);
            sb.AppendLine("Remaining agent plan (" + (string.IsNullOrWhiteSpace(plan.Title) ? "Plan" : plan.Title.Trim()) + "):");
            var cur = Math.Max(0, plan.CurrentStepIndex);
            if (cur >= plan.Steps.Count)
            {
                sb.AppendLine("- (all steps complete — finish unless the user asks for more)");
                return sb.ToString().TrimEnd();
            }
            for (var i = cur; i < plan.Steps.Count; i++)
            {
                var s = plan.Steps[i];
                var label = string.IsNullOrWhiteSpace(s.Title) ? ("Step " + (i + 1)) : s.Title.Trim();
                var owner = string.IsNullOrWhiteSpace(s.OwnerName) ? s.OwnerSkillKey : s.OwnerName;
                sb.Append(i == cur ? "- ▶ " : "- ").Append(label);
                if (!string.IsNullOrWhiteSpace(s.WorkflowKey) || !string.IsNullOrWhiteSpace(s.WorkflowName))
                    sb.Append(" {WF: ")
                        .Append(string.IsNullOrWhiteSpace(s.WorkflowName) ? s.WorkflowKey.Trim() : s.WorkflowName.Trim())
                        .Append('}');
                if (!string.IsNullOrWhiteSpace(s.TaskName))
                    sb.Append(" (Workflow task: ").Append(s.TaskName.Trim()).Append(")");
                if (!string.IsNullOrWhiteSpace(s.RepeatFor))
                    sb.Append(" ×").Append(s.RepeatFor.Trim());
                if (!string.IsNullOrWhiteSpace(owner))
                    sb.Append(" — ").Append(owner.Trim());
                if (!string.IsNullOrWhiteSpace(s.Kind))
                    sb.Append(" [").Append(s.Kind.Trim()).Append("]");
                sb.AppendLine();
                if (s.SubSteps != null && s.SubSteps.Count > 0 && i == cur)
                {
                    foreach (var sub in s.SubSteps)
                    {
                        if (sub == null) continue;
                        var subLabel = string.IsNullOrWhiteSpace(sub.Title)
                            ? ("Sub-step " + sub.Index)
                            : sub.Title.Trim();
                        var onSub = plan.CurrentSubStepIndex > 0 && sub.Index == plan.CurrentSubStepIndex;
                        sb.Append(onSub ? "    · ▶ " : "    · ").Append(i + 1).Append('.').Append(sub.Index)
                            .Append(" ").Append(subLabel).AppendLine();
                    }
                }
            }
            return sb.ToString().TrimEnd();
        }

        public static AgentPlan Clone(AgentPlan plan)
        {
            if (plan == null) return null;
            try
            {
                var clone = JsonConvert.DeserializeObject<AgentPlan>(JsonConvert.SerializeObject(plan));
                NormalizeSubStepsInPlace(clone);
                return clone;
            }
            catch
            {
                return plan;
            }
        }

        /// <summary>
        /// Generic Agent entry plan: hand off to Workflow; Workflow lists/executes the detailed steps.
        /// </summary>
        private static AgentPlan BuildWorkflowOwnedLiveImportPlan(bool includeForms)
        {
            return new AgentPlan
            {
                Title = "Live import — Workflow owns the trunk",
                Summary =
                    "Import Setting = mapping + staging only. Live JSON/Excel/API data is imported by Workflow Import-type tasks. " +
                    "Hand off to Workflow Agent; it will plan and run Import Setting as a branch, then Forms if needed.",
                TemplateKey = TemplateWorkflowOwnedLiveImport,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Workflow Builder Agent (trunk owner)",
                        Detail = includeForms
                            ? "Plans: Workflow + Import task → Import Setting branch → bind live import → Forms → done."
                            : "Plans: Workflow + Import task → Import Setting branch → bind live import → done.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Workflow Builder Agent finishes the live-import trunk (or returns remaining work).",
                        Kind = "specialist"
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Done (on Workflow)",
                        Detail = "Detailed steps are listed and executed inside the Workflow Agent chat.",
                        OwnerSkillKey = "",
                        OwnerName = "",
                        DoneWhen = "User is satisfied.",
                        Kind = "finish"
                    }
                }
            };
        }

        private static AgentPlan BuildImportThenFormsPlan()
        {
            var plan = new AgentPlan
            {
                Title = "Import Setting, then manage on forms",
                Summary =
                    "Configure Import Setting (mapping + staging) first, return here, then build Forms. " +
                    "Note: bulk/live loads still belong on Workflow Import tasks — say so if you need a scheduled/live pipeline.",
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Import Setting",
                        Detail = "Sample JSON → mapping → synchronize staging tables → optional small test import / preview.",
                        OwnerSkillKey = ImportSkillKey,
                        OwnerName = "Import Setting Configurator Agent",
                        DoneWhen = "Staging tables ready (and sample import if you choose).",
                        Kind = "specialist"
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Return to General Agent",
                        Detail = "Bring back settingParameterId and table names; resume this plan.",
                        OwnerSkillKey = GeneralAgentConstants.SkillKey,
                        OwnerName = "General Agent",
                        DoneWhen = "Caller chat resumes with Import outcomes.",
                        Kind = "return"
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Forms to view & manage data",
                        Detail = "Transaction / Form / Search so you can view, manage, and manipulate imported data.",
                        OwnerSkillKey = "app-builder",
                        OwnerName = "App Builder Agent",
                        DoneWhen = "Forms ready on the imported tables.",
                        Kind = "specialist"
                    },
                    new AgentPlanStep
                    {
                        Index = 3,
                        Title = "Done",
                        Detail = "Optional later: Workflow live/scheduled import — ask to continue.",
                        OwnerSkillKey = "",
                        OwnerName = "",
                        DoneWhen = "User is satisfied or asks for another branch.",
                        Kind = "finish"
                    }
                }
            };
            return plan;
        }

        private static AgentPlan BuildImportThenWorkflowPlan()
        {
            // Prefer Workflow-owned trunk (Import is a branch under Workflow).
            return BuildWorkflowOwnedLiveImportPlan(includeForms: false);
        }

        /// <summary>Normalized hay: loop/iteration rows + call/attach existing child Workflow.</summary>
        private static bool IsLoopCallChildWorkflow(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return false;

            var hasLoop =
                hay.IndexOf("loop", StringComparison.Ordinal) >= 0
                || hay.IndexOf("iteration", StringComparison.Ordinal) >= 0
                || hay.IndexOf("each row", StringComparison.Ordinal) >= 0
                || hay.IndexOf("each entity", StringComparison.Ordinal) >= 0
                || hay.IndexOf("for each", StringComparison.Ordinal) >= 0
                || hay.IndexOf("every row", StringComparison.Ordinal) >= 0;

            var hasChildCall =
                hay.IndexOf("child workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("call child", StringComparison.Ordinal) >= 0
                || hay.IndexOf("external workflow", StringComparison.Ordinal) >= 0
                // attach_external also calls ordinary transaction commands. A Workflow
                // elsewhere in the request does not make that command a child Workflow.
                || Regex.IsMatch(hay,
                    @"\b(?:call|invoke|run|attach_external|attach\s+external)\s+(?:(?:the|an?|existing)\s+)*(?:workflow|automation)\b");

            if (!hasLoop || !hasChildCall) return false;

            // Construction or Workflow context (avoid pure "explain loop" questions).
            return HasWorkflowSignal(hay)
                   || hay.IndexOf("create", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("build", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("new ", StringComparison.Ordinal) >= 0;
        }

        private static bool IsWorkflowOwnedLiveImport(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return false;

            var hasSampleOrStructure =
                hay.IndexOf("sample", StringComparison.Ordinal) >= 0
                || hay.IndexOf("json", StringComparison.Ordinal) >= 0
                || hay.IndexOf("excel", StringComparison.Ordinal) >= 0
                || hay.IndexOf(".xlsx", StringComparison.Ordinal) >= 0
                || hay.IndexOf("same json structure", StringComparison.Ordinal) >= 0
                || hay.IndexOf("json structure", StringComparison.Ordinal) >= 0;

            var hasLiveOrWorkflowImport =
                HasWorkflowSignal(hay)
                || hay.IndexOf("live data", StringComparison.Ordinal) >= 0
                || hay.IndexOf("live import", StringComparison.Ordinal) >= 0
                || hay.IndexOf("production data", StringComparison.Ordinal) >= 0
                || hay.IndexOf("bulk import", StringComparison.Ordinal) >= 0
                || hay.IndexOf("import live", StringComparison.Ordinal) >= 0
                || hay.IndexOf("configured workflow", StringComparison.Ordinal) >= 0;

            var hasImportIntent =
                HasImportSignal(hay)
                || hay.IndexOf(" import ", StringComparison.Ordinal) >= 0
                || hay.StartsWith("import ", StringComparison.Ordinal)
                || hay.IndexOf("imported", StringComparison.Ordinal) >= 0
                || hay.IndexOf("configurations based on this sample", StringComparison.Ordinal) >= 0
                || hay.IndexOf("necessary configurations", StringComparison.Ordinal) >= 0;

            // Explicit: workflow + import (forms optional)
            if (HasWorkflowSignal(hay) && hasImportIntent) return true;
            // Sample/structure + live/bulk load intent → Workflow owns live path
            if (hasSampleOrStructure && hasLiveOrWorkflowImport && hasImportIntent) return true;
            return false;
        }

        /// <summary>
        /// List/all-IDs API + get-one-by-id API (or equivalent wording). Normalized hay (lowercase, no punctuation).
        /// </summary>
        private static bool IsApiListLoopDetailImport(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return false;

            var hasImport =
                hay.IndexOf("import", StringComparison.Ordinal) >= 0
                || hay.IndexOf("load all", StringComparison.Ordinal) >= 0
                || hay.IndexOf("pull all", StringComparison.Ordinal) >= 0;
            if (!hasImport) return false;

            var hasApi =
                hay.IndexOf(" api", StringComparison.Ordinal) >= 0
                || hay.StartsWith("api ", StringComparison.Ordinal)
                || hay.IndexOf("apis", StringComparison.Ordinal) >= 0
                || hay.IndexOf("http", StringComparison.Ordinal) >= 0
                || hay.IndexOf("webapi", StringComparison.Ordinal) >= 0
                || hay.IndexOf("rest ", StringComparison.Ordinal) >= 0
                || hay.IndexOf("localhost", StringComparison.Ordinal) >= 0;
            if (!hasApi) return false;

            var hasList =
                hay.IndexOf("getall", StringComparison.Ordinal) >= 0
                || hay.IndexOf("get all", StringComparison.Ordinal) >= 0
                || hay.IndexOf("list all", StringComparison.Ordinal) >= 0
                || hay.IndexOf("all reference", StringComparison.Ordinal) >= 0
                || hay.IndexOf("all id", StringComparison.Ordinal) >= 0
                || hay.IndexOf("all ids", StringComparison.Ordinal) >= 0
                || hay.IndexOf("referenceids", StringComparison.Ordinal) >= 0
                || hay.IndexOf("reference ids", StringComparison.Ordinal) >= 0
                || (hay.IndexOf("list", StringComparison.Ordinal) >= 0
                    && (hay.IndexOf("id", StringComparison.Ordinal) >= 0
                        || hay.IndexOf("reference", StringComparison.Ordinal) >= 0));

            var hasDetail =
                hay.IndexOf("getdetail", StringComparison.Ordinal) >= 0
                || hay.IndexOf("get detail", StringComparison.Ordinal) >= 0
                || hay.IndexOf("get one", StringComparison.Ordinal) >= 0
                || hay.IndexOf("getmaterial", StringComparison.Ordinal) >= 0
                || hay.IndexOf("by its", StringComparison.Ordinal) >= 0
                || hay.IndexOf("by id", StringComparison.Ordinal) >= 0
                || hay.IndexOf("by reference", StringComparison.Ordinal) >= 0
                || hay.IndexOf("referenceid", StringComparison.Ordinal) >= 0
                || hay.IndexOf("reference id", StringComparison.Ordinal) >= 0
                || hay.IndexOf("details data", StringComparison.Ordinal) >= 0
                || hay.IndexOf("product details", StringComparison.Ordinal) >= 0
                || hay.IndexOf("one material", StringComparison.Ordinal) >= 0
                || hay.IndexOf("each id", StringComparison.Ordinal) >= 0
                || hay.IndexOf("each reference", StringComparison.Ordinal) >= 0
                || hay.IndexOf("loop", StringComparison.Ordinal) >= 0;

            // Two API endpoints (hay is Normalize'd — no "://"; count http / webapi / localhost).
            var httpHits = Regex.Matches(hay, @"\bhttp\b").Count;
            var webApiHits = Regex.Matches(hay, @"\bwebapi\b").Count;
            var twoApis =
                httpHits >= 2
                || webApiHits >= 2
                || (hay.IndexOf(" 1 ", StringComparison.Ordinal) >= 0
                    && hay.IndexOf(" 2 ", StringComparison.Ordinal) >= 0
                    && hay.IndexOf("api", StringComparison.Ordinal) >= 0);

            return (hasList && hasDetail) || (twoApis && (hasList || hasDetail));
        }

        private static async Task<AgentPlan> TryBuildWithLlmAsync(
            string userMessage,
            List<JObject> chatHistory,
            List<SpecialistHandoffCandidate> shortlist,
            Kernel kernel,
            CancellationToken ct)
        {
            if (kernel == null) return null;
            try
            {
                var chat = kernel.GetRequiredService<IChatCompletionService>();
                var prompt = new ChatHistory();
                prompt.AddSystemMessage(
                    "You write a short agent plan for a General Agent before Specialist hand-off. " +
                    "Return ONLY JSON: {\"title\":\"\",\"summary\":\"\",\"steps\":[{\"title\":\"\",\"detail\":\"\"," +
                    "\"ownerSkillKey\":\"app-import-configurator|app-builder|app-workflow-configurator|app-api-configurator|__general_agent__|empty\"," +
                    "\"ownerName\":\"\",\"doneWhen\":\"\",\"kind\":\"specialist|return|finish\"}]}. " +
                    "2-4 steps. First actionable specialist step first. Include a return-to-General step between specialist branches. " +
                    "RULE: sample/structure + live/production/bulk import (or explicit workflow to import live data) → " +
                    "FIRST specialist must be app-workflow-configurator (trunk). Import Setting is a later branch for mapping/staging only; " +
                    "live loads use Workflow Import-type tasks. Forms (app-builder) come after if asked. " +
                    "Do not invent specialists not listed. Prefer known keys: app-import-configurator, app-builder, " +
                    "app-workflow-configurator, app-api-configurator, __general_agent__.");
                var allowed = string.Join(", ",
                    (shortlist ?? new List<SpecialistHandoffCandidate>()).Select(c => c.SkillKey + " (" + c.Name + ")"));
                prompt.AddUserMessage(
                    "Allowed specialists: " + (string.IsNullOrWhiteSpace(allowed) ? "(catalog defaults)" : allowed) +
                    "\n\nUser request:\n" + (userMessage ?? "") +
                    "\n\nRecent chat:\n" + RecentPlain(chatHistory, 4));
                var raw = await chat.GetChatMessageContentAsync(prompt, cancellationToken: ct).ConfigureAwait(false);
                return ParseLlmPlan(raw?.Content);
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Agent plan LLM failed");
                return null;
            }
        }

        private static AgentPlan ParseLlmPlan(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var raw = text.Trim();
            var fence = Regex.Match(raw, @"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase);
            if (fence.Success) raw = fence.Groups[1].Value.Trim();
            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try
            {
                var obj = JObject.Parse(raw.Substring(start, end - start + 1));
                var plan = new AgentPlan
                {
                    Title = (obj.Value<string>("title") ?? "Proposed plan").Trim(),
                    Summary = (obj.Value<string>("summary") ?? "").Trim(),
                    CurrentStepIndex = 0
                };
                var arr = obj["steps"] as JArray;
                if (arr == null) return null;
                var i = 0;
                foreach (var t in arr.OfType<JObject>())
                {
                    var kind = (t.Value<string>("kind") ?? "specialist").Trim().ToLowerInvariant();
                    if (kind != "specialist" && kind != "return" && kind != "finish")
                        kind = "specialist";
                    plan.Steps.Add(new AgentPlanStep
                    {
                        Index = i++,
                        Title = (t.Value<string>("title") ?? "").Trim(),
                        Detail = (t.Value<string>("detail") ?? "").Trim(),
                        OwnerSkillKey = (t.Value<string>("ownerSkillKey") ?? "").Trim(),
                        OwnerName = (t.Value<string>("ownerName") ?? "").Trim(),
                        DoneWhen = (t.Value<string>("doneWhen") ?? "").Trim(),
                        Kind = kind
                    });
                }
                Renumber(plan);
                return plan.Steps.Count >= 2 ? plan : null;
            }
            catch
            {
                return null;
            }
        }

        private static void Renumber(AgentPlan plan)
        {
            if (plan?.Steps == null) return;
            for (var i = 0; i < plan.Steps.Count; i++)
                plan.Steps[i].Index = i;
        }

        private static bool IsImportThenForms(string hay) =>
            HasImportSignal(hay) && HasFormsSignal(hay);

        private static bool IsImportThenWorkflow(string hay) =>
            HasImportSignal(hay) && HasWorkflowSignal(hay) && !HasFormsSignal(hay);

        private static bool HasImportSignal(string hay) =>
            hay.IndexOf("import setting", StringComparison.Ordinal) >= 0
            || hay.IndexOf("staging table", StringComparison.Ordinal) >= 0
            || ((hay.IndexOf(" import ", StringComparison.Ordinal) >= 0
                    || hay.StartsWith("import ", StringComparison.Ordinal)
                    || hay.IndexOf("imported", StringComparison.Ordinal) >= 0)
                && (hay.IndexOf("json", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("excel", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("sample", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("live data", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("api", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("http", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("webapi", StringComparison.Ordinal) >= 0));

        private static bool HasFormsSignal(string hay) =>
            hay.IndexOf(" form ", StringComparison.Ordinal) >= 0
            || hay.IndexOf("forms", StringComparison.Ordinal) >= 0
            || hay.IndexOf("transaction", StringComparison.Ordinal) >= 0
            || hay.IndexOf("search view", StringComparison.Ordinal) >= 0
            || ((hay.IndexOf("view", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("manage", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("manipulate", StringComparison.Ordinal) >= 0)
                && hay.IndexOf("import", StringComparison.Ordinal) >= 0);

        private static bool HasWorkflowSignal(string hay) =>
            hay.IndexOf("workflow", StringComparison.Ordinal) >= 0
            || hay.IndexOf("schedule", StringComparison.Ordinal) >= 0
            || hay.IndexOf("batch job", StringComparison.Ordinal) >= 0;

        private static bool HasApiProviderSignal(string hay) =>
            hay.IndexOf("openapi", StringComparison.Ordinal) >= 0
            || hay.IndexOf("api provider", StringComparison.Ordinal) >= 0
            || hay.IndexOf("swagger", StringComparison.Ordinal) >= 0;

        private static string Normalize(string text)
        {
            var s = Regex.Replace((text ?? "").ToLowerInvariant(), @"[^a-z0-9\u4e00-\u9fff]+", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        private static string RecentPlain(List<JObject> chatHistory, int take)
        {
            if (chatHistory == null || chatHistory.Count == 0) return "";
            return string.Join(" ", chatHistory
                .Skip(Math.Max(0, chatHistory.Count - Math.Max(1, take)))
                .Select(m =>
                {
                    if (m == null) return "";
                    var c = m["content"];
                    if (c == null || c.Type == JTokenType.Null) return "";
                    if (c.Type == JTokenType.String) return c.ToString();
                    return c.ToString();
                }));
        }
    }
}
