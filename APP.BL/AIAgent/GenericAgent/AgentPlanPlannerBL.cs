using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Workflow-led plan author: LLM assembles steps from the user goal + pattern hints,
    /// then platform validates shell-first shape. Fixed templates remain fallback only.
    /// </summary>
    internal static class AgentPlanPlannerBL
    {
        public const int MinSteps = 2;
        public const int MaxSteps = 24;

        /// <summary>
        /// Broad gate: show Approve-plan UI for Workflow construction (list→loop, loop→child,
        /// hierarchical multi-task, PLM template, …). Not Import-only.
        /// </summary>
        public static bool LooksNeedsWorkflowConstructionPlan(string userMessage, List<JObject> chatHistory = null)
        {
            if (AgentPlanBL.LooksLikeSchedulerRequest(userMessage)) return false;
            if (AgentPlanBL.LooksWorkflowOwnedLiveImport(userMessage, chatHistory)) return true;
            if (AgentPlanBL.LooksHierarchicalWorkflowConstruction(userMessage, chatHistory)) return true;
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 6));
            if (string.IsNullOrWhiteSpace(hay)) return false;

            // Loop + command on a peer Transaction built on a table needs App Builder → attach_external steps.
            if (AgentPlanBL.LooksPeerTransactionCommand(userMessage, chatHistory)
                && (hay.IndexOf("loop", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("iteration", StringComparison.Ordinal) >= 0))
                return true;

            // Complex construction signals (PLM template, multi-tab, UI leaves, nested WFs, …).
            if (hay.IndexOf("template", StringComparison.Ordinal) >= 0
                && (hay.IndexOf("tab", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("plm", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("import", StringComparison.Ordinal) >= 0))
                return true;
            if (hay.IndexOf("form group", StringComparison.Ordinal) >= 0
                || hay.IndexOf("formgroup", StringComparison.Ordinal) >= 0)
                return true;
            if (hay.IndexOf("linked search", StringComparison.Ordinal) >= 0
                || hay.IndexOf("linked target", StringComparison.Ordinal) >= 0)
                return true;
            if (hay.IndexOf("folder management", StringComparison.Ordinal) >= 0
                || hay.IndexOf("folder mgt", StringComparison.Ordinal) >= 0)
                return true;
            if (hay.IndexOf("nested workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("multiple workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("several workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("child workflow", StringComparison.Ordinal) >= 0
                || hay.IndexOf("call child", StringComparison.Ordinal) >= 0
                || hay.IndexOf("attach_external", StringComparison.Ordinal) >= 0
                || hay.IndexOf("attach external", StringComparison.Ordinal) >= 0)
                return true;
            if (CountTabsHint(hay) >= 3 && hay.IndexOf("api", StringComparison.Ordinal) >= 0)
                return true;
            if ((hay.IndexOf("entity", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("data source", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("datasource", StringComparison.Ordinal) >= 0)
                && hay.IndexOf("import", StringComparison.Ordinal) >= 0
                && hay.IndexOf("workflow", StringComparison.Ordinal) >= 0)
                return true;
            if ((hay.IndexOf("image", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("file", StringComparison.Ordinal) >= 0)
                && hay.IndexOf("import", StringComparison.Ordinal) >= 0
                && (hay.IndexOf("loop", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("tab", StringComparison.Ordinal) >= 0
                    || hay.IndexOf("workflow", StringComparison.Ordinal) >= 0))
                return true;

            return false;
        }

        /// <summary>
        /// Prefer LLM Workflow-led plan; on failure use fixed pattern templates
        /// (list→loop, loop→child, live-import, or generic shell-first).
        /// </summary>
        public static async Task<AgentPlan> BuildWorkflowLedPlanAsync(
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            CancellationToken ct)
        {
            if (WorkflowConfig.WorkflowPeerTransactionPlan.Matches(userMessage, chatHistory)
                && !LooksExplicitMultiWorkflow(userMessage, chatHistory))
                return WorkflowConfig.WorkflowPeerTransactionPlan.Build(userMessage + "\n" + RecentPlain(chatHistory, 6));
            var forms = HasFormsSignal(userMessage, chatHistory);
            var listLoop = AgentPlanBL.LooksApiListLoopDetail(userMessage, chatHistory);
            var loopChild = AgentPlanBL.LooksLoopCallChildWorkflow(userMessage, chatHistory);
            var liveImport = AgentPlanBL.LooksWorkflowOwnedLiveImport(userMessage, chatHistory)
                             && !listLoop
                             && !loopChild;

            AgentPlan fromLlm = null;
            if (kernel != null)
            {
                try
                {
                    fromLlm = await TryBuildWithLlmAsync(
                            userMessage, chatHistory, kernel, listLoop, liveImport, forms, loopChild, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    SwallowLog.Write(ex, "Workflow-led plan LLM failed");
                }
            }

            if (fromLlm != null)
            {
                // list→loop / live-import / loop→existing-child = ONE new parent Automation.
                // loop→child mentions "child workflow" but must NOT split into two create_workflow calls.
                var preferSingleWf = listLoop || liveImport || loopChild
                    || !LooksExplicitMultiWorkflow(userMessage, chatHistory);
                var validated = ValidateAndNormalize(fromLlm, preferSingleWf, out _);
                if (validated != null)
                    return validated;
            }

            // Fallback: deterministic pattern assembly (shell-first templates).
            if (listLoop)
                return AgentPlanBL.BuildWorkflowApiListLoopDetailPlan(forms);
            if (loopChild)
                return AgentPlanBL.BuildWorkflowLoopCallChildPlan();
            if (liveImport
                || AgentPlanBL.LooksWorkflowOwnedLiveImport(userMessage, chatHistory))
                return AgentPlanBL.BuildWorkflowInternalLiveImportPlan(forms);
            return AgentPlanBL.BuildWorkflowGenericShellFirstPlan();
        }

        /// <summary>
        /// Enforce shell-first: each workflowKey must scaffold before fill/bind steps for that key.
        /// Normalize owners, kinds, indices; clamp step count.
        /// </summary>
        public static AgentPlan ValidateAndNormalize(AgentPlan plan, out string error) =>
            ValidateAndNormalize(plan, preferSingleWorkflow: false, out error);

        /// <param name="preferSingleWorkflow">
        /// When true, clear spurious wf_list/wf_detail splits and keep one scaffold
        /// (list→Iteration→detail belongs in one Automation tree).
        /// </param>
        public static AgentPlan ValidateAndNormalize(AgentPlan plan, bool preferSingleWorkflow, out string error)
        {
            error = null;
            if (plan?.Steps == null || plan.Steps.Count < MinSteps)
            {
                error = "Plan needs at least " + MinSteps + " steps.";
                return null;
            }

            var clone = AgentPlanBL.Clone(plan) ?? plan;
            if (clone.Steps.Count > MaxSteps)
                clone.Steps = clone.Steps.Take(MaxSteps).ToList();

            if (preferSingleWorkflow)
                CollapseToSingleWorkflow(clone);

            // Ensure finish last.
            var last = clone.Steps[clone.Steps.Count - 1];
            if (last == null
                || (!string.Equals(last.Kind, "finish", StringComparison.OrdinalIgnoreCase)
                    && !IsDoneTitle(last.Title)))
            {
                clone.Steps.Add(new AgentPlanStep
                {
                    Title = "Done",
                    Detail = "Construction complete; run, validate, or schedule as needed.",
                    Kind = "finish",
                    OwnerSkillKey = "",
                    OwnerName = "",
                    DoneWhen = "User is satisfied."
                });
            }
            else
            {
                last.Kind = "finish";
                last.OwnerSkillKey = "";
            }

            for (var i = 0; i < clone.Steps.Count; i++)
            {
                var s = clone.Steps[i];
                if (s == null) continue;
                s.Index = i;
                NormalizeStep(s);

                if (s.SubSteps != null)
                {
                    for (var j = 0; j < s.SubSteps.Count; j++)
                    {
                        if (s.SubSteps[j] == null) continue;
                        if (s.SubSteps[j].Index <= 0) s.SubSteps[j].Index = j + 1;
                    }
                }
            }

            // Shell-first per workflowKey (empty key = default).
            var keys = clone.Steps
                .Select(s => (s.WorkflowKey ?? "").Trim().ToLowerInvariant())
                .Distinct()
                .ToList();
            foreach (var wfKey in keys)
            {
                var idxs = new List<int>();
                for (var i = 0; i < clone.Steps.Count; i++)
                {
                    var k = (clone.Steps[i].WorkflowKey ?? "").Trim().ToLowerInvariant();
                    if (k == wfKey) idxs.Add(i);
                }
                if (idxs.Count == 0) continue;

                var first = idxs[0];
                var scaffoldAt = -1;
                foreach (var i in idxs)
                {
                    if (LooksScaffoldStep(clone.Steps[i]))
                    {
                        scaffoldAt = i;
                        break;
                    }
                }

                if (scaffoldAt < 0)
                {
                    // Insert a scaffold step before the first step of this workflow.
                    var insert = new AgentPlanStep
                    {
                        Title = string.IsNullOrWhiteSpace(wfKey)
                            ? "Create Automation + placeholder tasks"
                            : "Create Automation '" + (clone.Steps[first].WorkflowName
                                                       ?? clone.Steps[first].WorkflowKey
                                                       ?? wfKey) + "' + placeholder tasks",
                        Detail =
                            "create_workflow (if needed) and add_task placeholders (types + names only; omit setting ids). " +
                            "Open/reload the editor so the left Automation tree shows the empty shell before filling APIs/Imports.",
                        OwnerSkillKey = AgentPlanBL.WorkflowSkillKey,
                        OwnerName = WorkflowConfigConstants.DisplayName,
                        Kind = "trunk",
                        WorkflowKey = clone.Steps[first].WorkflowKey ?? "",
                        WorkflowName = clone.Steps[first].WorkflowName ?? "",
                        DoneWhen = "Workflow shell and placeholder tasks exist (bindings may be empty).",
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
                                Title = "Add placeholder tasks",
                                DoneWhen = "Task tree visible with types and names."
                            }
                        }
                    };
                    clone.Steps.Insert(first, insert);
                    // Re-index after insert
                    for (var i = 0; i < clone.Steps.Count; i++)
                        clone.Steps[i].Index = i;
                }
                else if (scaffoldAt > first)
                {
                    // Move scaffold before other steps of this workflow.
                    var sc = clone.Steps[scaffoldAt];
                    clone.Steps.RemoveAt(scaffoldAt);
                    var newFirst = first;
                    if (scaffoldAt < first) newFirst = first - 1;
                    clone.Steps.Insert(newFirst, sc);
                    for (var i = 0; i < clone.Steps.Count; i++)
                        clone.Steps[i].Index = i;
                }
            }

            // Reject plans that put App Builder / Search before any scaffold.
            var firstScaffold = clone.Steps.FindIndex(LooksScaffoldStep);
            if (firstScaffold < 0)
            {
                error = "Plan missing Create Automation + placeholder tasks step.";
                return null;
            }
            for (var i = 0; i < firstScaffold; i++)
            {
                var s = clone.Steps[i];
                if (IsUiLeafOwner(s?.OwnerSkillKey))
                {
                    error = "UI/Forms steps cannot appear before Create Automation + placeholder tasks.";
                    return null;
                }
            }

            // Shell-first ownership: scaffold steps are always Workflow-owned (never API/Import/Forms).
            // Prevents Approve → recover Hand-off to API Config while Current is still scaffold.
            for (var i = 0; i < clone.Steps.Count; i++)
            {
                var s = clone.Steps[i];
                if (s == null || !LooksScaffoldStep(s)) continue;
                s.OwnerSkillKey = AgentPlanBL.WorkflowSkillKey;
                s.OwnerName = WorkflowConfigConstants.DisplayName;
                if (!string.Equals(s.Kind, "finish", StringComparison.OrdinalIgnoreCase))
                    s.Kind = "trunk";
            }

            // LLM often repeats 2.1/2.2/2.3; collapse duplicates and cap length.
            AgentPlanBL.NormalizeSubStepsInPlace(clone);

            if (string.IsNullOrWhiteSpace(clone.TemplateKey))
                clone.TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction;
            clone.FromPlanner = true;
            // Always start on the first scaffold step after Approve.
            clone.CurrentStepIndex = Math.Max(0, firstScaffold);
            AgentPlanBL.ResetSubStepForCurrent(clone);

            if (string.IsNullOrWhiteSpace(clone.Summary))
            {
                clone.Summary =
                    "Workflow-led construction: Create Automation + placeholder tasks first, then fill each task. "
                    + "Step count follows this request.";
            }
            else if (clone.Summary.Length > 280)
            {
                clone.Summary = clone.Summary.Trim();
                if (clone.Summary.Length > 280)
                    clone.Summary = clone.Summary.Substring(0, 277) + "…";
            }

            if (string.IsNullOrWhiteSpace(clone.Title))
                clone.Title = "Workflow construction plan";

            AgentCapabilityRoutingBL.NormalizeWorkflowIntegrationSteps(clone);
            return clone.Steps.Count >= MinSteps ? clone : null;
        }

        static async Task<AgentPlan> TryBuildWithLlmAsync(
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            bool listLoopHint,
            bool liveImportHint,
            bool formsHint,
            bool loopChildHint,
            CancellationToken ct)
        {
            var chat = kernel.GetRequiredService<IChatCompletionService>();
            var prompt = new ChatHistory();
            prompt.AddSystemMessage(BuildSystemPrompt());
            prompt.AddUserMessage(BuildUserPrompt(
                userMessage, chatHistory, listLoopHint, liveImportHint, formsHint, loopChildHint));
            var raw = await chat.GetChatMessageContentAsync(prompt, cancellationToken: ct).ConfigureAwait(false);
            return ParsePlannerJson(raw?.Content);
        }

        static string BuildSystemPrompt() =>
            @"You are the Workflow construction planner for AppAI Workflow Automation.
Return ONLY JSON (no markdown) with this shape:
{
  ""title"": ""short title"",
  ""summary"": ""1 short sentence — do NOT repeat Step 1 details"",
  ""steps"": [
    {
      ""title"": """",
      ""detail"": """",
      ""ownerSkillKey"": ""app-workflow-configurator|app-import-configurator|app-builder|app-api-configurator|app-search-view-config|empty"",
      ""ownerName"": """",
      ""doneWhen"": """",
      ""kind"": ""trunk|specialist|finish"",
      ""taskKey"": ""optional workflow task key"",
      ""taskName"": ""optional Automation tree task display name"",
      ""workflowKey"": ""LEAVE EMPTY for a single Automation. Only set when the user needs multiple separate Workflows"",
      ""workflowName"": ""optional"",
      ""repeatFor"": ""optional e.g. each tab in the template — fold repeated fills"",
      ""subSteps"": [ { ""index"": 1, ""title"": """", ""detail"": """", ""doneWhen"": """" } ]
    }
  ]
}

HARD RULES (shell-first — never violate):
1) DEFAULT = ONE Workflow Automation. list import → Iteration → detail import are TASKS under the SAME Workflow — do NOT invent wf_list + wf_detail as two create_workflow calls.
2) Leave workflowKey EMPTY unless the user explicitly asks for nested/multiple NEW Workflows, or clearly separates a data pipeline from a later UI-only Workflow. Calling an EXISTING child via attach_external stays ONE new parent Workflow (workflowKey empty).
3) First step MUST be titled ""Create Automation + placeholder tasks"" (create_workflow + add_task types+names and/or attach_external edges; omit import/API setting ids, Iteration DataSet SQL, LLM prompts) once for that Automation.
4) Later steps FILL a named Workflow task: provider/API → Import Setting → tables/test → bind; OR Iteration DataSet/KEY; OR Prompt LLM / Execute SQL; OR batchLoopKeyMap on an attach_external peer. Use subSteps 2.1/2.2/2.3 style ONCE — never paste the same block repeatedly.
5) Do NOT put Connect-all-APIs / create-all-Import-Settings / configure Iteration DataSet before the Workflow task tree exists.
6) Forms / Form Group / Search / Folder / Linked Search-Target come AFTER data tasks are bound (same Workflow steps, or a separate wf_ui ONLY if user asked for a separate Workflow).
7) Step count MUST follow the user goal (about 3–20 actionable steps + Done). Simple list→loop→detail ≈ ONE Create Automation + placeholder tasks + list fill + iteration + detail fill (+ forms) + Done. Loop table → call existing child ≈ Create Automation + attach_external shell + Iteration fill + KEY map + Done. Complex multi-tab: use repeatFor; still prefer ONE Workflow unless user asked to split.
8) Last step kind=finish titled Done.
9) Create Automation + placeholder tasks AND all provider/API/Import Setting fill/bind steps ownerSkillKey MUST be app-workflow-configurator. Workflow performs these with api_cfg_* / import_cfg_* in the same chat after the shell exists. Use app-builder / app-search-view-config for UI leaves after data binds, and other specialists only for capabilities not available to Workflow.
10) summary must be ONE short sentence; details live in steps/subSteps. Max 5 unique subSteps per step. Do NOT put secrets, access tokens, or long URLs in subStep detail.
11) Invent concrete taskName values from the user domain when possible (e.g. Import all material IDs).
12) Shell-first applies to ALL hierarchical construction — not only Import. Never skip Approve → empty shell.";

        static string BuildUserPrompt(
            string userMessage,
            List<JObject> chatHistory,
            bool listLoopHint,
            bool liveImportHint,
            bool formsHint,
            bool loopChildHint)
        {
            var sb = new StringBuilder();
            sb.AppendLine("User request:");
            sb.AppendLine(userMessage ?? "");
            sb.AppendLine();
            sb.AppendLine("Recent chat:");
            sb.AppendLine(RecentPlain(chatHistory, 6));
            sb.AppendLine();
            sb.AppendLine("Hints:");
            if (listLoopHint)
            {
                sb.AppendLine("- Pattern hint: list/all-IDs → Iteration → detail-by-id (Path B Import Rest 71).");
                sb.AppendLine("- REQUIRED: ONE Workflow only. Leave workflowKey empty. List/Iteration/detail are sibling/child TASKS, not separate Workflows.");
            }
            if (loopChildHint)
            {
                sb.AppendLine("- Pattern hint: NEW parent Workflow loops table/DataSet KEY rows and attach_external an EXISTING child Workflow.");
                sb.AppendLine("- REQUIRED: ONE new parent only (workflowKey empty). Shell = create_workflow + add_task {key:'iterate_each_row',name:'Iteration Loop',actionType:200} + attach_external {parent:'iterate_each_row',transaction:<child tx>,task:<child root>}. Tree: Workflow root -> independent Iteration Loop -> external child. Keep Iteration off on the Workflow root. Do NOT copy child tasks into the parent.");
                sb.AppendLine("- Fill AFTER shell: Iteration DataSet + KEY column, then batchLoopKeyMapToFieldId on the external peer.");
            }
            if (liveImportHint)
                sb.AppendLine("- Pattern hint: live file/API import via Workflow Import-type tasks; Import Setting is mapping/staging only. Prefer ONE Workflow.");
            if (AgentPlanBL.LooksPeerTransactionCommand(userMessage, chatHistory))
            {
                sb.AppendLine("- Pattern hint: the business command runs on a PEER Transaction built on the user's table (not on the Workflow).");
                sb.AppendLine("- Steps: shell (create_workflow + Iteration Composition only) → app-builder: create Master-Detail Transaction from that table (KEY column = root PK) unless one exists → "
                              + "app-workflow-configurator: upsert_command on the peer TX (Execute SQL body = peer field sqlToken) + attach_external under Iteration → Iteration DataSet/KEY → Done.");
                sb.AppendLine("- Do NOT add_task the business command on the Workflow itself.");
            }
            if (formsHint)
                sb.AppendLine("- User also wants Forms / manage UI — put after data binds (same Workflow unless they asked for a separate UI Workflow).");
            var tabs = CountTabsHint(Normalize(userMessage ?? ""));
            if (tabs >= 2)
                sb.AppendLine("- User mentioned ~" + tabs + " tabs — use repeatFor for per-tab detail fills; do not invent fake API URLs; still ONE Workflow unless they asked to split.");
            if (loopChildHint)
                sb.AppendLine("- Do NOT invent a second create_workflow for the child — reuse the existing child via attach_external.");
            else if (LooksExplicitMultiWorkflow(userMessage, chatHistory))
                sb.AppendLine("- User explicitly asked for multiple/nested Workflows — workflowKey splits are allowed.");
            else
                sb.AppendLine("- Do NOT split into wf_list / wf_detail / two create_workflow unless clearly required.");
            sb.AppendLine("- Omit setting ids on Create Automation + placeholder tasks add_task; bind later.");
            return sb.ToString();
        }

        /// <summary>
        /// Clear workflowKey/Name and drop duplicate scaffolds so list→loop stays one Automation.
        /// </summary>
        static void CollapseToSingleWorkflow(AgentPlan plan)
        {
            if (plan?.Steps == null) return;
            foreach (var s in plan.Steps)
            {
                if (s == null) continue;
                s.WorkflowKey = "";
                s.WorkflowName = "";
            }

            // Keep only the first scaffold step; later scaffolds were for fake extra WFs.
            var seenScaffold = false;
            var keep = new List<AgentPlanStep>();
            foreach (var s in plan.Steps)
            {
                if (s == null) continue;
                if (LooksScaffoldStep(s))
                {
                    if (seenScaffold) continue;
                    seenScaffold = true;
                }
                keep.Add(s);
            }
            plan.Steps = keep;
            for (var i = 0; i < plan.Steps.Count; i++)
                plan.Steps[i].Index = i;
        }

        static bool LooksExplicitMultiWorkflow(string userMessage, List<JObject> chatHistory)
        {
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("nested workflow", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("multiple workflow", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("several workflow", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("two workflow", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("separate workflow", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("parent workflow", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("child workflow", StringComparison.Ordinal) >= 0) return true;
            // Chinese-ish romanization not needed; English phrases above cover agent prompts.
            return false;
        }

        public static AgentPlan ParsePlannerJson(string text)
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
                    Title = (obj.Value<string>("title") ?? "Workflow construction plan").Trim(),
                    Summary = (obj.Value<string>("summary") ?? "").Trim(),
                    TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction,
                    FromPlanner = true,
                    CurrentStepIndex = 0,
                    Steps = new List<AgentPlanStep>()
                };
                var arr = obj["steps"] as JArray;
                if (arr == null) return null;
                var i = 0;
                foreach (var t in arr.OfType<JObject>())
                {
                    var kind = (t.Value<string>("kind") ?? "trunk").Trim().ToLowerInvariant();
                    if (kind != "specialist" && kind != "return" && kind != "finish" && kind != "trunk")
                        kind = "trunk";
                    var step = new AgentPlanStep
                    {
                        Index = i++,
                        Title = (t.Value<string>("title") ?? "").Trim(),
                        Detail = (t.Value<string>("detail") ?? "").Trim(),
                        OwnerSkillKey = (t.Value<string>("ownerSkillKey") ?? "").Trim(),
                        OwnerName = (t.Value<string>("ownerName") ?? "").Trim(),
                        DoneWhen = (t.Value<string>("doneWhen") ?? "").Trim(),
                        Kind = kind,
                        TaskKey = (t.Value<string>("taskKey") ?? "").Trim(),
                        TaskName = (t.Value<string>("taskName") ?? "").Trim(),
                        WorkflowKey = (t.Value<string>("workflowKey") ?? "").Trim(),
                        WorkflowName = (t.Value<string>("workflowName") ?? "").Trim(),
                        RepeatFor = (t.Value<string>("repeatFor") ?? "").Trim()
                    };
                    var subs = t["subSteps"] as JArray ?? t["SubSteps"] as JArray;
                    if (subs != null && subs.Count > 0)
                    {
                        step.SubSteps = new List<AgentPlanSubStep>();
                        var si = 1;
                        foreach (var s in subs.OfType<JObject>())
                        {
                            step.SubSteps.Add(new AgentPlanSubStep
                            {
                                Index = s.Value<int?>("index") ?? s.Value<int?>("Index") ?? si,
                                Title = (s.Value<string>("title") ?? s.Value<string>("Title") ?? "").Trim(),
                                Detail = (s.Value<string>("detail") ?? s.Value<string>("Detail") ?? "").Trim(),
                                DoneWhen = (s.Value<string>("doneWhen") ?? s.Value<string>("DoneWhen") ?? "").Trim()
                            });
                            si++;
                        }
                    }
                    plan.Steps.Add(step);
                }
                return plan.Steps.Count >= MinSteps ? plan : null;
            }
            catch
            {
                return null;
            }
        }

        static void NormalizeStep(AgentPlanStep s)
        {
            var kind = (s.Kind ?? "").Trim().ToLowerInvariant();
            if (kind != "specialist" && kind != "return" && kind != "finish" && kind != "trunk")
                kind = "trunk";
            if (IsDoneTitle(s.Title)) kind = "finish";
            s.Kind = kind;

            if (string.IsNullOrWhiteSpace(s.OwnerSkillKey)
                && !string.Equals(kind, "finish", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(kind, "return", StringComparison.OrdinalIgnoreCase))
            {
                s.OwnerSkillKey = AgentPlanBL.WorkflowSkillKey;
            }
            if (string.Equals(s.OwnerSkillKey, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(s.OwnerName))
                s.OwnerName = WorkflowConfigConstants.DisplayName;
        }

        static bool LooksScaffoldStep(AgentPlanStep s) => AgentPlanBL.IsScaffoldStep(s);

        static bool IsUiLeafOwner(string skillKey)
        {
            var k = (skillKey ?? "").Trim();
            return string.Equals(k, "app-builder", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(k, "app-search-view-config", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsDoneTitle(string title) =>
            !string.IsNullOrWhiteSpace(title)
            && title.Trim().Equals("Done", StringComparison.OrdinalIgnoreCase);

        static bool HasFormsSignal(string userMessage, List<JObject> chatHistory)
        {
            var hay = Normalize(userMessage + " " + RecentPlain(chatHistory, 4));
            return hay.IndexOf("form", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("manage", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("search", StringComparison.Ordinal) >= 0
                   || hay.IndexOf("folder", StringComparison.Ordinal) >= 0;
        }

        static int CountTabsHint(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return 0;
            var m = Regex.Match(hay, @"(\d+)\s*tabs?\b", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0) return n;
            // "tab1" … crude
            var hits = Regex.Matches(hay, @"\btab\s*\d+\b", RegexOptions.IgnoreCase);
            return hits.Count;
        }

        static string Normalize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var t = s.ToLowerInvariant();
            t = Regex.Replace(t, @"[^a-z0-9\s]+", " ");
            return Regex.Replace(t, @"\s+", " ").Trim();
        }

        static string RecentPlain(List<JObject> chatHistory, int take)
        {
            if (chatHistory == null || chatHistory.Count == 0 || take <= 0) return "";
            var sb = new StringBuilder();
            foreach (var m in chatHistory.Skip(Math.Max(0, chatHistory.Count - take)))
            {
                if (m == null) continue;
                var role = m.Value<string>("role") ?? "";
                var content = m.Value<string>("content") ?? "";
                if (string.IsNullOrWhiteSpace(content)) continue;
                if (content.Length > 500) content = content.Substring(0, 500) + "…";
                sb.Append('[').Append(role).Append("] ").AppendLine(content);
            }
            return sb.ToString().Trim();
        }
    }
}
