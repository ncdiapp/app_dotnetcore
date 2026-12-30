using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent.ApiProvider;
using App.BL.AIAgent.GenericAgent.Plugins;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.EntityDto;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Specialist hand-off (HITL). Emits the same <c>handoff_proposal</c> UI card
    /// as General Agent. Does NOT switch until the user clicks Hand off (CreateSpecialistHandoff).
    /// Supports branch return to the caller (including General Agent) via <c>returnToCaller</c>.
    /// </summary>
    public static class SpecialistHandoffPlugin
    {
        /// <summary>
        /// Accept common LLM phrasings — not only settingParameterId=N.
        /// e.g. "Import Setting ID 13", "restApiDbImportSettingId=13", "Setting Parameter ID: 13".
        /// </summary>
        static readonly Regex SettingIdInText = new Regex(
            @"(?:settingParameterId|restApiDbImportSettingId|jsonImportSettingId|excelImportSettingId|"
            + @"Import\s+Setting\s+(?:Parameter\s+)?ID|Setting\s+Parameter\s+ID|Setting\s+ID)"
            + @"\s*[=:#\s]\s*(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex ImportChatScopeId = new Regex(
            @"import:(?:json|api):(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static async Task<string> ProposeSpecialistHandoff(
            string targetSkillKey,
            string reason,
            string seedGoal = null,
            bool returnToCaller = false,
            AgentToolContext context = null,
            string requiredToolName = null)
        {
            if (BackgroundAgentExecution.Current != null)
                return await BackgroundAgentExecution.Current.HandoffAsync(targetSkillKey,
                    seedGoal ?? reason, returnToCaller).ConfigureAwait(false);
            targetSkillKey = (targetSkillKey ?? "").Trim();
            reason = (reason ?? "").Trim();
            seedGoal = (seedGoal ?? "").Trim();

            var callerSkill = (context?.SkillKey ?? "").Trim();
            TryResolveCaller(context, out var sourceSkillKey, out var sourceSessionKey, out var sourceLabel);

            // LLM often sets returnToCaller=true while also naming the next Specialist (e.g. app-builder).
            // Prefer forward hand-off to that Specialist — do NOT treat it as Return.
            var wantsExplicitSpecialist =
                !string.IsNullOrWhiteSpace(targetSkillKey)
                && !string.Equals(targetSkillKey, "caller", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(targetSkillKey, "return", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(targetSkillKey, "source", StringComparison.OrdinalIgnoreCase)
                && !GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey)
                && (string.IsNullOrWhiteSpace(sourceSkillKey)
                    || !string.Equals(targetSkillKey, sourceSkillKey, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrWhiteSpace(callerSkill)
                    || !string.Equals(targetSkillKey, callerSkill, StringComparison.OrdinalIgnoreCase));
            if (returnToCaller && wantsExplicitSpecialist)
                returnToCaller = false;

            // Flow-tree: finish this branch → return to whoever opened this chat.
            if (returnToCaller
                || string.Equals(targetSkillKey, "caller", StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetSkillKey, "return", StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetSkillKey, "source", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(sourceSkillKey)
                    && string.Equals(targetSkillKey, sourceSkillKey, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(sourceSkillKey)
                    && GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey)
                    && GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey)))
            {
                if (string.IsNullOrWhiteSpace(sourceSessionKey) || string.IsNullOrWhiteSpace(sourceSkillKey))
                    return ApiJsonFail(
                        "No caller recorded on this chat (missing sourceSessionKey). " +
                        "This chat was not opened via Hand-off, so there is nowhere to return. " +
                        "Summarize outcomes and wait, or propose a Specialist for a clear next trunk step.");

                // Import Setting leaf must finish sample→mapping→staging before Return to Workflow/caller.
                if ((string.Equals(callerSkill, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                    || ImportConfigConstants.IsImportConfigKey(callerSkill))
                    && !AgentCapabilityRoutingBL.IsPrerequisiteBranch(context))
                {
                    var gate = TryRefuseImportReturnBeforeSettingReady(context, seedGoal, reason);
                    if (gate != null) return gate;
                }

                var builderMessages = BuilderCommandCapabilities.Applies(callerSkill)
                    ? AppGenericAgentSessionBL.LoadBySessionKey(context.ChatSessionKey, callerSkill, context.UserId, context.DataSourceId)?.Messages
                    : null;
                var builderCheck = BuilderCommandCompletion.Check(callerSkill, builderMessages, context);
                if (builderCheck.Error != null) return ApiJsonFail(builderCheck.Error);

                return await EmitReturnProposalAsync(
                    sourceSkillKey,
                    sourceSessionKey,
                    sourceLabel,
                    reason,
                    seedGoal,
                    callerSkill,
                    context).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(targetSkillKey))
                return ApiJsonFail(
                    "targetSkillKey is required (Specialist SkillKey), or set returnToCaller=true to resume the caller.");

            if (GeneralAgentConstants.IsGeneralAgentKey(targetSkillKey))
                return ApiJsonFail(
                    "Cannot open a new General Agent chat via hand-off. " +
                    "To resume the caller after this branch, call propose_specialist_handoff(returnToCaller=true, reason=..., seedGoal=outcomes).");

            if (!string.IsNullOrWhiteSpace(callerSkill)
                && string.Equals(callerSkill, targetSkillKey, StringComparison.OrdinalIgnoreCase))
                return ApiJsonFail("Cannot hand off to the same Specialist that is already running.");

            // A genuine missing prerequisite is different from opening an unrelated later branch.
            // Verify both inventories before relaxing completion/bind gates; approvals and shell-first remain.
            var standaloneTransactionHandoff = StandaloneTransactionRequest.IsBuilderHandoff(context, targetSkillKey);
            var prerequisiteRecovery = !standaloneTransactionHandoff && !string.IsNullOrWhiteSpace(requiredToolName);
            if (prerequisiteRecovery && context?.UserId > 0 && !string.IsNullOrWhiteSpace(context.ChatSessionKey)
                && string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var plan = AgentPlanBL.TryFindLatest(AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey, callerSkill, context.UserId, context.DataSourceId)?.Messages);
                // Extra LLM arguments must not turn an already-planned branch into a capability
                // exception. Normal handoff gates still apply; none are relaxed on this path.
                if (AgentCapabilityRoutingBL.IsPlannedWorkflowHandoff(plan, targetSkillKey))
                    prerequisiteRecovery = false;
            }
            if (prerequisiteRecovery)
            {
                var targetTools = context?.DataSourceId > 0
                    ? App.BL.TenantBusiness.AppAgentToolRegisterBL.GetBySkillKeyWithLibraries(targetSkillKey, context.DataSourceId)
                    : App.BL.TenantBusiness.AppAgentToolRegisterBL.GetBySkillKeyWithLibraries(targetSkillKey);
                var capabilityError = AgentCapabilityRoutingBL.ValidateMissingCapability(requiredToolName,
                    context?.AvailableToolNames, targetTools?.Select(t => t.ToolName));
                if (capabilityError != null) return ApiJsonFail(capabilityError);
                seedGoal = "PREREQUISITE_RECOVERY: perform only the missing capability '" + requiredToolName.Trim()
                    + "', then returnToCaller so the unfinished caller resumes. Do not claim the whole trunk is complete.\n" + seedGoal;
            }

            // Shell-first: no leaf Specialist (API / Import / Forms / Search) until scaffold is done.
            if (!standaloneTransactionHandoff && string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var shellGate = TryRefuseWorkflowToSpecialistBeforeShell(context, targetSkillKey);
                if (shellGate != null) return shellGate;
            }

            // REST Import tasks already bound → API Provider usually unnecessary (Reuse Import Setting).
            if (!prerequisiteRecovery && string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(targetSkillKey, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                    || ApiProviderConfigConstants.IsApiProviderConfigKey(targetSkillKey)))
            {
                var apiGate = TryRefuseWorkflowToApiWhenImportsAlreadyBound(context);
                if (apiGate != null) return apiGate;
            }

            // Live-import trunk: Workflow must have an Import-type task before Import Setting branch.
            if (!prerequisiteRecovery && string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(targetSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var gate = TryRefuseWorkflowToImportWithoutImportTask(context);
                if (gate != null) return gate;
                gate = TryRefuseWorkflowToImportBeforeIterationConfigured(context);
                if (gate != null) return gate;
                gate = TryRefuseWorkflowToImportWhenAlreadyBound(context);
                if (gate != null) return gate;
                gate = TryRefuseWorkflowToImportWithoutCreateOrModifyIntent(seedGoal, reason);
                if (gate != null) return gate;
            }

            // Live-import: bind setting + FilePath (+ Iteration/detail) before UI leaves.
            if (!standaloneTransactionHandoff && !prerequisiteRecovery && string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(targetSkillKey, "app-builder", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(targetSkillKey, "app-search-view-config", StringComparison.OrdinalIgnoreCase)))
            {
                var gate = TryRefuseWorkflowToUiLeafBeforeImportBind(context, targetSkillKey);
                if (gate != null) return gate;
            }

            // Any Workflow → Specialist: refuse empty re-handoff when that branch already completed on the plan.
            if (!standaloneTransactionHandoff && !prerequisiteRecovery && string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(targetSkillKey)
                && !string.Equals(targetSkillKey, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                var gate = await TryRefuseWorkflowToSpecialistWhenBranchAlreadyDoneAsync(context, targetSkillKey)
                    .ConfigureAwait(false);
                if (gate != null) return gate;
            }

            var dsId = context?.DataSourceId ?? 0;
            var agent = UniversalAgentWorkflowBL.FindActiveSpecialist(dsId, targetSkillKey);
            if (agent == null)
                return ApiJsonFail("Specialist was not found or is inactive: " + targetSkillKey);

            var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
            if (string.IsNullOrWhiteSpace(reason))
                reason = name + " owns the next step (tools this agent does not have).";

            var fullReason = reason;
            if (!string.IsNullOrWhiteSpace(seedGoal))
                fullReason = reason + " | Goal: " + (seedGoal.Length > 400 ? seedGoal.Substring(0, 400) : seedGoal);
            if (prerequisiteRecovery)
                fullReason = AgentCapabilityRoutingBL.PrerequisiteReasonPrefix + requiredToolName.Trim() + ": " + fullReason;

            // An explicit hand-off for a missing capability requires the target specialist.
            var stayAsCancel = IsRequiredSpecialistHandoff(callerSkill, agent.SkillKey);

            var payload = new JObject
            {
                ["targetSkillKey"] = agent.SkillKey,
                ["name"] = name,
                ["reason"] = fullReason.Length > 500 ? fullReason.Substring(0, 500) : fullReason,
                ["description"] = agent.Description ?? "",
                ["sourceSkillKey"] = string.IsNullOrWhiteSpace(callerSkill) ? null : callerSkill,
                ["returnToCaller"] = false,
                ["stayAsCancel"] = stayAsCancel
            };

            try
            {
                await EmitProposalAsync(payload, "Handoff proposed: " + name, context).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ApiJsonFail("Could not show Hand-off card: " + ex.Message);
            }

            return new JObject
            {
                ["ok"] = true,
                ["proposed"] = true,
                ["returnToCaller"] = false,
                ["stayAsCancel"] = stayAsCancel,
                ["targetSkillKey"] = agent.SkillKey,
                ["targetName"] = name,
                ["next"] = stayAsCancel
                    ? ("Shown a Hand-off card. STOP this turn — wait for the user. " +
                       "They must click Hand off (this agent cannot finish that work here). Cancel dismisses the card only.")
                    : ("Shown a Hand-off card. STOP this turn — wait for the user. " +
                       "If they click Hand off, a new app tab opens that Specialist. " +
                       "If they stay here, explain this agent cannot complete that work with its tools.")
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>
        /// Handoffs where staying in the caller chat cannot complete the work — UI hides Stay/Continue
        /// (Hand off only). Optional handoffs keep both buttons.
        /// </summary>
        public static bool IsRequiredSpecialistHandoff(string callerSkill, string targetSkillKey)
        {
            var caller = (callerSkill ?? "").Trim();
            var target = (targetSkillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(caller) || string.IsNullOrWhiteSpace(target)) return false;

            // General Agent has no configurator tools — specialist leaf work requires Hand off.
            if (GeneralAgentConstants.IsGeneralAgentKey(caller))
            {
                if (string.Equals(target, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(target, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                    || ImportConfigConstants.IsImportConfigKey(target))
                    return true;
                if (string.Equals(target, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                    || ApiProviderConfigConstants.IsApiProviderConfigKey(target))
                    return true;
                if (string.Equals(target, "app-builder", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(target, "app-search-view-config", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // Workflow normally configures API/Import locally; an explicit prerequisite hand-off is still required work.
            if (string.Equals(caller, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(target, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (ImportConfigConstants.IsImportConfigKey(target))
                    return true;
                if (string.Equals(target, "app-builder", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(target, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                    || ApiProviderConfigConstants.IsApiProviderConfigKey(target))
                    return true;
                if (string.Equals(target, "app-search-view-config", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // Import Setting → App Builder / Workflow / API when leaf cannot finish alone.
            if (string.Equals(caller, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                || ImportConfigConstants.IsImportConfigKey(caller))
            {
                if (string.Equals(target, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(target, "app-builder", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(target, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // API Provider → Workflow / Import when caller cannot finish live-import trunk alone.
            if (string.Equals(caller, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || ApiProviderConfigConstants.IsApiProviderConfigKey(caller))
            {
                if (string.Equals(target, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (string.Equals(target, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static async Task<string> EmitReturnProposalAsync(
            string sourceSkillKey,
            string sourceSessionKey,
            string sourceLabel,
            string reason,
            string seedGoal,
            string callerSkill,
            AgentToolContext context)
        {
            var name = string.IsNullOrWhiteSpace(sourceLabel) ? "Caller" : sourceLabel.Trim();
            if (GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey))
                name = "General Agent";

            if (string.IsNullOrWhiteSpace(reason))
                reason = "This branch is done — resume the agent plan at " + name + ".";

            var fullReason = reason;
            if (!string.IsNullOrWhiteSpace(seedGoal))
                fullReason = reason + " | Outcomes: " + (seedGoal.Length > 400 ? seedGoal.Substring(0, 400) : seedGoal);

            var payload = new JObject
            {
                ["targetSkillKey"] = GeneralAgentConstants.IsGeneralAgentKey(sourceSkillKey)
                    ? GeneralAgentConstants.SkillKey
                    : sourceSkillKey,
                ["targetSessionKey"] = sourceSessionKey,
                ["name"] = name,
                ["reason"] = fullReason.Length > 500 ? fullReason.Substring(0, 500) : fullReason,
                ["description"] = "Return to the chat that opened this branch and continue the original agent plan.",
                ["sourceSkillKey"] = string.IsNullOrWhiteSpace(callerSkill) ? null : callerSkill,
                ["returnToCaller"] = true,
                // UI: show only Return — no Cancel/Stay card (dismiss does nothing useful after branch done).
                ["hideStay"] = true
            };

            try
            {
                await EmitProposalAsync(payload, "Return proposed: " + name, context).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ApiJsonFail("Could not show Return Hand-off card: " + ex.Message);
            }

            return new JObject
            {
                ["ok"] = true,
                ["proposed"] = true,
                ["returnToCaller"] = true,
                ["targetSkillKey"] = payload["targetSkillKey"]?.ToString(),
                ["targetSessionKey"] = sourceSessionKey,
                ["targetName"] = name,
                ["next"] =
                    "Shown a Return-to-caller Hand-off card. STOP this turn — wait for the user. " +
                    "If they click Hand off / Return, the caller chat resumes with branch outcomes and continues the agent plan."
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static async Task EmitProposalAsync(JObject payload, string description, AgentToolContext context)
        {
            var callbacks = AgentHitlBridge.Resolve(context?.ChatSessionKey);
            if (callbacks?.OnStep == null)
                throw new InvalidOperationException(
                    "No interactive channel to show the Hand-off card (OnStep missing).");
            await callbacks.OnStep(new AgentStepEvent
            {
                Type = "handoff_proposal",
                Description = description,
                Details = payload.ToString(Newtonsoft.Json.Formatting.None),
                IsSuccess = true
            }).ConfigureAwait(false);
            // Card is on screen — end the SK tool loop so chat does not stay on Reasoning forever.
            AgentHitlBridge.RequestEndTurn(context?.ChatSessionKey);
        }

        /// <summary>
        /// Any agent opened another agent's editor UI without a full Specialist Hand-off —
        /// stamp caller so <see cref="TryResolveCaller"/> / returnToCaller works.
        /// No-op when a real (non-branchReturn) sourceSessionKey is already present.
        /// </summary>
        public static bool StampChatOpenedFromCaller(
            string targetSessionKey,
            string targetSkillKey,
            int userId,
            int dataSourceId,
            string callerSessionKey,
            string callerSkillKey,
            string seedHint = null)
        {
            var targetKey = (targetSessionKey ?? "").Trim();
            var targetSkill = (targetSkillKey ?? "").Trim();
            var callerKey = (callerSessionKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(targetKey)
                || string.IsNullOrWhiteSpace(targetSkill)
                || string.IsNullOrWhiteSpace(callerKey))
                return false;
            if (userId <= 0 || dataSourceId <= 0)
                return false;

            try
            {
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    targetKey, targetSkill, userId, dataSourceId);
                if (TryFindCallerInMessages(detail?.Messages, out _, out _, out _))
                    return false; // already linked to a trunk caller

                var skill = NormalizeCallerSkillKey(callerSkillKey);
                if (string.IsNullOrWhiteSpace(skill))
                    skill = AgentPlanBL.WorkflowSkillKey;
                var label = ResolveCallerLabel(dataSourceId, skill, callerSkillKey);
                var sourceAgentCode = GeneralAgentConstants.IsGeneralAgentKey(skill)
                    ? "UniversalAgent"
                    : skill;
                var hint = (seedHint ?? "").Trim();
                var content =
                    "Opened from " + label + " via editor UI.\n"
                    + (string.IsNullOrWhiteSpace(hint) ? "" : hint + "\n")
                    + "This chat is a caller branch (sourceSessionKey stamped). "
                    + "When THIS branch is done: REQUIRED propose_specialist_handoff(returnToCaller=true, "
                    + "reason=branch complete, seedGoal=outcomes + remaining Original trunk). "
                    + "STOP for the Return card. Do not invent unrelated Specialists on this leaf.";

                AppGenericAgentSessionBL.AppendMessage(
                    targetKey,
                    targetSkill,
                    userId,
                    dataSourceId,
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = content,
                        ["sourceAgent"] = sourceAgentCode,
                        ["sourceSessionKey"] = callerKey,
                        ["openedFromEditor"] = true
                    });
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Import Setting editor open — thin wrapper over <see cref="StampChatOpenedFromCaller"/>.</summary>
        public static bool StampImportChatOpenedFromCaller(
            string importSessionKey,
            int userId,
            int dataSourceId,
            string callerSessionKey,
            string callerSkillKey)
        {
            return StampChatOpenedFromCaller(
                importSessionKey,
                ImportConfigConstants.SkillKey,
                userId,
                dataSourceId,
                callerSessionKey,
                callerSkillKey,
                "Finish mapping → import_cfg_ensure_tables (optional Import/Preview) before Return.");
        }

        /// <summary>
        /// Earliest non-branchReturn sourceSessionKey in messages (hand-off or editor-open stamp).
        /// Skips branch-return stamps so a completed leaf is never mistaken for the trunk caller.
        /// </summary>
        internal static bool TryFindCallerInMessages(
            System.Collections.Generic.IList<JObject> messages,
            out string sourceSkillKey,
            out string sourceSessionKey,
            out string rawAgent)
        {
            sourceSkillKey = "";
            sourceSessionKey = "";
            rawAgent = "";
            if (messages == null || messages.Count == 0)
                return false;

            foreach (var m in messages)
            {
                if (m == null) continue;
                var sess = (m.Value<string>("sourceSessionKey") ?? m.Value<string>("SourceSessionKey") ?? "").Trim();
                if (string.IsNullOrWhiteSpace(sess)) continue;
                var isBranchReturn = m.Value<bool?>("branchReturn") == true
                    || m.Value<bool?>("BranchReturn") == true;
                if (isBranchReturn) continue;

                // openedFromEditor is a real caller stamp — never treat as branchReturn.
                var agent = (m.Value<string>("sourceAgent") ?? m.Value<string>("SourceAgent") ?? "").Trim();
                sourceSessionKey = sess;
                rawAgent = agent;
                sourceSkillKey = NormalizeCallerSkillKey(agent);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Caller identity is stamped on the first Hand-off / editor-open seed message
        /// (sourceAgent / sourceSessionKey).
        /// </summary>
        internal static bool TryResolveCaller(
            AgentToolContext context,
            out string sourceSkillKey,
            out string sourceSessionKey,
            out string sourceLabel)
        {
            sourceSkillKey = "";
            sourceSessionKey = "";
            sourceLabel = "";
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey))
                return false;

            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill))
                return false;

            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                context.ChatSessionKey.Trim(), skill, userId, dsId);
            if (!TryFindCallerInMessages(detail?.Messages, out sourceSkillKey, out sourceSessionKey, out var rawAgent))
                return false;
            sourceLabel = ResolveCallerLabel(dsId, sourceSkillKey, rawAgent);
            return true;
        }

        internal static string NormalizeCallerSkillKey(string sourceAgent)
        {
            var a = (sourceAgent ?? "").Trim();
            if (string.IsNullOrWhiteSpace(a)
                || string.Equals(a, "UniversalAgent", StringComparison.OrdinalIgnoreCase)
                || GeneralAgentConstants.IsGeneralAgentKey(a))
                return GeneralAgentConstants.SkillKey;
            return a;
        }

        static string ResolveCallerLabel(int dataSourceId, string skillKey, string rawAgent)
        {
            if (GeneralAgentConstants.IsGeneralAgentKey(skillKey))
                return "General Agent";
            var agent = UniversalAgentWorkflowBL.FindActiveSpecialist(dataSourceId, skillKey);
            if (agent != null)
                return string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
            return string.IsNullOrWhiteSpace(rawAgent) ? skillKey : rawAgent.Trim();
        }

        /// <summary>
        /// Import Setting → returnToCaller only after a real setting exists with sample + mapping + staging tables.
        /// Prevents bouncing back to Workflow mid-create (pending confirm / no file / empty shell).
        /// </summary>
        static string TryRefuseImportReturnBeforeSettingReady(
            AgentToolContext context,
            string seedGoal,
            string reason)
        {
            if (HasPendingAskUser(context))
            {
                return ApiJsonFail(
                    "REFUSED: cannot returnToCaller yet — there is a pending ask_user (Confirm create / mapping / pick sample). " +
                    "Finish that confirmation first: pick sample → create_from_json_file(fileId) (auto-creates, no Confirm card) → " +
                    "propose/apply mapping → import_cfg_ensure_tables. Only then returnToCaller with settingParameterId in seedGoal.");
            }

            if (!TryResolveImportSettingId(context, seedGoal, reason, out var id, out var how))
            {
                return ApiJsonFail(
                    "REFUSED: cannot returnToCaller yet — Import Setting branch is incomplete (no settingParameterId). " +
                    "Do NOT bounce to Workflow mid-create. " +
                    "Put the id in seedGoal explicitly, e.g. seedGoal='settingParameterId=13 + tables + remaining trunk' " +
                    "(also accepts Import Setting ID 13 / restApiDbImportSettingId=13). " +
                    "If still creating: finish create_from_api or pick_json_sample → create_from_json_file → " +
                    "mapping → import_cfg_ensure_tables, then propose_specialist_handoff(returnToCaller=true).");
            }

            // CREATE handoff: only settings created in THIS chat (or Workflow-named MODIFY id) may Return.
            // Prevents create_from_api fail → list leftover → ensure_tables → returnToCaller on old id.
            if (!IsImportSettingTrustedForReturn(context, id))
            {
                var leftoverList = ImportCreateBranchGateBL.IsImportCreateMode(context)
                                   && IsSettingAlreadyBoundOnCallerWorkflow(context, id);
                return ApiJsonFail(
                    leftoverList
                        ? ("REFUSED: cannot returnToCaller with settingParameterId=" + id + " (via " + how + ") — "
                           + "that id is already bound on the caller Workflow (LIST Import Setting leftover). "
                           + "THIS branch is IMPORT_BRANCH_MODE=create: do NOT bounce on first turn. "
                           + "Call import_cfg_resolve_api_for_create / create_from_api for the DETAIL API, "
                           + "then mapping → ensure_tables, then Return the NEW id.")
                        : ("REFUSED: cannot returnToCaller with settingParameterId=" + id + " (via " + how + ") — "
                           + "it was not created/authorized in THIS Import Setting chat. "
                           + "On CREATE: finish import_cfg_create_from_api / create_from_json_file "
                           + "(retry after capture_sample if needed), then mapping → ensure_tables, then Return the NEW id. "
                           + "✗ FORBIDDEN: bounce back immediately after Hand off with a leftover list Import Setting id. "
                           + "On MODIFY: Workflow must name settingParameterId=N in the handoff seedGoal."));
            }

            // CREATE + trusted somehow still equals caller-bound list id → refuse (defense in depth).
            if (ImportCreateBranchGateBL.IsImportCreateMode(context)
                && IsSettingAlreadyBoundOnCallerWorkflow(context, id)
                && !WasImportSettingCreatedInSession(context, id))
            {
                return ApiJsonFail(
                    "REFUSED: cannot returnToCaller with settingParameterId=" + id + " — already on caller Workflow. "
                    + "CREATE a NEW detail Import Setting in THIS chat first.");
            }

            var check = ImportSettingConfigBL.EvaluateBranchReady(id);
            if (check.Ok) return null;

            return ApiJsonFail(
                "REFUSED: Import Setting branch incomplete (settingParameterId=" + id + " via " + how + "): " +
                check.Reason + ". " +
                "CONTINUE on Import Setting Agent — finish that step, then propose_specialist_handoff(returnToCaller=true). " +
                "✗ FORBIDDEN: FinalResponse / stop the branch solely because Return was refused.");
        }

        /// <summary>
        /// Trusted = created via create_from_* this session, or Workflow stamped MODIFY id at handoff,
        /// or editor chat scoped to that setting (import:api|json:N).
        /// </summary>
        static bool IsImportSettingTrustedForReturn(AgentToolContext context, int settingParameterId)
        {
            if (settingParameterId <= 0) return false;
            if (WorkflowFillReuseGateBL.IsTrustedImportSetting(context, settingParameterId))
                return true;

            var chatKey = (context?.ChatSessionKey ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(chatKey))
            {
                var m = ImportChatScopeId.Match(chatKey);
                if (m.Success
                    && int.TryParse(m.Groups[1].Value, out var scopeId)
                    && scopeId == settingParameterId)
                {
                    WorkflowFillReuseGateBL.MarkTrustedImportSetting(context, settingParameterId);
                    return true;
                }
            }

            // Successful create_from_* in this chat for this id (durable even if in-memory trust was lost).
            if (WasImportSettingCreatedInSession(context, settingParameterId))
            {
                WorkflowFillReuseGateBL.MarkTrustedImportSetting(context, settingParameterId);
                return true;
            }

            return false;
        }

        /// <summary>
        /// True when <paramref name="settingParameterId"/> is already bound on the caller Workflow
        /// (list Import leftover — must not be Returned from a CREATE detail branch).
        /// </summary>
        static bool IsSettingAlreadyBoundOnCallerWorkflow(AgentToolContext context, int settingParameterId)
        {
            if (context == null || settingParameterId <= 0) return false;
            try
            {
                if (!TryResolveCaller(context, out var callerSkill, out var callerSession, out _))
                    return false;
                if (!string.Equals(callerSkill, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(callerSkill, WorkflowConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase))
                    return false;

                var tid = 0;
                var m = System.Text.RegularExpressions.Regex.Match(
                    callerSession ?? "",
                    @"^workflow-config:\d+:(\d+):",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success) int.TryParse(m.Groups[1].Value, out tid);
                if (tid <= 0
                    && !WorkflowConfigPlugin.TryResolveWorkflow(context, null, out tid, out _, out _))
                    return false;
                if (tid <= 0) return false;

                var dto = App.BL.AppTransactionBL.GetHierarchyTranscationFromDatabase(tid, null);
                var cmds = dto?.CommandActionList;
                if (cmds == null) return false;
                foreach (var c in cmds)
                {
                    if (c == null) continue;
                    var attr = c.ActionAttribute;
                    if (attr?.RestApiDbImportSettingId == settingParameterId) return true;
                    if (attr?.JsonImportSettingId == settingParameterId) return true;
                    if (attr?.ExcelImportSettingId == settingParameterId) return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        static bool WasImportSettingCreatedInSession(AgentToolContext context, int settingParameterId)
        {
            if (context == null || settingParameterId <= 0 || string.IsNullOrWhiteSpace(context.ChatSessionKey))
                return false;
            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill))
                return false;

            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                context.ChatSessionKey.Trim(), skill, userId, dsId);
            var messages = detail?.Messages;
            if (messages == null || messages.Count == 0)
                return false;

            for (var i = messages.Count - 1; i >= 0; i--)
            {
                var msg = messages[i];
                if (msg == null) continue;
                var steps = msg["toolSteps"] as JArray ?? msg["ToolSteps"] as JArray;
                if (steps == null) continue;
                for (var s = steps.Count - 1; s >= 0; s--)
                {
                    var step = steps[s] as JObject;
                    if (step == null) continue;
                    var tool = (step.Value<string>("toolName") ?? step.Value<string>("ToolName") ?? "").Trim();
                    if (!string.Equals(tool, "import_cfg_create_from_api", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(tool, "import_cfg_create_from_json_file", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var successTok = step["isSuccess"] ?? step["IsSuccess"];
                    if (successTok != null && successTok.Type == JTokenType.Boolean && !successTok.Value<bool>())
                        continue;
                    var raw = (step.Value<string>("result") ?? step.Value<string>("Result") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    try
                    {
                        var jo = JObject.Parse(raw);
                        if (jo.Value<bool?>("ok") == false) continue;
                        if (jo.Value<bool?>("created") == false) continue;
                        var sid = jo.Value<int?>("settingParameterId") ?? jo.Value<int?>("SettingParameterId");
                        if (sid == settingParameterId)
                            return true;
                    }
                    catch { /* ignore */ }
                }
            }
            return false;
        }

        static bool HasPendingAskUser(AgentToolContext context)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey))
                return false;
            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill))
                return false;

            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                context.ChatSessionKey.Trim(), skill, userId, dsId);
            var messages = detail?.Messages;
            if (messages == null || messages.Count == 0)
                return false;

            for (var i = messages.Count - 1; i >= 0; i--)
            {
                var m = messages[i];
                if (m == null) continue;
                var role = (m.Value<string>("role") ?? "").Trim();
                if (!string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
                    continue;
                var pending = m["pendingAskUser"] ?? m["PendingAskUser"];
                return pending != null && pending.Type != JTokenType.Null;
            }
            return false;
        }

        static bool TryResolveImportSettingId(
            AgentToolContext context,
            string seedGoal,
            string reason,
            out int settingParameterId,
            out string source)
        {
            settingParameterId = 0;
            source = "";

            if (TryParseSettingId(seedGoal, out settingParameterId))
            {
                source = "seedGoal";
                return true;
            }
            if (TryParseSettingId(reason, out settingParameterId))
            {
                source = "reason";
                return true;
            }

            var chatKey = (context?.ChatSessionKey ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(chatKey))
            {
                var m = ImportChatScopeId.Match(chatKey);
                if (m.Success && int.TryParse(m.Groups[1].Value, out settingParameterId) && settingParameterId > 0)
                {
                    source = "chatSessionKey";
                    return true;
                }
            }

            if (TryFindSettingIdInSessionToolSteps(context, out settingParameterId))
            {
                source = "session toolSteps";
                return true;
            }

            return false;
        }

        static bool TryParseSettingId(string text, out int id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = SettingIdInText.Match(text);
            if (!m.Success) return false;
            return int.TryParse(m.Groups[1].Value, out id) && id > 0;
        }

        static bool TryFindSettingIdInSessionToolSteps(AgentToolContext context, out int id)
        {
            id = 0;
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey))
                return false;
            var userId = context.UserId;
            var dsId = context.DataSourceId;
            var skill = (context.SkillKey ?? "").Trim();
            if (userId <= 0 || string.IsNullOrWhiteSpace(skill))
                return false;

            var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                context.ChatSessionKey.Trim(), skill, userId, dsId);
            var messages = detail?.Messages;
            if (messages == null || messages.Count == 0)
                return false;

            // Prefer latest successful create / ensure over get.
            for (var i = messages.Count - 1; i >= 0; i--)
            {
                var msg = messages[i];
                if (msg == null) continue;
                var steps = msg["toolSteps"] as JArray ?? msg["ToolSteps"] as JArray;
                if (steps == null) continue;
                for (var s = steps.Count - 1; s >= 0; s--)
                {
                    var step = steps[s] as JObject;
                    if (step == null) continue;
                    var tool = (step.Value<string>("toolName") ?? step.Value<string>("ToolName") ?? "").Trim();
                    if (!IsImportOutcomeTool(tool)) continue;
                    var successTok = step["isSuccess"] ?? step["IsSuccess"];
                    if (successTok != null && successTok.Type == JTokenType.Boolean && !successTok.Value<bool>())
                        continue;
                    var raw = (step.Value<string>("result") ?? step.Value<string>("Result") ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    try
                    {
                        var jo = JObject.Parse(raw);
                        var okTok = jo["ok"] ?? jo["created"] ?? jo["updated"];
                        if (okTok != null && okTok.Type == JTokenType.Boolean && !okTok.Value<bool>())
                            continue;
                        var sid = jo.Value<int?>("settingParameterId") ?? jo.Value<int?>("SettingParameterId");
                        if (sid.HasValue && sid.Value > 0)
                        {
                            id = sid.Value;
                            return true;
                        }
                    }
                    catch
                    {
                        // ignore non-JSON tool results
                    }
                }
            }
            return false;
        }

        static bool IsImportOutcomeTool(string toolName)
        {
            if (string.IsNullOrWhiteSpace(toolName)) return false;
            // Prefer create_* when resolving an id for Return. ensure_tables alone must not
            // authorize a leftover setting after a failed CREATE (trusted gate also enforces this).
            return string.Equals(toolName, "import_cfg_create_from_json_file", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, "import_cfg_create_from_api", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, "import_cfg_apply_mapping_patch", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, "import_cfg_test_import", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, "import_cfg_reset_from_sample", StringComparison.OrdinalIgnoreCase)
                || string.Equals(toolName, "import_cfg_ensure_tables", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// When every REST Import task already has an Import Setting id, API Provider Hand off is
        /// usually redundant (Reuse Import Setting implies parent API exists). Steer the model to
        /// <c>agent_plan_advance</c> instead of opening an empty API dock + second Approve.
        /// </summary>
        static string TryRefuseWorkflowToApiWhenImportsAlreadyBound(AgentToolContext context)
        {
            if (!AgentPlanRuntimeBL.WorkflowRestImportsAlreadyBound(0, context))
                return null;

            return ApiJsonFail(
                "REFUSED: Workflow REST Import tasks already have Import Setting ids bound. "
                + "Those settings already reference their parent APIs — do NOT Hand off app-api-configurator "
                + "unless the user asked to create/change an API. "
                + "Call agent_plan_advance(reason=Import Settings bound / user Reuse; parent APIs already configured) "
                + "to move Current, then continue Iteration / next fill work in this chat.");
        }

        /// <summary>
        /// Shell-first gate: while agent-plan Current is Scaffold, or the Workflow still has no
        /// placeholder task tree, refuse Hand off to API / Import / Forms / Search.
        /// Stops Approve → immediate API Config Hand-off before create_workflow + add_task.
        /// </summary>
        static string TryRefuseWorkflowToSpecialistBeforeShell(AgentToolContext context, string targetSkillKey)
        {
            if (!IsLeafFillSpecialist(targetSkillKey)) return null;

            AgentPlan plan = null;
            try
            {
                if (context != null
                    && !string.IsNullOrWhiteSpace(context.ChatSessionKey)
                    && context.UserId > 0)
                {
                    var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                        context.ChatSessionKey.Trim(),
                        AgentPlanBL.WorkflowSkillKey,
                        context.UserId,
                        context.DataSourceId);
                    plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                }
            }
            catch
            {
                plan = null;
            }

            if (AgentPlanBL.IsCurrentStepScaffold(plan))
            {
                return ApiJsonFail(
                    "REFUSED: agent-plan Current is still Create Automation + placeholder tasks. " +
                    "Do NOT propose_specialist_handoff to " + (targetSkillKey ?? "") + " yet. " +
                    "THIS TURN: workflow_plan_configuration (create_workflow if needed + add_task types/names " +
                    "and/or attach_external; omit setting ids) then apply/open so the left Automation tree shows the shell. " +
                    "Only after the placeholder task tree exists may you Hand off to API Provider / Import Setting / Forms.");
            }

            if (!WorkflowConfigPlugin.TryResolveWorkflow(context, null, out var tid, out var dto, out var err))
            {
                return ApiJsonFail(
                    "REFUSED: cannot hand off to " + (targetSkillKey ?? "Specialist") + " yet — no Workflow shell. " +
                    "Create/open the Workflow and add_task placeholders (types + names) first. " +
                    (string.IsNullOrWhiteSpace(err) ? "" : "(" + err + ") ") +
                    "Shell-first: Hand off to API/Import/Forms only after the task tree exists.");
            }

            if (WorkflowHasPlaceholderTaskShell(dto)) return null;

            return ApiJsonFail(
                "REFUSED: Workflow " + tid + " has no placeholder task tree yet " +
                "(need Import-type 66/67/71/76/77 or other child tasks under the root — not root Composition alone). " +
                "Call workflow_plan_configuration with create_workflow/add_task (omit setting ids), apply, " +
                "then workflow_open/reload. Only then propose_specialist_handoff(" + (targetSkillKey ?? "") + ").");
        }

        static bool IsLeafFillSpecialist(string targetSkillKey)
        {
            var target = (targetSkillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(target)) return false;
            if (string.Equals(target, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                || ImportConfigConstants.IsImportConfigKey(target))
                return true;
            if (string.Equals(target, ApiProviderConfigConstants.SkillKey, StringComparison.OrdinalIgnoreCase)
                || ApiProviderConfigConstants.IsApiProviderConfigKey(target))
                return true;
            if (string.Equals(target, "app-builder", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(target, "app-search-view-config", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        /// <summary>
        /// True when the Automation already has a scaffolded task tree (not only an empty root Composition).
        /// </summary>
        /// <summary>Used by plan recover to skip Hand-off until the Automation shell exists.</summary>
        internal static bool WorkflowHasPlaceholderTaskShellForRecover(AppTransactionExDto dto) =>
            WorkflowHasPlaceholderTaskShell(dto);

        static bool WorkflowHasPlaceholderTaskShell(AppTransactionExDto dto)
        {
            var commands = dto?.CommandActionList;
            if (commands == null || commands.Count == 0) return false;

            foreach (var c in commands)
            {
                if (c == null) continue;
                var t = c.ActionType;
                if (t == WorkflowContractCatalog.JsonImportActionType
                    || t == WorkflowContractCatalog.ExcelImportActionType
                    || t == WorkflowContractCatalog.MultiJsonImportActionType
                    || t == WorkflowContractCatalog.MultiExcelImportActionType
                    || t == WorkflowContractCatalog.RestApiImportActionType)
                    return true;
            }

            // Non-import shells: any child under a parent counts as a placeholder tree.
            if (commands.Count > 1) return true;
            if (commands.Any(c =>
                c != null
                && c.ParentTreeNodeCommandId.HasValue
                && c.ParentTreeNodeCommandId.Value > 0))
                return true;
            // Loop→child shell: attach_external adds ChildActionList edges only (no extra owned command).
            return commands.Any(c =>
            {
                var edges = c?.ActionAttribute?.ChildActionList;
                return edges != null
                       && edges.Any(e => e != null && e.ExternalTransactionId.HasValue && e.ExternalTransactionId.Value > 0);
            });
        }

        /// <summary>
        /// Workflow owns create vs modify — seedGoal/reason must say which so Import does not invent from list_settings.
        /// </summary>
        static string TryRefuseWorkflowToImportWithoutCreateOrModifyIntent(string seedGoal, string reason)
        {
            var text = ((seedGoal ?? "") + "\n" + (reason ?? "")).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                return ApiJsonFail(
                    "REFUSED: Workflow → Import Setting handoff must state create vs modify in seedGoal/reason. " +
                    "Examples: seedGoal='mode=create new Import Setting for task 26 / API PLM_…' " +
                    "OR seedGoal='mode=modify settingParameterId=8 load & edit for task 26'. " +
                    "Import Agent follows YOUR decision — it must not invent create vs modify from list_settings.");
            }

            if (TryParseSettingId(text, out _))
                return null; // named id ⇒ modify/load that setting

            if (LooksLikeImportCreateIntent(text) || LooksLikeImportModifyIntent(text))
                return null;

            return ApiJsonFail(
                "REFUSED: Workflow → Import Setting handoff must state create vs modify in seedGoal/reason. " +
                "Examples: seedGoal='mode=create new Import Setting for task …' " +
                "OR seedGoal='mode=modify settingParameterId=N load & edit for task …'. " +
                "Import Agent follows YOUR decision — it must not invent create vs modify from list_settings.");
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

            // Natural phrasing from Workflow after USER_CHOSE_CREATE (no settingParameterId).
            var createWord = text.IndexOf("create", StringComparison.OrdinalIgnoreCase) >= 0;
            var importSetting = text.IndexOf("import setting", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("apitableimportsetting", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("api table import", StringComparison.OrdinalIgnoreCase) >= 0;
            return createWord && importSetting && !LooksLikeImportModifyIntent(text);
        }

        static bool LooksLikeImportModifyIntent(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return text.IndexOf("mode=modify", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("mode:modify", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("mode=reuse", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("reuse", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("load & edit", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("load and edit", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("edit existing", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("modify existing", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// List already bound + loop Composition without IsBatchCommand → configure Iteration first.
        /// Do not Hand off Import Setting for the detail child while the Loop task is unconfigured.
        /// </summary>
        static string TryRefuseWorkflowToImportBeforeIterationConfigured(AgentToolContext context)
        {
            if (!AgentPlanRuntimeBL.WorkflowNeedsIterationBeforeDetailImport(0, context))
                return null;

            return ApiJsonFail(
                "REFUSED: cannot Hand off Import Setting yet — list Import is bound but the Loop Composition "
                + "still has Is Iteration Main Loop (IsBatchCommand) OFF. "
                + "Configure the Loop task FIRST (IsBatchCommand + Iteration DataSet/KEY from the list staging table), "
                + "THEN Hand off Import Setting for the detail child under the loop. "
                + "Order: list Import → Iteration → detail Import Setting.");
        }

        /// <summary>
        /// Workflow → Import Setting is only valid after an Import-type task (66/76/71) exists on the Workflow.
        /// Root Composition alone leaves the Tasks grid empty and skips Step 1 of the live-import trunk.
        /// </summary>
        static string TryRefuseWorkflowToImportWithoutImportTask(AgentToolContext context)
        {
            if (!WorkflowConfigPlugin.TryResolveWorkflow(context, null, out var tid, out var dto, out var err))
            {
                // No Workflow bound / named yet — still refuse: create_workflow + add_task first.
                return ApiJsonFail(
                    "REFUSED: cannot hand off to Import Setting Configurator yet. " +
                    "Create/open the Workflow and add_task Import-type (JSON 66 / Excel 76 / API 71), " +
                    "then workflow_apply_configuration_plan. " +
                    (string.IsNullOrWhiteSpace(err) ? "" : "(" + err + ") ") +
                    "Only after the Import task exists call propose_specialist_handoff(app-import-configurator).");
            }

            var commands = dto?.CommandActionList;
            var hasImportTask = commands != null && commands.Any(c =>
                c?.ActionType == WorkflowContractCatalog.JsonImportActionType
                || c?.ActionType == WorkflowContractCatalog.MultiJsonImportActionType
                || c?.ActionType == WorkflowContractCatalog.RestApiImportActionType
                || c?.ActionType == WorkflowContractCatalog.ExcelImportActionType
                || c?.ActionType == WorkflowContractCatalog.MultiExcelImportActionType);

            if (hasImportTask) return null;

            return ApiJsonFail(
                "REFUSED: Workflow " + tid + " has no Import-type task yet (need ActionType 66 JSON / 76 Multi-JSON / 71 API). " +
                "A root Composition alone is not enough — the Tasks list stays empty until you add a child Import task. " +
                "Call workflow_plan_configuration with add_task actionType 66|76|71, then workflow_apply_configuration_plan, " +
                "then request_workflow_reload / workflow_open so the left Tasks tree shows it. " +
                "Only then propose_specialist_handoff(app-import-configurator). Do not plan-without-apply.");
        }

        /// <summary>
        /// After ALL Import tasks are fully bound (+ FilePath for 66/76), do not open Import again.
        /// List→loop→detail: list bound while detail still unbound MUST still allow Import Hand off.
        /// </summary>
        static string TryRefuseWorkflowToImportWhenAlreadyBound(AgentToolContext context)
        {
            if (!WorkflowConfigPlugin.TryResolveWorkflow(context, null, out var tid, out var dto, out _))
                return null;

            var commands = dto?.CommandActionList;
            if (commands == null || commands.Count == 0) return null;

            var anyImport = false;
            var anyUnbound = false;
            foreach (var c in commands)
            {
                if (c == null) continue;
                var attr = c.ActionAttribute;
                if (c.ActionType == WorkflowContractCatalog.JsonImportActionType
                    || c.ActionType == WorkflowContractCatalog.MultiJsonImportActionType)
                {
                    anyImport = true;
                    var id = attr?.JsonImportSettingId;
                    var path = (attr?.FilePath ?? "").Trim();
                    if (!id.HasValue || id.Value <= 0
                        || string.IsNullOrWhiteSpace(path)
                        || string.Equals(path, "pending", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(path, "placeholder", StringComparison.OrdinalIgnoreCase))
                        anyUnbound = true;
                }
                else if (c.ActionType == WorkflowContractCatalog.ExcelImportActionType
                         || c.ActionType == WorkflowContractCatalog.MultiExcelImportActionType)
                {
                    anyImport = true;
                    var id = attr?.ExcelImportSettingId;
                    var path = (attr?.FilePath ?? "").Trim();
                    if (!id.HasValue || id.Value <= 0
                        || string.IsNullOrWhiteSpace(path)
                        || string.Equals(path, "pending", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(path, "placeholder", StringComparison.OrdinalIgnoreCase))
                        anyUnbound = true;
                }
                else if (c.ActionType == WorkflowContractCatalog.RestApiImportActionType)
                {
                    anyImport = true;
                    var id = attr?.RestApiDbImportSettingId;
                    if (!id.HasValue || id.Value <= 0)
                        anyUnbound = true;
                }
            }

            // Still have unbound Import tasks (e.g. detail under loop) — allow another Import Hand off.
            if (!anyImport || anyUnbound) return null;

            AgentPlan plan = null;
            try
            {
                if (context != null && !string.IsNullOrWhiteSpace(context.ChatSessionKey) && context.UserId > 0)
                {
                    var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                        ? AgentPlanBL.WorkflowSkillKey
                        : context.SkillKey.Trim();
                    var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                        context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                    plan = AgentPlanBL.TryFindLatest(detail?.Messages);
                }
            }
            catch { /* non-blocking */ }

            return ApiJsonFail(
                "REFUSED: Import Setting branch is already done on Workflow " + tid
                + " (every Import task has setting id + FilePath where required). "
                + "Do NOT propose_specialist_handoff(app-import-configurator) again. "
                + AgentPlanBL.FormatPlanDrivenNextHint(plan));
        }

        /// <summary>
        /// After a Specialist branch returned / trunk past that owner: stop empty re-handoff.
        /// IMPORTANT: Import Setting Return messages often list "App Builder Agent" in Remaining plan —
        /// only treat as App Builder return when the short window after "Returned from" names that Specialist
        /// (not a later mention in the same message).
        /// If plan Current still owns <paramref name="targetSkillKey"/>, always allow Hand off.
        /// </summary>
        static async Task<string> TryRefuseWorkflowToSpecialistWhenBranchAlreadyDoneAsync(
            AgentToolContext context,
            string targetSkillKey)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ChatSessionKey) || context.UserId <= 0)
                return null;
            var target = (targetSkillKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(target)) return null;

            try
            {
                var skill = string.IsNullOrWhiteSpace(context.SkillKey)
                    ? AgentPlanBL.WorkflowSkillKey
                    : context.SkillKey.Trim();
                var detail = AppGenericAgentSessionBL.LoadBySessionKey(
                    context.ChatSessionKey.Trim(), skill, context.UserId, context.DataSourceId);
                var plan = AgentPlanBL.TryFindLatest(detail?.Messages);

                // Forms still Current → user never finished this branch; allow Hand off.
                if (AgentPlanBL.TryGetOutgoingSpecialist(plan, out var currentOwner, out _)
                    && string.Equals(currentOwner, target, StringComparison.OrdinalIgnoreCase))
                    return null;

                var returnedStamp = HasRealReturnedFromSpecialistStamp(detail?.Messages, target);
                var alreadyPast = AgentPlanBL.SpecialistBranchAlreadyCompleted(plan, target);

                // Plan pointer past the step but no real Return stamp (false advance / lag) → allow Hand off again.
                if (alreadyPast && !returnedStamp)
                    return null;

                if (!alreadyPast && !returnedStamp)
                    return null;

                var advanced = false;
                // Real Return stamp with lagged pointer — advance so Current leaves this Specialist.
                if (!alreadyPast && returnedStamp)
                {
                    try
                    {
                        plan = AgentPlanRuntimeBL.AdvanceAfterBranchReturn(plan, target);
                        await AgentPlanRuntimeBL.EmitAndPersistAsync(
                            context,
                            skill,
                            plan,
                            "Agent plan advanced after Returned from " + target + " (lagged pointer).")
                            .ConfigureAwait(false);
                        advanced = true;
                    }
                    catch
                    {
                        /* non-blocking — still return coherent next hint below */
                    }
                }

                AgentHitlBridge.RequestEndTurn(context.ChatSessionKey);
                var finished = AgentPlanBL.IsPlanCompleteOrFinish(plan);
                string nextSkillKey = null;
                if (!finished && AgentPlanBL.TryGetOutgoingSpecialist(plan, out var ns, out _))
                    nextSkillKey = ns;

                return new JObject
                {
                    ["ok"] = true,
                    ["alreadyReturned"] = true,
                    ["proposed"] = false,
                    ["agentPlanAdvanced"] = advanced,
                    ["agentPlanFinished"] = finished,
                    ["nextSkillKey"] = nextSkillKey,
                    ["next"] = finished
                        ? ("Branch '" + target + "' already returned and the remaining agent plan is Done. "
                           + "Summarize briefly and finish. Do NOT propose_specialist_handoff(" + target + ") again.")
                        : ("Branch '" + target + "' already returned — do NOT propose_specialist_handoff("
                           + target + ") again. " + AgentPlanBL.FormatPlanDrivenNextHint(plan))
                }.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// True only when a message starts/contains "Returned from &lt;this Specialist&gt;" in the
        /// immediate window — not when Remaining plan later mentions App Builder after Import Return.
        /// </summary>
        static bool HasRealReturnedFromSpecialistStamp(System.Collections.Generic.IList<JObject> messages, string targetSkillKey)
        {
            if (messages == null || messages.Count == 0 || string.IsNullOrWhiteSpace(targetSkillKey))
                return false;

            var target = targetSkillKey.Trim();
            var needleA = target.Replace('-', ' ');
            for (var i = messages.Count - 1; i >= 0 && i >= messages.Count - 12; i--)
            {
                var m = messages[i];
                if (m == null) continue;
                if (m.Value<bool?>("prerequisiteRecovery") == true) continue;
                var c = (m.Value<string>("content") ?? "").Trim();
                if (AgentCapabilityRoutingBL.IsPrerequisiteReturnStamp(c)) continue;
                if (c.Length == 0) continue;
                var lower = c.ToLowerInvariant();
                var idx = lower.IndexOf("returned from", StringComparison.Ordinal);
                if (idx < 0) continue;

                // Only the phrase right after "Returned from" — ~80 chars (matches SharedAgentEngine stamp helpers).
                var window = lower.Substring(idx, Math.Min(80, lower.Length - idx));
                if (window.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (!string.IsNullOrWhiteSpace(needleA)
                    && window.IndexOf(needleA, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                // Latest "Returned from …" was a different Specialist — stop scanning.
                return false;
            }
            return false;
        }

        /// <summary>
        /// Workflow → App Builder / Search View only after Import tasks are bound (+ FilePath for 66/76)
        /// and list→loop shells have Iteration enabled + detail Import Setting.
        /// </summary>
        static string TryRefuseWorkflowToUiLeafBeforeImportBind(AgentToolContext context, string targetSkillKey)
        {
            if (!WorkflowConfigPlugin.TryResolveWorkflow(context, null, out var tid, out var dto, out var err))
            {
                // No workflow bound — allow UI leaf (may be Forms-only trunk).
                return null;
            }

            var leafName = string.Equals(targetSkillKey, "app-search-view-config", StringComparison.OrdinalIgnoreCase)
                ? "Search View"
                : "App Builder";

            var commands = dto?.CommandActionList;
            if (commands == null || commands.Count == 0) return null;

            var importFileTasks = commands.Where(c =>
                c?.ActionType == WorkflowContractCatalog.JsonImportActionType
                || c?.ActionType == WorkflowContractCatalog.MultiJsonImportActionType
                || c?.ActionType == WorkflowContractCatalog.ExcelImportActionType
                || c?.ActionType == WorkflowContractCatalog.MultiExcelImportActionType).ToList();

            var apiImportTasks = commands.Where(c =>
                c?.ActionType == WorkflowContractCatalog.RestApiImportActionType).ToList();

            // No import tasks on this Workflow → UI handoff is fine.
            if (importFileTasks.Count == 0 && apiImportTasks.Count == 0)
                return null;

            foreach (var c in importFileTasks)
            {
                var attr = c.ActionAttribute;
                var isJson = c.ActionType == WorkflowContractCatalog.JsonImportActionType
                    || c.ActionType == WorkflowContractCatalog.MultiJsonImportActionType;
                var settingId = isJson
                    ? attr?.JsonImportSettingId
                    : attr?.ExcelImportSettingId;
                var filePath = (attr?.FilePath ?? "").Trim();
                var pathOk = !string.IsNullOrWhiteSpace(filePath)
                    && !string.Equals(filePath, "pending", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(filePath, "placeholder", StringComparison.OrdinalIgnoreCase);

                if (!settingId.HasValue || settingId.Value <= 0 || !pathOk)
                {
                    return ApiJsonFail(
                        "REFUSED: cannot hand off to " + leafName + " yet on Workflow " + tid + ". " +
                        "Finish Bind Import Setting + live FilePath first: " +
                        "workflow_config_one_task with jsonImportSettingId/excelImportSettingId from Import Setting return, " +
                        "then FilePath gate (ask_user source type → path/picker → apply). " +
                        "Import task still missing setting id and/or a real FilePath" +
                        (string.IsNullOrWhiteSpace(err) ? "." : " (" + err + ").") +
                        " Do NOT jump to " + leafName + " while JsonImportSettingId is 0 or FilePath is empty/placeholder.");
                }
            }

            foreach (var c in apiImportTasks)
            {
                var restId = c.ActionAttribute?.RestApiDbImportSettingId;
                if (!restId.HasValue || restId.Value <= 0)
                {
                    return ApiJsonFail(
                        "REFUSED: cannot hand off to " + leafName + " yet on Workflow " + tid + ". " +
                        "Bind restApiDbImportSettingId on EVERY API Import task (71) first " +
                        "(list AND detail under Iteration). Then configure Iteration KEY, then " + leafName + ".");
                }
            }

            // Composition named as loop with child Import but IsBatchCommand off → still incomplete.
            if (AgentPlanRuntimeBL.WorkflowListLoopStillIncomplete(tid, context))
            {
                return ApiJsonFail(
                    "REFUSED: cannot hand off to " + leafName + " yet on Workflow " + tid + ". " +
                    "List→loop→detail is incomplete: enable Iteration Main Loop (IsBatchCommand) on the loop " +
                    "Composition, bind detail Import Setting, and map detail API param to Iteration KEY (-1). " +
                    "Do NOT jump to " + leafName + " while the loop/detail shell is unfinished.");
            }

            return null;
        }

        static string ApiJsonFail(string error) =>
            new JObject { ["ok"] = false, ["error"] = error }.ToString(Newtonsoft.Json.Formatting.None);
    }
}
