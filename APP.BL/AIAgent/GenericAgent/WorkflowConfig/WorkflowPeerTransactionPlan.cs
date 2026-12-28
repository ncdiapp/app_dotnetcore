using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    internal static class WorkflowPeerTransactionPlan
    {
        internal const string CommandKey = "peer_transaction_sql_command";

        internal static bool Applies(AgentPlan plan) => plan?.Steps?.Any(s => s.TaskKey == CommandKey) == true;

        internal static bool Matches(string request, List<JObject> history = null)
        {
            var text = (request ?? "") + " " + string.Join(" ", (history ?? new List<JObject>()).TakeLast(6)
                .Where(m => m.Value<string>("role") == "user").Select(m => m.Value<string>("content")));
            return AgentPlanBL.LooksPeerTransactionCommand(text)
                && Regex.IsMatch(text, @"\b(workflow|automation)\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\b(loop|iteration|iterate)\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\bcommand\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"sql[\s-]+text[\s\S]*\b(stored|column|field)\b|stored[\s-]+sql", RegexOptions.IgnoreCase);
        }

        internal static AgentPlan Build(string request)
        {
            var name = Regex.Match(request ?? "", "command\\s+name\\s*:\\s*[\"'](?<name>[^\"'\\r\\n]+)", RegexOptions.IgnoreCase)
                .Groups["name"].Value;
            var plan = new AgentPlan
            {
                Title = "Create the transaction command and iteration Workflow",
                Summary = "Build the requested Master-Detail transaction, its per-record command and the Workflow that calls it for all selected rows.",
                TemplateKey = AgentPlanBL.TemplateWorkflowLedConstruction,
                FromPlanner = true,
                Steps = new List<AgentPlanStep>
                {
                    new AgentPlanStep
                    {
                        Title = "Create Automation + placeholder tasks", Kind = "trunk",
                        OwnerSkillKey = AgentPlanBL.WorkflowSkillKey,
                        Detail = "Create the Workflow with the user's name and an Iteration Composition only. The business Execute SQL command belongs to the external transaction: do not add an owned SQL task or SELECT 1 placeholder.",
                        DoneWhen = "The new parent Workflow and its Iteration Composition are saved."
                    },
                    new AgentPlanStep
                    {
                        Title = "Create the requested Master-Detail transaction", Kind = "specialist", OwnerSkillKey = "app-builder",
                        Detail = "Resolve or create the user's named Master-Detail transaction using the specified EXISTING table as the root unit. Include its real columns, especially the key and SQL-text field. Inspect key metadata; do not invent tables or silently alter business data. Return transactionId, root unit/key field ID and SQL-text field ID/token to Workflow. This branch creates the transaction/fields only; the caller configures the command and loop.",
                        DoneWhen = "The requested transaction exists and its real root key and SQL-text field IDs are known."
                    },
                    new AgentPlanStep
                    {
                        Title = "Configure the external transaction's per-record SQL command", Kind = "trunk",
                        OwnerSkillKey = AgentPlanBL.WorkflowSkillKey, TaskKey = CommandKey, TaskName = name,
                        Detail = "On the returned PEER transactionId, upsert_command with the user's command name and actionType=42. notificationMessage must be the real SQL-text field token alone, so execution loads and runs that record's stored SQL. Never SELECT 1, a copied query or a Workflow-owned substitute. Inspect and remove/detach an incorrect owned placeholder through the normal configuration plan if recovering an earlier build.",
                        DoneWhen = "Readback confirms the external command owner, actionType 42 and actual peer field token."
                    },
                    new AgentPlanStep
                    {
                        Title = "Configure the new DataSet and runtime iteration", Kind = "trunk", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey,
                        Detail = "Create a NEW DataSet with the user's exact SELECT and WHERE clause. Enable Iteration on the Composition with that DataSet and the user's key column; loop all returned rows at runtime. Inspect columns without persisting a preview row limit.",
                        DoneWhen = "Readback confirms the saved query, enabled DataSet iteration and requested key column."
                    },
                    new AgentPlanStep
                    {
                        Title = "Attach the external command, validate and publish", Kind = "trunk", OwnerSkillKey = AgentPlanBL.WorkflowSkillKey,
                        Detail = "attach_external the real peer transaction command under Iteration. For stored SQL on existing records, the loop KEY must load that peer record by its actual root key; a non-PK new-record input mapping does not load the SQL-text column. Verify the key relationship. Read back the full configuration, require workflow_validate valid=true, then publish the Workflow to the menu. Do not run the stored SQL or Workflow during setup.",
                        DoneWhen = "The loop calls the real external command on existing records, validation passes and menu publication succeeds."
                    },
                    new AgentPlanStep { Title = "Done", Kind = "finish", OwnerSkillKey = "", DoneWhen = "All requested configuration is saved and verified." }
                }
            };
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                plan.Steps[i].Index = i;
                plan.Steps[i].OwnerName = plan.Steps[i].OwnerSkillKey == "app-builder" ? "App Builder Agent" : "Workflow Configurator";
            }
            return plan;
        }

        internal static AgentPlan RepairMissingTransactionStep(AgentPlan plan, IEnumerable<JObject> messages)
        {
            if (!AgentPlanBL.IsWorkflowTrunkPlan(plan) || AgentPlanBL.IsPlanCompleteOrFinish(plan)
                || plan.ScaffoldWorkflowTransactionId <= 0 || plan.CurrentStepIndex > 1
                || Applies(plan) || plan.Steps.Any(s => s.OwnerSkillKey == "app-builder")) return null;
            var request = messages?.LastOrDefault(m => m.Value<string>("role") == "user"
                && Matches(m.Value<string>("content")))?.Value<string>("content");
            if (string.IsNullOrWhiteSpace(request)) return null;
            var repaired = Build(request);
            repaired.Title = plan.Title;
            repaired.ScaffoldWorkflowTransactionId = plan.ScaffoldWorkflowTransactionId;
            repaired.CurrentStepIndex = AgentPlanBL.IsCurrentStepScaffold(plan) ? 0 : 1;
            AgentPlanBL.ResetSubStepForCurrent(repaired);
            return repaired;
        }

        internal static string RejectOwnedCommand(AgentPlan plan, IEnumerable<WorkflowChangeOp> operations)
        {
            if (!Applies(plan)) return null;
            var expectedName = plan.Steps.First(s => s.TaskKey == CommandKey).TaskName;
            return operations?.Any(op => string.Equals(op.Op, "add_task", StringComparison.OrdinalIgnoreCase) && op.ActionType == 42
                && (string.IsNullOrWhiteSpace(expectedName) || string.Equals(op.Name, expectedName, StringComparison.OrdinalIgnoreCase))) == true
                ? "PEER_COMMAND_OWNER_REQUIRED: create the Execute SQL command on the requested external transaction using its SQL-text field token, then attach_external under Iteration. Do not add a Workflow-owned substitute or SELECT 1 placeholder."
                : null;
        }

        internal static IEnumerable<WorkflowIssue> Validate(AgentPlan plan, IReadOnlyList<AppProjectWorkFlowActionExDto> commands,
            Func<int, IReadOnlyList<AppProjectWorkFlowActionExDto>> resolveExternal)
        {
            if (!Applies(plan)) yield break;
            var byId = commands.Where(c => c.Id != null).ToDictionary(c => Convert.ToInt32(c.Id));
            var reachable = new HashSet<int>();
            void Visit(AppProjectWorkFlowActionExDto c)
            {
                if (!reachable.Add(Convert.ToInt32(c.Id))) return;
                foreach (var edge in c.ActionAttribute?.ChildActionList ?? new())
                    if (edge.IsSkip != true && !(edge.ExternalTransactionId > 0) && edge.CommandId.HasValue
                        && byId.TryGetValue(edge.CommandId.Value, out var child)) Visit(child);
            }
            foreach (var root in commands.Where(c => c.ActionAttribute?.IsWorkflowRootCommand == true)) Visit(root);
            var loops = commands.Where(c => reachable.Contains(Convert.ToInt32(c.Id)) && c.ActionType == 200
                && c.ActionAttribute?.IsBatchCommand == true && c.ActionAttribute.BatchCommandSourceFromType == 1
                && c.ActionAttribute.BatchCommandDataSetId > 0 && !string.IsNullOrWhiteSpace(c.ActionAttribute.BatchCommandSourceDataSetFieldName)).ToList();
            if (loops.Count == 0) yield return new WorkflowIssue { Severity = "error", Code = "PEER_ITERATION_MISSING", Message = "Enable DataSet Iteration with the requested query and key before completion." };
            var name = plan.Steps.First(s => s.TaskKey == CommandKey).TaskName;
            var found = loops.SelectMany(c => c.ActionAttribute.ChildActionList ?? new()).Any(e =>
            {
                if (!(e.ExternalTransactionId > 0) || e.IsSkip == true || e.PredictValue.HasValue) return false;
                var command = resolveExternal?.Invoke(e.ExternalTransactionId.Value)?.FirstOrDefault(c => Convert.ToInt32(c.Id) == e.CommandId);
                return command?.ActionType == 42 && (string.IsNullOrWhiteSpace(name) || string.Equals(command.Name, name, StringComparison.OrdinalIgnoreCase))
                    && Regex.IsMatch(command.NotificationMessage?.Trim() ?? "", @"^\[(?:GlobalTF|TF)_[1-9]\d*_[^\]]+\]$");
            });
            if (!found) yield return new WorkflowIssue { Severity = "error", Code = "PEER_SQL_COMMAND_MISSING", Message = "The enabled loop must attach the real external transaction's Execute SQL command bound to its SQL-text field token. An owned SELECT 1 task is incomplete." };
        }
    }
}
