using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Newtonsoft.Json.Linq;
using TbSkillSetDto = App.BL.AIAgent.AiSkill.AppAgentSkillSetDto;
using TbToolBL = App.BL.TenantBusiness.AppAgentToolRegisterBL;
using TbMcpBL = App.BL.TenantBusiness.AppAgentMcpServerBL;
using CatalogBL = App.BL.TenantBusiness.AppAgentToolCatalogBL;

namespace App.BL.AIAgent.GenericAgent
{
    internal sealed class SpecialistHandoffCandidate
    {
        public string SkillKey { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Reason { get; set; } = "";
        public int Score { get; set; }
        public int LexicalScore { get; set; }
        public int PhraseScore { get; set; }
        public int ModelScore { get; set; }
    }

    /// <summary>
    /// LLM scores each Specialist against the current General turn using Code, Display,
    /// Description, Tools, and Prompt, plus the scoring rubric. C# only filters by
    /// HandoffMinScore and takes the top HandoffMaxSuggestions.
    /// </summary>
    internal static class UniversalHandoffScoring
    {
        private const int PromptExcerptChars = 1200;
        private const int MaxToolNames = 24;
        private const int MaxMcpApiNames = 40;

        public static async Task<List<SpecialistHandoffCandidate>> SelectAsync(
            int dataSourceId,
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            CancellationToken ct)
        {
            var empty = new List<SpecialistHandoffCandidate>();
            if (string.IsNullOrWhiteSpace(userMessage)) return empty;
            if (string.Equals(userMessage.Trim(), "[session_start]", StringComparison.OrdinalIgnoreCase))
                return empty;
            if (userMessage.IndexOf(GeneralAgentConstants.StayInGeneralMarker, StringComparison.OrdinalIgnoreCase) >= 0)
                return empty;

            List<TbSkillSetDto> agents;
            try
            {
                agents = dataSourceId > 0
                    ? App.BL.AIAgent.AiSkill.AppAgentSkillSetBL.GetAll(dataSourceId)
                    : App.BL.AIAgent.AiSkill.AppAgentSkillSetBL.GetAll();
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal specialist catalog load failed");
                return empty;
            }

            var catalog = (agents ?? new List<TbSkillSetDto>())
                .Where(a => a != null && !GeneralAgentConstants.IsGeneralAgentKey(a.SkillKey))
                .Take(30)
                .ToList();
            if (catalog.Count == 0) return empty;

            var mcpApis = await LoadMcpApisByAgentAsync(dataSourceId, catalog, ct).ConfigureAwait(false);
            var scored = await ScoreWithLlmAsync(dataSourceId, catalog, mcpApis, userMessage, chatHistory, kernel, ct)
                .ConfigureAwait(false);
            scored = MergeScores(scored, FallbackByName(catalog, userMessage));
            scored = MergeScores(scored, FallbackByCatalog(dataSourceId, catalog, userMessage, chatHistory));
            scored = ApplyMcpApiBoost(scored, catalog, mcpApis, userMessage);
            scored = ApplyNextStepOwnershipFilter(scored, userMessage, chatHistory);

            return scored
                .Where(x => x.Score >= GeneralAgentConstants.HandoffMinScore)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(GeneralAgentConstants.HandoffMaxSuggestions)
                .ToList();
        }

        public static JObject ToProposalPayload(SpecialistHandoffCandidate c, string callerSkillKey = null)
        {
            var stayAsCancel = SpecialistHandoffPlugin.IsRequiredSpecialistHandoff(
                callerSkillKey, c?.SkillKey);
            return new JObject
            {
                ["targetSkillKey"] = c.SkillKey,
                ["name"] = c.Name,
                ["reason"] = c.Reason,
                ["description"] = c.Description ?? "",
                ["score"] = c.Score,
                ["lexicalScore"] = c.LexicalScore,
                ["phraseScore"] = c.PhraseScore,
                ["modelScore"] = c.ModelScore,
                ["stayAsCancel"] = stayAsCancel
            };
        }

