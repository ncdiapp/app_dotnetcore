using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    internal enum WorkflowIntentKind { Analyze, Inspect, Create, Modify, Continue, Schedule, OtherAction, Unclear }

    /// <summary>Classify before entering the construction planner or recovering an old plan.</summary>
    internal sealed class WorkflowTurnIntent
    {
        internal WorkflowIntentKind Kind { get; }
        internal bool ReadOnly => Kind == WorkflowIntentKind.Analyze || Kind == WorkflowIntentKind.Inspect
            || Kind == WorkflowIntentKind.Unclear;
        internal bool UsesConstructionPlan => Kind == WorkflowIntentKind.Create || Kind == WorkflowIntentKind.Continue;
        internal bool ClassificationFailed { get; }

        internal WorkflowTurnIntent(WorkflowIntentKind kind, bool classificationFailed = false)
        { Kind = kind; ClassificationFailed = classificationFailed; }

        internal const string ClassificationInstructions = @"You classify the CURRENT user request for an AppAI Workflow agent. You do not build a plan or execute tools.
Return ONLY JSON: {""intent"":""analyze|inspect|create|modify|continue|schedule|other_action|unclear""}.
- analyze: answer/explain feasibility, diagnose, compare approaches, or provide a query/script as text without applying it.
- inspect: read existing database data/schema or saved configuration without changing it.
- create: the user actually requests creating a NEW Workflow/Automation or an executable automation pipeline, including its prerequisite resources.
- modify: the user requests changes to an EXISTING Workflow/configuration, without a new Workflow.
- continue: an explicit approval/resume of the current Workflow construction plan. A plan invented by the assistant is not user authorization. Bare 'continue' after analysis means continue analysis, not construction. A branch-return/platform-continue message may resume an already authorized build.
- schedule: the user requests creating/changing a schedule or running a Workflow, not merely asking how scheduling works.
- other_action: another explicit action, e.g. creating a standalone business transaction/command without a Workflow.
- unclear: intent or authorization is ambiguous. Do not infer creation from missing information.
The latest explicit user instruction overrides earlier user goals, old approvals, assistant proposals and plans. History supplies background, not permission. Respect negation and common typos such as 'dno't'. An interaction answer may be a refusal (Stay/revise); it is not automatically approval.
Mentions of entity/import/workflow, completed imports, SQL strings, code examples and quoted plans do NOT themselves request building anything.
'Can we use a query to create AppEntityInfo? Only analyze the imported tables; do not change any workflow or transaction' is analyze.
'Only answer the question; do not create a workflow' is analyze, even after a proposed or approved build plan.
'Create a Workflow with a DataSet and iteration; do not run it' is create: do not run limits execution, not configuration.
'Create a transaction and SQL command, no Workflow' is other_action. Do not turn questions into construction requests.";

        internal static ChatHistory BuildClassificationPrompt(string request, IEnumerable<JObject> history)
        {
            var prompt = new ChatHistory();
            prompt.AddSystemMessage(ClassificationInstructions);
            // Keep role boundaries; never concatenate assistant plans into the user's intent.
            var recent = (history ?? Enumerable.Empty<JObject>()).Where(m => m != null
                && (m.Value<string>("role") == "user" || m.Value<string>("role") == "assistant"))
                .TakeLast(10).Select(m => new
                {
                    role = m.Value<string>("role"),
                    content = Limit(m.Value<string>("content"), m.Value<string>("role") == "user" ? 4000 : 1000),
                    isInteractionAnswer = m.Value<bool?>("askUserAnswer") == true
                });
            prompt.AddUserMessage(JsonConvert.SerializeObject(new { recentChat = recent, currentRequest = request ?? "" }));
            return prompt;
        }

        private static string Limit(string value, int max) => value?.Length > max ? value.Substring(0, max) : value ?? "";

        internal static WorkflowTurnIntent Parse(string response)
        {
            try
            {
                var text = (response ?? "").Trim();
                if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal))
                {
                    var newline = text.IndexOf('\n');
                    if (newline < 0) return new WorkflowTurnIntent(WorkflowIntentKind.Unclear, true);
                    text = text.Substring(newline + 1, text.Length - newline - 4).Trim();
                }
                var token = JObject.Parse(text)["intent"];
                var value = token?.Type == JTokenType.String ? token.Value<string>() : null;
                var kind = value?.ToLowerInvariant() switch
                {
                    "analyze" => WorkflowIntentKind.Analyze,
                    "inspect" => WorkflowIntentKind.Inspect,
                    "create" => WorkflowIntentKind.Create,
                    "modify" => WorkflowIntentKind.Modify,
                    "continue" => WorkflowIntentKind.Continue,
                    "schedule" => WorkflowIntentKind.Schedule,
                    "other_action" => WorkflowIntentKind.OtherAction,
                    _ => WorkflowIntentKind.Unclear
                };
                return new WorkflowTurnIntent(kind, kind == WorkflowIntentKind.Unclear
                    && !string.Equals(value, "unclear", StringComparison.OrdinalIgnoreCase));
            }
            catch (JsonException) { return new WorkflowTurnIntent(WorkflowIntentKind.Unclear, true); }
        }

        internal static async Task<WorkflowTurnIntent> ClassifyAsync(string request, IEnumerable<JObject> history,
            Kernel kernel, CancellationToken ct)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var service = kernel.GetRequiredService<IChatCompletionService>();
                    // Do not pass the execution kernel/tools to this separate classification request.
                    var response = await service.GetChatMessageContentAsync(BuildClassificationPrompt(request, history),
                        cancellationToken: ct).ConfigureAwait(false);
                    var intent = Parse(response?.Content);
                    if (!intent.ClassificationFailed) return intent;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    SwallowLog.Write(ex, "Workflow intent classification failed (attempt " + (attempt + 1) + ")");
                }
            }
            return new WorkflowTurnIntent(WorkflowIntentKind.Unclear, true);
        }

        internal const string ReadOnlyInstructions = @"

## Current turn: read-only (overrides construction, role defaults and historical plans)
Answer the CURRENT question. Use the available read tools to inspect the actual database data/schema/configuration when needed. Distinguish verified facts from suggestions. A proposed SQL script is text, not permission to execute it.
Do not create/modify resources, run/schedule workflows, show build approval cards, advance/recover old plans, hand off construction, or automatically continue a past build. Prior assistant plans and approvals do not override the latest read-only request.
If the request is ambiguous, answer what can be established by reading and ask only for the missing intent/target. Never default to creating a Workflow. Do not ask to approve a Workflow just to analyze data.";

        internal const string ModifyInstructions = @"

## Current turn: existing configuration
Modify only the existing target requested by the user. Do not create a new Workflow shell, resume unrelated historical plans, or publish/run/schedule beyond this request. Resolve and read the actual target before changing it; retain normal tool confirmation gates.";
    }
}
