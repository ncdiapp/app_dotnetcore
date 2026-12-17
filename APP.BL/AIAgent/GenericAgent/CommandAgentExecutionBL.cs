using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Threading;
using System.Threading.Tasks;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    public static class CommandAgentExecutionBL
    {
        public static async Task<JObject> ExecuteAsync(CommandAgentSettingDto setting, AppClientIdentity identity,
            IDictionary<int, object> fields, string loopKey, int transactionId, int commandId, object recordId,
            string batchNumber, CancellationToken cancellation = default)
        {
            var error = setting?.Validate() ?? (setting == null ? "Call Local AI Agent settings are required." : null);
            if (error != null) throw new InvalidOperationException(error);
            if (BackgroundAgentExecution.Current != null)
                throw new InvalidOperationException("A background agent cannot recursively execute another Call Local AI Agent command. Use handoff instead.");
            var prompt = BackgroundAgentExecution.ExpandPrompt(setting.PromptTemplate, loopKey, fields,
                setting.InputFieldMappings, transactionId, recordId);
            var expanded = JsonConvert.DeserializeObject<CommandAgentSettingDto>(JsonConvert.SerializeObject(setting));
            expanded.DecisionInstructions = BackgroundAgentExecution.ExpandPrompt(setting.DecisionInstructions,
                loopKey, fields, setting.InputFieldMappings, transactionId, recordId);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(setting.TimeoutSeconds));
            var forceStopped = 0;
            // Existing Workflow Force Stop is cache-backed. Propagate it during a long agent action as well.
            using var stopPoll = new Timer(_ =>
            {
                if (string.IsNullOrWhiteSpace(batchNumber)) return;
                try
                {
                    if (AppCacheManagerBL.GetIsWorkflowForceStoppedByBatchIdFromCache(batchNumber))
                    {
                        Interlocked.Exchange(ref forceStopped, 1);
                        timeout.Cancel();
                    }
                }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Agent action stop check failed"); }
            }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            BackgroundAgentExecution run = null;
            run = new BackgroundAgentExecution(identity, expanded, prompt, timeout.Token,
                (kind, data) => ExecuteAudit(identity.CurrentUserDbConnectionString,
                    "INSERT dbo.AppCommandAgentRunEvent(RunId,EventType,DataJson) VALUES(@id,@kind,@json)",
                    run.RunId, kind, JsonConvert.SerializeObject(data)));
            // Fail before invoking any tools if the audit migration has not been installed.
            using (var connection = new SqlConnection(identity.CurrentUserDbConnectionString))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = @"INSERT dbo.AppCommandAgentRun
                    (RunId,UserId,CompanyId,TransactionId,CommandId,BatchNumber,LoopKey,EntryAgentSkillKey,Prompt,SettingsJson,Status)
                    VALUES(@id,@user,@company,@tx,@cmd,@batch,@key,@agent,@prompt,@settings,'Running')";
                cmd.Parameters.AddWithValue("@id", run.RunId);
                cmd.Parameters.AddWithValue("@user", Convert.ToInt32(identity.UserId));
                cmd.Parameters.AddWithValue("@company", Convert.ToInt32(identity.CurrentWorkingCompanyId));
                cmd.Parameters.AddWithValue("@tx", transactionId);
                cmd.Parameters.AddWithValue("@cmd", commandId);
                cmd.Parameters.AddWithValue("@batch", (object)batchNumber ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@key", (object)loopKey ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@agent", setting.EntryAgentSkillKey);
                cmd.Parameters.AddWithValue("@prompt", prompt);
                cmd.Parameters.AddWithValue("@settings", JsonConvert.SerializeObject(expanded));
                cmd.ExecuteNonQuery();
            }
            JObject result;
            try
            {
                var text = await run.RunAsync(setting.EntryAgentSkillKey, prompt).ConfigureAwait(false);
                result = BackgroundAgentExecution.ParseResult(text);
            }
            catch (Exception ex)
            {
                var status = timeout.IsCancellationRequested
                    ? (cancellation.IsCancellationRequested || Volatile.Read(ref forceStopped) != 0 ? "Cancelled" : "TimedOut")
                    : "Failed";
                result = new JObject { ["status"] = status, ["summary"] = ex.Message, ["outputs"] = new JObject() };
            }
            result["agentRunId"] = run.RunId;
            ExecuteAudit(identity.CurrentUserDbConnectionString,
                "UPDATE dbo.AppCommandAgentRun SET Status=@kind,ResultJson=@json,FinishedAt=SYSUTCDATETIME() WHERE RunId=@id",
                run.RunId, result.Value<string>("status"), result.ToString(Formatting.None));
            return result;
        }

        private static void ExecuteAudit(string connectionString, string sql, string id, string kind, string json)
        {
            using var connection = new SqlConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@kind", kind);
            cmd.Parameters.AddWithValue("@json", json);
            cmd.ExecuteNonQuery();
        }
    }
}