        private static async Task<List<SpecialistHandoffCandidate>> ScoreWithLlmAsync(
            int dataSourceId,
            List<TbSkillSetDto> catalog,
            Dictionary<string, List<string>> mcpApis,
            string userMessage,
            List<JObject> chatHistory,
            Kernel kernel,
            CancellationToken ct)
        {
            var result = new List<SpecialistHandoffCandidate>();
            if (kernel == null) return result;
            try
            {
                var chat = kernel.GetRequiredService<IChatCompletionService>();
                var prompt = new ChatHistory();
                prompt.AddSystemMessage(BuildRubric());
                prompt.AddUserMessage(
                    "Specialist agents:\n" + BuildCatalogForLlm(dataSourceId, catalog, mcpApis) +
                    "\n\nRecent chat:\n" + BuildRecentPlain(chatHistory, 6) +
                    "\n\nCurrent user message:\n" + (userMessage ?? ""));
                var raw = await chat.GetChatMessageContentAsync(prompt, cancellationToken: ct).ConfigureAwait(false);
                var parsed = ParseModelScores(raw?.Content, catalog);
                foreach (var agent in catalog)
                {
                    if (!parsed.TryGetValue(agent.SkillKey, out var hit)) continue;
                    var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
                    result.Add(new SpecialistHandoffCandidate
                    {
                        SkillKey = agent.SkillKey,
                        Name = name,
                        Description = agent.Description ?? "",
                        Reason = string.IsNullOrWhiteSpace(hit.Reason) ? TrimTo(agent.Description, 220) : hit.Reason,
                        Score = hit.Score,
                        ModelScore = hit.Score
                    });
                }
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal specialist score model failed");
            }
            return result;
        }

        private static string BuildRubric()
        {
            return
                "You score Specialist Agents for a General Agent triage step. " +
                "Use the current user message, recent chat, and each specialist's Code, Display, Description, Tools, and Prompt. " +
                "Score 0-100 how well THAT specialist should own the IMMEDIATE next step (not every eventual step).\n" +
                "90-100: user named this agent, or its tools/prompt/description are the specific capability for the next step.\n" +
                GeneralAgentConstants.HandoffMinScore + "-89: same job/domain; this specialist is the better entry for the next step.\n" +
                "40-69: only loosely related.\n" +
                "0-39: not a fit for the next step.\n" +
                "Rules:\n" +
                "- Score ONLY who should run NEXT. Multi-step goals must NOT give high scores to later specialists on this turn.\n" +
                "- LIVE import via Workflow: sample/structure JSON/Excel + configure for live/production/bulk load " +
                "(or user says workflow to import live data) → score app-workflow-configurator 90-100 as trunk owner. " +
                "Import Setting is mapping/staging only (a branch under Workflow). Score app-import-configurator and app-builder 0-25 this turn.\n" +
                "- Mapping/staging ONLY (Import Setting / ensure tables / small sample preview) with NO live/workflow intent: " +
                "score app-import-configurator 90-100. Score app-builder and app-api-configurator 0-25 for this turn.\n" +
                "- OpenAPI / API Provider / 3rd-party provider documents: app-api-configurator. Not Import Setting from a local JSON sample.\n" +
                "- Transaction / Form / Search View / App package (without needing Import Setting or live Workflow first): app-builder.\n" +
                "- Judge only the specialist's Code, Display, Description, Tools, MCP APIs, and Prompt against the user request.\n" +
                "- Do not assume product or domain synonyms. Distinct specialists stay distinct unless the user's words match that specialist's own settings.\n" +
                "- If an MCP API name (split on _ or camel case) matches the user's words, score that specialist 90-100. " +
                "An API like Product_ForwardTimeline matches a request for product forward timeline.\n" +
                "- A specialist that can technically query or search data is not a match unless those settings or MCP APIs describe this request.\n" +
                "- Overlap with General Agent tools is not a reason to raise a specialist's score.\n" +
                "- Shared words like data, json, api, form, manage, import must NOT raise unrelated specialists.\n" +
                "- If the user asks for the SQL, query, or statement that produced the current Result/card view, score a specialist whose tools or prompt are SQL/database work at 88-95. Do not leave every specialist below threshold just because General could recap the chat.\n" +
                "- Score every listed skillKey. Do not invent keys.\n" +
                "Return only JSON: {\"scores\":[{\"skillKey\":\"x\",\"score\":82,\"reason\":\"one short sentence\"}]}.";
        }

