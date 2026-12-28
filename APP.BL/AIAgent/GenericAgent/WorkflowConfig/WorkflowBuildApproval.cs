using System;
using System.Collections.Generic;
using System.Linq;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>Reuse the persisted Steps approval only while configuring the new Workflow it created.</summary>
    internal static class WorkflowBuildApproval
    {
        internal static AgentPlan Load(AgentToolContext context)
        {
            if (context == null || context.UserId <= 0 || context.DataSourceId <= 0
                || string.IsNullOrWhiteSpace(context.ChatSessionKey)) return null;
            try
            {
                var plan = AgentPlanBL.TryFindLatest(AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey, AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId)?.Messages);
                // A newer local plan (including Done) takes precedence over the list chat.
                if (plan != null) return plan;
                var parts = context.ChatSessionKey.Split(':');
                if (parts.Length < 3 || !int.TryParse(parts[2], out var boundId) || boundId <= 0) return null;
                var listPlan = AgentPlanBL.TryFindLatest(AppGenericAgentSessionBL.LoadBySessionKey(
                    WorkflowConfigConstants.MakeChatKey(context.UserId, 0, "workflow:list"),
                    AgentPlanBL.WorkflowSkillKey, context.UserId, context.DataSourceId)?.Messages);
                return listPlan?.ScaffoldWorkflowTransactionId == boundId ? listPlan : null;
            }
            catch { return null; }
        }

        internal static bool Covers(AgentPlan plan, int workflowId) =>
            workflowId > 0 && plan?.ScaffoldWorkflowTransactionId == workflowId
            && AgentPlanBL.IsWorkflowTrunkPlan(plan) && !AgentPlanBL.IsPlanCompleteOrFinish(plan)
            && !AgentPlanBL.IsCurrentStepScaffold(plan)
            && string.Equals(AgentPlanBL.GetCurrentStep(plan)?.OwnerSkillKey,
                AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase);

        internal static bool AllowsChanges(AgentPlan plan, int workflowId, IList<WorkflowChangeOp> ops)
        {
            if (!Covers(plan, workflowId) || ops == null || ops.Count == 0) return false;
            // Removal, standalone detachment, publication and schedules retain a separate approval.
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "add_task", "attach_task", "attach_external", "reorder", "set_edge", "rename_task",
                "set_sql", "set_binding", "add_param", "set_param"
            };
            return ops.All(op => op != null && (allowed.Contains((op.Op ?? "").Trim()) || IsMove(op, ops)));
        }

        private static bool IsMove(WorkflowChangeOp op, IList<WorkflowChangeOp> ops)
        {
            var external = string.Equals(op.Op, "detach_external", StringComparison.OrdinalIgnoreCase);
            if (!external && !string.Equals(op.Op, "detach", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.IsNullOrWhiteSpace(op.Task) || (external && !(op.Transaction > 0))) return false;
            // Moving a reference within the same new parent does not delete the referenced command.
            // The ordinary dry run still validates the full tree, duplicate edges and cycles.
            return ops.Any(other => other != null
                && string.Equals(other.Op, external ? "attach_external" : "attach_task", StringComparison.OrdinalIgnoreCase)
                && string.Equals(other.Task?.Trim(), op.Task.Trim(), StringComparison.OrdinalIgnoreCase)
                && (!external || other.Transaction == op.Transaction));
        }

        internal static bool AllowsTask(AgentPlan plan, int workflowId, bool external,
            bool externalRoot, string notificationMessage, JObject options)
        {
            if (!Covers(plan, workflowId)) return false;
            if (!external) return true; // Caller already validates supported, nonstructural options.
            // Attached definitions are shared: only invocation input mapping and outcome logging are covered.
            // Editing their actual task logic remains a separate decision.
            if (!externalRoot || notificationMessage != null || options == null || !options.HasValues) return false;
            return options.Properties().All(p => IsChildInvocationOption(p.Name, p.Value));
        }

        private static bool IsChildInvocationOption(string name, JToken value)
        {
            if (name.Equals("batchLoopKeyMapToFieldId", StringComparison.OrdinalIgnoreCase)
                || name.Equals("batchLoopKeyMapToTransFieldId", StringComparison.OrdinalIgnoreCase)
                || name.Equals("batchLoopKeyMapToFieldName", StringComparison.OrdinalIgnoreCase)) return true;
            return name.Equals("actionAttribute", StringComparison.OrdinalIgnoreCase) && value is JObject logging
                && logging.Properties().All(p =>
                    p.Name.Equals("IsLogCommandStartEnd", StringComparison.OrdinalIgnoreCase)
                    || p.Name.Equals("IsLogErrorDetails", StringComparison.OrdinalIgnoreCase));
        }
    }
}
