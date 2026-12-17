using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using App.BL.GenericAgent;
using App.BL.AppMgr.AiSkill;
using APP.Components.Dto;
using APP.Components.EntityDto;

namespace App.BL.AIAgent.GenericAgent
{
    public static class PromptLlmExecutionBL
    {
        private static readonly AsyncLocal<PromptLlmSkillSnapshot> CurrentSkills = new();

        private sealed class SkillScope : IDisposable
        {
            private readonly PromptLlmSkillSnapshot previous;
            public SkillScope(PromptLlmSkillSnapshot previous) { this.previous = previous; }
            public void Dispose() { CurrentSkills.Value = previous; }
        }

        internal static Func<int, int, AppAISkillDto> CreateSkillLoader()
        {
            HashSet<int> accessibleSources = null;
            return (sourceId, skillId) =>
            {
                accessibleSources ??= AppDataSourceRegisterBL.GetTenantAccessibleDataSourceIds();
                if (!accessibleSources.Contains(sourceId))
                    throw new InvalidOperationException("Skill data source is unavailable to the current tenant: " + sourceId);
                return AppAISkillBL.GetSkillById(sourceId, skillId);
            };
        }

        internal static IDisposable BeginWorkflowRun(IEnumerable<AppProjectWorkFlowActionDto> commands,
            Func<int, int, AppAISkillDto> loadSkill = null, Action<PromptLlmCapturedSkill> audit = null)
        {
            var snapshot = new PromptLlmSkillSnapshot(loadSkill ?? CreateSkillLoader(), audit ?? LogCapturedSkill);
            void Capture(IEnumerable<AppProjectWorkFlowActionDto> nodes)
            {
                foreach (var node in nodes ?? Enumerable.Empty<AppProjectWorkFlowActionDto>())
                {
                    if (node.ActionType == (int)EmAppTransactionCommandType.PromptAiLlm)
                    {
                        var cfg = node.ActionAttribute?.LlmPrompt;
                        var error = cfg == null ? "Prompt AI LLM settings are required." : cfg.Validate();
                        if (error != null) throw new InvalidOperationException(error);
                        foreach (var reference in PromptLlmSkillSnapshot.References(cfg)) snapshot.Resolve(reference);
                    }
                    var children = node.WorkflowChildTreeNodes?.AsEnumerable();
                    var edges = node.ActionAttribute?.ChildActionList;
                    if (edges?.Count > 0 && children != null)
                        children = children.Where(child => child.Id != null && edges.Any(edge => edge.CommandId == Convert.ToInt32(child.Id) && !edge.IsSkip));
                    Capture(children);
                }
            }
            Capture(commands);
            snapshot.Seal();
            var previous = CurrentSkills.Value;
            CurrentSkills.Value = snapshot;
            return new SkillScope(previous);
        }

        private static void LogCapturedSkill(PromptLlmCapturedSkill skill)
            => NLog.LogManager.GetCurrentClassLogger().Info("LLM skill snapshot source={0} skill={1} name={2} updated={3} sha256={4}",
                skill.DataSourceId, skill.SkillId, skill.Name, skill.UpdatedDate, skill.ContentHash);

        public static PromptLlmPromptResolution Preview(CommandLlmPromptPreviewRequestDto request)
        {
            if (request == null) throw new InvalidOperationException("Preview settings are required.");
            return ResolvePrompt(request.Setting, request.FieldValues, request.LoopKey, request.TransactionId,
                request.RecordId, new PromptLlmSkillSnapshot(CreateSkillLoader()));
        }

        internal static PromptLlmPromptResolution ResolvePrompt(CommandLlmPromptSettingDto setting,
            IDictionary<int, object> fields, string loopKey, int transactionId, object recordId, PromptLlmSkillSnapshot snapshot)
        {
            var error = setting == null ? "Prompt AI LLM settings are required." : setting.ValidatePrompt();
            if (error != null) throw new InvalidOperationException(error);
            var references = PromptLlmSkillSnapshot.References(setting).ToList();
            var resolved = references.Select(snapshot.Resolve).ToList();
            var inline = PromptLlmSkillSnapshot.InlineReferences(setting.PromptTemplate)
                .Select(s => (s.DataSourceId, s.SkillId)).ToHashSet();
            // An explicit token chooses placement; avoid also prepending that same selected skill.
            var leadingSkills = (setting.Skills ?? new()).DistinctBy(s => (s.DataSourceId, s.SkillId))
                .Where(s => !inline.Contains((s.DataSourceId, s.SkillId))).Select(s => snapshot.Resolve(s).Text);
            var prompt = BackgroundAgentExecution.ExpandPrompt(setting.PromptTemplate, loopKey, fields,
                null, transactionId, recordId, token => snapshot.Resolve(PromptLlmSkillSnapshot.ParseToken(token)).Text);
            return new() { Prompt = string.Join("\n\n", leadingSkills.Append(prompt)), Skills = resolved };
        }

        public static Task<string> ExecuteAsync(CommandLlmPromptSettingDto setting, AppClientIdentity identity,
            IDictionary<int, object> fields, string loopKey, int transactionId, object recordId,
            string batchNumber, CancellationToken cancellation = default)
        {
            var provider = AIConfigSettingBL.GetProvider(identity);
            var model = AIConfigSettingBL.GetModel(identity);
            return ExecuteCoreAsync(setting, fields, loopKey, transactionId, recordId,
                (prompt, ct) => SharedAgentEngine.CompleteOnceAsync(identity, null, prompt, ct),
                batchNumber, cancellation, provider, model, CreateSkillLoader());
        }

        internal static async Task<string> ExecuteCoreAsync(CommandLlmPromptSettingDto setting,
            IDictionary<int, object> fields, string loopKey, int transactionId, object recordId,
            Func<string, CancellationToken, Task<string>> complete, string batchNumber = null,
            CancellationToken cancellation = default, string provider = null, string model = null,
            Func<int, int, AppAISkillDto> loadSkill = null)
        {
            var error = setting == null ? "Prompt AI LLM settings are required." : setting.Validate();
            if (error != null) throw new InvalidOperationException(error);
            var resolution = ResolvePrompt(setting, fields, loopKey, transactionId, recordId,
                CurrentSkills.Value ?? new PromptLlmSkillSnapshot(loadSkill, LogCapturedSkill));
            var prompt = resolution.Prompt;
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
                // Models often wrap SQL/code in ```sql ... ```; Execute SQL needs bare text.
                result = StripMarkdownCodeFence(result);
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

        /// <summary>Remove a leading/trailing markdown fence (```sql … ```) so Execute SQL can run the body.</summary>
        public static string StripMarkdownCodeFence(string text)
        {
            text = (text ?? "").Trim();
            if (!text.StartsWith("```", StringComparison.Ordinal))
                return text;

            var start = text.IndexOf('\n');
            var end = text.LastIndexOf("```", StringComparison.Ordinal);
            if (start < 0 || end <= start)
                return text;

            return text.Substring(start + 1, end - start - 1).Trim();
        }
    }
}