        private static string BuildCatalogForLlm(
            int dataSourceId,
            List<TbSkillSetDto> catalog,
            Dictionary<string, List<string>> mcpApis)
        {
            var sb = new StringBuilder();
            foreach (var a in catalog)
            {
                sb.AppendLine("### Specialist");
                sb.AppendLine("Code: " + (a.SkillKey ?? ""));
                sb.AppendLine("Display: " + (a.DisplayName ?? a.SkillKey ?? ""));
                sb.AppendLine("Description: " + TrimTo(a.Description, 400));
                sb.AppendLine("Tools: " + LoadToolSummary(dataSourceId, a.SkillKey));
                var apis = mcpApis != null && mcpApis.TryGetValue(a.SkillKey, out var list) ? list : null;
                sb.AppendLine("MCP APIs: " + (
                    apis == null || apis.Count == 0
                        ? "(none listed)"
                        : string.Join(", ", apis.Take(MaxMcpApiNames))));
                sb.AppendLine("Prompt: " + TrimTo(a.SystemPrompt, PromptExcerptChars));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string LoadToolSummary(int dataSourceId, string skillKey)
        {
            var names = new List<string>();
            try
            {
                var tools = dataSourceId > 0
                    ? TbToolBL.GetBySkillKeyWithLibraries(skillKey, dataSourceId)
                    : TbToolBL.GetBySkillKeyWithLibraries(skillKey);
                foreach (var t in tools ?? new List<App.BL.TenantBusiness.AppAgentToolRegisterDto>())
                {
                    if (t == null || string.IsNullOrWhiteSpace(t.ToolName)) continue;
                    names.Add(t.ToolName.Trim());
                    if (names.Count >= MaxToolNames) break;
                }
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal specialist tools for score");
            }
            try
            {
                foreach (var srv in LoadMcpServers(dataSourceId, skillKey))
                {
                    if (srv == null || string.IsNullOrWhiteSpace(srv.ServerName)) continue;
                    var label = "mcp:" + srv.ServerName.Trim();
                    if (!names.Contains(label, StringComparer.OrdinalIgnoreCase))
                        names.Add(label);
                    if (names.Count >= MaxToolNames) break;
                }
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal specialist MCP for score");
            }
            return names.Count == 0 ? "(none listed)" : string.Join(", ", names);
        }

        private static List<App.BL.TenantBusiness.AppAgentMcpServerDto> LoadMcpServers(int dataSourceId, string skillKey)
        {
            var list = new List<App.BL.TenantBusiness.AppAgentMcpServerDto>();
            var seen = new HashSet<int>();
            void Add(IEnumerable<App.BL.TenantBusiness.AppAgentMcpServerDto> rows)
            {
                foreach (var m in rows ?? new List<App.BL.TenantBusiness.AppAgentMcpServerDto>())
                {
                    if (m == null || seen.Contains(m.McpServerId)) continue;
                    seen.Add(m.McpServerId);
                    list.Add(m);
                }
            }
            try
            {
                Add(dataSourceId > 0
                    ? TbMcpBL.GetBySkillKey(skillKey, dataSourceId)
                    : TbMcpBL.GetBySkillKey(skillKey));
            }
            catch (Exception ex) { SwallowLog.Write(ex, "Universal specialist MCP by skill"); }
            try
            {
                Add(dataSourceId > 0
                    ? TbMcpBL.GetBySkillKeyWithLibraries(skillKey, dataSourceId)
                    : TbMcpBL.GetBySkillKeyWithLibraries(skillKey));
            }
            catch (Exception ex) { SwallowLog.Write(ex, "Universal specialist MCP by library"); }
            return list;
        }

        private static async Task<Dictionary<string, List<string>>> LoadMcpApisByAgentAsync(
            int dataSourceId,
            List<TbSkillSetDto> catalog,
            CancellationToken ct)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (catalog == null) return map;
            List<App.BL.TenantBusiness.AppAgentToolCatalogDto> catalogRows;
            try
            {
                catalogRows = dataSourceId > 0
                    ? CatalogBL.GetAll(dataSourceId)
                    : new List<App.BL.TenantBusiness.AppAgentToolCatalogDto>();
            }
            catch (Exception ex)
            {
                SwallowLog.Write(ex, "Universal specialist MCP catalog");
                catalogRows = new List<App.BL.TenantBusiness.AppAgentToolCatalogDto>();
            }

            foreach (var agent in catalog)
            {
                var servers = LoadMcpServers(dataSourceId, agent.SkillKey);
                var names = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var srv in servers)
                {
                    var fromDb = catalogRows
                        .Where(t => t.McpServerId == srv.McpServerId && !string.IsNullOrWhiteSpace(t.ToolName))
                        .Select(t => t.ToolName.Trim())
                        .ToList();
                    if (fromDb.Count == 0)
                    {
                        try
                        {
                            var live = await McpConnectionHelper.ListCatalogToolsAsync(srv, ct).ConfigureAwait(false);
                            if (live.Tools != null)
                                fromDb = live.Tools
                                    .Where(t => !string.IsNullOrWhiteSpace(t.ToolName))
                                    .Select(t => t.ToolName.Trim())
                                    .ToList();
                        }
                        catch (Exception ex)
                        {
                            SwallowLog.Write(ex, "Universal specialist live MCP tools");
                        }
                    }
                    foreach (var n in fromDb)
                    {
                        if (seen.Add(n)) names.Add(n);
                        if (names.Count >= MaxMcpApiNames) break;
                    }
                    if (names.Count >= MaxMcpApiNames) break;
                }
                map[agent.SkillKey] = names;
            }
            return map;
        }

