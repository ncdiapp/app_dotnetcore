using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// After Scaffold: fill each Workflow task recursively. Before binding an existing
    /// Import Setting or Iteration DataSet discovered via list_*, ask the user
    /// Reuse vs Create — never silently attach leftovers from an older Automation.
    /// </summary>
    internal static class WorkflowFillReuseGateBL
    {
        static readonly ConcurrentDictionary<string, ConcurrentDictionary<int, byte>> TrustedImportSettings
            = new ConcurrentDictionary<string, ConcurrentDictionary<int, byte>>(StringComparer.OrdinalIgnoreCase);

        static readonly ConcurrentDictionary<string, ConcurrentDictionary<int, byte>> TrustedDataSets
            = new ConcurrentDictionary<string, ConcurrentDictionary<int, byte>>(StringComparer.OrdinalIgnoreCase);

        static string SessionKey(AgentToolContext context) =>
            (context?.ChatSessionKey ?? "").Trim();

        public static void MarkTrustedImportSetting(AgentToolContext context, int settingParameterId)
        {
            if (context == null || settingParameterId <= 0) return;
            var key = SessionKey(context);
            if (string.IsNullOrWhiteSpace(key)) return;
            TrustedImportSettings.GetOrAdd(key, _ => new ConcurrentDictionary<int, byte>())[settingParameterId] = 1;
        }

        public static void MarkTrustedImportSetting(string chatSessionKey, int settingParameterId)
        {
            var key = (chatSessionKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key) || settingParameterId <= 0) return;
            TrustedImportSettings.GetOrAdd(key, _ => new ConcurrentDictionary<int, byte>())[settingParameterId] = 1;
        }

        public static void MarkTrustedDataSet(AgentToolContext context, int dataSetId)
        {
            if (context == null || dataSetId <= 0) return;
            var key = SessionKey(context);
            if (string.IsNullOrWhiteSpace(key)) return;
            TrustedDataSets.GetOrAdd(key, _ => new ConcurrentDictionary<int, byte>())[dataSetId] = 1;
        }

        public static bool IsTrustedImportSetting(AgentToolContext context, int settingParameterId)
        {
            if (settingParameterId <= 0) return false;
            var key = SessionKey(context);
            if (string.IsNullOrWhiteSpace(key)) return false;
            return TrustedImportSettings.TryGetValue(key, out var set) && set.ContainsKey(settingParameterId);
        }

        public static bool IsTrustedDataSet(AgentToolContext context, int dataSetId)
        {
            if (dataSetId <= 0) return false;
            var key = SessionKey(context);
            if (string.IsNullOrWhiteSpace(key)) return false;
            return TrustedDataSets.TryGetValue(key, out var set) && set.ContainsKey(dataSetId);
        }

        /// <summary>
        /// When Current is still list/fill Import and the call configures Iteration — refuse (plan order).
        /// </summary>
        public static string TryRefuseOutOfOrderConfig(AgentToolContext context, JObject opts, string targetTaskName)
        {
            if (opts == null || context == null) return null;
            var hasIteration = opts["iteration"] is JObject || opts["Iteration"] is JObject
                               || opts["IsBatchCommand"] != null || opts["isBatchCommand"] != null;
            if (!hasIteration) return null;

            var plan = LoadPlan(context);
            if (plan == null || AgentPlanBL.IsCurrentStepScaffold(plan)) return null;
            var cur = AgentPlanBL.GetCurrentStep(plan);
            if (cur == null) return null;

            var hay = ((cur.Title ?? "") + " " + (cur.TaskName ?? "") + " " + (cur.Detail ?? "")).ToLowerInvariant();
            var onIterationStep = hay.IndexOf("iterat", StringComparison.Ordinal) >= 0
                                  || hay.IndexOf("loop", StringComparison.Ordinal) >= 0;
            if (onIterationStep) return null;

            // Still on list/detail fill / scaffold-adjacent fill — do not jump to Iteration.
            if (hay.IndexOf("scaffold", StringComparison.Ordinal) >= 0) return null;
            if (hay.IndexOf("fill", StringComparison.Ordinal) >= 0
                || hay.IndexOf("import", StringComparison.Ordinal) >= 0
                || hay.IndexOf("api", StringComparison.Ordinal) >= 0
                || hay.IndexOf("reference", StringComparison.Ordinal) >= 0)
            {
                return ApiJsonFail(
                    "REFUSED: agent-plan Current is still '" + (cur.Title ?? "").Trim() + "'. "
                    + "Finish that step (confirm/create API + Import Setting for the Current Workflow task, then bind) "
                    + "before configuring Iteration on '" + (targetTaskName ?? "") + "'. "
                    + "Work the plan recursively: shell → fill task 1 → then Iteration → then detail.");
            }
            return null;
        }

        /// <summary>
        /// Binding an Import Setting that was only listed (not created/returned this session)
        /// requires Reuse vs Create. Returns refuse JSON, or null to continue (trusted / user reused).
        /// </summary>
        public static async Task<string> TryGateImportSettingBindAsync(
            AgentToolContext context,
            int settingParameterId,
            string taskName)
        {
            if (settingParameterId <= 0) return null;
            if (IsTrustedImportSetting(context, settingParameterId)) return null;

            var label = DescribeImportSetting(settingParameterId);
            var onAsk = AgentHitlBridge.Resolve(context?.ChatSessionKey)?.OnAskUser;
            if (onAsk == null)
            {
                return ApiJsonFail(
                    "REFUSED: Import Setting #" + settingParameterId + " (" + label + ") was not created in this chat. "
                    + "Ask the user Reuse vs Create new, or Hand off Import Setting, before binding to '"
                    + (taskName ?? "") + "'.");
            }

            AgentAskUserResponse resp;
            try
            {
                resp = await onAsk(new AgentAskUserEvent
                {
                    Prompt =
                        "Workflow task '" + (taskName ?? "") + "' needs an Import Setting.\n\n"
                        + "Found existing #" + settingParameterId + " — " + label + "\n"
                        + "(May be leftover from an earlier Automation.)\n\n"
                        + "Reuse it for THIS Workflow, or create a new Import Setting for this task?",
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = "import_setting_reuse_or_create",
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = "reuse_" + settingParameterId,
                            Display = "Reuse existing #" + settingParameterId + " — " + Trunc(label, 60)
                        },
                        new LookupItemDto
                        {
                            Id = "create_new",
                            Display = "Create new Import Setting (Hand off Import Setting Agent)"
                        },
                        new LookupItemDto
                        {
                            Id = "cancel",
                            Display = "Cancel — do not bind yet"
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ApiJsonFail("Import Setting reuse confirm failed (" + ex.Message + "). Nothing was changed.");
            }

            var pick = FirstSelectedId(resp);
            if (pick.StartsWith("reuse_", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(pick.Substring("reuse_".Length), out var rid)
                && rid == settingParameterId)
            {
                MarkTrustedImportSetting(context, settingParameterId);
                return null;
            }

            if (string.Equals(pick, "create_new", StringComparison.OrdinalIgnoreCase)
                || string.Equals(pick, "create", StringComparison.OrdinalIgnoreCase))
            {
                return ApiJsonFail(
                    "USER_CHOSE_CREATE_IMPORT_SETTING: Do NOT bind #" + settingParameterId + ". "
                    + "propose_specialist_handoff(app-import-configurator, returnToCaller=true) to create a new "
                    + "Import Setting for task '" + (taskName ?? "") + "', then bind the returned settingParameterId.");
            }

            return ApiJsonFail("User cancelled Import Setting bind. Nothing was changed.");
        }

        /// <summary>
        /// Iteration DataSet not produced/trusted this session → confirm before Apply.
        /// </summary>
        public static async Task<string> TryGateIterationDataSetAsync(
            AgentToolContext context,
            int dataSetId,
            string keyFieldName,
            string loopTaskName)
        {
            if (dataSetId <= 0) return null;
            if (IsTrustedDataSet(context, dataSetId)) return null;

            var dsName = DescribeDataSet(dataSetId);
            var onAsk = AgentHitlBridge.Resolve(context?.ChatSessionKey)?.OnAskUser;
            if (onAsk == null)
            {
                return ApiJsonFail(
                    "REFUSED: DataSet " + dataSetId + " (" + dsName + ") was not created in this chat. "
                    + "Confirm with the user before using it as Iteration source on '" + (loopTaskName ?? "") + "'.");
            }

            AgentAskUserResponse resp;
            try
            {
                resp = await onAsk(new AgentAskUserEvent
                {
                    Prompt =
                        "Configure Iteration on '" + (loopTaskName ?? "") + "'?\n\n"
                        + "Proposed KEY source: DataSet #" + dataSetId + " — " + dsName + "\n"
                        + "KEY column: '" + (keyFieldName ?? "") + "'\n"
                        + "(This may be a DataSet from an older Import Setting / prior run.)\n\n"
                        + "Use this DataSet, or stop so we can use tables from THIS Workflow's list Import?",
                    Mode = "single_choice",
                    Ui = "button_group",
                    ContextKey = "iteration_dataset_reuse_or_create",
                    Options = new List<LookupItemDto>
                    {
                        new LookupItemDto
                        {
                            Id = "reuse_" + dataSetId,
                            Display = "Use DataSet #" + dataSetId + " — " + Trunc(dsName, 50)
                        },
                        new LookupItemDto
                        {
                            Id = "create_new",
                            Display = "Do not use this DataSet — finish list Import / new staging first"
                        },
                        new LookupItemDto
                        {
                            Id = "cancel",
                            Display = "Cancel"
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ApiJsonFail("Iteration DataSet confirm failed (" + ex.Message + "). Nothing was changed.");
            }

            var pick = FirstSelectedId(resp);
            if (pick.StartsWith("reuse_", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(pick.Substring("reuse_".Length), out var rid)
                && rid == dataSetId)
            {
                MarkTrustedDataSet(context, dataSetId);
                return null;
            }

            if (string.Equals(pick, "create_new", StringComparison.OrdinalIgnoreCase))
            {
                return ApiJsonFail(
                    "USER_CHOSE_NEW_ITERATION_SOURCE: Do NOT set BatchCommandDataSetId=" + dataSetId + ". "
                    + "Finish the list Import task for THIS Workflow (Import Setting + staging tables / DataSet), "
                    + "then configure Iteration with that DataSet KEY.");
            }

            return ApiJsonFail("User cancelled Iteration DataSet bind. Nothing was changed.");
        }

        static string FirstSelectedId(AgentAskUserResponse resp)
        {
            if (resp?.SelectedIds != null)
            {
                foreach (var id in resp.SelectedIds)
                {
                    if (!string.IsNullOrWhiteSpace(id)) return id.Trim();
                }
            }
            return "";
        }

        public static bool TryReadImportSettingId(JObject opts, out int settingId)
        {
            settingId = 0;
            if (opts == null) return false;
            var tok = opts["restApiDbImportSettingId"] ?? opts["RestApiDbImportSettingId"]
                      ?? opts["jsonImportSettingId"] ?? opts["JsonImportSettingId"]
                      ?? opts["excelImportSettingId"] ?? opts["ExcelImportSettingId"];
            return tok != null && int.TryParse(tok.ToString(), out settingId) && settingId > 0;
        }

        public static bool TryReadIterationDataSet(JObject opts, out int dataSetId, out string keyField)
        {
            dataSetId = 0;
            keyField = "";
            if (opts == null) return false;
            var iter = opts["iteration"] as JObject ?? opts["Iteration"] as JObject;
            if (iter != null)
            {
                var idTok = iter["dataSetId"] ?? iter["DataSetId"] ?? iter["datasetId"];
                keyField = (iter.Value<string>("keyFieldName")
                            ?? iter.Value<string>("KeyFieldName")
                            ?? iter.Value<string>("keyField")
                            ?? "").Trim();
                return idTok != null && int.TryParse(idTok.ToString(), out dataSetId) && dataSetId > 0;
            }
            var batchId = opts["BatchCommandDataSetId"] ?? opts["batchCommandDataSetId"];
            keyField = (opts.Value<string>("BatchCommandSourceDataSetFieldName")
                        ?? opts.Value<string>("batchCommandSourceDataSetFieldName")
                        ?? "").Trim();
            return batchId != null && int.TryParse(batchId.ToString(), out dataSetId) && dataSetId > 0;
        }

        static AgentPlan LoadPlan(AgentToolContext context)
        {
            try
            {
                if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                    return null;
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                return AgentPlanBL.TryFindLatest(detail?.Messages);
            }
            catch
            {
                return null;
            }
        }

        static string DescribeImportSetting(int settingParameterId)
        {
            try
            {
                var dto = AppIntergrationSettingBL
                    .RetrieveOneAppIntergrationSettingParameterExDto(settingParameterId, false);
                if (dto == null) return "unknown";
                var code = (dto.ActionCode ?? "").Trim();
                return string.IsNullOrWhiteSpace(code) ? ("setting " + settingParameterId) : code;
            }
            catch
            {
                return "setting " + settingParameterId;
            }
        }

        static string DescribeDataSet(int dataSetId)
        {
            try
            {
                // Best-effort label; list tools already showed names to the model.
                return "DataSet " + dataSetId;
            }
            catch
            {
                return "DataSet " + dataSetId;
            }
        }

        static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, Math.Max(1, max - 1)) + "…";
        }

        static string ApiJsonFail(string message) =>
            new JObject { ["ok"] = false, ["error"] = message ?? "" }.ToString(Newtonsoft.Json.Formatting.None);
    }
}
