using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Plugin;
using App.BL.AIAgent.GenericAgent.DataAnalyze;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkillLib = App.BL.AppMgr.AiSkill.AppAISkillBL;
using SkillSetDto = App.BL.AIAgent.AiSkill.AppAgentSkillSetDto;
using AgentCatalogBL = App.BL.AIAgent.AiSkill.AppAgentSkillSetBL;

namespace App.BL.AIAgent.GenericAgent
{
    public sealed class UniversalSkillDraft
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string SkillContent { get; set; } = "";
    }

    public sealed class UniversalSkillSaveResult
    {
        public int SkillId { get; set; }
        public string Name { get; set; } = "";
        public bool Overwritten { get; set; }
    }

    public sealed class UniversalHandoffResult
    {
        public string TargetSkillKey { get; set; } = "";
        public string TargetSessionKey { get; set; } = "";
        public string TargetName { get; set; } = "";
        public string Summary { get; set; } = "";
        /// <summary>True when resuming an existing caller chat (branch return), not opening a new Specialist.</summary>
        public bool ReturnToCaller { get; set; }
        /// <summary>
        /// Frontend must auto-start a trunk turn after Return (platform continue).
        /// Always true for successful returnToCaller so the dock does not wait for the user to type CONTINUE.
        /// </summary>
        public bool PlatformContinuePending { get; set; }
        /// <summary>Workflow TransactionId when the caller was remapped to an editor-bound session.</summary>
        public int WorkflowTransactionId { get; set; }
        /// <summary>Agent-plan Current index after AdvanceAfterBranchReturn (informational).</summary>
        public int? AgentPlanCurrentStepIndex { get; set; }
        /// <summary>Finish | HandoffSpecialist | ContinueInPlace | NoPlan</summary>
        public string NextAction { get; set; } = "";
    }

    /// <summary>
    /// Universal-only skill draft/save and Specialist hand-off.
    /// Skills stay in AppAISkill. Hand-off metadata stays in MessagesJson.
    /// </summary>
    public static class UniversalAgentWorkflowBL
    {
        public const string SourceContextFileName = "_source_context.md";

        public static async Task<UniversalSkillDraft> DraftSkillAsync(
            AppClientIdentity identity,
            string sessionKey,
            CancellationToken ct)
        {
            var evidence = LoadEvidence(identity, sessionKey);
            if (!HasSavableWork(evidence))
                throw new InvalidOperationException("This chat has no completed work to save as a skill.");

            string raw = "";
            try
            {
                raw = await SharedAgentEngine.CompleteOnceAsync(
                    identity,
                    SkillDraftSystemPrompt,
                    evidence.Text,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal skill draft LLM failed");
            }

            var draft = ParseSkillDraft(raw) ?? FallbackSkillDraft(evidence);
            draft.Name = TrimTo(string.IsNullOrWhiteSpace(draft.Name) ? "Saved skill" : draft.Name.Trim(), 80);
            draft.Description = TrimTo((draft.Description ?? "").Trim(), 400);
            draft.SkillContent = FinalizeDraftSkillContent(draft.SkillContent, evidence);
            try
            {
                draft.SkillContent = await CompactSkillContentWithLlmAsync(
                    identity, draft.SkillContent, evidence, ct).ConfigureAwait(false);
                draft.SkillContent = FinalizeSkillContentAfterCompact(draft.SkillContent, evidence);
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal skill compact LLM failed");
            }
            return draft;
        }

        public static UniversalSkillSaveResult SaveSkill(
            AppClientIdentity identity,
            string sessionKey,
            string name,
            string description,
            string skillContent,
            bool overwriteExisting = false,
            int skillId = 0)
        {
            var dsId = ResolveDataSourceId(identity);
            if (dsId <= 0)
                throw new InvalidOperationException("Data source is not available.");
            if (string.IsNullOrWhiteSpace(skillContent))
                throw new InvalidOperationException("Skill instructions are required.");

            var evidence = LoadEvidence(identity, sessionKey);
            var trimmedName = NormalizeSkillName(name);
            var descriptionTrim = TrimTo((description ?? "").Trim(), 500);
            var contentTrim = FinalizeSavedSkillContent(skillContent, evidence);

            if (skillId > 0)
            {
                var linked = SkillLib.GetSkillById(dsId, skillId);
                if (linked == null)
                    throw new InvalidOperationException("This skill no longer exists.");
                var taken = SkillLib.FindSkillByName(dsId, trimmedName);
                if (taken != null && taken.SkillId != linked.SkillId)
                    throw new InvalidOperationException(
                        "A skill named \"" + taken.Name + "\" already exists.");
                linked.Name = trimmedName;
                linked.Description = descriptionTrim;
                linked.SkillContent = contentTrim;
                linked.IsActive = true;
                SkillLib.UpdateSkill(dsId, linked);
                UpsertSourceContextRef(dsId, linked.SkillId, evidence.Text);
                return new UniversalSkillSaveResult
                {
                    SkillId = linked.SkillId,
                    Name = trimmedName,
                    Overwritten = true
                };
            }

            var existing = SkillLib.FindSkillByName(dsId, trimmedName);
            if (existing != null && !overwriteExisting)
                throw new InvalidOperationException(
                    "A skill named \"" + existing.Name + "\" already exists. Confirm overwrite to replace its instructions.");

            if (existing != null)
            {
                existing.Description = descriptionTrim;
                existing.SkillContent = contentTrim;
                existing.IsActive = true;
                SkillLib.UpdateSkill(dsId, existing);
                UpsertSourceContextRef(dsId, existing.SkillId, evidence.Text);
                return new UniversalSkillSaveResult
                {
                    SkillId = existing.SkillId,
                    Name = existing.Name,
                    Overwritten = true
                };
            }

            var dto = new AppAISkillDto
            {
                Name = trimmedName,
                Description = descriptionTrim,
                SkillContent = contentTrim,
                IsActive = true,
                CreatedDate = DateTime.UtcNow,
                References = new List<AppAISkillRefDto>()
            };
            var createdId = SkillLib.CreateSkill(dsId, dto);
            if (createdId <= 0)
                throw new InvalidOperationException("Could not save skill.");

            UpsertSourceContextRef(dsId, createdId, evidence.Text);

            return new UniversalSkillSaveResult { SkillId = createdId, Name = trimmedName, Overwritten = false };
        }

        private static string NormalizeSkillName(string name)
        {
            var baseName = (name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "Saved skill";
            if (baseName.Length > 200) baseName = baseName.Substring(0, 200).TrimEnd();
            return baseName;
        }

        private static void UpsertSourceContextRef(int dataSourceId, int skillId, string evidenceText)
        {
            if (string.IsNullOrWhiteSpace(evidenceText)) return;
            var body = TrimTo(
                "Audit context for this skill. Not instructions.\n\n" + evidenceText,
                30000);
            try
            {
                var refs = SkillLib.GetRefsBySkillId(dataSourceId, skillId);
                var existing = refs?.FirstOrDefault(r =>
                    string.Equals((r.FileName ?? "").Trim(), SourceContextFileName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.FileContent = body;
                    existing.SortOrder = 1000;
                    SkillLib.UpdateRef(dataSourceId, existing);
                    return;
                }
                SkillLib.CreateRef(dataSourceId, new AppAISkillRefDto
                {
                    SkillId = skillId,
                    FileName = SourceContextFileName,
                    FileContent = body,
                    SortOrder = 1000,
                    CreatedDate = DateTime.UtcNow
                });
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal skill source context ref failed");
            }
        }

        public static async Task<UniversalHandoffResult> CreateHandoffAsync(
            AppClientIdentity identity,
            string sourceSessionKey,
            string targetSkillKey,
            string reason,
            CancellationToken ct,
            string sourceSkillKey = null,
            bool returnToCaller = false,
            string targetSessionKeyHint = null)
        {
            var userId = UserIdOf(identity);
            var dsId = ResolveDataSourceId(identity);
            if (userId <= 0 || dsId <= 0)
                throw new InvalidOperationException("User identity required.");

            var branchSkillKey = string.IsNullOrWhiteSpace(sourceSkillKey)
                ? GeneralAgentConstants.SkillKey
                : sourceSkillKey.Trim();
            if (GeneralAgentConstants.IsGeneralAgentKey(branchSkillKey))
                branchSkillKey = GeneralAgentConstants.SkillKey;

            // Branch return: resume the existing caller chat (often General) with outcomes.
            if (returnToCaller || GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey))
            {
                return CreateReturnToCaller(
                    identity,
                    sourceSessionKey.Trim(),
                    branchSkillKey,
                    reason,
                    targetSessionKeyHint,
                    targetSkillKey);
            }

            var agent = FindActiveSpecialist(dsId, targetSkillKey);
            if (agent == null)
                throw new InvalidOperationException("Specialist agent was not found or is inactive.");

            if (string.Equals(agent.SkillKey, branchSkillKey, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cannot hand off to the same Specialist.");

            var evidence = LoadEvidence(identity, sourceSessionKey, branchSkillKey);
            var summary = await WriteHandoffSummaryAsync(identity, evidence, agent, reason, ct).ConfigureAwait(false);
            summary = EnsureHandoffSummaryKeepsUserGoal(summary, evidence);
            var targetName = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();

            var sourceAgentLabel = ResolveSourceAgentLabel(dsId, branchSkillKey);
            var sourceAgentCode = GeneralAgentConstants.IsGeneralAgentKey(branchSkillKey)
                ? "UniversalAgent"
                : branchSkillKey;

            var targetSessionKey = AppGenericAgentSessionBL.CreateChat(agent.SkillKey, userId, dsId);
            if (string.IsNullOrWhiteSpace(targetSessionKey))
                throw new InvalidOperationException("Could not create the Specialist chat.");

            var sourceKey = sourceSessionKey.Trim();
            var copied = AgentDataAnalyzeCacheBL.CopySession(sourceKey, targetSessionKey);
            // Export/PDF transfer rules ("Do NOT call APIs") must NOT land on Import/API/Workflow
            // config specialists — they misread it as skip create_from_api / capture_sample.
            var transferBlock = IsConfigSpecialistSkill(agent.SkillKey)
                ? null
                : BuildTransferredDataInstructions(copied, sourceKey);
            var prerequisiteRecovery = AgentCapabilityRoutingBL.IsPrerequisiteReason(reason);
            var branchBlock = prerequisiteRecovery ? "" : BuildSpecialistBranchHandoffInstructions(agent.SkillKey);
            if (prerequisiteRecovery)
                branchBlock += "\n\nPREREQUISITE RECOVERY ONLY: " + reason
                    + "\nComplete only this missing capability, then returnToCaller. The caller's original step is unfinished and must resume at the same plan pointer; do not complete a later planned branch.";
            // Mode/id from Workflow handoff reason/seedGoal only — not LLM summary (may cite leftover ids).
            // URL hints may also come from summary/user request text for Import CREATE resolve-by-URL.
            var importModeStamp = prerequisiteRecovery ? new ImportBranchModeStamp()
                : BuildImportBranchModeStamp(agent.SkillKey, reason, summary);
            if (!string.IsNullOrWhiteSpace(importModeStamp.TrustedModifySettingIdText)
                && int.TryParse(importModeStamp.TrustedModifySettingIdText, out var modifySid)
                && modifySid > 0)
            {
                // Workflow decided MODIFY — authorize that id for returnToCaller in the new Import chat.
                WorkflowFillReuseGateBL.MarkTrustedImportSetting(targetSessionKey, modifySid, dsId);
            }
            var originalBlock = BuildOriginalUserRequestBlock(evidence);
            var content =
                "Transferred from " + sourceAgentLabel + ".\n\n"
                + (string.IsNullOrWhiteSpace(originalBlock) ? "" : originalBlock + "\n\n")
                + summary.Trim()
                + (string.IsNullOrWhiteSpace(importModeStamp.StampLine) ? "" : "\n\n" + importModeStamp.StampLine)
                + (string.IsNullOrWhiteSpace(branchBlock) ? "" : "\n\n" + branchBlock)
                + (string.IsNullOrWhiteSpace(transferBlock) ? "" : "\n\n" + transferBlock);

            var sourceDetail = AppGenericAgentSessionBL.LoadBySessionKey(
                sourceKey, branchSkillKey, userId, dsId);
            // Result cards are for export/analyze handoffs — not Import Setting / config leaves.
            var lastRenders = IsConfigSpecialistSkill(agent.SkillKey)
                ? null
                : ExtractLastDataRenders(sourceDetail?.Messages);
            if (lastRenders != null && lastRenders.Count > 0)
            {
                AppGenericAgentSessionBL.AppendMessage(
                    targetSessionKey,
                    agent.SkillKey,
                    userId,
                    dsId,
                    new JObject
                    {
                        ["role"] = "assistant",
                        ["content"] = "Results transferred from " + sourceAgentLabel + " (same card/query output — do not re-fetch).",
                        ["dataRenders"] = new JArray(lastRenders.Select(r => r.DeepClone())),
                        ["sourceAgent"] = sourceAgentCode,
                        ["sourceSessionKey"] = sourceKey
                    });
            }

            AppGenericAgentSessionBL.AppendMessage(
                targetSessionKey,
                agent.SkillKey,
                userId,
                dsId,
                new JObject
                {
                    ["role"] = "user",
                    ["content"] = content,
                    ["sourceAgent"] = sourceAgentCode,
                    ["sourceSessionKey"] = sourceKey,
                    ["prerequisiteRecovery"] = prerequisiteRecovery,
                    ["handoffSummary"] = summary.Trim()
                });
            AppGenericAgentSessionBL.TryAutoTitle(targetSessionKey, agent.SkillKey, userId, content);

            // Seed trunk agentPlan so leaf Plan Rail / Plan tab stay visible (same as Return path).
            // Text-only "Original user request / agent plan" is not enough for the UI rail.
            try
            {
                var priorPlan = AgentPlanBL.TryFindLatest(sourceDetail?.Messages);
                if (priorPlan != null)
                {
                    var planSnapshot = AgentPlanBL.Clone(priorPlan) ?? priorPlan;
                    AgentPlanBL.NormalizeSubStepsInPlace(planSnapshot);
                    AppGenericAgentSessionBL.AppendMessage(
                        targetSessionKey,
                        agent.SkillKey,
                        userId,
                        dsId,
                        new JObject
                        {
                            ["role"] = "assistant",
                            ["content"] = "Agent plan carried from " + sourceAgentLabel + ".",
                            ["agentPlan"] = JObject.FromObject(planSnapshot),
                            ["platformPlanSnapshot"] = true
                        });
                }
            }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Persist agent plan on specialist handoff must not fail handoff");
            }

            AppGenericAgentSessionBL.AppendMessage(
                sourceSessionKey.Trim(),
                branchSkillKey,
                userId,
                dsId,
                new JObject
                {
                    ["role"] = "assistant",
                    ["content"] = "Handed off to " + targetName + ".",
                    ["handoff"] = new JObject
                    {
                        ["targetSkillKey"] = agent.SkillKey,
                        ["targetSessionKey"] = targetSessionKey,
                        ["targetName"] = targetName,
                        ["summary"] = summary.Trim()
                    }
                });

            return new UniversalHandoffResult
            {
                TargetSkillKey = agent.SkillKey,
                TargetSessionKey = targetSessionKey,
                TargetName = targetName,
                Summary = summary.Trim(),
                ReturnToCaller = false
            };
        }

        /// <summary>
        /// Resume the existing caller session (General or prior Specialist) after a branch finishes.
        /// </summary>
        public static UniversalHandoffResult CreateReturnToCaller(
            AppClientIdentity identity,
            string branchSessionKey,
            string branchSkillKey,
            string reason,
            string targetSessionKeyHint = null,
            string targetSkillKeyHint = null)
        {
            var userId = UserIdOf(identity);
            var dsId = ResolveDataSourceId(identity);
            if (userId <= 0 || dsId <= 0)
                throw new InvalidOperationException("User identity required.");

            branchSessionKey = (branchSessionKey ?? "").Trim();
            branchSkillKey = GeneralAgentConstants.IsGeneralAgentKey(branchSkillKey)
                ? GeneralAgentConstants.SkillKey
                : (branchSkillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(branchSessionKey) || string.IsNullOrWhiteSpace(branchSkillKey))
                throw new InvalidOperationException("Branch chat identity required.");

            if (!SpecialistHandoffPlugin.TryResolveCaller(
                    new AgentToolContext
                    {
                        ChatSessionKey = branchSessionKey,
                        SkillKey = branchSkillKey,
                        UserId = userId,
                        DataSourceId = dsId
                    },
                    out var callerSkill,
                    out var callerSession,
                    out var callerLabel))
            {
                // Fallback to explicit hints from the Hand-off card.
                callerSession = (targetSessionKeyHint ?? "").Trim();
                callerSkill = SpecialistHandoffPlugin.NormalizeCallerSkillKey(targetSkillKeyHint);
                callerLabel = GeneralAgentConstants.IsGeneralAgentKey(callerSkill)
                    ? "General Agent"
                    : ResolveSourceAgentLabel(dsId, callerSkill);
            }

            if (string.IsNullOrWhiteSpace(callerSession) || string.IsNullOrWhiteSpace(callerSkill))
                throw new InvalidOperationException(
                    "No caller session found to return to. Open this branch via Hand-off so sourceSessionKey is recorded.");

            if (GeneralAgentConstants.IsGeneralAgentKey(callerSkill))
                callerSkill = GeneralAgentConstants.SkillKey;

            var branchLabel = ResolveSourceAgentLabel(dsId, branchSkillKey);
            var outcomes = string.IsNullOrWhiteSpace(reason)
                ? "Branch work completed."
                : reason.Trim();

            var evidence = LoadEvidence(identity, branchSessionKey, branchSkillKey);
            var originalBlock = BuildOriginalUserRequestBlock(evidence);
            var branchDetail = AppGenericAgentSessionBL.LoadBySessionKey(branchSessionKey, branchSkillKey, userId, dsId);
            var prerequisiteRecovery = AgentCapabilityRoutingBL.IsPrerequisiteBranch(branchDetail?.Messages);

            // Prefer editor-bound Workflow chat (wfId>0) so Return opens Workflow editor dock, not list Agent chat.
            var unboundCallerSession = callerSession;
            if (!prerequisiteRecovery)
                TryRemapWorkflowCallerToEditorSession(
                    userId, dsId, ref callerSession, callerSkill, outcomes, evidence);

            AgentPlan advancedPlan = null;
            try
            {
                var callerDetail = AppGenericAgentSessionBL.LoadBySessionKey(
                    callerSession, callerSkill, userId, dsId);
                if ((callerDetail?.Messages == null || callerDetail.Messages.Count == 0)
                    && !string.Equals(unboundCallerSession, callerSession, StringComparison.OrdinalIgnoreCase))
                {
                    callerDetail = AppGenericAgentSessionBL.LoadBySessionKey(
                        unboundCallerSession, callerSkill, userId, dsId);
                }
                var priorPlan = AgentPlanBL.TryFindLatest(callerDetail?.Messages);
                advancedPlan = AgentPlanRuntimeBL.AdvanceAfterBranchReturn(priorPlan, branchSkillKey, prerequisiteRecovery);
                // Import Setting Return must not jump to Done while Import tasks still need bind/FilePath.
                if (!prerequisiteRecovery && advancedPlan != null
                    && string.Equals(branchSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
                {
                    var wfForClamp = TryParseWorkflowIdFromSessionKey(callerSession);
                    if (wfForClamp <= 0)
                        wfForClamp = TryFindWorkflowIdInText(
                            outcomes + " " + originalBlock + " " + (evidence?.Text ?? ""));
                    var bindNeeded = AgentPlanRuntimeBL.WorkflowImportBindStillNeeded(wfForClamp);
                    advancedPlan = AgentPlanRuntimeBL.ClampImportReturnAwayFromPrematureDone(
                        advancedPlan, bindNeeded);
                }
            }
            catch (Exception swallowed)
            {
                SwallowLog.Write(swallowed, "Advance agent plan on return must not fail handoff");
            }

            var wfIdForContent = TryParseWorkflowIdFromSessionKey(callerSession);
            if (wfIdForContent <= 0)
                wfIdForContent = TryFindWorkflowIdInText(
                    outcomes + " " + originalBlock + " " + (evidence?.Text ?? "") + " " + (evidence?.Goal ?? ""));

            var content = new StringBuilder();
            content.AppendLine("Returned from " + branchLabel + " " + (prerequisiteRecovery ? AgentCapabilityRoutingBL.PrerequisiteReturnStatus : "(branch complete)."));
            content.AppendLine();
            content.AppendLine("Branch outcomes:");
            content.AppendLine("- " + TrimTo(OneLine(outcomes), 800));
            if (wfIdForContent > 0)
                content.AppendLine("- Workflow Transaction ID " + wfIdForContent);
            content.AppendLine();
            if (!string.IsNullOrWhiteSpace(originalBlock))
            {
                content.AppendLine(originalBlock);
                content.AppendLine();
            }
            var remaining = AgentPlanBL.FormatRemaining(advancedPlan);
            if (!string.IsNullOrWhiteSpace(remaining))
            {
                content.AppendLine(remaining);
                content.AppendLine();
            }
            if (!prerequisiteRecovery && string.Equals(callerSkill, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(branchSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var bindNote = TryAutoBindImportSettingOnWorkflowReturn(
                    wfIdForContent, outcomes, evidence, callerSession, dsId,
                    out var boundSettingId, out var boundCommandId);
                if (!string.IsNullOrWhiteSpace(bindNote))
                {
                    content.AppendLine(bindNote);
                    content.AppendLine();
                }

                if (boundSettingId > 0)
                {
                    content.AppendLine(
                        "Platform already bound Import Setting " + boundSettingId
                        + (boundCommandId > 0 ? (" on Import task commandId=" + boundCommandId) : "")
                        + " (jsonImportSettingId / excelImportSettingId / restApiDbImportSettingId — same as editor dropdown). "
                        + "Call request_workflow_reload NOW so the left editor shows the setting. "
                        + "JSON/Excel (66/76): then MANDATORY FilePath gate — ask_user source type "
                        + "(server folder/file, URL, FTP folder/file, App File MGT folder/file) → "
                        + "workflow_pick_live_import_source OR ask_user for path/URL → "
                        + "workflow_config_one_task filePath (platform auto-applies); "
                        + "API Import (71): FilePath not required — continue list→loop→detail / Iteration KEY. "
                        + "platform auto-publishes Add To Main Menu when applicable; request_workflow_reload. "
                        + "✗ Do NOT propose returnToCaller. ✗ Do NOT hand off Import Setting again for the same bind. "
                        + "✗ Do NOT leave Import Setting id empty/0 on remaining unbound Import tasks.");
                }
                else
                {
                    content.AppendLine(
                        "Next (Workflow trunk): IMMEDIATELY workflow_config_one_task optionsJson="
                        + "{jsonImportSettingId or excelImportSettingId or restApiDbImportSettingId} "
                        + "(platform auto-applies — no Apply card); request_workflow_reload; "
                        + "JSON/Excel (66/76): then MANDATORY FilePath gate — ask_user source type "
                        + "(server folder/file, URL, FTP folder/file, App File MGT folder/file) → "
                        + "workflow_pick_live_import_source OR ask_user for path/URL → "
                        + "workflow_config_one_task filePath (platform auto-applies — no Apply card); "
                        + "API Import (71): skip FilePath — bind restApiDbImportSettingId then continue Iteration/detail. "
                        + "platform auto-publishes Add To Main Menu under Workflow Automation when applicable; "
                        + "request_workflow_reload. "
                        + "Do NOT invent FilePath. Do NOT hand off Import Setting again for the same bind. "
                        + "Do NOT propose returnToCaller.");
                }
                content.AppendLine();
            }
            if (prerequisiteRecovery)
            {
                content.AppendLine("Resume the SAME caller step and sub-step using the prerequisite outcomes. The caller's original work is unfinished. Do not skip to a later branch or mark the whole step complete.");
            }
            else if (string.Equals(callerSkill, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(branchSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                // Any non-Import specialist return: follow remaining plan via Runtime — never re-open same branch.
                content.AppendLine(
                    AgentPlanRuntimeBL.FormatResumeAfterSpecialistReturn(advancedPlan, branchSkillKey));
                content.AppendLine();
            }
            else if (!(string.Equals(callerSkill, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                       && string.Equals(branchSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)))
            {
                content.AppendLine(
                    "Resume the agent plan at the next remaining node (plan-driven). " +
                    "Hand off the Current step's Specialist, continue Workflow-owned work, or finish if Done. " +
                    "Do not re-do work this branch already completed. Never invent Form/Workflow/API unless the trunk asks.");
            }

            // Ensure editor session exists + adopt list transcript before appending return turns.
            if (!string.Equals(unboundCallerSession, callerSession, StringComparison.OrdinalIgnoreCase)
                && string.Equals(callerSkill, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
            {
                AppGenericAgentSessionBL.EnsureWorkflowConfigSession(callerSession, userId, dsId);
                AppGenericAgentSessionBL.CopyMessagesIfTargetShorter(
                    unboundCallerSession, callerSession, callerSkill, userId, dsId);
            }

            AgentDataAnalyzeCacheBL.CopySession(branchSessionKey, callerSession);

            var nextAction = AgentPlanRuntimeBL.ResolveNextAction(advancedPlan);
            var nextActionName = nextAction?.Kind.ToString() ?? AgentPlanRuntimeBL.NextActionKind.NoPlan.ToString();

            AppGenericAgentSessionBL.AppendMessage(
                callerSession,
                callerSkill,
                userId,
                dsId,
                new JObject
                {
                    ["role"] = "user",
                    ["content"] = content.ToString().Trim(),
                    ["sourceAgent"] = GeneralAgentConstants.IsGeneralAgentKey(branchSkillKey)
                        ? "UniversalAgent"
                        : branchSkillKey,
                    ["sourceSessionKey"] = branchSessionKey,
                    ["branchReturn"] = true,
                    ["prerequisiteRecovery"] = prerequisiteRecovery,
                    // Frontend + SharedAgentEngine: force a trunk turn (do not wait for typed CONTINUE).
                    ["platformContinue"] = true,
                    ["platformContinueNonce"] = Guid.NewGuid().ToString("N"),
                    ["returnedSkillKey"] = branchSkillKey,
                    ["nextAction"] = nextActionName,
                    ["agentPlanCurrentStepIndex"] = advancedPlan?.CurrentStepIndex
                });

            if (advancedPlan != null)
            {
                try
                {
                    AppGenericAgentSessionBL.AppendMessage(
                        callerSession,
                        callerSkill,
                        userId,
                        dsId,
                        new JObject
                        {
                            ["role"] = "assistant",
                            ["content"] = "Agent plan updated after return from " + branchLabel + ".",
                            ["agentPlan"] = JObject.FromObject(advancedPlan),
                            ["platformPlanSnapshot"] = true
                        });
                }
                catch (Exception swallowed)
                {
                    SwallowLog.Write(swallowed, "Persist advanced agent plan on return must not fail handoff");
                }
            }

            var summary = TrimTo(OneLine(outcomes), 400);
            if (wfIdForContent > 0 && summary.IndexOf("Workflow", StringComparison.OrdinalIgnoreCase) < 0)
                summary = TrimTo("Workflow Transaction ID " + wfIdForContent + ". " + summary, 400);

            AppGenericAgentSessionBL.AppendMessage(
                branchSessionKey,
                branchSkillKey,
                userId,
                dsId,
                new JObject
                {
                    ["role"] = "assistant",
                    ["content"] = "Returned to " + (string.IsNullOrWhiteSpace(callerLabel) ? "caller" : callerLabel) + ".",
                    ["handoff"] = new JObject
                    {
                        ["targetSkillKey"] = callerSkill,
                        ["targetSessionKey"] = callerSession,
                        ["targetName"] = string.IsNullOrWhiteSpace(callerLabel) ? callerSkill : callerLabel,
                        ["summary"] = summary,
                        ["returnToCaller"] = true,
                        ["platformContinuePending"] = true,
                        ["workflowTransactionId"] = wfIdForContent > 0 ? wfIdForContent : 0
                    }
                });

            return new UniversalHandoffResult
            {
                TargetSkillKey = callerSkill,
                TargetSessionKey = callerSession,
                TargetName = string.IsNullOrWhiteSpace(callerLabel) ? callerSkill : callerLabel,
                Summary = summary,
                ReturnToCaller = true,
                PlatformContinuePending = true,
                WorkflowTransactionId = wfIdForContent > 0 ? wfIdForContent : 0,
                AgentPlanCurrentStepIndex = advancedPlan?.CurrentStepIndex,
                NextAction = nextActionName
            };
        }

        /// <summary>
        /// If caller is Workflow list chat (workflow-config:{user}:0:…), remap to editor-bound key
        /// when a Workflow Transaction ID can be recovered from outcomes / evidence / messages.
        /// </summary>
        static void TryRemapWorkflowCallerToEditorSession(
            int userId,
            int dsId,
            ref string callerSession,
            string callerSkill,
            string outcomes,
            ChatEvidence evidence)
        {
            if (!string.Equals(callerSkill, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                return;
            var wfId = TryParseWorkflowIdFromSessionKey(callerSession);
            if (wfId > 0) return;

            wfId = TryFindWorkflowIdInText(outcomes ?? "");
            if (wfId <= 0)
                wfId = TryFindWorkflowIdInText((evidence?.Text ?? "") + " " + (evidence?.Goal ?? "") + " " + (evidence?.FinalAnswer ?? ""));
            if (wfId <= 0)
            {
                try
                {
                    var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                        callerSession, callerSkill, userId, dsId);
                    wfId = TryFindWorkflowIdInMessages(detail?.Messages);
                }
                catch (Exception swallowed)
                {
                    SwallowLog.Write(swallowed, "Scan caller chat for Workflow id on return");
                }
            }
            if (wfId <= 0) return;

            var scope = TryParseScopeFromWorkflowSessionKey(callerSession);
            if (string.IsNullOrWhiteSpace(scope)) scope = "default";
            callerSession = WorkflowConfigConstants.MakeChatKey(userId, wfId, scope);
        }

        static readonly Regex SettingParameterIdRegex = new Regex(
            @"(?:settingParameterId|restApiDbImportSettingId|jsonImportSettingId|excelImportSettingId|"
            + @"Import\s+Setting\s+(?:Parameter\s+)?ID|Setting\s+Parameter\s+ID|Setting\s+ID)"
            + @"\s*[=:#\s]\s*(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// After Import Setting returns: bind settingParameterId onto the Workflow Import task
        /// (same as editor JSON Import Setting dropdown) so the user does not wait for the agent.
        /// </summary>
        static string TryAutoBindImportSettingOnWorkflowReturn(
            int workflowTransactionId,
            string outcomes,
            ChatEvidence evidence,
            string workflowChatSessionKey,
            int dataSourceId,
            out int boundSettingId,
            out int boundCommandId)
        {
            boundSettingId = 0;
            boundCommandId = 0;
            if (workflowTransactionId <= 0) return null;

            try
            {
                var hay = (outcomes ?? "") + " " + (evidence?.Text ?? "") + " " + (evidence?.Goal ?? "") + " " + (evidence?.FinalAnswer ?? "");
                var m = SettingParameterIdRegex.Match(hay);
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out var settingId) || settingId <= 0)
                    return "Platform could not parse settingParameterId from Import Setting outcomes — bind via workflow_config_one_task.";

                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(workflowTransactionId, null);
                var commands = dto?.CommandActionList;
                if (commands == null || commands.Count == 0)
                    return "Workflow " + workflowTransactionId + " has no tasks to bind.";

                // Prefer first unbound Import task: REST 71 (list→loop) then JSON/Excel 66/76.
                AppProjectWorkFlowActionExDto target = null;
                var boundAsRest = false;
                foreach (var c in commands)
                {
                    if (c == null || c.ActionType != WorkflowContractCatalog.RestApiImportActionType)
                        continue;
                    var attr = c.ActionAttribute ?? new AppActionAttributeDto();
                    c.ActionAttribute = attr;
                    if (attr.RestApiDbImportSettingId.HasValue && attr.RestApiDbImportSettingId.Value > 0
                        && attr.RestApiDbImportSettingId.Value != settingId)
                        continue;
                    if (attr.RestApiDbImportSettingId.HasValue && attr.RestApiDbImportSettingId.Value > 0)
                        continue; // already bound (same or other) — leave for sibling tasks
                    attr.RestApiDbImportSettingId = settingId;
                    target = c;
                    boundAsRest = true;
                    break;
                }
                if (target == null)
                {
                    foreach (var c in commands)
                    {
                        if (c == null) continue;
                        var isJson = c.ActionType == WorkflowContractCatalog.JsonImportActionType
                            || c.ActionType == WorkflowContractCatalog.MultiJsonImportActionType;
                        var isExcel = c.ActionType == WorkflowContractCatalog.ExcelImportActionType
                            || c.ActionType == WorkflowContractCatalog.MultiExcelImportActionType;
                        if (!isJson && !isExcel) continue;

                        var attr = c.ActionAttribute ?? new AppActionAttributeDto();
                        c.ActionAttribute = attr;
                        if (isJson)
                        {
                            if (attr.JsonImportSettingId.HasValue && attr.JsonImportSettingId.Value > 0)
                                continue;
                            attr.JsonImportSettingId = settingId;
                            target = c;
                            break;
                        }

                        if (attr.ExcelImportSettingId.HasValue && attr.ExcelImportSettingId.Value > 0)
                            continue;
                        attr.ExcelImportSettingId = settingId;
                        target = c;
                        break;
                    }
                }

                if (target == null)
                    return "No unbound Import task (71/66/76) found on Workflow " + workflowTransactionId
                        + " — add_task first or bind manually.";

                var save = AppTransactionCommandBL.SaveOneWorkflowAutomation(dto);
                if (save == null || save.ValidationResult.HasErrors)
                    return "Auto-bind settingParameterId=" + settingId + " failed on save.";

                AppCacheManagerBL.RefreshOneHierarchyTransaction(workflowTransactionId);
                boundSettingId = settingId;
                boundCommandId = target.Id == null ? 0 : Convert.ToInt32(target.Id);
                // Returned from Import Setting branch this session — safe to auto-bind / re-bind later.
                WorkflowFillReuseGateBL.MarkTrustedImportSetting(workflowChatSessionKey, settingId, dataSourceId);
                var bindField = boundAsRest ? "restApiDbImportSettingId" : "jsonImportSettingId/excelImportSettingId";
                return "✓ Platform auto-bound Import Setting " + settingId
                    + " (" + bindField + ") onto task '" + (target.Name ?? "") + "' (commandId=" + boundCommandId
                    + ") — same as selecting it in File / Import Settings.";
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Auto-bind Import Setting on Workflow return");
                return "Auto-bind Import Setting failed (" + ex.Message + ") — use workflow_config_one_task.";
            }
        }

        static int TryParseWorkflowIdFromSessionKey(string sessionKey)
        {
            var m = Regex.Match(sessionKey ?? "", @"^workflow-config:\d+:(\d+):", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            return int.TryParse(m.Groups[1].Value, out var id) ? id : 0;
        }

        static string TryParseScopeFromWorkflowSessionKey(string sessionKey)
        {
            var m = Regex.Match(sessionKey ?? "", @"^workflow-config:\d+:\d+:(.+)$", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        static int TryFindWorkflowIdInText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            var patterns = new[]
            {
                @"Workflow(?:\s+Transaction)?\s*ID[:\s#]*(\d+)",
                @"workflowTransactionId[=:\s""']+(\d+)",
                @"create_workflow[^\d]{0,40}(\d{3,})",
            };
            foreach (var p in patterns)
            {
                var m = Regex.Match(text, p, RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var id) && id > 0)
                    return id;
            }
            return 0;
        }

        static int TryFindWorkflowIdInMessages(List<JObject> messages)
        {
            if (messages == null || messages.Count == 0) return 0;
            for (var i = messages.Count - 1; i >= 0; i--)
            {
                var m = messages[i];
                if (m == null) continue;
                var c = (m.Value<string>("content") ?? "") + " " + (m.ToString(Formatting.None) ?? "");
                var id = TryFindWorkflowIdInText(c);
                if (id > 0) return id;
            }
            return 0;
        }

        static string ResolveSourceAgentLabel(int dataSourceId, string sourceSkillKey)
        {
            if (GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey))
                return "General Agent";
            var src = FindActiveSpecialist(dataSourceId, sourceSkillKey);
            if (src == null) return sourceSkillKey;
            return string.IsNullOrWhiteSpace(src.DisplayName) ? src.SkillKey : src.DisplayName.Trim();
        }

        public static SkillSetDto FindActiveSpecialist(int dataSourceId, string skillKeyOrName)
        {
            var key = (skillKeyOrName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key) || GeneralAgentConstants.IsGeneralAgentKey(key))
                return null;
            var agents = dataSourceId > 0 ? AgentCatalogBL.GetAll(dataSourceId) : AgentCatalogBL.GetAll();
            return (agents ?? new List<SkillSetDto>())
                .FirstOrDefault(a => a != null && (
                    string.Equals(a.SkillKey, key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.DisplayName, key, StringComparison.OrdinalIgnoreCase)));
        }

        private static async Task<string> WriteHandoffSummaryAsync(
            AppClientIdentity identity,
            ChatEvidence evidence,
            SkillSetDto agent,
            string reason,
            CancellationToken ct)
        {
            var targetName = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
            var user = new StringBuilder();
            user.AppendLine("Target Specialist: " + targetName + " (" + agent.SkillKey + ")");
            if (!string.IsNullOrWhiteSpace(agent.Description))
                user.AppendLine("Specialist description: " + agent.Description.Trim());
            if (!string.IsNullOrWhiteSpace(reason))
                user.AppendLine("Why this Specialist was proposed: " + TrimTo(reason.Trim(), 500));
            user.AppendLine();
            user.AppendLine(string.IsNullOrWhiteSpace(evidence.Text) ? "(no chat evidence)" : evidence.Text);

            string raw = "";
            try
            {
                raw = await SharedAgentEngine.CompleteOnceAsync(
                    identity,
                    HandoffSummarySystemPrompt,
                    user.ToString(),
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal handoff summary LLM failed");
            }

            var summary = StripFences(raw);
            if (string.IsNullOrWhiteSpace(summary) || summary.IndexOf("Goal:", StringComparison.OrdinalIgnoreCase) < 0)
                summary = FallbackHandoffSummary(evidence, reason);
            return summary.Trim();
        }

        private static ChatEvidence LoadEvidence(
            AppClientIdentity identity,
            string sessionKey,
            string skillKey = null)
        {
            var userId = UserIdOf(identity);
            var dsId = ResolveDataSourceId(identity);
            var key = string.IsNullOrWhiteSpace(skillKey)
                ? GeneralAgentConstants.SkillKey
                : skillKey.Trim();
            if (GeneralAgentConstants.IsGeneralAgentKey(key))
                key = GeneralAgentConstants.SkillKey;
            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                sessionKey?.Trim(),
                key,
                userId,
                dsId);
            return BuildEvidence(detail?.Messages);
        }

        private static ChatEvidence BuildEvidence(List<JObject> messages)
        {
            var ev = new ChatEvidence();
            if (messages == null) return ev;

            var trace = new StringBuilder();
            var userCount = 0;
            string pendingUserVerbatim = null;
            List<ProvenToolStep> lastProvenChain = null;
            string goalUserVerbatim = null;

            foreach (var m in messages)
            {
                if (m == null) continue;
                var role = m.Value<string>("role") ?? "";
                if (string.Equals(role, "system", StringComparison.OrdinalIgnoreCase)) continue;
                var content = ExtractContent(m["content"]);
                if (content == "[session_start]" || content == "[run_in_progress]") continue;

                if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(content)) continue;
                    var isDecision = m.Value<bool?>("askUserAnswer") == true;
                    var trimmedUser = content.Trim();
                    if (!isDecision)
                    {
                        pendingUserVerbatim = trimmedUser;
                        if (string.IsNullOrWhiteSpace(goalUserVerbatim))
                            goalUserVerbatim = pendingUserVerbatim;
                        AddUserRequestLine(ev, trimmedUser);
                        CollectUserLimits(trimmedUser, ev);
                    }
                    userCount++;
                    if (userCount > 8) continue;
                    var line = TrimTo(OneLine(content), 400);
                    if (!isDecision && string.IsNullOrWhiteSpace(ev.Goal))
                        ev.Goal = line;
                    foreach (var constraint in ExtractUserFilterLines(content))
                    {
                        if (!ev.UserFilterLines.Any(x => string.Equals(x, constraint, StringComparison.OrdinalIgnoreCase)))
                            ev.UserFilterLines.Add(constraint);
                    }
                    trace.AppendLine(isDecision ? "User decision: " + line : "User request: " + line);
                    continue;
                }

                if (!string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase)) continue;
                if (m["handoff"] == null && !string.IsNullOrWhiteSpace(content))
                    ev.FinalAnswer = TrimTo(OneLine(content), 600);

                var steps = m["toolSteps"] as JArray;
                if (steps == null || steps.Count == 0) continue;

                var chain = BuildProvenChainFromSteps(steps);
                if (chain.Count > 0)
                {
                    lastProvenChain = chain;
                    if (!string.IsNullOrWhiteSpace(pendingUserVerbatim))
                        goalUserVerbatim = pendingUserVerbatim;
                }

                foreach (var step in steps.OfType<JObject>())
                {
                    if (ev.ToolNames.Count >= 24) break;
                    var name = (step.Value<string>("toolName") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (string.Equals(name, "propose_specialist_handoff", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!ev.ToolNames.Any(t => string.Equals(t, name, StringComparison.OrdinalIgnoreCase)))
                        ev.ToolNames.Add(name);
                    trace.AppendLine("Tool call: " + name);
                    var args = TrimTo(OneLine(step.Value<string>("args")), 350);
                    if (!string.IsNullOrWhiteSpace(args))
                        trace.AppendLine("Arguments: " + args);
                    trace.AppendLine("Result shape: " + ResultShape(step.Value<string>("result")));
                }
            }

            ev.GoalVerbatim = goalUserVerbatim;
            // Prefer the richest real user ask (forms + import often lost when first/last turn is a short gate answer).
            var bestGoal = (ev.UserRequestLines ?? new List<string>())
                .Where(LooksLikeRealUserGoal)
                .OrderByDescending(s => s.Length)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(bestGoal))
            {
                ev.GoalVerbatim = bestGoal;
                ev.Goal = TrimTo(OneLine(bestGoal), 400);
            }
            else if (!string.IsNullOrWhiteSpace(goalUserVerbatim) && LooksLikeRealUserGoal(goalUserVerbatim))
            {
                ev.GoalVerbatim = goalUserVerbatim;
            }
            ev.ProvenChain = lastProvenChain ?? new List<ProvenToolStep>();
            if (ev.ProvenChain.Count > 0)
            {
                ev.AllowedTools = ev.ProvenChain
                    .Select(s => s.ToolName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                ev.ToolNames = ev.AllowedTools.ToList();
            }
            ev.RowLimitHint = ExtractRowLimitHint(ev.ProvenChain, ev.GoalVerbatim);
            if (ev.LatestDisplayLimit.HasValue)
                ev.RowLimitHint = ev.LatestDisplayLimit;
            ev.SqlTopLimit = ExtractSqlTopFromChain(ev.ProvenChain);
            if (string.IsNullOrWhiteSpace(ev.SortHint))
                ev.SortHint = InferSortHint(ev.UserRequestLines, ev.ProvenChain);

            var sb = new StringBuilder();
            sb.AppendLine("=== DRAFT RULES ===");
            sb.AppendLine("- skillContent must follow the proven tool chain order in # Do.");
            sb.AppendLine("- List ONLY tools under ALLOWED TOOLS. Do not add tools that never ran.");
            sb.AppendLine("- No persona / Role section. Use # When to use, # Do, # Tools, # Notes only.");
            sb.AppendLine("- Never paraphrase data filters: copy exact column names and predicates from PROVEN SQL / USER FILTER LINES.");
            sb.AppendLine("- Do NOT substitute Extension/FileType for Description (or any column) unless that column appears in proven SQL or user filter lines.");
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(ev.GoalVerbatim))
            {
                sb.AppendLine("=== PRIMARY USER REQUEST (last before successful run) ===");
                sb.AppendLine(TrimTo(ev.GoalVerbatim, 800));
                sb.AppendLine();
            }
            if (ev.UserRequestLines.Count > 0)
            {
                sb.AppendLine("=== ALL USER REQUESTS (cumulative; apply every constraint that still applies) ===");
                for (var i = 0; i < ev.UserRequestLines.Count; i++)
                    sb.AppendLine((i + 1) + ". " + ev.UserRequestLines[i]);
                sb.AppendLine();
            }
            if (ev.ProvenChain.Count > 0)
            {
                sb.AppendLine("=== PROVEN TOOL CHAIN (successful last run; preserve order) ===");
                for (var i = 0; i < ev.ProvenChain.Count; i++)
                {
                    var s = ev.ProvenChain[i];
                    sb.AppendLine((i + 1) + ". " + s.ToolName
                        + " | args: " + (string.IsNullOrWhiteSpace(s.ArgsSummary) ? "{}" : s.ArgsSummary)
                        + " | result: " + (string.IsNullOrWhiteSpace(s.ResultHints) ? ResultShape(s.RawResult) : s.ResultHints));
                    if (!string.IsNullOrWhiteSpace(s.SqlSnippet))
                    {
                        var where = ExtractWhereClauseForSkill(s.SqlSnippet);
                        sb.AppendLine("   sql_where: " + (string.IsNullOrWhiteSpace(where)
                            ? TrimTo(OneLine(s.SqlSnippet), 500)
                            : where));
                    }
                }
                sb.AppendLine();
                sb.AppendLine("=== ALLOWED TOOLS (only these may appear in skillContent) ===");
                sb.AppendLine(string.Join(", ", ev.AllowedTools));
                sb.AppendLine();
            }
            if (ev.UserFilterLines.Count > 0)
            {
                sb.AppendLine("=== USER FILTER LINES (verbatim; must appear in skill # Data filters or # Notes) ===");
                foreach (var line in ev.UserFilterLines)
                    sb.AppendLine("- " + line);
                sb.AppendLine();
            }
            if (ev.RowLimitHint.HasValue || ev.SqlTopLimit.HasValue)
            {
                sb.AppendLine("=== ROW / DISPLAY LIMIT ===");
                if (ev.LatestDisplayLimit.HasValue)
                    sb.AppendLine("UI display limit (latest user ask): " + ev.LatestDisplayLimit.Value);
                if (ev.SqlTopLimit.HasValue)
                    sb.AppendLine("SQL TOP/limit in proven execute_sql: " + ev.SqlTopLimit.Value);
                if (ev.RowLimitHint.HasValue && !ev.LatestDisplayLimit.HasValue)
                    sb.AppendLine("Limit hint: " + ev.RowLimitHint.Value);
                sb.AppendLine();
            }
            if (!string.IsNullOrWhiteSpace(ev.SortHint))
            {
                sb.AppendLine("=== SORT / ORDER ===");
                sb.AppendLine(ev.SortHint);
                sb.AppendLine();
            }
            sb.AppendLine("=== CHAT TRACE (reference) ===");
            sb.Append(trace);
            if (!string.IsNullOrWhiteSpace(ev.FinalAnswer))
                sb.AppendLine("Final answer: " + ev.FinalAnswer);

            ev.Text = sb.ToString().Trim();
            if (ev.Text.Length > 12000)
                ev.Text = ev.Text.Substring(0, 12000);
            return ev;
        }

        private static List<ProvenToolStep> BuildProvenChainFromSteps(JArray steps)
        {
            var chain = new List<ProvenToolStep>();
            if (steps == null) return chain;
            foreach (var step in steps.OfType<JObject>())
            {
                if (!IsToolStepSuccess(step)) continue;
                var name = (step.Value<string>("toolName") ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (string.Equals(name, "propose_specialist_handoff", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rawArgs = ExtractRawArgsFromStep(step);
                var rawResult = ExtractRawResultFromStep(step);
                var sqlSnippet = ExtractSqlFromRawArgs(rawArgs);
                chain.Add(new ProvenToolStep
                {
                    ToolName = name,
                    ArgsSummary = SummarizeToolArgs(name, rawArgs, sqlSnippet),
                    ResultHints = SummarizeToolResultHints(rawResult),
                    RawResult = rawResult,
                    SqlSnippet = sqlSnippet
                });
            }
            return chain;
        }

        private static bool IsToolStepSuccess(JObject step)
        {
            if (step == null) return false;
            var token = step["isSuccess"] ?? step["IsSuccess"];
            if (token == null || token.Type == JTokenType.Null) return true;
            if (token.Type == JTokenType.Boolean) return token.Value<bool>();
            return true;
        }

        private static string SummarizeToolArgs(string toolName, string rawArgs, string sqlSnippet)
        {
            if (!string.IsNullOrWhiteSpace(sqlSnippet) && IsSqlToolName(toolName))
            {
                var where = ExtractWhereClauseForSkill(sqlSnippet);
                if (!string.IsNullOrWhiteSpace(where))
                    return "{ sql_where=" + TrimTo(where, 220) + " }";
            }
            return SummarizeToolArgsJson(rawArgs);
        }

        private static bool IsSqlToolName(string toolName)
        {
            var n = (toolName ?? "").Trim();
            return string.Equals(n, "execute_sql", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "run_sql", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "sql_query", StringComparison.OrdinalIgnoreCase);
        }

        private static string SummarizeToolArgsJson(string rawArgs)
        {
            if (string.IsNullOrWhiteSpace(rawArgs)) return "{}";
            var trimmed = rawArgs.Trim();
            try
            {
                if (trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    var obj = JObject.Parse(trimmed);
                    if (obj.Count == 0) return "{}";
                    var parts = new List<string>();
                    foreach (var p in obj.Properties().Take(12))
                    {
                        var v = p.Value;
                        if (v.Type == JTokenType.String)
                            parts.Add(p.Name + "=" + TrimTo(v.ToString(), 40));
                        else if (v.Type is JTokenType.Integer or JTokenType.Float or JTokenType.Boolean)
                            parts.Add(p.Name + "=" + v.ToString(Formatting.None));
                        else
                            parts.Add(p.Name + "=(set)");
                    }
                    return "{" + string.Join(", ", parts) + "}";
                }
            }
            catch
            {
                /* fall through */
            }
            return TrimTo(OneLine(trimmed), 120);
        }

        private static string SummarizeToolResultHints(string rawResult)
        {
            if (string.IsNullOrWhiteSpace(rawResult)) return "";
            var candidate = ExtractJsonFence(rawResult) ?? rawResult.Trim();
            try
            {
                var token = JToken.Parse(candidate);
                if (token is not JObject obj) return "";
                var hints = new List<string>();
                foreach (var key in new[] { "display_row_limit", "DisplayRowLimit", "totalRows", "TotalRows", "dataset_name", "datasetName", "cache_key", "CacheKey", "rowCount", "RowCount" })
                {
                    var val = obj[key];
                    if (val == null || val.Type == JTokenType.Null) continue;
                    hints.Add(key + "=" + TrimTo(val.ToString(), 40));
                }
                return hints.Count == 0 ? "" : string.Join(", ", hints);
            }
            catch
            {
                return "";
            }
        }

        private static int? ExtractRowLimitHint(IList<ProvenToolStep> chain, string goalVerbatim)
        {
            int? fromGoal = ParseLimitFromText(goalVerbatim);
            int? fromSteps = null;
            if (chain != null)
            {
                foreach (var step in chain)
                {
                    var fromArgs = ParseLimitFromText(step.ArgsSummary);
                    if (fromArgs.HasValue) fromSteps = fromArgs;
                    var fromResult = ParseLimitFromText(step.ResultHints);
                    if (fromResult.HasValue) fromSteps = fromResult;
                }
            }
            if (fromGoal.HasValue && fromSteps.HasValue)
                return Math.Min(fromGoal.Value, fromSteps.Value);
            return fromGoal ?? fromSteps;
        }

        private static int? ParseLimitFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var m = Regex.Match(text, @"(?:display_row_limit|limit|top|rowlimit|maxrows)\s*[=:]\s*(\d+)", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0) return n;
            m = Regex.Match(text, @"(?:first|top|latest|最近|前)\s*(\d+)\s*(?:条|行|records|rows)?", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out n) && n > 0) return n;
            return null;
        }

        private static string ResultShape(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "(empty)";
            var candidate = ExtractJsonFence(raw) ?? raw.Trim();
            try
            {
                return DescribeShape(JToken.Parse(candidate));
            }
            catch
            {
                var one = OneLine(raw);
                return one.Length > 160 ? one.Substring(0, 160) + "…" : one;
            }
        }

        private static string DescribeShape(JToken token)
        {
            if (token is JObject obj)
            {
                var keys = obj.Properties().Select(p => p.Name).Take(40).ToList();
                return keys.Count == 0 ? "object" : "object fields: " + string.Join(", ", keys);
            }
            if (token is JArray arr)
            {
                if (arr.Count == 0) return "array[0]";
                if (arr[0] is JObject first)
                {
                    var keys = first.Properties().Select(p => p.Name).Take(40).ToList();
                    return "array[" + arr.Count + "] fields: " + string.Join(", ", keys);
                }
                return "array[" + arr.Count + "]";
            }
            return token.Type.ToString();
        }

        private static UniversalSkillDraft ParseSkillDraft(string raw)
        {
            var json = ExtractJsonObject(raw);
            if (json == null) return null;
            var content = json.Value<string>("skillContent") ?? json.Value<string>("SkillContent") ?? "";
            if (string.IsNullOrWhiteSpace(content)) return null;
            return new UniversalSkillDraft
            {
                Name = json.Value<string>("name") ?? json.Value<string>("Name") ?? "",
                Description = json.Value<string>("description") ?? json.Value<string>("Description") ?? "",
                SkillContent = content
            };
        }

        private static UniversalSkillDraft FallbackSkillDraft(ChatEvidence evidence)
        {
            var name = string.IsNullOrWhiteSpace(evidence.Goal)
                ? "Saved skill"
                : TrimTo(OneLine(evidence.Goal), 60);
            var whenLine = string.IsNullOrWhiteSpace(evidence.GoalVerbatim)
                ? (string.IsNullOrWhiteSpace(evidence.Goal)
                    ? "Similar requests handled in the source General Agent chat."
                    : evidence.Goal)
                : TrimTo(OneLine(evidence.GoalVerbatim), 300);
            return new UniversalSkillDraft
            {
                Name = name,
                Description = TrimTo(
                    "Repeat the proven tool workflow for: " + whenLine,
                    400),
                SkillContent = BuildFallbackSkillContentBody(evidence)
            };
        }

        private static string FallbackHandoffSummary(ChatEvidence evidence, string reason)
        {
            var tools = evidence.ToolNames.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
            var sb = new StringBuilder();
            sb.AppendLine("Goal:");
            var goalLine = FirstNonEmpty(
                evidence.GoalVerbatim,
                evidence.UserRequestLines != null && evidence.UserRequestLines.Count > 0
                    ? evidence.UserRequestLines[0]
                    : null,
                evidence.Goal);
            sb.AppendLine(string.IsNullOrWhiteSpace(goalLine)
                ? "- Continue the user's current task."
                : "- " + TrimTo(OneLine(goalLine), 500));
            if (evidence.UserRequestLines != null && evidence.UserRequestLines.Count > 1)
            {
                for (var i = 1; i < evidence.UserRequestLines.Count && i < 4; i++)
                    sb.AppendLine("- " + TrimTo(OneLine(evidence.UserRequestLines[i]), 400));
            }
            sb.AppendLine();
            sb.AppendLine("Decisions already made:");
            sb.AppendLine(string.IsNullOrWhiteSpace(reason) ? "- None recorded beyond the chat so far." : "- " + TrimTo(OneLine(reason), 400));
            sb.AppendLine();
            sb.AppendLine("Relevant tool outcomes:");
            if (tools.Count == 0)
                sb.AppendLine("- No tool calls recorded.");
            else
                foreach (var t in tools) sb.AppendLine("- " + t);
            sb.AppendLine();
            sb.AppendLine("Known inputs and constraints:");
            sb.AppendLine(string.IsNullOrWhiteSpace(evidence.FinalAnswer)
                ? "- Use only information already established in this handoff."
                : "- Latest result: " + evidence.FinalAnswer);
            sb.AppendLine("- Keep the full multi-step agent plan; do not drop later steps or invent new branches.");
            return sb.ToString().Trim();
        }

        /// <summary>
        /// Always surface the user's verbatim ask so specialists (e.g. Import → App Builder)
        /// keep later steps like "view/manage on forms" that LLM summaries often drop.
        /// </summary>
        private static string BuildOriginalUserRequestBlock(ChatEvidence evidence)
        {
            if (evidence == null) return "";
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(evidence.GoalVerbatim))
                lines.Add("- " + TrimTo(OneLine(evidence.GoalVerbatim), 600));
            if (evidence.UserRequestLines != null)
            {
                foreach (var req in evidence.UserRequestLines)
                {
                    if (string.IsNullOrWhiteSpace(req)) continue;
                    var bullet = "- " + TrimTo(OneLine(req), 500);
                    if (lines.Any(x => string.Equals(x, bullet, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    lines.Add(bullet);
                    if (lines.Count >= 5) break;
                }
            }
            if (lines.Count == 0 && !string.IsNullOrWhiteSpace(evidence.Goal))
                lines.Add("- " + TrimTo(OneLine(evidence.Goal), 500));
            if (lines.Count == 0) return "";

            var sb = new StringBuilder();
            sb.AppendLine("Original user request / agent plan (verbatim — keep ALL steps; do not replace with specialist description):");
            foreach (var line in lines)
                sb.AppendLine(line);
            sb.AppendLine("Flow-tree: THIS Specialist is one branch. When the branch is done, propose_specialist_handoff(returnToCaller=true) so the caller resumes the trunk and picks the next branch (or finishes). Never invent the next branch on this leaf.");
            sb.AppendLine("If this chat has sourceSessionKey (Hand-off or editor-open stamp): REQUIRED returnToCaller when the branch is done — do not open an unrelated Specialist.");
            return sb.ToString().Trim();
        }

        /// <summary>
        /// If the LLM rewrote Goal as the specialist skill blurb, force the user's request back in.
        /// </summary>
        private static string EnsureHandoffSummaryKeepsUserGoal(string summary, ChatEvidence evidence)
        {
            var userGoal = FirstNonEmpty(
                evidence?.GoalVerbatim,
                evidence?.UserRequestLines != null && evidence.UserRequestLines.Count > 0
                    ? evidence.UserRequestLines[0]
                    : null,
                evidence?.Goal);
            if (string.IsNullOrWhiteSpace(userGoal))
                return summary ?? "";

            var text = summary ?? "";
            var goalLooksWrong =
                string.IsNullOrWhiteSpace(text)
                || text.IndexOf(TrimTo(OneLine(userGoal), 40), StringComparison.OrdinalIgnoreCase) < 0;
            if (!goalLooksWrong)
                return text;

            var sb = new StringBuilder();
            sb.AppendLine("Goal:");
            sb.AppendLine("- " + TrimTo(OneLine(userGoal), 500));
            if (evidence.UserRequestLines != null)
            {
                foreach (var req in evidence.UserRequestLines.Skip(1).Take(3))
                {
                    if (string.IsNullOrWhiteSpace(req)) continue;
                    sb.AppendLine("- " + TrimTo(OneLine(req), 400));
                }
            }
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(text))
            {
                sb.AppendLine(text.Trim());
            }
            return sb.ToString().Trim();
        }

        private static string FirstNonEmpty(params string[] values)
        {
            if (values == null) return "";
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v))
                    return v.Trim();
            }
            return "";
        }

        private static bool LooksLikeRealUserGoal(string text)
        {
            var s = (text ?? "").Trim();
            if (s.Length < 40) return false;
            if (s.StartsWith("Transferred from ", StringComparison.OrdinalIgnoreCase)) return false;
            if (s.StartsWith("Import Setting Editor is open", StringComparison.OrdinalIgnoreCase)) return false;
            if (s.StartsWith("HostContext.mode=", StringComparison.OrdinalIgnoreCase)) return false;
            if (s.StartsWith("Results transferred from ", StringComparison.OrdinalIgnoreCase)) return false;
            // Specialist display names used as ask_user answers
            if (string.Equals(s, "Import Setting Configurator Agent", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(s, "App Builder Agent", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static string BuildFallbackSkillContentBody(ChatEvidence evidence)
        {
            var when = string.IsNullOrWhiteSpace(evidence.GoalVerbatim)
                ? (string.IsNullOrWhiteSpace(evidence.Goal)
                    ? "When the user has a similar request to the saved chat."
                    : "When the user asks like: " + evidence.Goal)
                : "When the user asks like: \"" + TrimTo(OneLine(evidence.GoalVerbatim), 280) + "\"";

            var doLines = new List<string>();
            if (evidence.ProvenChain != null && evidence.ProvenChain.Count > 0)
            {
                for (var i = 0; i < evidence.ProvenChain.Count; i++)
                {
                    var s = evidence.ProvenChain[i];
                    var stepLine = (i + 1) + ". Call `" + s.ToolName + "` with args "
                        + (string.IsNullOrWhiteSpace(s.ArgsSummary) ? "{}" : s.ArgsSummary) + ".";
                    if (!string.IsNullOrWhiteSpace(s.SqlSnippet))
                    {
                        var where = ExtractWhereClauseForSkill(s.SqlSnippet);
                        if (!string.IsNullOrWhiteSpace(where))
                            stepLine += " Reuse this WHERE exactly: " + where;
                    }
                    doLines.Add(stepLine);
                }
            }
            else if (evidence.AllowedTools != null && evidence.AllowedTools.Count > 0)
            {
                doLines.Add("1. Call `" + evidence.AllowedTools[0] + "` using the same argument pattern as the saved chat.");
            }
            else
            {
                doLines.Add("1. Confirm the user goal and required inputs.");
                doLines.Add("2. Use the library tool that matches the task; do not invent results.");
            }
            if (evidence.RowLimitHint.HasValue)
                doLines.Add((doLines.Count + 1) + ". Show at most " + evidence.RowLimitHint.Value + " rows in the UI when displaying tabular data.");
            doLines.Add((doLines.Count + 1) + ". Summarize what was retrieved for the user.");

            var tools = evidence.AllowedTools != null && evidence.AllowedTools.Count > 0
                ? evidence.AllowedTools
                : evidence.ToolNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var toolLines = tools.Count == 0
                ? "- (Use the tool that matched the saved chat.)"
                : string.Join("\n", tools.Select(t => "- `" + t + "`"));

            var notes = new List<string>
            {
                "- Do not invent tool results or data.",
                "- Do not call tools that were not in the proven chain unless the user asks for something new."
            };
            if (evidence.RowLimitHint.HasValue)
                notes.Add("- Honor display limit " + evidence.RowLimitHint.Value + " when rendering lists.");
            if (evidence.SqlTopLimit.HasValue && evidence.LatestDisplayLimit.HasValue
                && evidence.SqlTopLimit.Value != evidence.LatestDisplayLimit.Value)
            {
                notes.Add("- SQL TOP (" + evidence.SqlTopLimit.Value + ") may differ from UI display count ("
                    + evidence.LatestDisplayLimit.Value + "); match render_interactive limit to the latest user ask.");
            }
            if (!string.IsNullOrWhiteSpace(evidence.SortHint))
                notes.Add("- Sort order: " + evidence.SortHint);
            notes.Add("- Ask the user before destructive or irreversible actions.");

            return string.Join("\n\n", new[]
            {
                "# When to use",
                when,
                "# Do",
                string.Join("\n", doLines),
                "# Tools",
                toolLines,
                "# Notes",
                string.Join("\n", notes)
            });
        }

        private const string DataFiltersHeading = "# Data filters (exact — do not reinterpret)";
        private const string ConversationRequirementsHeading = "# Conversation requirements (verbatim)";
        private const string CompactConstraintsHeading = "# Constraints (from chat)";

        private static void AddUserRequestLine(ChatEvidence ev, string trimmedUser)
        {
            if (ev == null || string.IsNullOrWhiteSpace(trimmedUser)) return;
            var line = TrimTo(OneLine(trimmedUser), 450);
            if (ev.UserRequestLines.Any(x => string.Equals(x, line, StringComparison.OrdinalIgnoreCase)))
                return;
            ev.UserRequestLines.Add(line);
        }

        private static void CollectUserLimits(string userText, ChatEvidence ev)
        {
            if (ev == null || string.IsNullOrWhiteSpace(userText)) return;
            var display = ParseDisplayLimitFromUserText(userText);
            if (display.HasValue)
                ev.LatestDisplayLimit = display;
            if (Regex.IsMatch(userText, @"\b(latest|newest|most recent)\b", RegexOptions.IgnoreCase))
                ev.SortHint = "Order by newest / latest first (as in the chat).";
        }

        private static int? ParseDisplayLimitFromUserText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var patterns = new[]
            {
                @"(?:show|display)\s+(?:me\s+)?(?:the\s+)?(?:latest\s+)?(\d+)\s*(?:images?|rows?|records?|files?)?",
                @"(?:latest|top|first)\s+(\d+)\s*(?:images?|rows?|records?|files?)?",
                @"(?:show|display)\s+(\d+)\s*(?:images?|rows?|records?|files?)?",
            };
            foreach (var pattern in patterns)
            {
                var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0)
                    return n;
            }
            return ParseLimitFromText(text);
        }

        private static int? ExtractSqlTopFromChain(IList<ProvenToolStep> chain)
        {
            if (chain == null) return null;
            int? top = null;
            foreach (var step in chain)
            {
                if (string.IsNullOrWhiteSpace(step.SqlSnippet)) continue;
                var fromSql = ParseTopFromSql(step.SqlSnippet);
                if (fromSql.HasValue) top = fromSql;
            }
            return top;
        }

        private static int? ParseTopFromSql(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return null;
            var m = Regex.Match(sql, @"\bTOP\s*\(\s*(\d+)\s*\)", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n)) return n;
            m = Regex.Match(sql, @"\bTOP\s+(\d+)\b", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out n)) return n;
            return null;
        }

        private static string InferSortHint(IList<string> userLines, IList<ProvenToolStep> chain)
        {
            if (userLines != null)
            {
                foreach (var line in userLines)
                {
                    if (Regex.IsMatch(line ?? "", @"\b(latest|newest|most recent)\b", RegexOptions.IgnoreCase))
                        return "Order by newest / latest first (user asked for latest).";
                }
            }
            if (chain != null)
            {
                foreach (var step in chain)
                {
                    if (string.IsNullOrWhiteSpace(step.SqlSnippet)) continue;
                    if (Regex.IsMatch(step.SqlSnippet, @"\bORDER\s+BY\b", RegexOptions.IgnoreCase))
                    {
                        var ob = Regex.Match(step.SqlSnippet, @"\bORDER\s+BY\s+([^;\r\n]+)", RegexOptions.IgnoreCase);
                        if (ob.Success)
                            return "SQL ORDER BY from proven run: " + TrimTo(OneLine(ob.Groups[1].Value), 120);
                    }
                }
            }
            return "";
        }

        private static string ExtractRawArgsFromStep(JObject step)
        {
            if (step == null) return "";
            var token = step["args"];
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type == JTokenType.String) return token.ToString();
            return token.ToString(Formatting.None);
        }

        private static string ExtractRawResultFromStep(JObject step)
        {
            if (step == null) return "";
            var token = step["result"];
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type == JTokenType.String) return token.ToString();
            return token.ToString(Formatting.None);
        }

        private static string SanitizeVagueFilterLanguage(string text, ChatEvidence evidence)
        {
            if (string.IsNullOrWhiteSpace(text) || evidence == null) return text ?? "";
            var corpus = string.Join("\n", evidence.UserFilterLines.Concat(evidence.UserRequestLines));
            if (corpus.IndexOf("description", StringComparison.OrdinalIgnoreCase) >= 0
                && corpus.IndexOf("extension", StringComparison.OrdinalIgnoreCase) < 0)
            {
                text = Regex.Replace(text, @"\bDescription\s+or\s+Extension\b", "Description", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"\bExtension\s+or\s+Description\b", "Description", RegexOptions.IgnoreCase);
                text = Regex.Replace(text, @"\bfile extension column\b", "Description column (suffix .jpg / .png)", RegexOptions.IgnoreCase);
            }
            if (corpus.IndexOf("regularimagefilepath", StringComparison.OrdinalIgnoreCase) >= 0
                || corpus.IndexOf("regular image filepath", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                text = Regex.Replace(text, @"\bvalid image file paths\b",
                    "`RegularImageFilepath` IS NOT NULL AND not empty (per chat)", RegexOptions.IgnoreCase);
            }
            return text;
        }

        private static string InjectConversationRequirements(string skillContent, ChatEvidence evidence)
        {
            var section = BuildConversationRequirementsSection(evidence);
            if (string.IsNullOrWhiteSpace(section)) return skillContent ?? "";
            var text = (skillContent ?? "").Trim();
            if (text.IndexOf(ConversationRequirementsHeading, StringComparison.OrdinalIgnoreCase) >= 0)
                return ReplaceMarkdownSection(text, ConversationRequirementsHeading, section);
            return text + "\n\n" + section;
        }

        private static string BuildConversationRequirementsSection(ChatEvidence evidence)
        {
            if (evidence == null) return "";
            var lines = new List<string>();
            for (var i = 0; i < evidence.UserRequestLines.Count; i++)
                lines.Add((i + 1) + ". " + evidence.UserRequestLines[i]);
            if (lines.Count == 0) return "";
            var footer = new List<string>
            {
                "- Apply **all** numbered requests above unless the user clearly replaces an earlier one.",
                "- Column/filter rules from earlier turns stay in force (e.g. Description suffix + RegularImageFilepath not empty).",
            };
            if (evidence.LatestDisplayLimit.HasValue)
                footer.Add("- Latest UI count ask: show " + evidence.LatestDisplayLimit.Value + " (render_interactive limit / card count).");
            if (evidence.SqlTopLimit.HasValue)
                footer.Add("- Proven SQL used TOP " + evidence.SqlTopLimit.Value + "; keep the same predicates when re-running.");
            if (!string.IsNullOrWhiteSpace(evidence.SortHint))
                footer.Add("- " + evidence.SortHint);
            return ConversationRequirementsHeading + "\n"
                + string.Join("\n", lines) + "\n"
                + string.Join("\n", footer);
        }

        private static string FinalizeDraftSkillContent(string content, ChatEvidence evidence)
        {
            var text = NormalizeSkillContent(content, evidence);
            if (evidence != null && !SkillContentReferencesOnlyAllowedTools(text, evidence))
                text = BuildFallbackSkillContentBody(evidence);
            return ApplySkillContentPolish(text, evidence);
        }

        private static string FinalizeSkillContentAfterCompact(string content, ChatEvidence evidence)
        {
            var text = StripLegacyAuditSections(content ?? "");
            text = SanitizeVagueFilterLanguage(text, evidence);
            text = InjectCompactConstraints(text, evidence);
            text = DedupeSqlBetweenDoAndNotes(text);
            return TrimTo(text, 3500);
        }

        private static string FinalizeSavedSkillContent(string content, ChatEvidence evidence = null)
        {
            var text = TrimTo((content ?? "").Trim(), 12000);
            if (evidence == null)
                return StripLegacyAuditSections(text);
            text = StripLegacyAuditSections(text);
            text = SanitizeVagueFilterLanguage(text, evidence);
            text = InjectCompactConstraints(text, evidence);
            text = DedupeSqlBetweenDoAndNotes(text);
            return TrimTo(text, 12000);
        }

        private static string ApplySkillContentPolish(string text, ChatEvidence evidence)
        {
            text = SanitizeVagueFilterLanguage(text, evidence);
            text = StripLegacyAuditSections(text);
            text = InjectCompactConstraints(text, evidence);
            text = DedupeSqlBetweenDoAndNotes(text);
            return TrimTo(text, 5000);
        }

        private static async Task<string> CompactSkillContentWithLlmAsync(
            AppClientIdentity identity,
            string skillContent,
            ChatEvidence evidence,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(skillContent)) return skillContent ?? "";
            var input = new StringBuilder();
            input.AppendLine("=== SKILL DRAFT (remove repetition) ===");
            input.AppendLine(TrimTo(skillContent, 4500));
            input.AppendLine();
            input.AppendLine("=== CHAT FACTS (must stay accurate) ===");
            input.AppendLine(BuildCompactEvidenceSummary(evidence));
            var raw = await SharedAgentEngine.CompleteOnceAsync(
                identity,
                SkillCompactSystemPrompt,
                input.ToString(),
                ct).ConfigureAwait(false);
            var trimmed = (raw ?? "").Trim();
            if (trimmed.IndexOf("# When to use", StringComparison.OrdinalIgnoreCase) >= 0)
                return TrimTo(trimmed, 3500);
            return skillContent;
        }

        private static string BuildCompactEvidenceSummary(ChatEvidence evidence)
        {
            if (evidence == null) return "";
            var sb = new StringBuilder();
            for (var i = 0; i < evidence.UserRequestLines.Count; i++)
                sb.AppendLine((i + 1) + ". " + evidence.UserRequestLines[i]);
            if (evidence.UserFilterLines.Count > 0)
            {
                sb.AppendLine("Filter lines:");
                foreach (var f in evidence.UserFilterLines)
                    sb.AppendLine("- " + f);
            }
            if (evidence.LatestDisplayLimit.HasValue)
                sb.AppendLine("Final UI display count: " + evidence.LatestDisplayLimit.Value);
            if (evidence.SqlTopLimit.HasValue)
                sb.AppendLine("Proven SQL TOP: " + evidence.SqlTopLimit.Value);
            if (!string.IsNullOrWhiteSpace(evidence.SortHint))
                sb.AppendLine(evidence.SortHint);
            foreach (var step in evidence.ProvenChain ?? new List<ProvenToolStep>())
            {
                if (string.IsNullOrWhiteSpace(step.SqlSnippet)) continue;
                var where = ExtractWhereClauseForSkill(step.SqlSnippet);
                if (!string.IsNullOrWhiteSpace(where))
                    sb.AppendLine("Proven WHERE: " + where);
            }
            return TrimTo(sb.ToString().Trim(), 1500);
        }

        private static string StripLegacyAuditSections(string markdown)
        {
            var text = markdown ?? "";
            text = RemoveMarkdownSection(text, DataFiltersHeading);
            text = RemoveMarkdownSection(text, ConversationRequirementsHeading);
            return text.Trim();
        }

        private static string RemoveMarkdownSection(string markdown, string heading)
        {
            if (string.IsNullOrWhiteSpace(markdown) || string.IsNullOrWhiteSpace(heading)) return markdown ?? "";
            if (markdown.IndexOf(heading, StringComparison.OrdinalIgnoreCase) < 0) return markdown;
            return ReplaceMarkdownSection(markdown, heading, "").Trim();
        }

        private static string InjectCompactConstraints(string skillContent, ChatEvidence evidence)
        {
            var section = BuildCompactConstraintsSection(evidence);
            if (string.IsNullOrWhiteSpace(section)) return skillContent ?? "";
            var text = (skillContent ?? "").Trim();
            if (text.IndexOf(CompactConstraintsHeading, StringComparison.OrdinalIgnoreCase) >= 0)
                return ReplaceMarkdownSection(text, CompactConstraintsHeading, section);
            return text + "\n\n" + section;
        }

        private static string BuildCompactConstraintsSection(ChatEvidence evidence)
        {
            if (evidence == null) return "";
            var bullets = new List<string>();

            var filterLine = evidence.UserFilterLines.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(filterLine))
            {
                foreach (var step in evidence.ProvenChain ?? new List<ProvenToolStep>())
                {
                    if (string.IsNullOrWhiteSpace(step.SqlSnippet)) continue;
                    var where = ExtractWhereClauseForSkill(step.SqlSnippet);
                    if (!string.IsNullOrWhiteSpace(where))
                    {
                        filterLine = "Use WHERE: " + where;
                        break;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(filterLine))
                bullets.Add("- **Filters:** " + TrimTo(filterLine, 220));

            if (evidence.UserRequestLines.Count > 0 && evidence.LatestDisplayLimit.HasValue)
            {
                var firstLimit = ParseDisplayLimitFromUserText(evidence.UserRequestLines[0]);
                if (firstLimit.HasValue && firstLimit.Value != evidence.LatestDisplayLimit.Value)
                {
                    bullets.Add("- **Count:** Show **" + evidence.LatestDisplayLimit.Value
                        + "** in the UI (user refined from " + firstLimit.Value + "; keep the same filters).");
                }
                else
                {
                    bullets.Add("- **Count:** Show **" + evidence.LatestDisplayLimit.Value
                        + "** via `render_interactive` (match proven SQL TOP when possible).");
                }
            }
            else if (evidence.LatestDisplayLimit.HasValue)
            {
                bullets.Add("- **Count:** Show **" + evidence.LatestDisplayLimit.Value + "** in the UI.");
            }

            if (!string.IsNullOrWhiteSpace(evidence.SortHint))
                bullets.Add("- **Order:** Newest / latest first.");

            if (bullets.Count == 0) return "";
            bullets.Add("- Do not replace **Description** with Extension or other columns unless the user named them.");
            return CompactConstraintsHeading + "\n" + string.Join("\n", bullets);
        }

        private static string DedupeSqlBetweenDoAndNotes(string markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return markdown ?? "";
            var doSection = ExtractMarkdownSection(markdown, "# Do");
            var notesSection = ExtractMarkdownSection(markdown, "# Notes");
            if (string.IsNullOrWhiteSpace(doSection) || string.IsNullOrWhiteSpace(notesSection)) return markdown;

            var sqlInDo = Regex.Match(doSection, @"\((Description[^)]+\))\)", RegexOptions.IgnoreCase);
            if (!sqlInDo.Success) return markdown;

            var predicate = sqlInDo.Groups[1].Value;
            var notesLines = notesSection.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            var filtered = notesLines.Where(line =>
            {
                if (!line.TrimStart().StartsWith("-", StringComparison.Ordinal)) return true;
                if (line.IndexOf(predicate, StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (line.IndexOf("SQL filter condition", StringComparison.OrdinalIgnoreCase) >= 0
                    && line.IndexOf("Description", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                return true;
            }).ToList();
            if (filtered.Count == notesLines.Count) return markdown;

            var newNotes = "# Notes\n" + string.Join("\n", filtered.Skip(1));
            return ReplaceMarkdownSection(markdown, "# Notes", newNotes);
        }

        private static bool SkillContentReferencesOnlyAllowedTools(string content, ChatEvidence evidence)
        {
            if (evidence?.AllowedTools == null || evidence.AllowedTools.Count == 0)
                return true;
            var allowed = new HashSet<string>(evidence.AllowedTools, StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(content ?? "", @"`([^`]+)`"))
            {
                var token = (m.Groups[1].Value ?? "").Trim();
                if (string.IsNullOrWhiteSpace(token)) continue;
                if (token.IndexOf(' ') >= 0) continue;
                if (allowed.Contains(token)) continue;
                if (LooksLikeToolName(token)) return false;
            }
            return true;
        }

        private static bool LooksLikeToolName(string token)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 80) return false;
            return token.Contains('_') || token.StartsWith("PLM_", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("render_", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("execute_", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("prepare_", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("cache_", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeSkillContent(string content, ChatEvidence evidence)
        {
            var text = (content ?? "").Trim();
            if (evidence == null) return text;
            if (string.IsNullOrWhiteSpace(text))
                return BuildFallbackSkillContentBody(evidence);

            var fallback = BuildFallbackSkillContentBody(evidence);
            foreach (var heading in new[] { "# When to use", "# Do", "# Tools", "# Notes" })
            {
                if (text.IndexOf(heading, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var section = ExtractMarkdownSection(fallback, heading);
                if (string.IsNullOrWhiteSpace(section)) continue;
                text = text + "\n\n" + section;
            }
            return text.Trim();
        }

        private static string ExtractMarkdownSection(string markdown, string heading)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return "";
            var lines = markdown.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            var sb = new StringBuilder();
            var inSection = false;
            foreach (var line in lines)
            {
                if (line.StartsWith("# ", StringComparison.Ordinal) && !line.StartsWith(heading, StringComparison.OrdinalIgnoreCase))
                {
                    if (inSection) break;
                    continue;
                }
                if (line.StartsWith(heading, StringComparison.OrdinalIgnoreCase))
                {
                    inSection = true;
                    sb.AppendLine(line);
                    continue;
                }
                if (inSection) sb.AppendLine(line);
            }
            return sb.ToString().Trim();
        }

        private static JObject ExtractJsonObject(string raw)
        {
            var text = StripFences(raw);
            if (string.IsNullOrWhiteSpace(text)) return null;
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try
            {
                return JObject.Parse(text.Substring(start, end - start + 1));
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractJsonFence(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var m = Regex.Match(raw, @"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        private static string StripFences(string raw)
        {
            var text = (raw ?? "").Trim();
            var fenced = ExtractJsonFence(text);
            return string.IsNullOrWhiteSpace(fenced) ? text : fenced.Trim();
        }

        private static string ExtractContent(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type == JTokenType.String) return token.ToString();
            return token.ToString(Formatting.None);
        }

        private static string OneLine(string text)
        {
            return Regex.Replace(text ?? "", @"\s+", " ").Trim();
        }

        private static string TrimTo(string text, int max)
        {
            var s = text ?? "";
            if (max < 1 || s.Length <= max) return s;
            return s.Substring(0, max).TrimEnd();
        }

        private static string ExtractSqlFromRawArgs(string rawArgs)
        {
            if (string.IsNullOrWhiteSpace(rawArgs)) return "";
            var trimmed = rawArgs.Trim();
            try
            {
                if (trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    var obj = JObject.Parse(trimmed);
                    foreach (var key in new[] { "sql", "query", "statement", "Sql", "Query" })
                    {
                        var val = obj[key]?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(val) && LooksLikeSqlText(val))
                            return val;
                    }
                    foreach (var p in obj.Properties())
                    {
                        if (!IsSqlArgName(p.Name)) continue;
                        var val = p.Value?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(val) && LooksLikeSqlText(val))
                            return val;
                    }
                }
            }
            catch
            {
                /* fall through */
            }
            var selectMatch = Regex.Match(trimmed, @"(SELECT[\s\S]{20,8000})", RegexOptions.IgnoreCase);
            if (selectMatch.Success)
                return selectMatch.Groups[1].Value.Trim();
            return LooksLikeSqlText(trimmed) ? trimmed : "";
        }

        private static bool IsSqlArgName(string key) =>
            string.Equals(key, "sql", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "query", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "statement", StringComparison.OrdinalIgnoreCase);

        private static bool LooksLikeSqlText(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Length < 6) return false;
            var t = s.TrimStart();
            return t.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("EXEC", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractWhereClauseForSkill(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return "";
            var m = Regex.Match(sql, @"\bWHERE\b([\s\S]*)", RegexOptions.IgnoreCase);
            if (!m.Success) return TrimTo(OneLine(sql), 500);
            var tail = m.Groups[1].Value;
            var cut = Regex.Split(tail, @"\b(ORDER\s+BY|GROUP\s+BY|HAVING)\b", RegexOptions.IgnoreCase);
            return TrimTo(OneLine(cut[0]), 600);
        }

        private static IEnumerable<string> ExtractUserFilterLines(string userText)
        {
            if (string.IsNullOrWhiteSpace(userText)) yield break;
            var normalized = userText.Replace("\r\n", "\n");
            var lines = normalized.Split('\n');
            var emitted = false;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length < 8) continue;
                if (!LooksLikeFilterConstraint(line)) continue;
                emitted = true;
                yield return TrimTo(line, 450);
            }
            if (!emitted && LooksLikeFilterConstraint(normalized))
                yield return TrimTo(OneLine(normalized), 450);
        }

        private static bool LooksLikeFilterConstraint(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var lower = text.ToLowerInvariant();
            if (lower.Contains("filter")) return true;
            if (lower.Contains(" where ")) return true;
            if (lower.Contains(" must ")) return true;
            if (lower.Contains("ends with") || lower.Contains("end with")) return true;
            if (lower.Contains("cannot be null") || lower.Contains("can not be null")) return true;
            if (lower.Contains("not null") && (lower.Contains("empty") || lower.Contains("null"))) return true;
            if (lower.Contains(".jpg") || lower.Contains(".png")) return true;
            if (Regex.IsMatch(text, @"\bAPPFILE\b", RegexOptions.IgnoreCase)) return true;
            if (Regex.IsMatch(text, @"\b(description|filepath|imagepath|regularimagefilepath|regularimage)\b", RegexOptions.IgnoreCase)
                && (lower.Contains("null") || lower.Contains("empty") || lower.Contains("ends"))) return true;
            if (Regex.IsMatch(text, @"\b(show|display)\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\d+", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\b(images?|files?|rows?)\b", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        private static string BuildDataFiltersSection(ChatEvidence evidence)
        {
            if (evidence == null) return "";
            var bullets = new List<string>();
            foreach (var line in evidence.UserFilterLines ?? new List<string>())
                bullets.Add("- User requirement (verbatim): " + line);
            foreach (var line in evidence.UserRequestLines ?? new List<string>())
            {
                if (evidence.UserFilterLines.Any(x => string.Equals(x, line, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!LooksLikeFilterConstraint(line) && !ParseDisplayLimitFromUserText(line).HasValue) continue;
                bullets.Add("- User requirement (verbatim): " + line);
            }
            if (evidence.ProvenChain != null)
            {
                foreach (var step in evidence.ProvenChain)
                {
                    if (string.IsNullOrWhiteSpace(step.SqlSnippet)) continue;
                    var where = ExtractWhereClauseForSkill(step.SqlSnippet);
                    if (!string.IsNullOrWhiteSpace(where))
                    {
                        bullets.Add("- Proven `" + step.ToolName + "` WHERE (reuse these columns/predicates): "
                            + where);
                    }
                    else
                    {
                        bullets.Add("- Proven `" + step.ToolName + "` SQL: "
                            + TrimTo(OneLine(step.SqlSnippet), 450));
                    }
                }
            }
            if (evidence.LatestDisplayLimit.HasValue)
                bullets.Add("- UI display count (latest user message): " + evidence.LatestDisplayLimit.Value);
            if (evidence.SqlTopLimit.HasValue)
                bullets.Add("- SQL TOP from proven run: " + evidence.SqlTopLimit.Value);
            if (!string.IsNullOrWhiteSpace(evidence.SortHint))
                bullets.Add("- " + evidence.SortHint);
            if (bullets.Count == 0) return "";
            bullets.Add("- Do NOT invent a different column (e.g. Extension) unless it appears in the bullets above.");
            bullets.Add("- Do NOT generalize to \"valid extensions\" without the exact column names listed above.");
            return DataFiltersHeading + "\n" + string.Join("\n", bullets);
        }

        private static string InjectProvenDataFilters(string skillContent, ChatEvidence evidence)
        {
            var section = BuildDataFiltersSection(evidence);
            if (string.IsNullOrWhiteSpace(section)) return skillContent ?? "";
            var text = (skillContent ?? "").Trim();
            if (text.IndexOf(DataFiltersHeading, StringComparison.OrdinalIgnoreCase) >= 0)
                return ReplaceMarkdownSection(text, DataFiltersHeading, section);
            return text + "\n\n" + section;
        }

        private static string ReplaceMarkdownSection(string markdown, string heading, string newSection)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return newSection.Trim();
            var lines = markdown.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            var sb = new StringBuilder();
            var skipping = false;
            foreach (var line in lines)
            {
                if (line.StartsWith("# ", StringComparison.Ordinal)
                    && !line.StartsWith(heading, StringComparison.OrdinalIgnoreCase))
                {
                    if (skipping)
                    {
                        skipping = false;
                        if (!string.IsNullOrWhiteSpace(newSection))
                            sb.AppendLine(newSection.Trim());
                    }
                    sb.AppendLine(line);
                    continue;
                }
                if (line.StartsWith(heading, StringComparison.OrdinalIgnoreCase))
                {
                    skipping = true;
                    continue;
                }
                if (skipping) continue;
                sb.AppendLine(line);
            }
            if (skipping)
            {
                if (!string.IsNullOrWhiteSpace(newSection))
                    sb.AppendLine(newSection.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(newSection)
                && sb.ToString().IndexOf(heading, StringComparison.OrdinalIgnoreCase) < 0)
                sb.AppendLine().AppendLine(newSection.Trim());
            return sb.ToString().Trim();
        }

        private static bool HasSavableWork(ChatEvidence evidence)
        {
            if (evidence == null) return false;
            if (evidence.ProvenChain != null && evidence.ProvenChain.Count > 0) return true;
            if (!string.IsNullOrWhiteSpace(evidence.FinalAnswer)) return true;
            if (!string.IsNullOrWhiteSpace(evidence.Goal)) return true;
            if (!string.IsNullOrWhiteSpace(evidence.GoalVerbatim)) return true;
            return false;
        }

        /// <summary>
        /// Workflow / Import / API / Forms / Search leaves — not export/PDF converters.
        /// </summary>
        private static bool IsConfigSpecialistSkill(string skillKey)
        {
            if (string.IsNullOrWhiteSpace(skillKey)) return false;
            var k = skillKey.Trim();
            return string.Equals(k, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, ImportConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || ApiProviderConfigConstants.IsApiProviderConfigKey(k)
                || string.Equals(k, AppBuilderEditorConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, FormConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, SearchViewConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class ImportBranchModeStamp
        {
            public string StampLine;
            public string TrustedModifySettingIdText;
        }

        /// <summary>
        /// Machine-readable create vs modify stamp for Import leaves (returnToCaller trust).
        /// Uses Workflow handoff reason/seedGoal only.
        /// </summary>
        private static ImportBranchModeStamp BuildImportBranchModeStamp(
            string targetSkillKey,
            string reason,
            string summaryForUrlHints = null)
        {
            if (!string.Equals(targetSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(targetSkillKey, ImportConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                return new ImportBranchModeStamp();

            var text = (reason ?? "").Trim();
            var hasId = TryParseImportSettingIdFromText(text, out var namedId);
            var modify = LooksLikeImportModifyIntent(text);
            var create = LooksLikeImportCreateIntent(text);

            var urlHints = ExtractHttpUrlHints(text);
            foreach (var u in ExtractHttpUrlHints(summaryForUrlHints))
            {
                if (urlHints.Any(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase))) continue;
                urlHints.Add(u);
                if (urlHints.Count >= 4) break;
            }
            var urlBlock = urlHints.Count == 0
                ? ""
                : "\n" + string.Join("\n", urlHints.Select(u => "API_URL_HINT=" + u));

            if (modify || (hasId && !create))
            {
                return new ImportBranchModeStamp
                {
                    StampLine = (namedId > 0
                        ? "IMPORT_BRANCH_MODE=modify settingParameterId=" + namedId
                        : "IMPORT_BRANCH_MODE=modify") + urlBlock,
                    TrustedModifySettingIdText = namedId > 0 ? namedId.ToString() : null
                };
            }

            return new ImportBranchModeStamp
            {
                StampLine = "IMPORT_BRANCH_MODE=create" + urlBlock
            };
        }

        static List<string> ExtractHttpUrlHints(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            var matches = System.Text.RegularExpressions.Regex.Matches(
                text,
                @"https?://[^\s""'<>]+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                if (!m.Success) continue;
                var u = m.Value.Trim().TrimEnd(')', ']', ',', ';', '.', '"', '\'');
                if (u.Length < 12) continue;
                if (list.Any(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(u);
                if (list.Count >= 4) break;
            }
            return list;
        }

        static bool LooksLikeImportCreateIntent(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (text.IndexOf("mode=create", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("mode:create", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("create new", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("create a new", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("new import setting", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("create_from_api", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("create_from_json", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("user chose create", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("chose create new", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var createWord = text.IndexOf("create", StringComparison.OrdinalIgnoreCase) >= 0;
            var importSetting = text.IndexOf("import setting", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("apitableimportsetting", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("api table import", StringComparison.OrdinalIgnoreCase) >= 0;
            return createWord && importSetting && !LooksLikeImportModifyIntent(text);
        }

        static bool TryParseImportSettingIdFromText(string text, out int id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = SettingParameterIdRegex.Match(text);
            return m.Success && int.TryParse(m.Groups[1].Value, out id) && id > 0;
        }

        static bool LooksLikeImportModifyIntent(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return text.IndexOf("mode=modify", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("mode:modify", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("mode=reuse", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("load & edit", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("load and edit", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("edit existing", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("modify existing", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Leaf-specific hard rules injected into the handoff user message (beats conflicting export text).
        /// </summary>
        private static string BuildSpecialistBranchHandoffInstructions(string targetSkillKey)
        {
            if (string.Equals(targetSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetSkillKey, ImportConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
            {
                return string.Join("\n",
                    "Import Setting branch (platform — THIS leaf):",
                    "Obey IMPORT_BRANCH_MODE above (Workflow decides create vs modify):",
                    "✓ IMPORT_BRANCH_MODE=create → resolve LIVE ApiOperation by API_URL_HINT / user URL "
                    + "(import_cfg_resolve_api_for_create or api_cfg_list_apis urlContains) → create_from_api.",
                    "  Empty sample → platform AUTO live-captures (Send Request). If that fails → ask_user Create new API vs Open existing (api_cfg_open).",
                    "✓ IMPORT_BRANCH_MODE=modify settingParameterId=N → load & edit that id only — do NOT create a duplicate.",
                    "✓ Then returnToCaller with the authorized settingParameterId + tables.",
                    "✗ FORBIDDEN: invent create vs modify from import_cfg_list_settings.",
                    "✗ FORBIDDEN: take ParentOperationId from an old Import Setting (often deleted) — match by URL instead.",
                    "✗ FORBIDDEN on CREATE: list/get/ensure leftover Import Settings before a NEW trusted create.",
                    "✗ FORBIDDEN: on CREATE, ensure_tables/returnToCaller on a leftover listed id after create_from_api failed.",
                    "✗ FORBIDDEN: bounce returnToCaller on the FIRST turn after Hand off — especially with a list Import Setting id already on the Workflow.",
                    "✗ Export \"Do NOT call APIs\" rules do NOT apply when CREATE needs live capture / create_from_api.");
            }

            if (string.Equals(targetSkillKey, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || ApiProviderConfigConstants.IsApiProviderConfigKey(targetSkillKey))
            {
                return string.Join("\n",
                    "API Provider branch (platform — THIS leaf):",
                    "✓ Configure/upsert the live ApiOperation(s) named in the plan; api_cfg_capture_sample when sample is missing.",
                    "✗ FORBIDDEN: skip live capture because a handoff mentioned transferred cache / \"do not re-fetch\".",
                    "✓ When this branch is done: propose_specialist_handoff(returnToCaller=true) with apiOperationId outcomes.");
            }

            return null;
        }

        private static string BuildTransferredDataInstructions(IReadOnlyList<AgentCachedDataset> copied, string sourceSessionKey)
        {
            var hasDatasets = copied != null && copied.Count > 0;
            var hasCard = AgentDataAnalyzeCacheBL.TryGetCardRender(sourceSessionKey, out var cardRows, out var cardTitle)
                && cardRows != null && cardRows.Count > 0;

            // Empty transfer block used to still inject "Do NOT call APIs" and derail Import/API leaves.
            if (!hasDatasets && !hasCard)
                return null;

            var sb = new StringBuilder();
            sb.AppendLine("TRANSFERRED SESSION DATA (already in this chat cache — for export/convert only):");
            if (hasDatasets)
            {
                foreach (var ds in copied.OrderByDescending(d => d.CachedAt))
                {
                    var cols = ds.Columns == null || ds.Columns.Count == 0
                        ? ""
                        : " columns: " + string.Join(", ", ds.Columns.Select(c => c.Name).Take(12));
                    var limit = ds.DisplayRowLimit is > 0 ? ", display_limit=" + ds.DisplayRowLimit : "";
                    sb.AppendLine("- dataset_name=`" + ds.Name + "`: " + (ds.Rows?.Count ?? 0) + " rows"
                        + cols + limit
                        + (string.IsNullOrWhiteSpace(ds.SourceTool) ? "" : " (from " + ds.SourceTool + ")"));
                }
            }

            if (hasCard)
            {
                sb.AppendLine("- Card view titled \"" + TrimTo(cardTitle ?? "Results", 80) + "\" (" + cardRows.Count
                    + " rows) is in this session. Export tools must use this panel, not a new query.");
            }

            sb.AppendLine("Hard rules (export/PDF only): Do NOT search, query, SQL, or call APIs to fetch data again.");
            sb.AppendLine("Convert the transferred dataset / card view (export_pdf / export_* / document tools with dataset_name).");
            sb.AppendLine("If the user asked for PDF of the current Result, export that cache only.");
            return sb.ToString().Trim();
        }

        private static List<JObject> ExtractLastDataRenders(List<JObject> messages)
        {
            if (messages == null || messages.Count == 0) return null;
            for (var i = messages.Count - 1; i >= 0; i--)
            {
                var m = messages[i];
                if (m == null) continue;
                var arr = m["dataRenders"] as JArray;
                if (arr == null || arr.Count == 0) continue;
                var list = arr.OfType<JObject>().ToList();
                if (list.Count > 0) return list;
            }
            return null;
        }

        private static int ResolveDataSourceId(AppClientIdentity identity)
        {
            if (identity.DataSourceId > 0) return identity.DataSourceId;
            return SkillLib.GetDefaultDataSourceId() ?? 0;
        }

        private static int UserIdOf(AppClientIdentity identity)
        {
            return identity.UserId == null ? 0 : Convert.ToInt32(identity.UserId);
        }

        private const string SkillDraftSystemPrompt = @"
You write a reusable skill from the evidence package (ALL USER REQUESTS, USER FILTER LINES, PROVEN TOOL CHAIN, sql_where, limits).
Return only JSON with keys name, description, and skillContent.

skillContent must be markdown with exactly these headings in order:
# When to use
# Do
# Tools
# Notes

Rules:
- # Do: numbered steps (max 8). Each data/UI step must name tools with backticks. Follow PROVEN TOOL CHAIN order and args.
- Treat the conversation as cumulative: early user turns (filters, column names) still apply after later turns (e.g. ""show 5"" only changes display count, not Description/RegularImageFilepath rules).
- Copy exact column names and predicates from USER FILTER LINES and sql_where. Never write ""Description or Extension"" unless Extension appears in evidence.
- # Tools: one bullet per tool; only tools listed under ALLOWED TOOLS in the evidence.
- Do NOT invent tools, polish/render steps, personas, or extra confirmations not in the evidence.
- Do NOT use # Role, # Inputs, # Steps, # Outputs, or long agent personas.
- Keep skillContent under 2000 characters for the four headings above (platform will dedupe and append a short # Constraints (from chat) section).
- name: under 80 characters. description: one sentence under 400 characters describing when to select this skill.";

        private const string SkillCompactSystemPrompt = @"
You deduplicate agent skill markdown. The input often repeats the same SQL filter in # Do, # Notes, and legacy audit sections.

Return ONLY markdown with exactly these headings in order:
# When to use
# Do
# Tools
# Notes
# Constraints (from chat)

Rules:
- Keep exact column names and SQL predicates (e.g. Description, RegularImageFilepath).
- Put the SQL WHERE predicate once — in # Do step 1; do not repeat the full predicate in # Notes.
- # Notes: behavioral reminders only (limits, sort, do not invent columns), max 3 bullets.
- # Constraints (from chat): at most 4 short bullets summarizing multi-turn intent (filters + final display count + sort). Do not paste numbered copies of every user message.
- If the user said 50 images then 5, state final display **5** and that filter rules still apply.
- Remove any # Data filters or # Conversation requirements sections.
- Under 2200 characters total.";

        private const string HandoffSummarySystemPrompt = @"
Write a handoff summary for one Specialist Agent.
Use exactly these headings and short bullets under each:
Goal:
Decisions already made:
Relevant tool outcomes:
Known inputs and constraints:

Critical rules for Goal:
- Goal MUST be the user's verbatim request from PRIMARY USER REQUEST / ALL USER REQUESTS.
- Keep the FULL multi-step agent plan (every step the user asked). Never drop later steps.
- NEVER replace Goal with the Specialist description, skill blurb, or what the specialist generally does.
- Specialist description is only context for what the target can do — it is not the Goal.
- Do not invent Form/Workflow/API as Goal steps the user did not ask for.

Do not paste the raw transcript or full tool results. Mention tool names and field names only.
If the user wants export/PDF/document of results already shown, say so: convert the transferred cached dataset / card view; do not search or query again.";

        private sealed class ProvenToolStep
        {
            public string ToolName = "";
            public string ArgsSummary = "";
            public string ResultHints = "";
            public string RawResult = "";
            public string SqlSnippet = "";
        }

        private sealed class ChatEvidence
        {
            public string Text = "";
            public string Goal = "";
            public string GoalVerbatim = "";
            public string FinalAnswer = "";
            public string SortHint = "";
            public List<string> ToolNames = new List<string>();
            public List<string> AllowedTools = new List<string>();
            public List<string> UserFilterLines = new List<string>();
            public List<string> UserRequestLines = new List<string>();
            public List<ProvenToolStep> ProvenChain = new List<ProvenToolStep>();
            public int? RowLimitHint;
            public int? LatestDisplayLimit;
            public int? SqlTopLimit;
        }
    }
}