        private static List<SpecialistHandoffCandidate> ApplyMcpApiBoost(
            List<SpecialistHandoffCandidate> scored,
            List<TbSkillSetDto> catalog,
            Dictionary<string, List<string>> mcpApis,
            string userMessage)
        {
            var byKey = (scored ?? new List<SpecialistHandoffCandidate>())
                .ToDictionary(c => c.SkillKey, c => c, StringComparer.OrdinalIgnoreCase);
            foreach (var agent in catalog)
            {
                mcpApis.TryGetValue(agent.SkillKey, out var apis);
                var hit = BestMcpApiMatch(userMessage, apis);
                if (hit.Score < GeneralAgentConstants.HandoffMinScore) continue;
                var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
                if (!byKey.TryGetValue(agent.SkillKey, out var row))
                {
                    row = new SpecialistHandoffCandidate
                    {
                        SkillKey = agent.SkillKey,
                        Name = name,
                        Description = agent.Description ?? "",
                        Score = hit.Score,
                        PhraseScore = hit.Score,
                        Reason = hit.Reason
                    };
                    byKey[agent.SkillKey] = row;
                }
                else if (hit.Score > row.Score)
                {
                    row.Score = hit.Score;
                    row.PhraseScore = hit.Score;
                    row.Reason = hit.Reason;
                }
                else
                    row.PhraseScore = Math.Max(row.PhraseScore, hit.Score);
            }
            return byKey.Values.ToList();
        }

