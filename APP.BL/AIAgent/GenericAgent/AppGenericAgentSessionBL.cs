using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using APP.Components.EntityDto;
using APP.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    public class GenericAgentSessionDetailDto
    {
        public string        SessionKey { get; set; }
        public string        SkillKey   { get; set; }
        /// <summary>DisplayTitle if renamed; otherwise first real user message.</summary>
        public string        Title      { get; set; }
        public List<JObject> Messages   { get; set; }
        public GenericAgentSavedSkillDto SavedSkill { get; set; }
    }

    /// <summary>
    /// Persistence for GenericAgent conversations in dbo.AppGenericAgentSession
    /// (SessionKey, SkillKey, UserId, MessagesJson, DisplayTitle, UpdatedAt).
    /// SessionKey holds either:
    ///   - "{SkillKey}:{UserId}" for Agent Management test RUN (fixed session)
    ///   - a new GUID for New Chat based on an agent
    /// </summary>
    public static class AppGenericAgentSessionBL
    {
        private const int AutoTitleMax = 80;
        private const int RenameTitleMax = 200;

        /// <summary>NULL AgentID = built-in General Agent (not in AppAgentSkillSet).</summary>
        private const string AgentIdMatch = "((@S IS NULL AND AgentID IS NULL) OR AgentID=@S)";
        private const string AgentIdMatchS = "((@S IS NULL AND s.AgentID IS NULL) OR s.AgentID=@S)";

        private const string EnsureDisplayTitleSql = @"
IF COL_LENGTH('dbo.AppGenericAgentSession', 'DisplayTitle') IS NULL
    ALTER TABLE dbo.AppGenericAgentSession ADD DisplayTitle NVARCHAR(200) NULL;
IF COL_LENGTH('dbo.AppGenericAgentSession', 'AgentID') IS NOT NULL
   AND EXISTS (
        SELECT 1 FROM sys.columns
        WHERE object_id = OBJECT_ID(N'dbo.AppGenericAgentSession')
          AND name = N'AgentID' AND is_nullable = 0)
    ALTER TABLE dbo.AppGenericAgentSession ALTER COLUMN AgentID INT NULL;
IF COL_LENGTH('dbo.AppGenericAgentSession', 'TrustJson') IS NULL
    ALTER TABLE dbo.AppGenericAgentSession ADD TrustJson NVARCHAR(MAX) NULL";

        public static string MakeFixedKey(string skillKey, int userId) =>
            $"{skillKey}:{userId}";

        /// <summary>
        /// Insert an empty form-host chat row if missing. The key must already be
        /// form-host:{userId}:... for this user.
        /// </summary>
        public static bool EnsureFormHostSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!FormAgentConstants.IsFormHostChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(sessionKey, userId, dataSourceId, FormAgentConstants.SkillKey, nameof(EnsureFormHostSession));
        }

        /// <summary>
        /// Insert an empty form-config chat row if missing. Key must be form-config:{userId}:...
        /// </summary>
        public static bool EnsureFormConfigSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!FormConfigConstants.IsFormConfigChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(sessionKey, userId, dataSourceId, FormConfigConstants.SkillKey, nameof(EnsureFormConfigSession));
        }

        /// <summary>
        /// Insert an empty Instruction Designer chat row if missing.
        /// Key must be agent-design:{userId}:{targetScope}.
        /// </summary>
        public static bool EnsureInstructionDesignerSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!AgentInstructionDesignerConstants.IsDesignerChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(
                sessionKey, userId, dataSourceId,
                AgentInstructionDesignerConstants.SkillKey,
                nameof(EnsureInstructionDesignerSession));
        }

        /// <summary>Insert empty Search View Config chat if missing. Key search-view-config:{userId}:…</summary>
        public static bool EnsureSearchViewConfigSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!SearchViewConfigConstants.IsSearchViewConfigChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(
                sessionKey, userId, dataSourceId,
                SearchViewConfigConstants.SkillKey,
                nameof(EnsureSearchViewConfigSession));
        }

        /// <summary>Insert empty Workflow Config chat if missing. Key workflow-config:{userId}:…</summary>
        public static bool EnsureWorkflowConfigSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!WorkflowConfigConstants.IsWorkflowConfigChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(
                sessionKey, userId, dataSourceId,
                WorkflowConfigConstants.SkillKey,
                nameof(EnsureWorkflowConfigSession));
        }

        /// <summary>
        /// Copy transcript from <paramref name="sourceSessionKey"/> into <paramref name="targetSessionKey"/>
        /// when the target is empty (or has fewer messages). Used when Workflow list chat continues
        /// into an editor-bound key so Return resumes in the editor dock.
        /// </summary>
        public static bool CopyMessagesIfTargetShorter(
            string sourceSessionKey,
            string targetSessionKey,
            string skillKey,
            int userId,
            int dataSourceId)
        {
            try
            {
                sourceSessionKey = (sourceSessionKey ?? "").Trim();
                targetSessionKey = (targetSessionKey ?? "").Trim();
                skillKey = (skillKey ?? "").Trim();
                if (string.IsNullOrWhiteSpace(sourceSessionKey)
                    || string.IsNullOrWhiteSpace(targetSessionKey)
                    || string.IsNullOrWhiteSpace(skillKey)
                    || string.Equals(sourceSessionKey, targetSessionKey, StringComparison.OrdinalIgnoreCase)
                    || userId <= 0
                    || dataSourceId <= 0)
                    return false;

                var source = LoadBySessionKey(sourceSessionKey, skillKey, userId, dataSourceId);
                var srcList = CloneMessages(source?.Messages);
                if (srcList == null || srcList.Count == 0) return false;

                var target = LoadBySessionKey(targetSessionKey, skillKey, userId, dataSourceId);
                var tgtList = CloneMessages(target?.Messages);
                if (tgtList != null && tgtList.Count >= srcList.Count) return false;

                SaveSession(skillKey, userId, dataSourceId, srcList, targetSessionKey);
                return true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(CopyMessagesIfTargetShorter));
                return false;
            }
        }

        /// <summary>Insert empty API Provider Config chat if missing. Key api-config:{userId}:…</summary>
        public static bool EnsureApiProviderConfigSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!ApiProviderConfigConstants.IsApiProviderConfigChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(
                sessionKey, userId, dataSourceId,
                ApiProviderConfigConstants.SkillKey,
                nameof(EnsureApiProviderConfigSession));
        }

        /// <summary>Insert empty Import Setting Config chat if missing. Key import-config:{userId}:…</summary>
        public static bool EnsureImportConfigSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!ImportConfigConstants.IsImportConfigChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(
                sessionKey, userId, dataSourceId,
                ImportConfigConstants.SkillKey,
                nameof(EnsureImportConfigSession));
        }

        /// <summary>Insert empty App Builder Editor chat if missing. Key app-builder-editor:{userId}:…</summary>
        public static bool EnsureAppBuilderEditorSession(string sessionKey, int userId, int dataSourceId)
        {
            if (!AppBuilderEditorConstants.IsAppBuilderEditorChatKeyForUser(sessionKey, userId) || dataSourceId <= 0)
                return false;
            return EnsureHostedSkillSession(
                sessionKey, userId, dataSourceId,
                AppBuilderEditorConstants.SkillKey,
                nameof(EnsureAppBuilderEditorSession));
        }

        internal static bool EnsureBackgroundCommandSession(string key, string skillKey, int userId, int dataSourceId)
            => !string.IsNullOrWhiteSpace(key) && key.StartsWith("command-agent:", StringComparison.Ordinal)
                && EnsureHostedSkillSession(key, userId, dataSourceId, skillKey, nameof(EnsureBackgroundCommandSession));

        static bool EnsureHostedSkillSession(
            string sessionKey, int userId, int dataSourceId, string skillKey, string logName)
        {
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return false;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId))
                    return false;
                if (agentId == null) return false;

                var sql = @"
