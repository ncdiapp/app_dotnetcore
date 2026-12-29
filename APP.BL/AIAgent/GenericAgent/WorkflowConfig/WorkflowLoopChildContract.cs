using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    internal static class WorkflowLoopChildContract
    {
        internal static bool Applies(AgentPlan plan)
        {
            if (plan == null) return false;
            if (plan.TemplateKey == AgentPlanBL.TemplateWorkflowLoopCallChild) return true;
            return AgentPlanBL.LooksLoopCallChildWorkflow(PlanText(plan));
        }

        private static string PlanText(AgentPlan plan) => plan.Title + " " + plan.Summary + " "
            + string.Join(" ", (plan.Steps ?? new()).Select(s => s.Title + " " + s.Detail));

        internal static List<string> Verify(IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            int childTransactionId, int childInputFieldId, string keyFieldName, bool requireContinueOnError,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> resolveExternal)
        {
            var errors = new List<string>();
            if (childTransactionId <= 0 || childInputFieldId <= 0 || string.IsNullOrWhiteSpace(keyFieldName))
            {
                errors.Add("Expected child Workflow ID, child input field ID and loop key column are all required for loop-child verification.");
                return errors;
            }
            var byId = (commands ?? Array.Empty<AppProjectWorkFlowActionExDto>()).Where(c => c.Id != null).ToDictionary(c => Convert.ToInt32(c.Id));
            var reachable = new HashSet<int>();
            void Visit(AppProjectWorkFlowActionExDto c)
            {
                if (!reachable.Add(Convert.ToInt32(c.Id))) return;
                foreach (var e in c.ActionAttribute?.ChildActionList ?? new())
                    if (!e.ExternalTransactionId.HasValue && e.CommandId.HasValue && e.IsSkip != true
                        && !e.PredictValue.HasValue && !string.IsNullOrWhiteSpace(e.CommandDisplay)
                        && byId.TryGetValue(e.CommandId.Value, out var child)) Visit(child);
            }
            foreach (var root in byId.Values.Where(c => c.ActionAttribute?.IsWorkflowRootCommand == true)) Visit(root);
            if (byId.Values.Any(c => c.ActionAttribute?.IsWorkflowRootCommand == true && c.ActionAttribute.IsBatchCommand))
                errors.Add("Keep the Workflow root outside Iteration; create an independent Iteration Loop task under it.");
            var loops = byId.Values.Where(c => reachable.Contains(Convert.ToInt32(c.Id)) && c.ActionType == 200
                && c.ActionAttribute?.IsWorkflowRootCommand != true
                && c.ActionAttribute?.IsBatchCommand == true && c.ActionAttribute.BatchCommandSourceFromType == 1
                && c.ActionAttribute.BatchCommandDataSetId > 0
                && string.Equals(c.ActionAttribute.BatchCommandSourceDataSetFieldName, keyFieldName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (loops.Count == 0) errors.Add("No reachable enabled DataSet Iteration task outside the Workflow root uses the expected key column '" + keyFieldName + "'.");
            var childCommands = resolveExternal?.Invoke(childTransactionId);
            var childRoots = childCommands?.Where(c => c.ActionAttribute?.IsWorkflowRootCommand == true).ToList();
            var rootCommand = childRoots?.Count == 1 ? childRoots[0] : null;
            int? rootCommandId = rootCommand?.Id == null ? null : Convert.ToInt32(rootCommand.Id);
            if (rootCommand?.ActionType != 200) errors.Add("The expected child Workflow does not have one accessible root Composition.");
            var bound = loops.SelectMany(c => (c.ActionAttribute.ChildActionList ?? new()).Select(e => (Loop: c, Edge: e)))
                .Where(p => p.Edge.ExternalTransactionId == childTransactionId && p.Edge.CommandId == rootCommandId
                    && p.Edge.IsSkip != true && !p.Edge.PredictValue.HasValue && !string.IsNullOrWhiteSpace(p.Edge.CommandDisplay)).ToList();
            if (bound.Count == 0) errors.Add("The expected child root is not directly attached under the enabled Iteration.");
            if (rootCommand?.ActionAttribute?.BatchLoopKeyMapToTransFieldId != childInputFieldId)
                errors.Add("Iteration KEY must map to the expected child input field, not be used as the child Workflow record RID.");
            if (requireContinueOnError && bound.Any(p => p.Edge.IsGoToNextCommandWithError != true))
                errors.Add("The child-call edge must continue on error as requested.");
            if (bound.Any(p => p.Loop.ActionAttribute.IsLogCommandStartEnd != true || p.Loop.ActionAttribute.IsLogErrorDetails != true)
                || rootCommand?.ActionAttribute?.IsLogCommandStartEnd != true || rootCommand?.ActionAttribute?.IsLogErrorDetails != true)
                errors.Add("Enable loop and child command start/end and error logging for per-key outcomes.");
            if (childCommands?.Any(c => c.ActionAttribute?.ChildActionList?.Any(e => e.IsGoToNextCommandWithError == true && e.IsSkip != true) == true) == true)
                errors.Add("Child Workflow contains continue-on-error edges; failures may be hidden from the parent outcome. Keep its table-creation pipeline stop-on-error.");
            return errors;
        }

        internal static string ScaffoldError(AgentPlan plan, IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> resolveExternal)
        {
            if (!Applies(plan) || commands == null || commands.Count == 0) return null;
            if (commands.Count == 1 && (commands[0].ActionAttribute?.ChildActionList?.Count ?? 0) == 0) return null;
            var required = Regex.Matches(PlanText(plan), @"child\s+workflow\s*(?:\(\s*)?(?:#|id\s*[:=]?\s*)?(?<id>\d+)", RegexOptions.IgnoreCase)
                .Select(m => int.Parse(m.Groups["id"].Value)).Distinct().ToList();
            var byId = commands.Where(c => c.Id != null).ToDictionary(c => Convert.ToInt32(c.Id));
            var found = new HashSet<int>();
            var underLoop = new HashSet<int>();
            var visited = new HashSet<int>();
            void Visit(AppProjectWorkFlowActionExDto command)
            {
                if (command?.Id == null || !visited.Add(Convert.ToInt32(command.Id))) return;
                foreach (var edge in command.ActionAttribute?.ChildActionList ?? new())
                {
                    if (edge.IsSkip == true || edge.PredictValue.HasValue || !edge.CommandId.HasValue || string.IsNullOrWhiteSpace(edge.CommandDisplay)) continue;
                    if (edge.ExternalTransactionId > 0)
                    {
                        var child = resolveExternal?.Invoke(edge.ExternalTransactionId.Value)
                            ?.FirstOrDefault(c => Convert.ToInt32(c.Id) == edge.CommandId.Value);
                        if (child?.ActionType == 200 && child.ActionAttribute?.IsWorkflowRootCommand == true)
                        {
                            found.Add(edge.ExternalTransactionId.Value);
                            if (command.ActionType == 200 && command.ActionAttribute?.IsWorkflowRootCommand != true)
                                underLoop.Add(edge.ExternalTransactionId.Value);
                        }
                    }
                    else if (byId.TryGetValue(edge.CommandId.Value, out var owned)) Visit(owned);
                }
            }
            foreach (var root in commands.Where(c => c.ActionAttribute?.IsWorkflowRootCommand == true)) Visit(root);
            if (found.Count > 0 && required.All(found.Contains))
            {
                if (underLoop.Count > 0 && required.All(underLoop.Contains)
                    && !commands.Any(c => c.ActionAttribute?.IsWorkflowRootCommand == true && c.ActionAttribute.IsBatchCommand)) return null;
                return "ITERATION_LOOP_TASK_MISSING: create an independent Composition task (actionType:200) under the Workflow root, "
                    + "then attach_external the actual child root with parent:<loop task key/id>. Required tree: Workflow root -> Iteration Loop -> external child Workflow. "
                    + "Keep Iteration off on the Workflow root; configure the loop task's DataSet and KEY in the fill step. Root Iteration alone does not satisfy this build.";
            }
            return "CHILD_WORKFLOW_REFERENCE_MISSING: resolve the requested child Workflow and attach its real root command with attach_external. "
                + "An empty Composition named 'Call Child Workflow' is not a child call. If the requested ID is missing or inaccessible, ask for the correct target; "
                + "do not substitute another Workflow, invent command IDs, or mark scaffold complete.";
        }
    }
}