        private static (int Score, string Reason) BestMcpApiMatch(string userMessage, List<string> apiNames)
        {
            if (string.IsNullOrWhiteSpace(userMessage) || apiNames == null || apiNames.Count == 0)
                return (0, "");
            var hay = " " + NormalizeWords(userMessage) + " ";
            var best = 0;
            var bestName = "";
            foreach (var api in apiNames)
            {
                var parts = SplitApiName(api);
                if (parts.Count < 2) continue;
                var hits = parts.Count(p => hay.IndexOf(" " + p + " ", StringComparison.Ordinal) >= 0);
                if (hits < 2) continue;
                var score = 0;
                for (var n = Math.Min(3, parts.Count); n >= 2; n--)
                {
                    for (var i = 0; i + n <= parts.Count; i++)
                    {
                        var phrase = " " + string.Join(" ", parts.Skip(i).Take(n)) + " ";
                        if (hay.IndexOf(phrase, StringComparison.Ordinal) < 0) continue;
                        score = Math.Max(score, n >= 3 ? 96 : 93);
                    }
                }
                if (score == 0 && hits == parts.Count)
                    score = 94;
                else if (score == 0 && hits * 2 >= parts.Count)
                    score = 88;
                if (score > best)
                {
                    best = score;
                    bestName = api;
                }
            }
            if (best <= 0) return (0, "");
            return (best, "MCP API " + bestName + " matches this request.");
        }

        private static List<string> SplitApiName(string name)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(name)) return list;
            var spaced = Regex.Replace(name, @"([a-z])([A-Z])", "$1 $2");
            spaced = Regex.Replace(spaced, @"[_\-./]+", " ");
            foreach (var p in Regex.Split(spaced.ToLowerInvariant(), @"[^a-z0-9]+"))
            {
                if (p.Length < 3) continue;
                if (p == "get" || p == "set" || p == "list" || p == "find" || p == "search"
                    || p == "query" || p == "tool" || p == "api" || p == "data")
                    continue;
                list.Add(p);
            }
            return list;
        }

        private static string NormalizeWords(string text)
        {
            var s = Regex.Replace((text ?? "").ToLowerInvariant(), @"[^a-z0-9\u4e00-\u9fff]+", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        private sealed class ModelHit
        {
            public int Score;
            public string Reason = "";
        }

        private static Dictionary<string, ModelHit> ParseModelScores(string text, List<TbSkillSetDto> catalog)
        {
            var map = new Dictionary<string, ModelHit>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text) || catalog == null) return map;
            var raw = text.Trim();
            var fence = Regex.Match(raw, @"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase);
            if (fence.Success) raw = fence.Groups[1].Value.Trim();
            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return map;
            JObject obj;
            try { obj = JObject.Parse(raw.Substring(start, end - start + 1)); }
            catch { return map; }
            var arr = obj["scores"] as JArray ?? obj["Scores"] as JArray;
            if (arr == null) return map;
            var allowed = new HashSet<string>(catalog.Select(a => a.SkillKey), StringComparer.OrdinalIgnoreCase);
            foreach (var token in arr.OfType<JObject>())
            {
                var key = (token.Value<string>("skillKey") ?? token.Value<string>("SkillKey") ?? "").Trim();
                if (!allowed.Contains(key)) continue;
                var scoreToken = token["score"] ?? token["Score"];
                int score;
                if (scoreToken == null || !int.TryParse(Convert.ToString(scoreToken, CultureInfo.InvariantCulture), out score))
                    continue;
                var reason = (token.Value<string>("reason") ?? token.Value<string>("Reason") ?? "").Trim();
                map[key] = new ModelHit { Score = Clamp(score), Reason = TrimTo(reason, 220) };
            }
            return map;
        }

        private static List<SpecialistHandoffCandidate> MergeScores(
            List<SpecialistHandoffCandidate> primary,
            List<SpecialistHandoffCandidate> extra)
        {
            var byKey = (primary ?? new List<SpecialistHandoffCandidate>())
                .ToDictionary(c => c.SkillKey, c => c, StringComparer.OrdinalIgnoreCase);
            foreach (var row in extra ?? new List<SpecialistHandoffCandidate>())
            {
                if (row == null || string.IsNullOrWhiteSpace(row.SkillKey)) continue;
                if (!byKey.TryGetValue(row.SkillKey, out var cur) || row.Score > cur.Score)
                    byKey[row.SkillKey] = row;
            }
            return byKey.Values.ToList();
        }

        /// <summary>
        /// Keep shortlist focused on who owns the IMMEDIATE next step.
        /// Example: JSON Import Setting first → drop App Builder / API Provider even if later forms are mentioned.
        /// </summary>
        private static List<SpecialistHandoffCandidate> ApplyNextStepOwnershipFilter(
            List<SpecialistHandoffCandidate> scored,
            string userMessage,
            List<JObject> chatHistory)
        {
            var list = (scored ?? new List<SpecialistHandoffCandidate>())
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.SkillKey))
                .ToList();
            if (list.Count == 0) return list;

