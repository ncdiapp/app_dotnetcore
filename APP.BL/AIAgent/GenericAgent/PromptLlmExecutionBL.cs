using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using App.BL.GenericAgent;
using APP.Components.Dto;
using APP.Components.EntityDto;

namespace App.BL.AIAgent.GenericAgent
{
    public static class PromptLlmExecutionBL
    {
        public static Task<string> ExecuteAsync(CommandLlmPromptSettingDto setting, AppClientIdentity identity,
            IDictionary<int, object> fields, string loopKey, int transactionId, object recordId,
            string batchNumber, CancellationToken cancellation = default)
        {
            var provider = AIConfigSettingBL.GetProvider(identity);
            var model = AIConfigSettingBL.GetModel(identity);
            return ExecuteCoreAsync(setting, fields, loopKey, transactionId, recordId,
                (prompt, ct) => SharedAgentEngine.CompleteOnceAsync(identity, null, prompt, ct),
                batchNumber, cancellation, provider, model);
        }

        internal static async Task<string> ExecuteCoreAsync(CommandLlmPromptSettingDto setting,
            IDictionary<int, object> fields, string loopKey, int transactionId, object recordId,
            Func<string, CancellationToken, Task<string>> complete, string batchNumber = null,
            CancellationToken cancellation = default, string provider = null, string model = null)
        {
            var error = setting == null ? "Prompt AI LLM settings are required." : setting.Validate();
            if (error != null) throw new InvalidOperationException(error);
            var prompt = BackgroundAgentExecution.ExpandPrompt(setting.PromptTemplate, loopKey, fields,
                null, transactionId, recordId);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(setting.TimeoutSeconds));
            var stopped = 0;
            using var stopPoll = new Timer(_ =>
            {
                if (string.IsNullOrWhiteSpace(batchNumber)) return;
                try
                {
                    if (AppCacheManagerBL.GetIsWorkflowForceStoppedByBatchIdFromCache(batchNumber))
                    {
                        Interlocked.Exchange(ref stopped, 1);
                        timeout.Cancel();
                    }
                }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { NLog.LogManager.GetCurrentClassLogger().Warn(ex, "LLM command stop check failed"); }
            }, null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
            var runId = Guid.NewGuid().ToString("N");
            var watch = Stopwatch.StartNew();
            var log = NLog.LogManager.GetCurrentClassLogger();
            log.Info("Prompt AI LLM started run={0} transaction={1} provider={2} model={3}", runId, transactionId, provider, model);
            try
            {
                timeout.Token.ThrowIfCancellationRequested();
                var result = await complete(prompt, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(result)) throw new InvalidOperationException("LLM returned no response text.");
                log.Info("Prompt AI LLM succeeded run={0} ms={1} result={2}", runId, watch.ElapsedMilliseconds, result);
                return result;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                var message = cancellation.IsCancellationRequested || Volatile.Read(ref stopped) != 0
                    ? "Prompt AI LLM was cancelled." : "Prompt AI LLM timed out.";
                log.Warn("{0} run={1} ms={2}", message, runId, watch.ElapsedMilliseconds);
                throw new OperationCanceledException(message, timeout.Token);
            }
            catch (Exception ex)
            {
                log.Warn(ex, "Prompt AI LLM failed run={0} ms={1}", runId, watch.ElapsedMilliseconds);
                throw;
            }
        }

        public static void ValidateResultField(AppTransactionFieldExDto field, string response = null)
        {
            if (field == null || (field.ControlType != (int)EmAppControlType.TextBox
                && field.ControlType != (int)EmAppControlType.Memo))
                throw new InvalidOperationException("LLM result must map to a text or multiline text field.");
            if (field.IsPrimaryKey || field.IsLinkToParentPrimaryKey)
                throw new InvalidOperationException("LLM result cannot overwrite a record key.");
            if (field.DataType.HasValue && field.DataType != (int)EmAppDataType.String
                && field.DataType != (int)EmAppDataType.LongString)
                throw new InvalidOperationException("LLM result field must have a text data type.");
            if (response != null && field.MaxCharLegnth > 0 && response.Length > field.MaxCharLegnth)
                throw new InvalidOperationException("LLM response exceeds the result field length; original value was preserved.");
        }
    }
}
