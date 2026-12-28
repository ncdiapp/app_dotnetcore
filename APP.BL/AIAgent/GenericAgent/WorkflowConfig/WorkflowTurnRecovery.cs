using System;
using System.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    internal static class WorkflowTurnRecovery
    {
        internal const int MaxProgressContinuations = 3;

        internal static bool ShouldRetry(AgentPlan plan, string reply, bool awaitingUser, bool background, int retries, bool madeProgress = false)
            => !awaitingUser && !background && ((retries == 0 && string.IsNullOrWhiteSpace(reply))
                || (madeProgress && retries < MaxProgressContinuations))
                && WorkflowBuildApproval.Covers(plan, plan?.ScaffoldWorkflowTransactionId ?? 0);

        internal static string Instruction(AgentPlan plan) =>
            "[platform_continue] The approved Workflow build is unfinished. A saved shell or progress summary is not completion. "
            + "Continue configuring Workflow " + plan.ScaffoldWorkflowTransactionId + " now. Current step: "
            + AgentPlanBL.GetCurrentStep(plan)?.Title + ". Read saved settings; correct failed tool results and configure remaining API/Data Transfer/SQL bindings. "
            + "Read the original request for required transactions, commands and DataSets as well as Workflow tasks. If Current needs another specialist, hand off with the exact remaining prerequisite. For commands on a peer transaction, create the real peer command using its SQL-text field token and attach_external; never substitute an owned SELECT 1 task. Use actual field IDs. "
            + "Do not repeat completed writes or ask for plan approval. Validate and publish only after configuration is complete; do not run the Workflow. "
            + "If a real blocker prevents further work, explain it explicitly instead of returning an empty response.";

        internal static bool IsConfigurationWrite(string toolName, string result)
        {
            if (!(new[] { "workflow_apply_configuration_plan", "workflow_config_one_task", "upsert_command", "upsert_data_transfer", "agent_plan_advance" })
                .Contains(toolName, StringComparer.OrdinalIgnoreCase)) return false;
            try
            {
                var data = Newtonsoft.Json.Linq.JObject.Parse(result ?? "");
                return data.Value<bool?>("ok") == true && data.Value<bool?>("IsSuccess") != false
                    && data.Value<bool?>("preview") != true;
            }
            catch { return false; }
        }
    }
}