            var hay = NormalizeWords(userMessage + " " + BuildRecentPlain(chatHistory, 4));
            var workflowOwned = AgentPlanBL.LooksWorkflowOwnedLiveImport(userMessage, chatHistory);
            var importNext = !workflowOwned && IsImportSettingNextStep(hay);
            var apiProviderNext = IsApiProviderNextStep(hay);
            var appBuilderNext = IsAppBuilderNextStep(hay) && !importNext && !workflowOwned;

            if (workflowOwned)
            {
                var hasWorkflow = false;
                foreach (var row in list)
                {
                    var key = (row.SkillKey ?? "").Trim();
                    if (string.Equals(key, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    {
                        hasWorkflow = true;
                        if (row.Score < 90) row.Score = Math.Max(row.Score, 95);
                        row.Reason = "Owns live import trunk: Workflow Import tasks; Import Setting is a branch for mapping/staging.";
                        continue;
                    }
                    if (string.Equals(key, AgentPlanBL.ImportSkillKey, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-builder", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-configurator", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-search-view-config", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-api-configurator", StringComparison.OrdinalIgnoreCase))
                    {
                        row.Score = Math.Min(row.Score, 18);
                        row.Reason = "Not the trunk owner — hand off Workflow first; it will call Import Setting / Forms as branches.";
                    }
                }
                if (!hasWorkflow)
                {
                    list.Add(new SpecialistHandoffCandidate
                    {
                        SkillKey = AgentPlanBL.WorkflowSkillKey,
                        Name = WorkflowConfigConstants.DisplayName,
                        Description = "Builds Workflows and Import-type tasks for live JSON/Excel/API loads.",
                        Reason = "Owns live import trunk: Workflow Import tasks; Import Setting is a branch for mapping/staging.",
                        Score = 96,
                        ModelScore = 96
                    });
                }
            }
            else if (importNext)
            {
                var hasImport = false;
                foreach (var row in list)
                {
                    var key = (row.SkillKey ?? "").Trim();
                    if (string.Equals(key, "app-import-configurator", StringComparison.OrdinalIgnoreCase))
                    {
                        hasImport = true;
                        if (row.Score < 90) row.Score = Math.Max(row.Score, 92);
                        row.Reason = "Owns JSON/API/Excel Import Setting + staging for the next step.";
                        continue;
                    }
                    // Later-step specialists must not appear beside Import on this turn.
                    if (string.Equals(key, "app-builder", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-configurator", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-search-view-config", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "app-api-configurator", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, AgentPlanBL.WorkflowSkillKey, StringComparison.OrdinalIgnoreCase))
                    {
                        row.Score = Math.Min(row.Score, 20);
                        row.Reason = "Not the next step — Import Setting must be configured first; resume trunk after Import returns.";
                    }
                }
                if (!hasImport)
                {
                    list.Add(new SpecialistHandoffCandidate
                    {
                        SkillKey = "app-import-configurator",
                        Name = "Import Setting Configurator Agent",
                        Description = "Configures JSON / API / Excel table Import Settings.",
                        Reason = "Owns JSON/API/Excel Import Setting + staging for the next step.",
                        Score = 94,
                        ModelScore = 94
                    });
                }
            }
            else if (apiProviderNext && !appBuilderNext)
            {
                foreach (var row in list)
                {
                    var key = (row.SkillKey ?? "").Trim();
                    if (string.Equals(key, "app-api-configurator", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (string.Equals(key, "app-import-configurator", StringComparison.OrdinalIgnoreCase)
                        && !importNext)
                    {
                        row.Score = Math.Min(row.Score, 25);
                        row.Reason = "Not the next step — this request is API Provider / OpenAPI, not file Import Setting.";
                    }
                }
            }

            return list;
        }

        private static bool IsImportSettingNextStep(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return false;
            // Live/workflow-owned goals are NOT Import Setting as the trunk next step.
            // (Caller should use LooksWorkflowOwnedLiveImport before this.)

            // Strong Import Setting signals (mapping / staging work)
            if (hay.IndexOf("import setting", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("jsonfiletable", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("staging table", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("table import", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("excel import", StringComparison.Ordinal) >= 0) return true;

            var hasJsonOrExcelSample =
                hay.IndexOf(" json ", StringComparison.Ordinal) >= 0
                || hay.IndexOf("json file", StringComparison.Ordinal) >= 0
                || hay.EndsWith(" json", StringComparison.Ordinal)
                || hay.StartsWith("json ", StringComparison.Ordinal)
                || hay.IndexOf(".json", StringComparison.Ordinal) >= 0
                || hay.IndexOf(" excel ", StringComparison.Ordinal) >= 0
                || hay.IndexOf(".xlsx", StringComparison.Ordinal) >= 0
                || hay.IndexOf("sample", StringComparison.Ordinal) >= 0;

            var hasImportVerb =
                hay.IndexOf(" import ", StringComparison.Ordinal) >= 0
                || hay.StartsWith("import ", StringComparison.Ordinal)
                || hay.IndexOf("imported", StringComparison.Ordinal) >= 0
                || hay.IndexOf("importing", StringComparison.Ordinal) >= 0;

            // Mapping/staging from sample — Import Setting next (when not workflow-owned).
            if (hasImportVerb && hasJsonOrExcelSample) return true;

            return false;
        }

        private static bool IsApiProviderNextStep(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("openapi", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("api provider", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("swagger", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("3rd party", StringComparison.Ordinal) >= 0
                || hay.IndexOf("third party", StringComparison.Ordinal) >= 0)
                return true;
            // Bare "api" alone is not enough — often appears in Import/Form chats.
            return false;
        }

        private static bool IsAppBuilderNextStep(string hay)
        {
            if (string.IsNullOrWhiteSpace(hay)) return false;
            if (hay.IndexOf("transaction", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("search view", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf("data model", StringComparison.Ordinal) >= 0) return true;
            if (hay.IndexOf(" app ", StringComparison.Ordinal) >= 0
                && hay.IndexOf("builder", StringComparison.Ordinal) >= 0)
                return true;
            // Forms alone often co-occur with import; only treat as next when import is not the next step.
            if (hay.IndexOf(" form ", StringComparison.Ordinal) >= 0
                || hay.IndexOf("forms", StringComparison.Ordinal) >= 0)
                return true;
            return false;
        }

        private static bool IsGenericTriageToken(string token)
        {
            switch ((token ?? "").Trim().ToLowerInvariant())
            {
                case "data":
                case "file":
                case "json":
                case "from":
                case "with":
                case "this":
                case "that":
                case "have":
                case "need":
                case "also":
                case "allow":
                case "later":
                case "large":
                case "volume":
                case "volumes":
                case "live":
                case "same":
                case "based":
                case "create":
                case "necessary":
                case "containing":
                case "sample":
                case "manage":
                case "view":
                case "through":
                case "ability":
                case "imported":
                case "import":
                case "forms":
                case "form":
                case "table":
                case "tables":
                case "api":
                case "user":
                case "profile":
                    return true;
                default:
                    return false;
            }
        }

        private static List<SpecialistHandoffCandidate> FallbackByCatalog(
            int dataSourceId,
            List<TbSkillSetDto> catalog,
            string userMessage,
            List<JObject> chatHistory)
        {
            var list = new List<SpecialistHandoffCandidate>();
            var hay = NormalizeWords(userMessage + " " + BuildRecentPlain(chatHistory, 6));
            if (string.IsNullOrWhiteSpace(hay)) return list;
            var wantsSql = hay.IndexOf(" query ", StringComparison.Ordinal) >= 0
                || hay.IndexOf(" sql ", StringComparison.Ordinal) >= 0
                || hay.IndexOf(" select ", StringComparison.Ordinal) >= 0
                || hay.IndexOf("query", StringComparison.Ordinal) >= 0
                || hay.IndexOf("sql", StringComparison.Ordinal) >= 0;

            foreach (var agent in catalog)
            {
                var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
                var tools = LoadToolSummary(dataSourceId, agent.SkillKey) ?? "";
                var blob = NormalizeWords(
                    (agent.SkillKey ?? "") + " " + name + " " + (agent.Description ?? "") + " " + tools);
                if (string.IsNullOrWhiteSpace(blob)) continue;

                var score = 0;
                var reason = "";
                if (wantsSql
                    && (blob.IndexOf("sql", StringComparison.Ordinal) >= 0
                        || blob.IndexOf("database", StringComparison.Ordinal) >= 0
                        || tools.IndexOf("execute_sql", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    score = 88;
                    reason = "This request is about the SQL/query behind the current result.";
                }

                // Loose token overlap used to pull App Builder / API Provider into Import shortlists
                // (shared words: data, json, form, manage, api). Require stronger, longer hits.
                var userParts = hay.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var hits = 0;
                foreach (var p in userParts)
                {
                    if (p.Length < 5) continue;
                    if (IsGenericTriageToken(p)) continue;
                    if (blob.IndexOf(p, StringComparison.Ordinal) >= 0) hits++;
                }
                if (hits >= 3)
                    score = Math.Max(score, 86);
                else if (hits == 2)
                    score = Math.Max(score, 70); // below HandoffMinScore — needs LLM/name/MCP to qualify

                if (score < GeneralAgentConstants.HandoffMinScore) continue;
                list.Add(new SpecialistHandoffCandidate
                {
                    SkillKey = agent.SkillKey,
                    Name = name,
                    Description = agent.Description ?? "",
                    Reason = string.IsNullOrWhiteSpace(reason) ? TrimTo(agent.Description, 220) : reason,
                    Score = score,
                    LexicalScore = score
                });
            }
            return list;
        }

        private static List<SpecialistHandoffCandidate> FallbackByName(List<TbSkillSetDto> catalog, string userMessage)
        {
            var hay = (userMessage ?? "").ToLowerInvariant();
            var list = new List<SpecialistHandoffCandidate>();
            foreach (var agent in catalog)
            {
                var name = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.SkillKey : agent.DisplayName.Trim();
                var score = 0;
                if (name.Length >= 3 && hay.IndexOf(name.ToLowerInvariant(), StringComparison.Ordinal) >= 0)
                    score = 92;
                else if ((agent.SkillKey ?? "").Length >= 3 && hay.IndexOf(agent.SkillKey.ToLowerInvariant(), StringComparison.Ordinal) >= 0)
                    score = 90;
                if (score < GeneralAgentConstants.HandoffMinScore) continue;
                list.Add(new SpecialistHandoffCandidate
                {
                    SkillKey = agent.SkillKey,
                    Name = name,
                    Description = agent.Description ?? "",
                    Reason = TrimTo(agent.Description, 220),
                    Score = score,
                    LexicalScore = score
                });
            }
            return list;
        }

        private static int Clamp(int v) => v < 0 ? 0 : (v > 100 ? 100 : v);

        private static string TrimTo(string text, int max)
        {
            var s = (text ?? "").Trim();
            if (s.Length <= max) return s;
            return s.Substring(0, max);
        }

        private static string BuildRecentPlain(List<JObject> chatHistory, int take)
        {
            if (chatHistory == null || chatHistory.Count == 0) return "";
            return string.Join("\n", chatHistory
                .Where(m => m != null)
                .Skip(Math.Max(0, chatHistory.Count - Math.Max(1, take)))
                .Select(m => (m.Value<string>("role") ?? "") + ": " + Extract(m["content"])));
        }

        private static string Extract(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type == JTokenType.String) return token.ToString();
            if (token.Type == JTokenType.Array) return string.Join(" ", token.Select(Extract));
            if (token.Type == JTokenType.Object)
                return token["text"]?.ToString() ?? token["content"]?.ToString() ?? "";
            return token.ToString();
        }
    }
}
