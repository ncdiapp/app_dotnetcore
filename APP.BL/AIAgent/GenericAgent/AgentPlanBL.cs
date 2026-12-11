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
    internal sealed class AgentPlanStep
    {
        public int Index { get; set; }
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        /// <summary>Specialist SkillKey, __general_agent__, or empty for passive steps (return/finish).</summary>
        public string OwnerSkillKey { get; set; } = "";
        public string OwnerName { get; set; } = "";
        public string DoneWhen { get; set; } = "";
        /// <summary>return | specialist | finish</summary>
        public string Kind { get; set; } = "specialist";
    }

    internal sealed class AgentPlan
    {
        public string Title { get; set; } = "Plan";
        public string Summary { get; set; } = "";
        public int CurrentStepIndex { get; set; }
        /// <summary>e.g. workflow_owned_live_import — drives routing / plan-gate rules.</summary>
        public string TemplateKey { get; set; } = "";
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
                || string.Equals(plan.TemplateKey, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase))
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
        public static AgentPlan BuildWorkflowApiListLoopDetailPlan(bool includeForms)
        {
            var plan = new AgentPlan
            {
                Title = "Import via list → loop → detail",
                Summary =
                    "Connect the APIs, load the ID list into its own tables, prepare detail import, " +
                    "then automate: load all IDs and for each ID load full details. " +
                    "Screens to browse data are optional at the end.",
                TemplateKey = TemplateWorkflowApiListLoopDetail,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Connect APIs (and access token)",
                        Detail =
                            "Register the provider and each API the user named (shared header token when required). " +
                            "Capture a sample response for every API.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Provider + APIs saved with samples (and required headers).",
                        Kind = "trunk"
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Import the ID / list API into its own tables",
                        Detail =
                            "Create an Import Setting for the list/all-IDs API, sync uniquely named staging tables " +
                            "(named from that API — not a shared RootObject table), and test import once.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "List Import Setting + unique staging tables + successful test import.",
                        Kind = "trunk"
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Prepare the detail API import",
                        Detail =
                            "Create an Import Setting for the get-one-by-id API, sync its own uniquely named tables, " +
                            "and test import with one sample id.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Detail Import Setting + unique staging tables + successful sample import.",
                        Kind = "trunk"
                    },
                    new AgentPlanStep
                    {
                        Index = 3,
                        Title = "Automate: load all IDs, then loop details",
                        Detail =
                            "Build the Workflow: first task loads all IDs; then an Iteration loop walks each ID; " +
                            "inside the loop, the detail import runs with that ID as the API parameter. " +
                            "Confirm the application name with the user if unclear.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Workflow has list import → Iteration on the ID column → detail import mapped to the loop key.",
                        Kind = "trunk"
                    }
                }
            };
            if (includeForms)
            {
                plan.Steps.Add(new AgentPlanStep
                {
                    Index = 4,
                    Title = "Screens to browse imported data",
                    Detail = "Optional: hand off App Builder for Transaction / Form / Search on the imported tables.",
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
                Detail = "List→loop→detail automation is configured; run or schedule as needed.",
                OwnerSkillKey = "",
                OwnerName = "",
                DoneWhen = "User is satisfied.",
                Kind = "finish"
            });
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
                    "Import Setting configures mapping + staging tables only. " +
                    "Live JSON / Excel / API loads run through Workflow Import-type tasks. " +
                    "This Workflow Agent owns the trunk.",
                TemplateKey = TemplateWorkflowOwnedLiveImport,
                CurrentStepIndex = 0,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Index = 0,
                        Title = "Create / open Workflow + Import task",
                        Detail = "Add an Import-type task (JSON 66 / Excel 76 / API 71) for live loads.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Workflow shell + Import task exist.",
                        Kind = "specialist"
                    },
                    new AgentPlanStep
                    {
                        Index = 1,
                        Title = "Import Setting (mapping / staging)",
                        Detail = "Hand off to Import Setting Configurator for sample → mapping → ensure tables; then return here.",
                        OwnerSkillKey = ImportSkillKey,
                        OwnerName = "Import Setting Configurator Agent",
                        DoneWhen = "settingParameterId + staging tables ready.",
                        Kind = "specialist"
                    },
                    new AgentPlanStep
                    {
                        Index = 2,
                        Title = "Bind Import Setting + live FilePath + publish menu",
                        Detail = "Bind settingParameterId on the Import task; then mandatory FilePath gate: " +
                            "ask_user source type (server folder/file, URL, FTP folder/file, App File MGT folder/file) → " +
                            "pick App File/Folder or type path/URL → workflow_config_one_task filePath; " +
                            "platform auto-publishes Add To Main Menu under Workflow Automation.",
                        OwnerSkillKey = WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        DoneWhen = "Import task bound + FilePath set; Workflow published under Workflow Automation menu.",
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
                    Title = "Forms to view & manage data",
                    Detail = "Hand off App Builder for Transaction / Form / Search; return when done.",
                    OwnerSkillKey = "app-builder",
                    OwnerName = "App Builder Agent",
                    DoneWhen = "Forms ready on imported tables.",
                    Kind = "specialist"
                });
            }
            plan.Steps.Add(new AgentPlanStep
            {
                Index = plan.Steps.Count,
                Title = "Done",
                Detail = "Workflow owns live import; optional schedule / more tasks as needed.",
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
                return string.Equals(plan.TemplateKey, TemplateWorkflowOwnedLiveImport, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(plan.TemplateKey, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase);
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
                        latest = plan;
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

            var finishIdx = -1;
            var automateIdx = -1;
            var detailIdx = -1;
            var listIdx = -1;
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var s = plan.Steps[i];
                if (s == null) continue;
                if (string.Equals(s.Kind, "finish", StringComparison.OrdinalIgnoreCase)
                    || ((s.Title ?? "").IndexOf("Done", StringComparison.OrdinalIgnoreCase) >= 0
                        && string.IsNullOrWhiteSpace(s.OwnerSkillKey)))
                    finishIdx = i;
                var title = (s.Title ?? "") + " " + (s.Detail ?? "");
                if (title.IndexOf("Automate", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("loop details", StringComparison.OrdinalIgnoreCase) >= 0)
                    automateIdx = i;
                if (title.IndexOf("detail API", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Prepare the detail", StringComparison.OrdinalIgnoreCase) >= 0)
                    detailIdx = i;
                if (title.IndexOf("ID / list", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("list API", StringComparison.OrdinalIgnoreCase) >= 0)
                    listIdx = i;
            }

            var type71 = commands
                .Where(c => c != null
                            && c.ActionType == WorkflowConfig.WorkflowContractCatalog.RestApiImportActionType
                            && c.ActionAttribute?.RestApiDbImportSettingId > 0)
                .ToList();
            if (type71.Count == 0) return null;

            var outsideLoop = type71
                .Where(c => !WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                    commands, Convert.ToInt32(c.Id)))
                .ToList();
            var insideLoop = type71
                .Where(c => WorkflowConfig.WorkflowValidator.IsUnderIterationMainLoop(
                    commands, Convert.ToInt32(c.Id)))
                .ToList();
            var hasIteration = commands.Any(c => c?.ActionAttribute?.IsBatchCommand == true);
            var detailKeyMapped = insideLoop.Any(WorkflowConfig.WorkflowValidator.UsesIterationKeyParam);

            int target;
            if (hasIteration && insideLoop.Count > 0 && detailKeyMapped
                && (outsideLoop.Count > 0 || type71.Count >= 2))
            {
                // List + Iteration + detail KEY map → Done
                target = finishIdx >= 0 ? finishIdx : plan.Steps.Count;
            }
            else if (outsideLoop.Count > 0 && insideLoop.Count > 0)
            {
                // Detail Import Setting exists under loop — Automate step is Current (or Done if no automate step)
                target = automateIdx >= 0 ? automateIdx : (finishIdx >= 0 ? finishIdx : plan.Steps.Count - 1);
            }
            else if (outsideLoop.Count > 0)
            {
                // List import ready → Prepare detail is Current
                target = detailIdx >= 0 ? detailIdx : (listIdx >= 0 ? listIdx + 1 : plan.CurrentStepIndex);
            }
            else if (insideLoop.Count > 0 && detailKeyMapped)
            {
                target = automateIdx >= 0 ? automateIdx : (finishIdx >= 0 ? finishIdx : plan.CurrentStepIndex);
            }
            else
                return null;

            if (target < 0) return null;
            if (target > plan.Steps.Count) target = plan.Steps.Count;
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
            return clone;
        }

        public static bool IsApiListLoopDetailPlan(AgentPlan plan) =>
            plan != null
            && string.Equals(plan.TemplateKey, TemplateWorkflowApiListLoopDetail, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// After Workflow bind + FilePath (+ publish): advance past the trunk bind step
        /// onto Forms (app-builder) or Done so the UI Current marker moves and handoff can fire.
        /// No-op for list→loop→detail plans — those advance via <see cref="SuggestApiListLoopDetailCurrentIndex"/>.
        /// </summary>
        public static AgentPlan AdvancePastBindFilePathStep(AgentPlan plan)
        {
            if (plan?.Steps == null || plan.Steps.Count == 0) return plan;
            // List→loop→detail: do NOT bump Current past Automate just because Rest API settings are bound.
            if (IsApiListLoopDetailPlan(plan)) return plan;
            var clone = Clone(plan);
            var cur = Math.Max(0, clone.CurrentStepIndex);
            var match = -1;
            for (var i = cur; i < clone.Steps.Count; i++)
            {
                var s = clone.Steps[i];
                if (s == null) continue;
                if (!string.Equals(s.Kind, "trunk", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(s.OwnerSkillKey, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                var title = (s.Title ?? "") + " " + (s.Detail ?? "");
                if (title.IndexOf("FilePath", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("Bind Import", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.IndexOf("publish menu", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    match = i;
                    break;
                }
            }
            if (match < 0
                && cur < clone.Steps.Count
                && string.Equals(clone.Steps[cur].Kind, "trunk", StringComparison.OrdinalIgnoreCase)
                && string.Equals(clone.Steps[cur].OwnerSkillKey, WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                match = cur;
            if (match < 0) return clone;

            var next = match + 1;
            if (next > clone.Steps.Count) next = clone.Steps.Count;
            clone.CurrentStepIndex = next;
            return clone;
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
                return "Next agent-plan step is '" + title + "' — propose_specialist_handoff(targetSkillKey="
                       + skill + ", returnToCaller=false). Do not invent a different Specialist.";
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
            return clone;
        }

        /// <summary>
        /// True for "Return to General Agent" style markers that have no trunk work of their own.
        /// False when Workflow (or another specialist) must still execute bind/FilePath/etc. on that step.
        /// </summary>
        static bool IsPassiveReturnMarker(AgentPlanStep step)
        {
            if (step == null) return true;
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
                sb.Append("- ").Append(label);
                if (!string.IsNullOrWhiteSpace(owner))
                    sb.Append(" — ").Append(owner.Trim());
                if (!string.IsNullOrWhiteSpace(s.Kind))
                    sb.Append(" [").Append(s.Kind.Trim()).Append("]");
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }

        public static AgentPlan Clone(AgentPlan plan)
        {
            if (plan == null) return null;
            try
            {
                return JsonConvert.DeserializeObject<AgentPlan>(JsonConvert.SerializeObject(plan));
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
