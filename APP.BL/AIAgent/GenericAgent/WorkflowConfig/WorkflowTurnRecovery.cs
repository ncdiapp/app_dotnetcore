using System;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    internal static class WorkflowTurnRecovery
    {
        internal static bool ShouldRetry(AgentPlan plan, string reply, bool awaitingUser, bool background, int retries)
            => retries == 0 && !awaitingUser && !background && string.IsNullOrWhiteSpace(reply)
                && WorkflowBuildApproval.Covers(plan, plan?.ScaffoldWorkflowTransactionId ?? 0);

        internal static string Instruction(AgentPlan plan) =>
            "[platform_continue] Your previous response was empty while the approved Workflow build is unfinished. "
            + "Continue configuring Workflow " + plan.ScaffoldWorkflowTransactionId + " now. Current step: "
            + AgentPlanBL.GetCurrentStep(plan)?.Title + ". Read saved settings; correct failed tool results and configure remaining API/Data Transfer/SQL bindings. "
            + "For API setup use the user's concrete example as samplePathParamsJson/sampleQueryParamsJson and capture a real successful response; never use a GET request body as response JSON. Map runtime fields separately. Use actual field IDs, not placeholder tokens. "
            + "Do not repeat completed writes or ask for plan approval. Validate and publish only after configuration is complete; do not run the Workflow. "
            + "If a real blocker prevents further work, explain it explicitly instead of returning an empty response.";
    }
}