IF NOT EXISTS (SELECT 1 FROM dbo.AppGenericAgentSession WHERE SessionKey=@K)
    INSERT INTO dbo.AppGenericAgentSession (SessionKey, AgentID, UserId, MessagesJson, UpdatedAt)
    VALUES (@K, @S, @U, N'[]', GETUTCDATE())";
                fixture.ExecuteNonQueryResult(sql, new List<DbParameter>
                {
                    P(fixture, "@K", sessionKey.Trim()),
                    P(fixture, "@S", agentId),
                    P(fixture, "@U", userId)
                });
                return true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, logName);
                return false;
            }
        }

        public static bool IsFixedKey(string sessionKey, string skillKey, int userId) =>
            string.Equals(sessionKey, MakeFixedKey(skillKey, userId), StringComparison.Ordinal);

        public static string CreateChat(string skillKey, int userId, int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(skillKey) || userId <= 0) return null;
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return null;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return null;

                var key = Guid.NewGuid().ToString("D");
                const string sql = @"
INSERT INTO dbo.AppGenericAgentSession (SessionKey, AgentID, UserId, MessagesJson, UpdatedAt)
VALUES (@K, @S, @U, N'[]', GETUTCDATE())";

                fixture.ExecuteNonQueryResult(sql, new List<DbParameter>
                {
                    P(fixture, "@K", key),
                    P(fixture, "@S", agentId),
                    P(fixture, "@U", userId)
                });
                return key;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(CreateChat));
                return null;
            }
        }

        public static List<GenericAgentSessionSummaryDto> ListChats(
            string skillKey, int userId, int take = 50, int dataSourceId = 0)
        {
            var list = new List<GenericAgentSessionSummaryDto>();
            if (string.IsNullOrWhiteSpace(skillKey) || userId <= 0) return list;
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return list;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return list;

                if (take <= 0 || take > 200) take = 50;
                var skill = skillKey.Trim();
                var fixedKey = MakeFixedKey(skill, userId);

                var dt = fixture.RetriveDataTable(
                    $@"SELECT TOP ({take}) s.SessionKey,
                            ISNULL(k.AgentCode, @FallbackSkill) AS SkillKey,
                            s.MessagesJson, s.DisplayTitle, s.UpdatedAt
                      FROM dbo.AppGenericAgentSession s
                      LEFT JOIN dbo.AppAgentSkillSet k ON k.AgentID = s.AgentID
                      WHERE {AgentIdMatchS} AND s.UserId=@UserId
                      ORDER BY s.UpdatedAt DESC",
                    new List<DbParameter>
                    {
                        P(fixture, "@S", agentId),
                        P(fixture, "@UserId", userId),
                        P(fixture, "@FallbackSkill", skill)
                    });

                if (dt == null) return list;
                foreach (DataRow row in dt.Rows)
                {
                    var key = row["SessionKey"] as string;
                    list.Add(new GenericAgentSessionSummaryDto
                    {
                        SessionKey = key,
                        SkillKey   = row["SkillKey"] as string,
                        Title      = ResolveTitle(row),
                        // DB stores UTC (GETUTCDATE). Mark Kind=Utc so JSON emits Z and the
                        // React chat list can convert to the browser's local ("client") time.
                        UpdatedAt  = AsUtc(ColDt(row, "UpdatedAt")),
                        IsFixedTestSession = string.Equals(key, fixedKey, StringComparison.Ordinal)
                    });
                }
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(ListChats));
            }
            return list;
        }

        public static GenericAgentSessionDetailDto LoadBySessionKey(
            string sessionKey, string skillKey, int userId, int dataSourceId = 0)
        {
            if (string.IsNullOrWhiteSpace(sessionKey) || string.IsNullOrWhiteSpace(skillKey) || userId <= 0)
                return null;
            try
            {
                // Must use the same fixture as SaveSession (caller's DataSourceId).
                // Default-DS GetFixture() alone can read a different DB and cause PersistTurnDone
                // to overwrite a good MessagesJson with a FinalResponse-only snapshot.
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return null;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return null;

                var dt = fixture.RetriveDataTable(
                    $@"SELECT s.SessionKey, ISNULL(k.AgentCode, @FallbackSkill) AS SkillKey, s.MessagesJson, s.DisplayTitle
                      FROM dbo.AppGenericAgentSession s
                      LEFT JOIN dbo.AppAgentSkillSet k ON k.AgentID = s.AgentID
                      WHERE s.SessionKey=@K AND {AgentIdMatchS} AND s.UserId=@U",
                    new List<DbParameter>
                    {
                        P(fixture, "@K", sessionKey.Trim()),
                        P(fixture, "@S", agentId),
                        P(fixture, "@U", userId),
                        P(fixture, "@FallbackSkill", skillKey.Trim())
                    });

                if (dt == null || dt.Rows.Count == 0) return null;
                var row = dt.Rows[0];
                var messages = ParseMessages(row["MessagesJson"]?.ToString());
                return new GenericAgentSessionDetailDto
                {
                    SessionKey = row["SessionKey"] as string,
                    SkillKey   = row["SkillKey"] as string,
                    Title      = ResolveTitle(row),
                    Messages   = messages,
                    SavedSkill = ExtractSavedSkill(messages)
                };
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(LoadBySessionKey));
                return null;
            }
        }

        public static List<JObject> LoadFixedSession(string skillKey, int userId)
        {
            if (string.IsNullOrWhiteSpace(skillKey) || userId <= 0) return null;
            var detail = LoadBySessionKey(MakeFixedKey(skillKey.Trim(), userId), skillKey.Trim(), userId);
            return detail?.Messages;
        }

        /// <summary>Save the active request before tools can ask questions or move to an editor chat.</summary>
        public static void PersistTurnStarted(string skillKey, int userId, int dataSourceId, string sessionKey, string userMessage)
        {
            if (string.IsNullOrWhiteSpace(sessionKey) || userId <= 0 || string.IsNullOrWhiteSpace(userMessage)
                || userMessage.Trim() == "[session_start]") return;
            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            if (detail == null && !IsFixedKey(sessionKey, skillKey, userId)) return;
            var list = CloneMessages(detail?.Messages);
            StripEphemeralMarkers(list);
            if (TranscriptAlreadyHasUserContent(list, userMessage)) return;
            list.Add(new JObject { ["role"] = "user", ["content"] = userMessage });
            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
        }

        /// <summary>
        /// HITL gate: append or replace the pending assistant. Never overwrite prior turns
        /// with the empty request.Messages from a long [session_start] run.
        /// </summary>
        public static void PersistAskUserPending(
            string skillKey,
            int userId,
            int dataSourceId,
            string sessionKey,
            string assistantContent,
            JObject pendingAskUser,
            string runSessionId,
            IList<JObject> toolSteps = null,
            IList<JObject> dataRenders = null)
        {
            if (string.IsNullOrWhiteSpace(sessionKey)) return;
            var list = CloneMessages(LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId)?.Messages);
            StripEphemeralMarkers(list);

            var assistant = new JObject
            {
                ["role"] = "assistant",
                // Prefer short question title while pending; full Prompt stays on pendingAskUser for the card.
                ["content"] = !string.IsNullOrWhiteSpace(assistantContent)
                    && !string.Equals(assistantContent.Trim(),
                        (pendingAskUser?["Prompt"] ?? pendingAskUser?["prompt"])?.ToString()?.Trim(),
                        StringComparison.Ordinal)
                    ? assistantContent
                    : SummarizeAskUserQuestion(
                        (pendingAskUser?["Prompt"] ?? pendingAskUser?["prompt"])?.ToString()
                        ?? assistantContent),
                ["pendingAskUser"] = pendingAskUser,
                ["runSessionId"] = runSessionId
            };
            if (toolSteps != null && toolSteps.Count > 0)
                assistant["toolSteps"] = new JArray(toolSteps);
            if (dataRenders != null && dataRenders.Count > 0)
                assistant["dataRenders"] = new JArray(dataRenders);

            if (IsPendingAskAssistant(Last(list)))
                list[list.Count - 1] = assistant;
            else
                list.Add(assistant);

            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
        }

        /// <summary>Finalize the pending ask and append the user's answer (same Chat, next line).</summary>
        public static void PersistAskUserAnswer(
            string skillKey,
            int userId,
            int dataSourceId,
            string sessionKey,
            string answerText,
            string questionSummary = null)
        {
            if (string.IsNullOrWhiteSpace(sessionKey)) return;
            var list = CloneMessages(LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId)?.Messages);
            StripEphemeralMarkers(list);

            var pendingMsg = FindPendingAskAssistant(list);
            if (pendingMsg != null)
            {
                var prompt = pendingMsg["pendingAskUser"]?["Prompt"]?.ToString()
                    ?? pendingMsg["pendingAskUser"]?["prompt"]?.ToString()
                    ?? pendingMsg["PendingAskUser"]?["Prompt"]?.ToString()
                    ?? pendingMsg["PendingAskUser"]?["prompt"]?.ToString();
                var q = !string.IsNullOrWhiteSpace(questionSummary)
                    ? questionSummary.Trim()
                    : SummarizeAskUserQuestion(prompt);
                if (string.IsNullOrWhiteSpace(q))
                    q = "(question)";
                pendingMsg["content"] = q;
                pendingMsg["askUserSummary"] = true;
                pendingMsg.Remove("pendingAskUser");
                pendingMsg.Remove("PendingAskUser");
                pendingMsg.Remove("runSessionId");
                pendingMsg.Remove("RunSessionId");
            }
            else if (!string.IsNullOrWhiteSpace(questionSummary)
                && !IsSameAssistantAskSummary(Last(list), questionSummary))
            {
                // Pending marker missing (rare) — still record Q then A.
                list.Add(new JObject
                {
                    ["role"] = "assistant",
                    ["content"] = questionSummary.Trim(),
                    ["askUserSummary"] = true
                });
            }

            if (!string.IsNullOrWhiteSpace(answerText)
                && !IsSameUserContent(Last(list), answerText))
            {
                list.Add(new JObject
                {
                    ["role"] = "user",
                    ["content"] = answerText,
                    ["askUserAnswer"] = true
                });
            }

            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
        }

        /// <summary>Short title / first line for long ask_user prompts (expand UI later).</summary>
        public static string SummarizeAskUserQuestion(string prompt, int maxLen = 220)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return "(question)";
            var s = prompt.Trim().Replace("\r\n", "\n");
            // Prefer a [Title] / ###[Title] line
            var m = System.Text.RegularExpressions.Regex.Match(
                s, @"^(?:#{1,6}\s*)?(\[[^\]]{1,80}\])", System.Text.RegularExpressions.RegexOptions.Multiline);
            string line;
            if (m.Success)
                line = m.Groups[1].Value.Trim();
            else
            {
                var nl = s.IndexOf('\n');
                line = (nl > 0 ? s.Substring(0, nl) : s).Trim();
            }
            if (line.Length > maxLen)
                line = line.Substring(0, maxLen).TrimEnd() + "…";
            return string.IsNullOrWhiteSpace(line) ? "(question)" : line;
        }

        private static bool IsSameAssistantAskSummary(JObject m, string questionSummary)
        {
            if (m == null || !IsAssistant(m)) return false;
            if (m["askUserSummary"]?.Value<bool>() != true
                && m["AskUserSummary"]?.Value<bool>() != true)
                return false;
            return string.Equals(
                (m.Value<string>("content") ?? "").Trim(),
                (questionSummary ?? "").Trim(),
                StringComparison.Ordinal);
        }

        /// <summary>
        /// End of a Run: append this turn onto MessagesJson already on disk.
        /// Do not replace the transcript with request.Messages (often [] on session_start).
        /// </summary>
        public static void PersistTurnDone(
            string skillKey,
            int userId,
            int dataSourceId,
            string sessionKey,
            string userMessage,
            bool isSessionStart,
            string assistantContent,
            IList<JObject> toolSteps = null,
            IList<JObject> dataRenders = null)
        {
            if (string.IsNullOrWhiteSpace(sessionKey)) return;
            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            var list = CloneMessages(detail?.Messages);
            StripEphemeralMarkers(list);

            // GUID chats must already exist; empty load means wrong DS / missing row — do not invent a wipe.
            if (detail == null && list.Count == 0 && !IsFixedKey(sessionKey, skillKey, userId))
                return;

            // Same Run may wait on ask_user (Approve plan) then continue tools — userMessage is still
            // the original request already in the transcript. Only append when it is not present yet
            // (do not only check Last: PersistAgentPlan / ask Q&A / advance sit after the original).
            if (!isSessionStart && !string.IsNullOrWhiteSpace(userMessage)
                && !TranscriptAlreadyHasUserContent(list, userMessage))
            {
                list.Add(new JObject { ["role"] = "user", ["content"] = userMessage });
            }

            var assistant = new JObject
            {
                ["role"] = "assistant",
                ["content"] = assistantContent ?? ""
            };
            if (toolSteps != null && toolSteps.Count > 0)
                assistant["toolSteps"] = new JArray(toolSteps);
            if (dataRenders != null && dataRenders.Count > 0)
                assistant["dataRenders"] = new JArray(dataRenders);

            // Never overwrite a finalized / still-pending ask_user Q with FinalResponse.
            var pendingMsg = FindPendingAskAssistant(list);
            if (pendingMsg != null)
            {
                var prompt = pendingMsg["pendingAskUser"]?["Prompt"]?.ToString()
                    ?? pendingMsg["pendingAskUser"]?["prompt"]?.ToString()
                    ?? pendingMsg["PendingAskUser"]?["Prompt"]?.ToString()
                    ?? pendingMsg["PendingAskUser"]?["prompt"]?.ToString();
                pendingMsg["content"] = SummarizeAskUserQuestion(prompt);
                pendingMsg["askUserSummary"] = true;
                pendingMsg.Remove("pendingAskUser");
                pendingMsg.Remove("PendingAskUser");
                pendingMsg.Remove("runSessionId");
                pendingMsg.Remove("RunSessionId");
            }
            list.Add(assistant);

            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
        }

        public static string FormatAskUserAnswer(JObject pendingAskUser, AgentAskUserResponse response)
        {
            if (response == null) return "(empty)";
            if (response.Cancelled) return "(cancelled)";

            var mode = (pendingAskUser?["Mode"] ?? pendingAskUser?["mode"])?.ToString()?.ToLowerInvariant();
            if (mode == "single_choice" || mode == "multi_choice")
            {
                var labels = new List<string>();
                var options = pendingAskUser?["Options"] ?? pendingAskUser?["options"] as JToken;
                foreach (var id in response.SelectedIds ?? new List<string>())
                {
                    string label = id;
                    if (options is JArray arr)
                    {
                        foreach (var opt in arr)
                        {
                            var optId = (opt?["Id"] ?? opt?["id"])?.ToString();
                            if (string.Equals(optId, id, StringComparison.Ordinal))
                            {
                                label = (opt?["Display"] ?? opt?["display"])?.ToString() ?? id;
                                break;
                            }
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(label)) labels.Add(label);
                }
                return labels.Count > 0 ? string.Join(", ", labels) : "(no selection)";
            }

            var fields = pendingAskUser?["Fields"] ?? pendingAskUser?["fields"];
            if (fields is JArray fieldArr && fieldArr.Count > 0 && response.Answers != null && response.Answers.Count > 0)
            {
                var lines = new List<string>();
                foreach (var field in fieldArr)
                {
                    var name = (field?["Name"] ?? field?["name"])?.ToString();
                    var label = (field?["Label"] ?? field?["label"])?.ToString() ?? name;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    response.Answers.TryGetValue(name, out var raw);
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        lines.Add($"{label}: (empty)");
                        continue;
                    }
                    var display = raw;
                    var opts = field?["Options"] ?? field?["options"];
                    if (opts is JArray optArr)
                    {
                        foreach (var opt in optArr)
                        {
                            var optId = (opt?["Id"] ?? opt?["id"])?.ToString();
                            if (string.Equals(optId, raw, StringComparison.Ordinal))
                            {
                                display = (opt?["Display"] ?? opt?["display"])?.ToString() ?? raw;
                                break;
                            }
                        }
                    }
                    lines.Add($"{label}: {display}");
                }
                if (lines.Count > 0) return string.Join("\n", lines);
            }

            return string.IsNullOrWhiteSpace(response.FreeText) ? "(empty)" : response.FreeText.Trim();
        }

        private static List<JObject> CloneMessages(List<JObject> source)
        {
            var list = new List<JObject>();
            if (source == null) return list;
            foreach (var m in source)
            {
                if (m != null) list.Add((JObject)m.DeepClone());
            }
            return list;
        }

        private static void StripEphemeralMarkers(List<JObject> list)
        {
            if (list == null) return;
            list.RemoveAll(m =>
            {
                if (m == null) return true;
                var role = m.Value<string>("role");
                var content = m.Value<string>("content");
                return string.Equals(role, "system", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(content, "[run_in_progress]", StringComparison.Ordinal);
            });
        }

        private static JObject Last(List<JObject> list) =>
            list == null || list.Count == 0 ? null : list[list.Count - 1];

        private static bool IsAssistant(JObject m) =>
            m != null && string.Equals(m.Value<string>("role"), "assistant", StringComparison.OrdinalIgnoreCase);

        private static bool IsPendingAskAssistant(JObject m) =>
            IsAssistant(m) && (m["pendingAskUser"] != null || m["PendingAskUser"] != null);

        private static JObject FindPendingAskAssistant(List<JObject> list)
        {
            if (list == null) return null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (IsPendingAskAssistant(list[i]))
                    return list[i];
            }
            return null;
        }

        private static bool IsSameUserContent(JObject m, string content)
        {
            if (m == null || string.IsNullOrWhiteSpace(content)) return false;
            if (!string.Equals(m.Value<string>("role"), "user", StringComparison.OrdinalIgnoreCase))
                return false;
            return string.Equals(m.Value<string>("content")?.Trim(), content.Trim(), StringComparison.Ordinal);
        }

        /// <summary>
        /// True when a real user turn (not ask_user answer) already has this content.
        /// Prevents PersistTurnDone from re-appending the original request after Approve / plan advance.
        /// </summary>
        private static bool TranscriptAlreadyHasUserContent(List<JObject> list, string content)
        {
            if (list == null || string.IsNullOrWhiteSpace(content)) return false;
            var want = content.Trim();
            foreach (var m in list)
            {
                if (m == null) continue;
                if (!string.Equals(m.Value<string>("role"), "user", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (m["askUserAnswer"]?.Value<bool>() == true
                    || m["AskUserAnswer"]?.Value<bool>() == true)
                    continue;
                if (string.Equals(m.Value<string>("content")?.Trim(), want, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Removes persisted in-progress markers whose in-memory run was lost during an
        /// application restart. The completed chat messages are preserved.
        /// </summary>
        public static void ClearStaleRunState(
            string skillKey,
            int userId,
            int dataSourceId,
            string sessionKey)
        {
            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            if (detail?.Messages == null) return;

            var changed = false;
            var cleaned = new List<JObject>();
            foreach (var message in detail.Messages)
            {
                if (message == null) continue;
                var content = message.Value<string>("content");
                if (string.Equals(message.Value<string>("role"), "system", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(content, "[run_in_progress]", StringComparison.Ordinal))
                {
                    changed = true;
                    continue;
                }

                var copy = (JObject)message.DeepClone();
                if (copy["runSessionId"] != null)
                {
                    copy.Remove("runSessionId");
                    changed = true;
                }
                if (copy["pendingAskUser"] != null || copy["PendingAskUser"] != null)
                {
                    copy.Remove("pendingAskUser");
                    copy.Remove("PendingAskUser");
                    changed = true;
                }
                cleaned.Add(copy);
            }

            if (changed)
                SaveSession(skillKey, userId, dataSourceId, cleaned, sessionKey);
        }

        public static void AppendMessage(
            string sessionKey,
            string skillKey,
            int userId,
            int dataSourceId,
            JObject message)
        {
            if (message == null || string.IsNullOrWhiteSpace(sessionKey)) return;
            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            var list = detail?.Messages != null
                ? new List<JObject>(detail.Messages)
                : new List<JObject>();
            list.Add(message);
            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
        }

        public static void MergeLastAssistant(
            string sessionKey,
            string skillKey,
            int userId,
            int dataSourceId,
            Action<JObject> merge)
        {
            if (merge == null || string.IsNullOrWhiteSpace(sessionKey)) return;
            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            var list = detail?.Messages;
            if (list == null || list.Count == 0) return;
            for (var i = list.Count - 1; i >= 0; i--)
            {
                var message = list[i];
                if (message == null) continue;
                if (!string.Equals(message.Value<string>("role"), "assistant", StringComparison.OrdinalIgnoreCase))
                    continue;
                merge(message);
                SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
                return;
            }
        }

        public static void SaveSession(
            string skillKey,
            int userId,
            int dataSourceId,
            List<JObject> messages,
            string sessionKey = null)
        {
            if (string.IsNullOrWhiteSpace(skillKey) || userId <= 0 || messages == null) return;
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return;

                var key = string.IsNullOrWhiteSpace(sessionKey)
                    ? MakeFixedKey(skillKey.Trim(), userId)
                    : sessionKey.Trim();
                var json = JsonConvert.SerializeObject(messages);

                if (!IsFixedKey(key, skillKey.Trim(), userId))
                {
                    var existing = LoadBySessionKey(key, skillKey.Trim(), userId, dataSourceId);
                    if (existing == null) return;
                }

                var sql = $@"
IF EXISTS (SELECT 1 FROM dbo.AppGenericAgentSession WHERE SessionKey=@K)
    UPDATE dbo.AppGenericAgentSession
    SET MessagesJson=@J, AgentID=@S, UserId=@U, UpdatedAt=GETUTCDATE()
    WHERE SessionKey=@K AND {AgentIdMatch} AND UserId=@U
ELSE
    INSERT INTO dbo.AppGenericAgentSession (SessionKey, AgentID, UserId, MessagesJson, UpdatedAt)
    VALUES (@K, @S, @U, @J, GETUTCDATE())";

                fixture.ExecuteNonQueryResult(sql, new List<DbParameter>
                {
                    P(fixture, "@K", key),
                    P(fixture, "@J", json),
                    P(fixture, "@S", agentId),
                    P(fixture, "@U", userId)
                });
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(SaveSession));
            }
        }

        public static bool SetSavedSkill(
            string sessionKey,
            string skillKey,
            int userId,
            int dataSourceId,
            GenericAgentSavedSkillDto savedSkill)
        {
            if (string.IsNullOrWhiteSpace(sessionKey)
                || string.IsNullOrWhiteSpace(skillKey)
                || userId <= 0
                || savedSkill == null
                || savedSkill.SkillId <= 0)
                return false;

            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            if (detail == null) return false;

            var list = CloneMessages(detail.Messages);
            var target = list.FirstOrDefault(m => m?["universalSavedSkill"] != null || m?["UniversalSavedSkill"] != null);
            if (target == null)
            {
                target = list.FirstOrDefault(m => m != null);
                if (target == null)
                {
                    target = new JObject
                    {
                        ["role"] = "system",
                        ["content"] = ""
                    };
                    list.Add(target);
                }
            }

            var payload = new JObject
            {
                ["skillId"] = savedSkill.SkillId,
                ["skillName"] = savedSkill.SkillName ?? "",
                ["savedAt"] = savedSkill.SavedAt == default ? DateTime.UtcNow : savedSkill.SavedAt
            };
            target["universalSavedSkill"] = payload;
            target.Remove("UniversalSavedSkill");

            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
            return true;
        }

        public static bool ClearSavedSkill(
            string sessionKey,
            string skillKey,
            int userId,
            int dataSourceId)
        {
            var detail = LoadBySessionKey(sessionKey, skillKey, userId, dataSourceId);
            if (detail?.Messages == null) return false;
            var list = CloneMessages(detail.Messages);
            var changed = false;
            foreach (var m in list)
            {
                if (m == null) continue;
                if (m.Remove("universalSavedSkill")) changed = true;
                if (m.Remove("UniversalSavedSkill")) changed = true;
            }
            if (!changed) return true;
            SaveSession(skillKey, userId, dataSourceId, list, sessionKey);
            return true;
        }

        public static void DeleteSession(string skillKey, int userId)
        {
            if (string.IsNullOrWhiteSpace(skillKey) || userId <= 0) return;
            DeleteBySessionKey(MakeFixedKey(skillKey.Trim(), userId), skillKey.Trim(), userId);
        }

        /// <summary>Wipe MessagesJson for a chat but keep the SessionKey row (Clear conversation).</summary>
        /// <remarks>
        /// Must use the same tenant fixture as LoadBySessionKey/SaveSession (dataSourceId).
        /// Default GetFixture() can target a different DB so Clear appears to succeed while
        /// LoadChat still restores the transcript after tab remount.
        /// </remarks>
        public static bool ClearBySessionKey(string sessionKey, string skillKey, int userId, int dataSourceId = 0)
        {
            if (string.IsNullOrWhiteSpace(sessionKey) || string.IsNullOrWhiteSpace(skillKey) || userId <= 0)
                return false;
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return false;
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return false;
                var n = fixture.ExecuteNonQueryResult(
                    $@"UPDATE dbo.AppGenericAgentSession
                      SET MessagesJson=N'[]', UpdatedAt=GETUTCDATE()
                      WHERE SessionKey=@K AND {AgentIdMatch} AND UserId=@U",
                    new List<DbParameter>
                    {
                        P(fixture, "@K", sessionKey.Trim()),
                        P(fixture, "@S", agentId),
                        P(fixture, "@U", userId)
                    });
                // Always drop in-memory KB mark for this key (even if DB row missing) —
                // Refresh keeps SessionKey; history is gone so a new file_read must return full body.
                AgentCommandsKbSessionStore.Clear(sessionKey.Trim());
                if (n > 0)
                {
                    AgentSchemaCacheBL.ClearSession(sessionKey.Trim());
                    AgentSessionSummaryBL.Reset(sessionKey, skillKey, userId);
                    Memory.AgentMemorySessionBL.ResetExtraction(0, sessionKey.Trim(), skillKey.Trim(), userId);
                    Documents.AgentRowLimitConfirmBL.Clear(sessionKey.Trim());
                    Documents.AgentDisplayRowLimitBL.ClearSession(sessionKey.Trim());
                }
                return n > 0;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(ClearBySessionKey));
                return false;
            }
        }

        public static bool DeleteBySessionKey(string sessionKey, string skillKey, int userId, int dataSourceId = 0)
        {
            if (string.IsNullOrWhiteSpace(sessionKey) || string.IsNullOrWhiteSpace(skillKey) || userId <= 0)
                return false;
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return false;
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return false;
                var n = fixture.ExecuteNonQueryResult(
                    $"DELETE FROM dbo.AppGenericAgentSession WHERE SessionKey=@K AND {AgentIdMatch} AND UserId=@U",
                    new List<DbParameter>
                    {
                        P(fixture, "@K", sessionKey.Trim()),
                        P(fixture, "@S", agentId),
                        P(fixture, "@U", userId)
                    });
                AgentCommandsKbSessionStore.Clear(sessionKey.Trim());
                if (n > 0)
                {
                    AgentSchemaCacheBL.ClearSession(sessionKey.Trim());
                    Documents.AgentRowLimitConfirmBL.Clear(sessionKey.Trim());
                    Documents.AgentDisplayRowLimitBL.ClearSession(sessionKey.Trim());
                }
                return n > 0;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(DeleteBySessionKey));
                return false;
            }
        }

        public static List<JObject> LoadSession(string skillKey, int userId) =>
            LoadFixedSession(skillKey, userId);

        /// <summary>Manual rename. Sets DisplayTitle and later auto-title will not overwrite it.</summary>
        public static bool Rename(string sessionKey, string skillKey, int userId, string title)
        {
            if (string.IsNullOrWhiteSpace(sessionKey) || string.IsNullOrWhiteSpace(skillKey) || userId <= 0)
                return false;
            var next = NormalizeTitle(title, RenameTitleMax);
            if (string.IsNullOrWhiteSpace(next)) return false;
            try
            {
                var fixture = GetFixture();
                if (fixture == null) return false;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return false;
                var n = fixture.ExecuteNonQueryResult(
                    $@"UPDATE dbo.AppGenericAgentSession
                      SET DisplayTitle=@T, UpdatedAt=GETUTCDATE()
                      WHERE SessionKey=@K AND {AgentIdMatch} AND UserId=@U",
                    new List<DbParameter>
                    {
                        P(fixture, "@T", next),
                        P(fixture, "@K", sessionKey.Trim()),
                        P(fixture, "@S", agentId),
                        P(fixture, "@U", userId)
                    });
                return n > 0;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(Rename));
                return false;
            }
        }

        /// <summary>
        /// First real user message becomes DisplayTitle only when it is still empty.
        /// Prefers the first persisted user turn so later "Continue" does not steal the name.
        /// </summary>
        public static void TryAutoTitle(string sessionKey, string skillKey, int userId, string incomingUserMessage)
        {
            if (string.IsNullOrWhiteSpace(sessionKey) || string.IsNullOrWhiteSpace(skillKey) || userId <= 0)
                return;
            try
            {
                var fixture = GetFixture();
                if (fixture == null) return;
                EnsureSchema(fixture);
                if (!AppAgentLookup.TryResolveSessionAgentId(fixture, skillKey, out var agentId)) return;

                var dt = fixture.RetriveDataTable(
                    $@"SELECT DisplayTitle, MessagesJson
                      FROM dbo.AppGenericAgentSession
                      WHERE SessionKey=@K AND {AgentIdMatch} AND UserId=@U",
                    new List<DbParameter>
                    {
                        P(fixture, "@K", sessionKey.Trim()),
                        P(fixture, "@S", agentId),
                        P(fixture, "@U", userId)
                    });
                if (dt == null || dt.Rows.Count == 0) return;
                var row = dt.Rows[0];
                if (!string.IsNullOrWhiteSpace(ColStr(row, "DisplayTitle"))) return;

                var title = DeriveTitle(ParseMessages(row["MessagesJson"]?.ToString()))
                    ?? NormalizeTitle(incomingUserMessage, AutoTitleMax);
                if (string.IsNullOrWhiteSpace(title)) return;

                fixture.ExecuteNonQueryResult(
                    $@"UPDATE dbo.AppGenericAgentSession
                      SET DisplayTitle=@T
                      WHERE SessionKey=@K AND {AgentIdMatch} AND UserId=@U
                        AND (DisplayTitle IS NULL OR LTRIM(RTRIM(DisplayTitle)) = N'')",
                    new List<DbParameter>
                    {
                        P(fixture, "@T", title),
                        P(fixture, "@K", sessionKey.Trim()),
                        P(fixture, "@S", agentId),
                        P(fixture, "@U", userId)
                    });
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(TryAutoTitle));
            }
        }

        private static List<JObject> ParseMessages(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<JObject>();
            return JsonConvert.DeserializeObject<List<JObject>>(json) ?? new List<JObject>();
        }

        private static GenericAgentSavedSkillDto ExtractSavedSkill(List<JObject> messages)
        {
            if (messages == null) return null;
            foreach (var m in messages)
            {
                var token = m?["universalSavedSkill"] ?? m?["UniversalSavedSkill"];
                if (token == null || token.Type == JTokenType.Null) continue;
                var id = (token["skillId"] ?? token["SkillId"])?.Value<int>() ?? 0;
                if (id <= 0) continue;
                DateTime.TryParse((token["savedAt"] ?? token["SavedAt"])?.ToString(), out var savedAt);
                if (savedAt != default && savedAt.Kind == DateTimeKind.Unspecified)
                    savedAt = DateTime.SpecifyKind(savedAt, DateTimeKind.Utc);
                return new GenericAgentSavedSkillDto
                {
                    SkillId = id,
                    SkillName = (token["skillName"] ?? token["SkillName"])?.ToString(),
                    SavedAt = savedAt == default ? DateTime.UtcNow : savedAt
                };
            }
            return null;
        }

        private static string ResolveTitle(DataRow row)
        {
            var display = ColStr(row, "DisplayTitle");
            if (!string.IsNullOrWhiteSpace(display)) return display.Trim();
            return DeriveTitle(ParseMessages(row["MessagesJson"]?.ToString()));
        }

        private static string DeriveTitle(List<JObject> messages)
        {
            if (messages == null) return null;
            foreach (var m in messages)
            {
                if (m == null) continue;
                var role = m["role"]?.ToString();
                if (!string.Equals(role, "user", StringComparison.OrdinalIgnoreCase)) continue;
                var content = ExtractPlainText(m["content"]);
                var title = NormalizeTitle(content, AutoTitleMax);
                if (!string.IsNullOrWhiteSpace(title)) return title;
            }
            return null;
        }

        private static string ExtractPlainText(JToken content)
        {
            if (content == null || content.Type == JTokenType.Null) return null;
            if (content.Type == JTokenType.String) return content.ToString();
            if (content.Type == JTokenType.Array)
            {
                foreach (var item in (JArray)content)
                {
                    if (item == null) continue;
                    var text = item.Type == JTokenType.String
                        ? item.ToString()
                        : item["text"]?.ToString() ?? item["content"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                return null;
            }
            var s = content.Type == JTokenType.Object ? content["text"]?.ToString() : content.ToString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        private static string NormalizeTitle(string raw, int max)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var content = raw.Trim().Replace("\r", " ").Replace("\n", " ");
            while (content.Contains("  ")) content = content.Replace("  ", " ");
            if (IsIgnoredUserText(content)) return null;
            return Trunc(content, max);
        }

        private static bool IsIgnoredUserText(string content) =>
            string.Equals(content, "[session_start]", StringComparison.Ordinal)
            || string.Equals(content, "[run_in_progress]", StringComparison.Ordinal);

        private static void EnsureSchema(DatabaseSchemaMrg.DatabaseFixture fixture)
        {
            if (fixture == null) return;
            try { fixture.ExecuteNonQueryResult(EnsureDisplayTitleSql, new List<DbParameter>()); }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, nameof(EnsureSchema));
            }
        }

        /// <summary>
        /// Load durable Fill-phase trust markers (Import Setting / DataSet ids) for a chat session.
        /// Returns empty object when missing.
        /// </summary>
        public static JObject LoadSessionTrustJson(string sessionKey, int dataSourceId)
        {
            var key = (sessionKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key)) return new JObject();
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return new JObject();
                EnsureSchema(fixture);
                var sql = @"SELECT TrustJson FROM dbo.AppGenericAgentSession WHERE SessionKey=@K";
                var table = fixture.RetriveDataTable(sql, new List<DbParameter>
                {
                    P(fixture, "@K", key)
                });
                if (table == null || table.Rows.Count == 0) return new JObject();
                var raw = ColStr(table.Rows[0], "TrustJson");
                if (string.IsNullOrWhiteSpace(raw)) return new JObject();
                var parsed = JToken.Parse(raw) as JObject;
                return parsed ?? new JObject();
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Warn(ex, nameof(LoadSessionTrustJson));
                return new JObject();
            }
        }

        /// <summary>
        /// Persist Fill-phase trust markers. Merges via <paramref name="mutate"/> onto existing TrustJson.
        /// No-op when the session row does not exist yet.
        /// </summary>
        public static bool MergeSessionTrustJson(string sessionKey, int dataSourceId, Action<JObject> mutate)
        {
            var key = (sessionKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key) || mutate == null) return false;
            try
            {
                var fixture = Fixture(dataSourceId);
                if (fixture == null) return false;
                EnsureSchema(fixture);

                var current = LoadSessionTrustJson(key, dataSourceId) ?? new JObject();
                mutate(current);
                var json = current.ToString(Formatting.None);

                var sql = @"
IF EXISTS (SELECT 1 FROM dbo.AppGenericAgentSession WHERE SessionKey=@K)
    UPDATE dbo.AppGenericAgentSession
    SET TrustJson=@J, UpdatedAt=GETUTCDATE()
    WHERE SessionKey=@K";
                fixture.ExecuteNonQueryResult(sql, new List<DbParameter>
                {
                    P(fixture, "@K", key),
                    P(fixture, "@J", json)
                });
                return true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Warn(ex, nameof(MergeSessionTrustJson));
                return false;
            }
        }

        private static string Trunc(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || max <= 0) return value;
            return value.Length <= max ? value : value.Substring(0, max);
        }

        private static string ColStr(DataRow row, string column)
        {
            if (row == null || row.Table == null || !row.Table.Columns.Contains(column)) return null;
            var v = row[column];
            return v == null || v == DBNull.Value ? null : v.ToString();
        }

        private static DatabaseSchemaMrg.DatabaseFixture Fixture(int dataSourceId) =>
            dataSourceId > 0
                ? AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId)
                : GetFixture();

        private static DatabaseSchemaMrg.DatabaseFixture GetFixture()
        {
            var id = AppDataSourceRegisterBL.GetDefaultDataSourceRegId();
            if (!id.HasValue) return null;
            return AppCacheManagerBL.GetOneDatabaseFixture(id.Value);
        }

        private static DbParameter P(DatabaseSchemaMrg.DatabaseFixture f, string name, object value)
        {
            var p = f.CreateParameter(name);
            p.Value = value ?? DBNull.Value;
            return p;
        }

        private static DateTime ColDt(DataRow row, string col)
        {
            if (!row.Table.Columns.Contains(col) || row[col] == DBNull.Value) return default;
            return row[col] is DateTime dt ? dt : default;
        }

        /// <summary>
        /// SQL datetime comes back as Unspecified even though we store UTC (GETUTCDATE).
        /// Mark Kind=Utc so Newtonsoft emits a trailing Z for the React client.
        /// </summary>
        private static DateTime AsUtc(DateTime utcDateTime)
        {
            if (utcDateTime == default) return utcDateTime;
            return utcDateTime.Kind == DateTimeKind.Utc
                ? utcDateTime
                : DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);
        }
    }
}
