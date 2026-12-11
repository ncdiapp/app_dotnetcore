using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using App.BL.AIAgent.GenericAgent;
using App.BL.AIAgent.GenericAgent.Memory;
using SkillSetBL = App.BL.AIAgent.AiSkill.AppAgentSkillSetBL;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Communication;
using APP.Framework.Validation;
using AppAI.Web.Controllers.Base;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SessionBL = App.BL.AIAgent.GenericAgent.AppGenericAgentSessionBL;

namespace AppAI.Web.Controllers;

/// <summary>
/// Generic AI agent endpoint — any skill registered in AppAgentSkillSet.
///
/// Streaming pattern (SSE):
///   1. POST /RunAgent   → { SessionId, ChatSessionKey }
///   2. GET  /StreamEvents?sessionId=...  → SSE stream
///   3. React stops on event type "done" or "error"
///
/// Polling fallback:
///   GET /PollEvents?sessionId=...  (call every 500 ms)
///
/// Plan/schema/ask_user gates:
///   POST /ConfirmPlan    → unblocks propose_plan
///   POST /ConfirmSchema  → unblocks propose_schema
///   POST /ConfirmAskUser → unblocks ask_user
///
/// ChatSessionKey = AppGenericAgentSession.SessionKey:
///   empty on request → fixed SkillKey:UserId (Agent Management test RUN)
///   GUID → New/Continue Chat
/// File area folder = ChatSessionKey (sanitized).
/// </summary>
[Route("webapi/GenericAgent/[action]")]
public class SharedAgentController : SecureBaseController
{
    [HttpPost]
    public OperationCallResult<GenericAgentStartResultDto> RunAgent(
        [FromBody] GenericAgentRequestDto request)
    {
        AppClientIdentity? agentIdentity = null;
        var currentIdentity = ServerContext.Instance.CurrnetClientIdentity;
        if (currentIdentity is AppClientIdentity ai) agentIdentity = ai;

        var agentUserId    = agentIdentity.HasValue && agentIdentity.Value.UserId != null
            ? Convert.ToInt32(agentIdentity.Value.UserId) : 0;
        var agentDsId      = agentIdentity.HasValue ? agentIdentity.Value.DataSourceId : 0;
        var agentCompanyId = agentIdentity.HasValue && agentIdentity.Value.CurrentWorkingCompanyId != null
            ? Convert.ToInt32(agentIdentity.Value.CurrentWorkingCompanyId) : 0;

        var result = new OperationCallResult<GenericAgentStartResultDto>();

        if (string.IsNullOrWhiteSpace(request?.SkillKey))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "GenericAgent_NoSkill",
                ValidationItemType.Error, "SkillKey is required."));
            return result;
        }

        if (string.IsNullOrWhiteSpace(request.UserMessage))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "GenericAgent_NoMessage",
                ValidationItemType.Error, "UserMessage is required."));
            return result;
        }

        string chatSessionKey;
        if (string.IsNullOrWhiteSpace(request.ChatSessionKey))
        {
            chatSessionKey = agentUserId > 0
                ? SessionBL.MakeFixedKey(request.SkillKey.Trim(), agentUserId)
                : "";
        }
        else
        {
            chatSessionKey = request.ChatSessionKey.Trim();
            if (chatSessionKey.StartsWith(FormAgentConstants.ChatKeyPrefix, StringComparison.OrdinalIgnoreCase)
                && !FormAgentConstants.IsFormHostChatKeyForUser(chatSessionKey, agentUserId))
            {
                result.ValidationResult.Items.Add(new ValidationItem(
                    typeof(SharedAgentController), "GenericAgent_BadChat",
                    ValidationItemType.Error, "Form chat does not belong to the signed-in user."));
                return result;
            }
            if (chatSessionKey.StartsWith(FormConfigConstants.ChatKeyPrefix, StringComparison.OrdinalIgnoreCase)
                && !FormConfigConstants.IsFormConfigChatKeyForUser(chatSessionKey, agentUserId))
            {
                result.ValidationResult.Items.Add(new ValidationItem(
                    typeof(SharedAgentController), "GenericAgent_BadChat",
                    ValidationItemType.Error, "Configurator chat does not belong to the signed-in user."));
                return result;
            }
            if (chatSessionKey.StartsWith(WorkflowConfigConstants.ChatKeyPrefix, StringComparison.OrdinalIgnoreCase)
                && !WorkflowConfigConstants.IsWorkflowConfigChatKeyForUser(chatSessionKey, agentUserId))
            {
                result.ValidationResult.Items.Add(new ValidationItem(
                    typeof(SharedAgentController), "GenericAgent_BadChat",
                    ValidationItemType.Error, "Workflow chat does not belong to the signed-in user."));
                return result;
            }
            if (chatSessionKey.StartsWith(AgentInstructionDesignerConstants.ChatKeyPrefix, StringComparison.OrdinalIgnoreCase)
                && !AgentInstructionDesignerConstants.IsDesignerChatKeyForUser(chatSessionKey, agentUserId))
            {
                result.ValidationResult.Items.Add(new ValidationItem(
                    typeof(SharedAgentController), "GenericAgent_BadChat",
                    ValidationItemType.Error, "Instruction Designer chat does not belong to the signed-in user."));
                return result;
            }
            if (FormAgentConstants.IsFormHostChatKeyForUser(chatSessionKey, agentUserId))
                SessionBL.EnsureFormHostSession(chatSessionKey, agentUserId, agentDsId);
            if (FormConfigConstants.IsFormConfigChatKeyForUser(chatSessionKey, agentUserId))
                SessionBL.EnsureFormConfigSession(chatSessionKey, agentUserId, agentDsId);
            if (WorkflowConfigConstants.IsWorkflowConfigChatKeyForUser(chatSessionKey, agentUserId))
                SessionBL.EnsureWorkflowConfigSession(chatSessionKey, agentUserId, agentDsId);
            if (AgentInstructionDesignerConstants.IsDesignerChatKeyForUser(chatSessionKey, agentUserId))
                SessionBL.EnsureInstructionDesignerSession(chatSessionKey, agentUserId, agentDsId);
            if (agentUserId > 0 &&
                !SessionBL.IsFixedKey(chatSessionKey, request.SkillKey.Trim(), agentUserId) &&
                SessionBL.LoadBySessionKey(chatSessionKey, request.SkillKey.Trim(), agentUserId, agentDsId) == null)
            {
                result.ValidationResult.Items.Add(new ValidationItem(
                    typeof(SharedAgentController), "GenericAgent_BadChat",
                    ValidationItemType.Error, "ChatSessionKey not found for this agent."));
                return result;
            }
        }

        var sessionId = GenericAgentSessionStore.CreateSession();
        GenericAgentSessionStore.BindChat(
            sessionId, request.SkillKey.Trim(), chatSessionKey, agentUserId, agentDsId);

        if (agentUserId > 0 && !string.IsNullOrWhiteSpace(chatSessionKey))
            SessionBL.TryAutoTitle(chatSessionKey, request.SkillKey, agentUserId, request.UserMessage);

        // Mark the chat as started so reopening it does not fire a second [session_start].
        if (agentUserId > 0 && agentDsId > 0 && !string.IsNullOrWhiteSpace(chatSessionKey))
        {
            try
            {
                var existing = SessionBL.LoadBySessionKey(chatSessionKey, request.SkillKey.Trim(), agentUserId, agentDsId);
                if (existing != null && (existing.Messages == null || existing.Messages.Count == 0))
                {
                    SessionBL.SaveSession(
                        request.SkillKey, agentUserId, agentDsId,
                        new List<JObject>
                        {
                            new JObject
                            {
                                ["role"] = "system",
                                ["content"] = "[run_in_progress]",
                                ["runSessionId"] = sessionId
                            }
                        },
                        sessionKey: chatSessionKey);
                }
            }
            catch { /* must not block the run */ }
        }

        // Accumulate tool steps for this run so they can be persisted with the chat session.
        var persistedToolSteps = new List<JObject>();
        var persistedDataRenders = new List<JObject>();
        var handoffProposals = new List<JObject>();
        var tokenBuf = new System.Text.StringBuilder();

        var callbacks = new GenericAgentCallbacks
        {
            OnStep = step =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "step", Step = step });
                if (step != null && string.Equals(step.Type, "handoff_proposal", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var proposal = JObject.Parse(step.Details ?? "{}");
                        var key = proposal.Value<string>("targetSkillKey");
                        if (!string.IsNullOrWhiteSpace(key)
                            && !handoffProposals.Any(x => string.Equals(x.Value<string>("targetSkillKey"), key, StringComparison.OrdinalIgnoreCase)))
                            handoffProposals.Add(proposal);
                    }
                    catch { /* proposal card must not fail the run */ }
                }
                if (step != null && !string.IsNullOrWhiteSpace(step.ToolName))
                {
                    if (string.Equals(step.Type, "tool_call", StringComparison.OrdinalIgnoreCase))
                    {
                        persistedToolSteps.Add(JObject.FromObject(new
                        {
                            toolName = step.ToolName,
                            label = step.Description,
                            args = step.Details,
                            isSuccess = true
                        }));
                    }
                    else if (string.Equals(step.Type, "tool_result", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int i = persistedToolSteps.Count - 1; i >= 0; i--)
                        {
                            var row = persistedToolSteps[i];
                            if (string.Equals(row.Value<string>("toolName"), step.ToolName, StringComparison.OrdinalIgnoreCase)
                                && row["result"] == null)
                            {
                                row["result"] = step.Details;
                                row["isSuccess"] = step.IsSuccess;
                                break;
                            }
                        }
                    }
                }
                return Task.CompletedTask;
            },
            OnToken = token =>
            {
                if (!string.IsNullOrEmpty(token)) tokenBuf.Append(token);
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "token", Token = token });
                return Task.CompletedTask;
            },
            OnDone = done =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "done", Done = new AgentDoneEvent { FinalResponse = done } });
                if (agentUserId > 0 && agentDsId > 0)
                {
                    var isSessionStart = string.Equals(
                        request.UserMessage?.Trim(), "[session_start]", StringComparison.Ordinal);
                    SessionBL.PersistTurnDone(
                        request.SkillKey, agentUserId, agentDsId, chatSessionKey,
                        request.UserMessage, isSessionStart, done ?? "", persistedToolSteps, persistedDataRenders);
                    if (handoffProposals.Count > 0)
                    {
                        SessionBL.MergeLastAssistant(
                            chatSessionKey, request.SkillKey, agentUserId, agentDsId,
                            message => message["handoffProposals"] = new JArray(handoffProposals));
                    }
                    SessionBL.TryAutoTitle(chatSessionKey, request.SkillKey, agentUserId, request.UserMessage);
                    if (agentCompanyId > 0 && !string.IsNullOrWhiteSpace(chatSessionKey))
                    {
                        try { GenericAgentFileBL.EnsureRoot(chatSessionKey, agentCompanyId, request.SkillKey); }
                        catch { /* file root ensure must not fail the run */ }
                    }
                }
                return Task.CompletedTask;
            },
            OnError = msg => { GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "error", Error = msg }); return Task.CompletedTask; },

            OnPlanReady = async planEvent =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "plan", Plan = planEvent });
                var tcs = GenericAgentSessionStore.RegisterPlanConfirmation(sessionId);
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                cts.Token.Register(() => tcs.TrySetResult(false));
                return await tcs.Task.ConfigureAwait(false);
            },

            OnHostTool = async hostEvent =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "host_tool", HostTool = hostEvent });
                var tcs = GenericAgentSessionStore.RegisterHostTool(sessionId);
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                cts.Token.Register(() => tcs.TrySetResult("{\"ok\":false,\"cancelled\":true,\"error\":\"Host tool timed out.\"}"));
                return await tcs.Task.ConfigureAwait(false);
            },

            OnAskUser = async askEvent =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "ask_user", AskUser = askEvent });
                if (agentUserId > 0 && agentDsId > 0)
                {
                    try
                    {
                        var draft = tokenBuf.ToString();
                        if (string.IsNullOrWhiteSpace(draft) && !string.IsNullOrWhiteSpace(askEvent?.Prompt))
                            draft = askEvent.Prompt;
                        SessionBL.PersistAskUserPending(
                            request.SkillKey, agentUserId, agentDsId, chatSessionKey,
                            draft,
                            askEvent != null ? JObject.FromObject(askEvent) : null,
                            sessionId,
                            persistedToolSteps,
                            persistedDataRenders);
                    }
                    catch { /* persist HITL snapshot must not fail the gate */ }
                }
                var tcs = GenericAgentSessionStore.RegisterAskUserConfirmation(sessionId);
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(60));
                cts.Token.Register(() => tcs.TrySetResult(new AgentAskUserResponse { Cancelled = true }));
                return await tcs.Task.ConfigureAwait(false);
            },

            OnDataRender = dataRenderEvent =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto
                {
                    EventType = "data_render",
                    DataRender = dataRenderEvent
                });
                if (dataRenderEvent != null)
                {
                    try { persistedDataRenders.Add(JObject.FromObject(dataRenderEvent)); }
                    catch { /* keep run going even if snapshot serialize fails */ }
                }
                return Task.CompletedTask;
            },

            OnUiRender = uiRenderEvent =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto
                {
                    EventType = "ui_render",
                    UiRender = uiRenderEvent
                });
                if (uiRenderEvent != null)
                {
                    try
                    {
                        // Persist chip + reload fields. Ui must match DataRenderPanel keys (card not cards).
                        var layout = (uiRenderEvent.Layout ?? "").Trim().ToLowerInvariant();
                        var ui = layout switch
                        {
                            "cards" => "card",
                            "form" => "form",
                            "page" => "page",
                            "kpi" or "dashboard" => "kpi_dashboard",
                            "chart" => "chart",
                            _ => string.IsNullOrEmpty(layout) ? "grid" : layout
                        };
                        persistedDataRenders.Add(JObject.FromObject(new
                        {
                            uiRenderEvent.RenderId,
                            Ui = ui,
                            uiRenderEvent.Title,
                            uiRenderEvent.RowCount,
                            uiRenderEvent.Truncated,
                            uiRenderEvent.Mode,
                            uiRenderEvent.Layout,
                            Html = uiRenderEvent.Html,
                            HtmlPath = uiRenderEvent.HtmlPath,
                            HtmlUrl = uiRenderEvent.HtmlUrl,
                            DataJson = uiRenderEvent.DataJson,
                            SpecJson = uiRenderEvent.SpecJson,
                            MetaJson = (layout == "cards" || layout == "page") ? uiRenderEvent.SpecJson : null,
                            uiRenderEvent.ActionsJson,
                            uiRenderEvent.Timestamp
                        }));
                    }
                    catch { /* keep run going even if snapshot serialize fails */ }
                }
                return Task.CompletedTask;
            },

            OnSchemaReady = async schemaEvent =>
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto { EventType = "schema", Schema = schemaEvent });
                var tcs = GenericAgentSessionStore.RegisterSchemaConfirmation(sessionId);
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                cts.Token.Register(() => tcs.TrySetResult(new AgentSchemaResponse { Confirmed = false, Feedback = "Schema review timed out." }));
                return await tcs.Task.ConfigureAwait(false);
            }
        };

        Task.Run(async () =>
        {
            var runCt = GenericAgentSessionStore.GetRunToken(sessionId);
            try
            {
                await GenericAgentBL.RunAsync(
                    request.SkillKey, request.UserMessage,
                    request.Messages ?? new List<JObject>(),
                    callbacks, agentIdentity,
                    runCt,
                    chatSessionKey: chatSessionKey,
                    hostContextJson: request.HostContextJson).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                GenericAgentSessionStore.Enqueue(sessionId, new AgentEventDto
                {
                    EventType = "done",
                    Done = new AgentDoneEvent { FinalResponse = "Stopped by user." }
                });
            }
        });

        result.Object = new GenericAgentStartResultDto
        {
            IsStarted = true,
            SessionId = sessionId,
            ChatSessionKey = chatSessionKey
        };
        return result;
    }

    /// <summary>Stop the current run (LLM / tools / nested call_agent / pending ask_user).</summary>
    [HttpPost]
    public OperationCallResult<bool> CancelRun([FromBody] GenericAgentCancelRequestDto request)
    {
        var result = new OperationCallResult<bool>();
        var sessionId = request?.SessionId?.Trim();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "GenericAgent_NoSession",
                ValidationItemType.Error, "SessionId is required."));
            return result;
        }

        result.Object = GenericAgentSessionStore.CancelRun(sessionId);
        if (!result.Object)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "GenericAgent_SessionGone",
                ValidationItemType.Warning, "Session not found or already finished."));
        }
        return result;
    }

    [HttpGet]
    public AgentPollResponseDto PollEvents(string sessionId)
    {
        return GenericAgentSessionStore.DequeueAll(sessionId);
    }

    [HttpGet]
    public async Task StreamEvents(string sessionId, CancellationToken cancellationToken)
    {
        Response.ContentType              = "text/event-stream";
        Response.Headers["Cache-Control"] = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        Response.Headers["Connection"]    = "keep-alive";
        await Response.Body.FlushAsync(cancellationToken);

        bool done = false;
        while (!done && !cancellationToken.IsCancellationRequested)
        {
            await GenericAgentSessionStore.WaitForEventAsync(
                sessionId, TimeSpan.FromSeconds(30), cancellationToken);

            if (cancellationToken.IsCancellationRequested) break;

            var poll = GenericAgentSessionStore.DequeueAll(sessionId);

            if (!poll.SessionExists)
            {
                var err = Encoding.UTF8.GetBytes("event: error\ndata: {\"error\":\"Session not found\"}\n\n");
                await Response.Body.WriteAsync(err, 0, err.Length, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
                break;
            }

            foreach (var evt in poll.Events)
            {
                var data  = JsonConvert.SerializeObject(evt);
                var bytes = Encoding.UTF8.GetBytes($"event: {evt.EventType}\ndata: {data}\n\n");
                await Response.Body.WriteAsync(bytes, 0, bytes.Length, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);

                if (evt.EventType == "done" || evt.EventType == "error") done = true;
            }

            if (!done && poll.Events.Count == 0)
            {
                var ka = Encoding.UTF8.GetBytes(": keepalive\n\n");
                await Response.Body.WriteAsync(ka, 0, ka.Length, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }
    }

    [HttpPost]
    public OperationCallResult<bool> ConfirmPlan([FromBody] GenericAgentConfirmPlanDto request)
    {
        var result = new OperationCallResult<bool>();

        if (string.IsNullOrWhiteSpace(request?.SessionId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmPlan_NoSession",
                ValidationItemType.Error, "SessionId is required."));
            return result;
        }

        bool found = GenericAgentSessionStore.ConfirmPlan(request.SessionId, request.Confirmed);

        if (!found)
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmPlan_NoPending",
                ValidationItemType.Warning, "No pending plan confirmation found. It may have already resolved or timed out."));

        result.Object = found;
        return result;
    }

    [HttpPost]
    public OperationCallResult<bool> ConfirmSchema([FromBody] GenericAgentConfirmSchemaDto request)
    {
        var result = new OperationCallResult<bool>();

        if (string.IsNullOrWhiteSpace(request?.SessionId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmSchema_NoSession",
                ValidationItemType.Error, "SessionId is required."));
            return result;
        }

        var response = new AgentSchemaResponse
        {
            Confirmed  = request.Confirmed,
            SchemaJson = request.SchemaJson,
            Feedback   = request.Feedback
        };

        bool found = GenericAgentSessionStore.ConfirmSchema(request.SessionId, response);

        if (!found)
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmSchema_NoPending",
                ValidationItemType.Warning, "No pending schema confirmation found. It may have already resolved or timed out."));

        result.Object = found;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureFormHostChat([FromBody] FormHostChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || request.TransactionId <= 0 || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureFormHostChat",
                ValidationItemType.Error, "TransactionId and Scope are required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureFormHostChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = FormAgentConstants.MakeChatKey(userId, request.TransactionId, request.Scope);
        if (!SessionBL.EnsureFormHostSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureFormHostChat",
                ValidationItemType.Error, "App Form Agent is not installed for this tenant."));
            return result;
        }
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureFormConfigChat([FromBody] FormHostChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || request.TransactionId <= 0 || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureFormConfigChat",
                ValidationItemType.Error, "TransactionId and Scope are required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureFormConfigChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = FormConfigConstants.MakeChatKey(userId, request.TransactionId, request.Scope);
        if (!SessionBL.EnsureFormConfigSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureFormConfigChat",
                ValidationItemType.Error, "App Configurator Agent is not installed for this tenant."));
            return result;
        }
        // Sync packaged AgentStarterSeeds → company AgentStarter, then fill chat source/ with any missing files.
        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId > 0)
        {
            try { GenericAgentFileBL.EnsureRoot(key, companyId, FormConfigConstants.SkillKey); }
            catch { /* seed sync must not block opening Configurator */ }
        }
        TryStampCallerAfterEnsure(
            key, FormConfigConstants.SkillKey, userId, ai.DataSourceId,
            request.CallerSessionKey, request.CallerSkillKey, request.SessionKeyToStamp);
        result.Object = key;
        return result;
    }

    /// <summary>
    /// Opens (or reuses) a Workflow Configurator chat for the managed agent app-workflow-configurator.
    /// TransactionId &gt; 0 binds the chat to one saved Workflow (editor). TransactionId = 0 is the
    /// Workflow Management list dock (scope e.g. workflow:list); tools must pass an explicit id or create_workflow.
    /// Chat key: workflow-config:{userId}:{workflowTransactionId}:{scope}.
    /// </summary>
    [HttpPost]
    public OperationCallResult<string> EnsureWorkflowConfigChat([FromBody] FormHostChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || request.TransactionId < 0 || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureWorkflowConfigChat",
                ValidationItemType.Error, "Scope is required. TransactionId must be >= 0 (0 = Workflow Management list)."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureWorkflowConfigChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = WorkflowConfigConstants.MakeChatKey(userId, request.TransactionId, request.Scope);
        if (!SessionBL.EnsureWorkflowConfigSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureWorkflowConfigChat",
                ValidationItemType.Error, "App Workflow Agent is not installed for this tenant (run the V095 migration)."));
            return result;
        }
        // List → editor: adopt unbound transcript so Return lands on the editor-bound key.
        var sourceKey = (request.SourceSessionKey ?? "").Trim();
        if (request.TransactionId > 0
            && !string.IsNullOrWhiteSpace(sourceKey)
            && !string.Equals(sourceKey, key, StringComparison.OrdinalIgnoreCase))
        {
            SessionBL.CopyMessagesIfTargetShorter(
                sourceKey, key, WorkflowConfigConstants.SkillKey, userId, ai.DataSourceId);
        }
        TryStampCallerAfterEnsure(
            key, WorkflowConfigConstants.SkillKey, userId, ai.DataSourceId,
            request.CallerSessionKey, request.CallerSkillKey, request.SessionKeyToStamp);
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureSearchViewConfigChat([FromBody] SearchViewConfigChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || request.SearchId <= 0 || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureSearchViewConfigChat",
                ValidationItemType.Error, "SearchId and Scope are required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureSearchViewConfigChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = SearchViewConfigConstants.MakeChatKey(userId, request.SearchId, request.Scope);
        if (!SessionBL.EnsureSearchViewConfigSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureSearchViewConfigChat",
                ValidationItemType.Error, "Search View Config Agent is not installed for this tenant."));
            return result;
        }
        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId > 0)
        {
            try { GenericAgentFileBL.EnsureRoot(key, companyId, SearchViewConfigConstants.SkillKey); }
            catch { /* seed sync must not block opening Configurator */ }
        }
        TryStampCallerAfterEnsure(
            key, SearchViewConfigConstants.SkillKey, userId, ai.DataSourceId,
            request.CallerSessionKey, request.CallerSkillKey, request.SessionKeyToStamp);
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureApiProviderConfigChat([FromBody] ApiProviderConfigChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureApiProviderConfigChat",
                ValidationItemType.Error, "Scope is required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureApiProviderConfigChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = ApiProviderConfigConstants.MakeChatKey(userId, request.Scope);
        if (!SessionBL.EnsureApiProviderConfigSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureApiProviderConfigChat",
                ValidationItemType.Error, "API Provider Configurator Agent is not installed for this tenant."));
            return result;
        }
        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId > 0)
        {
            try { GenericAgentFileBL.EnsureRoot(key, companyId, ApiProviderConfigConstants.SkillKey); }
            catch { /* seed sync must not block opening Configurator */ }
        }
        TryStampCallerAfterEnsure(
            key, ApiProviderConfigConstants.SkillKey, userId, ai.DataSourceId,
            request.CallerSessionKey, request.CallerSkillKey, request.SessionKeyToStamp);
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureImportConfigChat([FromBody] ImportConfigChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureImportConfigChat",
                ValidationItemType.Error, "Scope is required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureImportConfigChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = ImportConfigConstants.MakeChatKey(userId, request.Scope);
        if (!SessionBL.EnsureImportConfigSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureImportConfigChat",
                ValidationItemType.Error, "Import Setting Configurator Agent is not installed for this tenant."));
            return result;
        }
        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId > 0)
        {
            try { GenericAgentFileBL.EnsureRoot(key, companyId, ImportConfigConstants.SkillKey); }
            catch { /* seed sync must not block opening Configurator */ }
        }
        TryStampCallerAfterEnsure(
            key, ImportConfigConstants.SkillKey, userId, ai.DataSourceId,
            request.CallerSessionKey, request.CallerSkillKey, request.SessionKeyToStamp,
            "Finish mapping → import_cfg_ensure_tables (optional Import/Preview) before Return.");
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureAppBuilderEditorChat([FromBody] AppBuilderEditorChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        if (request == null || request.SaasApplicationId <= 0 || string.IsNullOrWhiteSpace(request.Scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureAppBuilderEditorChat",
                ValidationItemType.Error, "SaasApplicationId and Scope are required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureAppBuilderEditorChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var key = AppBuilderEditorConstants.MakeChatKey(userId, request.SaasApplicationId, request.Scope);
        if (!SessionBL.EnsureAppBuilderEditorSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureAppBuilderEditorChat",
                ValidationItemType.Error, "App Builder Agent is not installed for this tenant."));
            return result;
        }
        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId > 0)
        {
            try { GenericAgentFileBL.EnsureRoot(key, companyId, AppBuilderEditorConstants.SkillKey); }
            catch { /* seed sync must not block opening editor agent */ }
        }
        TryStampCallerAfterEnsure(
            key, AppBuilderEditorConstants.SkillKey, userId, ai.DataSourceId,
            request.CallerSessionKey, request.CallerSkillKey, request.SessionKeyToStamp);
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> EnsureInstructionDesignerChat([FromBody] InstructionDesignerChatRequestDto request)
    {
        var result = new OperationCallResult<string>();
        var targetCode = (request?.TargetAgentCode ?? "").Trim();
        var draftId = (request?.ClientDraftId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(targetCode) && string.IsNullOrWhiteSpace(draftId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureInstructionDesignerChat",
                ValidationItemType.Error, "TargetAgentCode or ClientDraftId is required."));
            return result;
        }
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureInstructionDesignerChat",
                ValidationItemType.Error, "Sign in is required."));
            return result;
        }
        var userId = Convert.ToInt32(ai.UserId);
        var scope = !string.IsNullOrWhiteSpace(targetCode)
            ? targetCode
            : "new:" + draftId;
        var key = AgentInstructionDesignerConstants.MakeChatKey(userId, scope);
        if (!SessionBL.EnsureInstructionDesignerSession(key, userId, ai.DataSourceId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "EnsureInstructionDesignerChat",
                ValidationItemType.Error, "Agent Instruction Designer is not installed for this tenant."));
            return result;
        }
        result.Object = key;
        return result;
    }

    [HttpPost]
    public OperationCallResult<bool> ConfirmHostTool([FromBody] GenericAgentConfirmHostToolDto request)
    {
        var result = new OperationCallResult<bool>();
        if (string.IsNullOrWhiteSpace(request?.SessionId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmHostTool",
                ValidationItemType.Error, "SessionId is required."));
            return result;
        }
        result.Object = GenericAgentSessionStore.ConfirmHostTool(request.SessionId, request.ResultJson);
        return result;
    }

    [HttpPost]
    public OperationCallResult<bool> ConfirmAskUser([FromBody] GenericAgentConfirmAskUserDto request)
    {
        var result = new OperationCallResult<bool>();

        if (string.IsNullOrWhiteSpace(request?.SessionId))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmAskUser_NoSession",
                ValidationItemType.Error, "SessionId is required."));
            return result;
        }

        var response = new AgentAskUserResponse
        {
            Cancelled = request.Cancelled,
            Answers = request.Answers ?? new Dictionary<string, string>(),
            SelectedIds = request.SelectedIds ?? new List<string>(),
            FreeText = request.FreeText
        };

        AppClientIdentity? identity = null;
        if (ServerContext.Instance.CurrnetClientIdentity is AppClientIdentity ai)
            identity = ai;
        var userId = identity.HasValue && identity.Value.UserId != null
            ? Convert.ToInt32(identity.Value.UserId) : 0;
        var dsId = identity.HasValue ? identity.Value.DataSourceId : 0;
        var bind = GenericAgentSessionStore.TryGet(request.SessionId);
        var skillKey = !string.IsNullOrWhiteSpace(request.SkillKey)
            ? request.SkillKey.Trim()
            : bind?.SkillKey;
        var chatKey = !string.IsNullOrWhiteSpace(request.ChatSessionKey)
            ? request.ChatSessionKey.Trim()
            : bind?.ChatSessionKey;
        if (userId <= 0 && bind != null) userId = bind.UserId;
        if (dsId <= 0 && bind != null) dsId = bind.DataSourceId;

        if (userId > 0 && dsId > 0
            && !string.IsNullOrWhiteSpace(skillKey)
            && !string.IsNullOrWhiteSpace(chatKey))
        {
            try
            {
                var existing = SessionBL.LoadBySessionKey(chatKey, skillKey, userId, dsId);
                JObject pending = null;
                if (existing?.Messages != null)
                {
                    for (int i = existing.Messages.Count - 1; i >= 0; i--)
                    {
                        var row = existing.Messages[i];
                        if (row == null) continue;
                        pending = row["pendingAskUser"] as JObject ?? row["PendingAskUser"] as JObject;
                        if (pending != null) break;
                    }
                }
                // Prefer UI-computed summaries so Q&A still lands when pending snapshot is missing.
                var answerText = !string.IsNullOrWhiteSpace(request.AnswerSummary)
                    ? request.AnswerSummary.Trim()
                    : SessionBL.FormatAskUserAnswer(pending, response);
                var questionSummary = !string.IsNullOrWhiteSpace(request.QuestionSummary)
                    ? request.QuestionSummary.Trim()
                    : SessionBL.SummarizeAskUserQuestion(
                        pending?["Prompt"]?.ToString() ?? pending?["prompt"]?.ToString());
                SessionBL.PersistAskUserAnswer(skillKey, userId, dsId, chatKey, answerText, questionSummary);
            }
            catch { /* answer persist must not block the gate */ }
        }

        bool found = GenericAgentSessionStore.ConfirmAskUser(request.SessionId, response);

        if (!found)
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ConfirmAskUser_NoPending",
                ValidationItemType.Warning, "No pending ask_user confirmation found. It may have already resolved or timed out."));

        result.Object = found;
        return result;
    }

    // GET /webapi/GenericAgent/GetFixedSessionKey?skillKey=...
    [HttpGet]
    public OperationCallResult<string> GetFixedSessionKey(string skillKey)
    {
        var result = new OperationCallResult<string>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null || string.IsNullOrWhiteSpace(skillKey))
            return result;
        result.Object = SessionBL.MakeFixedKey(skillKey.Trim(), Convert.ToInt32(ai.UserId));
        return result;
    }

    // GET /webapi/GenericAgent/LoadSession?skillKey=...  (fixed test key)
    [HttpGet]
    public OperationCallResult<List<JObject>> LoadSession(string skillKey)
    {
        var result   = new OperationCallResult<List<JObject>>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null) return result;
        result.Object = SessionBL.LoadFixedSession(skillKey, Convert.ToInt32(ai.UserId));
        return result;
    }

    // GET /webapi/GenericAgent/LoadChat?skillKey=...&sessionKey=...
    [HttpGet]
    public OperationCallResult<GenericAgentSessionDetailDto> LoadChat(string skillKey, string sessionKey)
    {
        var result = new OperationCallResult<GenericAgentSessionDetailDto>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null) return result;
        var userId = Convert.ToInt32(ai.UserId);
        var detail = SessionBL.LoadBySessionKey(sessionKey, skillKey, userId, ai.DataSourceId);
        var staleRun = detail?.Messages?
            .Select(message => message?.Value<string>("runSessionId"))
            .FirstOrDefault(runId => !string.IsNullOrWhiteSpace(runId)
                && !GenericAgentSessionStore.Exists(runId));
        if (!string.IsNullOrWhiteSpace(staleRun))
        {
            SessionBL.ClearStaleRunState(skillKey, userId, ai.DataSourceId, sessionKey);
            detail = SessionBL.LoadBySessionKey(sessionKey, skillKey, userId, ai.DataSourceId);
        }
        result.Object = detail;
        return result;
    }

    // GET /webapi/GenericAgent/ListChats?skillKey=...
    [HttpGet]
    public OperationCallResult<List<GenericAgentSessionSummaryDto>> ListChats(string skillKey)
    {
        var result = new OperationCallResult<List<GenericAgentSessionSummaryDto>>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null) return result;
        result.Object = SessionBL.ListChats(skillKey, Convert.ToInt32(ai.UserId), dataSourceId: ai.DataSourceId);
        return result;
    }

    // POST /webapi/GenericAgent/CreateChat?skillKey=...
    [HttpPost]
    public OperationCallResult<GenericAgentSessionSummaryDto> CreateChat([FromQuery] string skillKey)
    {
        var result = new OperationCallResult<GenericAgentSessionSummaryDto>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "CreateChat_NoUser",
                ValidationItemType.Error, "User identity required."));
            return result;
        }

        var userId = Convert.ToInt32(ai.UserId);
        var key = SessionBL.CreateChat(skillKey, userId, ai.DataSourceId);
        if (string.IsNullOrWhiteSpace(key))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "CreateChat_Failed",
                ValidationItemType.Error, "Failed to create chat."));
            return result;
        }

        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId > 0)
        {
            try { GenericAgentFileBL.EnsureRoot(key, companyId, skillKey); }
            catch { /* ignore */ }
        }

        result.Object = new GenericAgentSessionSummaryDto
        {
            SessionKey = key,
            SkillKey   = skillKey,
            Title      = null,
            // DB insert uses GETUTCDATE(); return UTC so the React chat list shows browser local time.
            UpdatedAt  = DateTime.UtcNow,
            IsFixedTestSession = false
        };
        return result;
    }

    // POST /webapi/GenericAgent/ClearSession?skillKey=...&sessionKey=...
    // sessionKey omitted → wipe/delete the fixed test key SkillKey:UserId.
    [HttpPost]
    public IActionResult ClearSession([FromQuery] string skillKey, [FromQuery] string sessionKey = null)
    {
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is AppClientIdentity ai && ai.UserId != null)
        {
            var userId = Convert.ToInt32(ai.UserId);
            if (!string.IsNullOrWhiteSpace(sessionKey))
            {
                // Memory extraction needs the transcript, so capture it before it is wiped.
                var transcript = SessionBL.LoadBySessionKey(sessionKey, skillKey, userId, ai.DataSourceId)?.Messages;
                AgentMemoryJob.QueueExtractOnClear(ai, skillKey, userId, sessionKey, ai.DataSourceId, transcript);
                SessionBL.ClearBySessionKey(sessionKey, skillKey, userId, ai.DataSourceId);
            }
            else
                SessionBL.DeleteSession(skillKey, userId);
        }
        return Ok();
    }

    // POST /webapi/GenericAgent/DeleteChat?skillKey=...&sessionKey=...
    [HttpPost]
    public OperationCallResult<bool> DeleteChat([FromQuery] string skillKey, [FromQuery] string sessionKey)
    {
        var result = new OperationCallResult<bool>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null) return result;
        result.Object = SessionBL.DeleteBySessionKey(
            sessionKey, skillKey, Convert.ToInt32(ai.UserId), ai.DataSourceId);
        return result;
    }

    // POST /webapi/GenericAgent/RenameChat
    [HttpPost]
    public OperationCallResult<bool> RenameChat([FromBody] GenericAgentRenameChatDto request)
    {
        var result = new OperationCallResult<bool>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "RenameChat_NoUser",
                ValidationItemType.Error, "User identity required."));
            return result;
        }
        if (request == null || string.IsNullOrWhiteSpace(request.SkillKey) || string.IsNullOrWhiteSpace(request.SessionKey))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "RenameChat_BadRequest",
                ValidationItemType.Error, "SkillKey and SessionKey are required."));
            return result;
        }
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "RenameChat_NoTitle",
                ValidationItemType.Error, "Title is required."));
            return result;
        }
        result.Object = SessionBL.Rename(
            request.SessionKey, request.SkillKey, Convert.ToInt32(ai.UserId), request.Title);
        return result;
    }

    // ── Agent Files APIs ──────────────────────────────────────────────────────

    [HttpPost]
    public OperationCallResult<bool> SetSavedSkill([FromBody] GenericAgentSavedSkillDto request)
    {
        var result = new OperationCallResult<bool>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "SetSavedSkill_NoUser",
                ValidationItemType.Error, "User identity required."));
            return result;
        }
        if (request == null
            || string.IsNullOrWhiteSpace(request.SkillKey)
            || string.IsNullOrWhiteSpace(request.SessionKey)
            || request.SkillId <= 0)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "SetSavedSkill_BadRequest",
                ValidationItemType.Error, "SkillKey, SessionKey, and SkillId are required."));
            return result;
        }

        request.SavedAt = request.SavedAt == default ? DateTime.UtcNow : request.SavedAt;
        result.Object = SessionBL.SetSavedSkill(
            request.SessionKey,
            request.SkillKey,
            Convert.ToInt32(ai.UserId),
            ai.DataSourceId,
            request);
        return result;
    }

    private bool TryFilesIdentity(out AppClientIdentity ai, out int companyId, out OperationCallResult<object> err)
    {
        ai = default;
        companyId = 0;
        err = null;
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity a)
        {
            err = new OperationCallResult<object>();
            err.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_NoUser",
                ValidationItemType.Error, "User identity required."));
            return false;
        }
        ai = a;
        companyId = a.CurrentWorkingCompanyId != null ? Convert.ToInt32(a.CurrentWorkingCompanyId) : 0;
        if (companyId <= 0)
        {
            err = new OperationCallResult<object>();
            err.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_NoCompany",
                ValidationItemType.Error, "Company id required."));
            return false;
        }
        return true;
    }

    private static bool IsDefaultSourceScope(string scope) =>
        string.Equals(scope, "defaultSource", StringComparison.OrdinalIgnoreCase);

    private bool AuthorizeAgentFiles(string skillKey, string sessionKey, string scope, int userId, OperationCallResult<object> result)
    {
        if (IsDefaultSourceScope(scope))
        {
            if (string.IsNullOrWhiteSpace(skillKey))
            {
                result.ValidationResult.Items.Add(new ValidationItem(
                    typeof(SharedAgentController), "Files_NoSkill",
                    ValidationItemType.Error, "skillKey is required."));
                return false;
            }
            return true;
        }
        return AssertChatOwned(skillKey, sessionKey, userId, result);
    }

    private bool AssertChatOwned(string skillKey, string sessionKey, int userId, OperationCallResult<object> result)
    {
        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_NoSession",
                ValidationItemType.Error, "sessionKey is required."));
            return false;
        }
        if (SessionBL.IsFixedKey(sessionKey, skillKey, userId)) return true;
        if (SessionBL.LoadBySessionKey(sessionKey, skillKey, userId) != null) return true;
        result.ValidationResult.Items.Add(new ValidationItem(
            typeof(SharedAgentController), "Files_BadChat",
            ValidationItemType.Error, "Chat session not found."));
        return false;
    }

    [HttpGet]
    public OperationCallResult<List<GenericAgentFileDto>> ListAgentFiles(
        [FromQuery] string skillKey, [FromQuery] string sessionKey, [FromQuery] string path = null,
        [FromQuery] string scope = null)
    {
        var result = new OperationCallResult<List<GenericAgentFileDto>>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, sessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            result.Object = IsDefaultSourceScope(scope)
                ? GenericAgentFileBL.ListDefaultSource(skillKey, path, companyId)
                : GenericAgentFileBL.List(sessionKey, path, companyId, skillKey);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_List",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpGet]
    public OperationCallResult<GenericAgentFileContentDto> ReadAgentFile(
        [FromQuery] string skillKey, [FromQuery] string sessionKey, [FromQuery] string path,
        [FromQuery] string scope = null)
    {
        var result = new OperationCallResult<GenericAgentFileContentDto>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, sessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            result.Object = IsDefaultSourceScope(scope)
                ? GenericAgentFileBL.ReadDefaultSourceText(skillKey, path, companyId)
                : GenericAgentFileBL.ReadText(sessionKey, path, companyId);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_Read",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    /// <summary>
    /// Serves interactive Result HTML (Wijmo CDN page) for iframe src.
    /// Prefer token URL so the document origin is the API host (Wijmo license + filter popups).
    /// </summary>
    [HttpGet]
    public IActionResult AgentUiInteractiveHtml(
        [FromQuery] string skillKey,
        [FromQuery] string sessionKey,
        [FromQuery] string path,
        [FromQuery] string token = null)
    {
        // Optional token path (print-like): reusable within TTL
        if (!string.IsNullOrWhiteSpace(token))
        {
            var tokenSvc = HttpContext.RequestServices.GetService<AppAI.Web.Services.AgentUiRenderTokenService>();
            if (tokenSvc != null && tokenSvc.TryGet(token, out var payload) && !string.IsNullOrEmpty(payload?.Html))
                return Content(payload.Html, "text/html; charset=utf-8");
            return NotFound("Interactive render token expired or invalid.");
        }

        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
            return Unauthorized(err?.ValidationResult?.Items?.FirstOrDefault()?.Message ?? "Unauthorized");

        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, sessionKey, null, Convert.ToInt32(ai.UserId), boxed))
            return Forbid();

        try
        {
            var file = GenericAgentFileBL.ReadText(sessionKey, path, companyId);
            if (file == null || string.IsNullOrEmpty(file.Content))
                return NotFound("Interactive HTML not found.");
            return Content(file.Content, "text/html; charset=utf-8");
        }
        catch (Exception ex)
        {
            return BadRequest(ex.Message);
        }
    }

    public class IssueAgentUiHtmlTokenRequest
    {
        public string Html { get; set; }
        public string RenderId { get; set; }
        public string SessionKey { get; set; }
    }

    /// <summary>
    /// Mint a short-lived token for Result iframe src= (avoids about:srcdoc / blob license issues).
    /// </summary>
    [HttpPost]
    public OperationCallResult<object> IssueAgentUiHtmlToken([FromBody] IssueAgentUiHtmlTokenRequest body)
    {
        var result = new OperationCallResult<object>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        if (body == null || string.IsNullOrWhiteSpace(body.Html))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "IssueAgentUiHtmlToken",
                ValidationItemType.Error, "Html is required."));
            return result;
        }
        var tokenSvc = HttpContext.RequestServices.GetService<AppAI.Web.Services.AgentUiRenderTokenService>();
        if (tokenSvc == null)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "IssueAgentUiHtmlToken",
                ValidationItemType.Error, "Token service unavailable."));
            return result;
        }
        var token = tokenSvc.Issue(new AppAI.Web.Services.AgentUiRenderTokenPayload
        {
            Html = body.Html,
            RenderId = body.RenderId,
            SessionKey = body.SessionKey,
            CompanyId = companyId,
            UserId = Convert.ToInt32(ai.UserId)
        });
        var url = Url.Action(nameof(AgentUiInteractiveHtml), "GenericAgent", new { token })
                  ?? $"/webapi/GenericAgent/AgentUiInteractiveHtml?token={Uri.EscapeDataString(token)}";
        // Absolute for iframe when SPA is on another port
        if (url.StartsWith("/"))
        {
            var req = HttpContext.Request;
            url = $"{req.Scheme}://{req.Host}{url}";
        }
        result.Object = new { Token = token, HtmlUrl = url };
        return result;
    }

    [HttpPost]
    public OperationCallResult<string> WriteAgentFile(
        [FromQuery] string skillKey,
        [FromQuery] string scope,
        [FromBody] GenericAgentFilePathDto body)
    {
        var result = new OperationCallResult<string>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, body?.SessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            result.Object = IsDefaultSourceScope(scope)
                ? GenericAgentFileBL.WriteDefaultSourceText(skillKey, body.RelativePath, body.Content, companyId)
                : GenericAgentFileBL.WriteText(body.SessionKey, body.RelativePath, body.Content, companyId);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_Write",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpPost]
    public OperationCallResult<bool> MkdirAgentFile(
        [FromQuery] string skillKey,
        [FromQuery] string scope,
        [FromBody] GenericAgentFilePathDto body)
    {
        var result = new OperationCallResult<bool>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, body?.SessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            if (IsDefaultSourceScope(scope))
                GenericAgentFileBL.MkdirDefaultSource(skillKey, body.RelativePath, companyId);
            else
                GenericAgentFileBL.Mkdir(body.SessionKey, body.RelativePath, companyId);
            result.Object = true;
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_Mkdir",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpPost]
    public OperationCallResult<bool> RenameAgentFile(
        [FromQuery] string skillKey,
        [FromQuery] string scope,
        [FromBody] GenericAgentFilePathDto body)
    {
        var result = new OperationCallResult<bool>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, body?.SessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            if (IsDefaultSourceScope(scope))
                GenericAgentFileBL.RenameDefaultSource(skillKey, body.RelativePath, body.NewPath, companyId);
            else
                GenericAgentFileBL.Rename(body.SessionKey, body.RelativePath, body.NewPath, companyId);
            result.Object = true;
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_Rename",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpPost]
    public OperationCallResult<bool> DeleteAgentFile(
        [FromQuery] string skillKey,
        [FromQuery] string scope,
        [FromBody] GenericAgentFilePathDto body)
    {
        var result = new OperationCallResult<bool>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, body?.SessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            if (IsDefaultSourceScope(scope))
                GenericAgentFileBL.DeleteDefaultSource(skillKey, body.RelativePath, companyId);
            else
                GenericAgentFileBL.Delete(body.SessionKey, body.RelativePath, companyId);
            result.Object = true;
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_Delete",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    /// <summary>
    /// Upsert optional file description into Default Source .agent-file-catalog.json (max 4000 chars).
    /// Empty description removes the catalog entry. Chat scope is not editable (copied with New Chat).
    /// </summary>
    [HttpPost]
    public OperationCallResult<bool> SetAgentFileDescription(
        [FromQuery] string skillKey,
        [FromQuery] string scope,
        [FromBody] GenericAgentFileDescriptionDto body)
    {
        var result = new OperationCallResult<bool>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        if (!IsDefaultSourceScope(scope))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_DescScope",
                ValidationItemType.Error, "Descriptions can only be edited on Default Source Files."));
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, null, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            GenericAgentFileCatalogBL.SetDescription(skillKey, body?.RelativePath, body?.Description, companyId);
            result.Object = true;
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_SetDescription",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpPost]
    public async Task<OperationCallResult<string>> UploadAgentFile(
        [FromQuery] string skillKey,
        [FromQuery] string sessionKey,
        [FromQuery] string path,
        [FromQuery] string scope,
        IFormFile file)
    {
        var result = new OperationCallResult<string>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, sessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        if (file == null || file.Length == 0)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_UploadEmpty",
                ValidationItemType.Error, "File is required."));
            return result;
        }
        try
        {
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var dest = string.IsNullOrWhiteSpace(path) ? file.FileName : path.Replace('\\', '/').Trim();
            var fileName = Path.GetFileName(file.FileName) ?? file.FileName;
            var destName = Path.GetFileName(dest);
            var rel = string.Equals(destName, fileName, StringComparison.OrdinalIgnoreCase)
                ? dest
                : (string.IsNullOrWhiteSpace(path) ? fileName : dest.TrimEnd('/') + "/" + fileName);
            result.Object = IsDefaultSourceScope(scope)
                ? GenericAgentFileBL.WriteDefaultSourceBytes(skillKey, rel, ms.ToArray(), companyId)
                : GenericAgentFileBL.WriteBytes(sessionKey, rel, ms.ToArray(), companyId);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_Upload",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    /// <summary>
    /// Result panel Export / Print-as-PDF. Uses session AI polish + AgentDocumentPlugin GENERATE.
    /// </summary>
    [HttpPost]
    public async Task<OperationCallResult<GenericAgentExportResultDto>> ExportResult(
        [FromBody] GenericAgentExportResultRequestDto body)
    {
        var result = new OperationCallResult<GenericAgentExportResultDto>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AssertChatOwned(body?.SkillKey, body?.SessionKey, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }

        var format = (body.Format ?? "pdf").Trim().ToLowerInvariant().TrimStart('.');
        var ext = format switch
        {
            "pdf" => ".pdf",
            "docx" or "word" => ".docx",
            "pptx" or "ppt" => ".pptx",
            "html" or "htm" => ".html",
            "xlsx" or "excel" => ".xlsx",
            "csv" => ".csv",
            _ => ".pdf"
        };
        var layout = string.IsNullOrWhiteSpace(body.Layout) ? "cards" : body.Layout.Trim().ToLowerInvariant();
        if (layout == "card") layout = "cards";
        if (layout == "kpi_dashboard") layout = "kpi";

        var dataset = body.DatasetName?.Trim();
        // SpecJson from Result chrome often carries dataset_name when body omits it.
        if (string.IsNullOrWhiteSpace(dataset) && !string.IsNullOrWhiteSpace(body.SpecJson))
        {
            try
            {
                var root = JObject.Parse(body.SpecJson);
                dataset = (root["dataset_name"] ?? root["datasetName"] ?? root["DatasetName"])?.ToString()?.Trim();
            }
            catch { /* ignore */ }
        }
        if (string.IsNullOrWhiteSpace(dataset))
            dataset = App.BL.AIAgent.GenericAgent.DataAnalyze.AgentDataAnalyzeCacheBL
                .Latest(body.SessionKey.Trim())?.Name;

        var context = new APP.Framework.Plugin.AgentToolContext
        {
            ConnectionString = ai.CurrentUserDbConnectionString ?? "",
            DatabaseName = ai.CurrentUserDataBaseName ?? "",
            SessionId = Guid.NewGuid().ToString("N"),
            UserSessionId = ai.SessionId?.ToString() ?? "",
            SkillKey = body.SkillKey?.Trim() ?? "",
            UserId = Convert.ToInt32(ai.UserId),
            CompanyId = companyId,
            ChatSessionKey = body.SessionKey.Trim(),
            LoginUserType = ai.CurrentLoginUserType,
            // Result chrome export after a confirmed render — skip ask_user gate for kpi/dashboard.
            IsDeterministic = true
        };

        try
        {
            var plugin = new App.BL.AIAgent.GenericAgent.Plugins.AgentDocumentPlugin();
            var path = "output/result_export";
            var ct = HttpContext?.RequestAborted ?? CancellationToken.None;
            var cpr = body.CardsPerRow > 0 ? body.CardsPerRow : 0;
            var cr = body.CardRows > 0 ? body.CardRows : 0;
            var pageGrid = string.IsNullOrWhiteSpace(body.PageGrid) ? null : body.PageGrid.Trim();
            // Prefer pageGrid when set (e.g. "2x2"); else cardsPerRow/cardRows from Result chrome / render.
            if (string.IsNullOrEmpty(pageGrid) && cpr > 0 && cr > 0)
                pageGrid = cpr + "x" + cr;
            var specJson = string.IsNullOrWhiteSpace(body.SpecJson) ? null : body.SpecJson.Trim();
            // Drop painted HTML from SpecJson if a fat client still sent cardsHtml/kpiHtml.
            specJson = StripHeavyUiFromExportSpecJson(specJson);
            // Restored Result carries DataJson; session analyze cache is empty after reopen.
            var recordsJson = string.IsNullOrWhiteSpace(body.RecordsJson) ? null : body.RecordsJson.Trim();
            // Prefer chrome/polish title, else SpecJson, else dataset name (not the placeholder "Result").
            var title = App.BL.AIAgent.GenericAgent.Plugins.AgentDocumentPlugin
                .ResolveExportTitle(body.Title, dataset, specJson);
            string json = ext switch
            {
                ".pdf" => await plugin.ExportPdf(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false),
                ".docx" => await plugin.ExportDocx(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false),
                ".pptx" => await plugin.ExportPptx(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false),
                ".html" => await plugin.ExportHtml(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false),
                ".xlsx" => await plugin.ExportExcel(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false),
                ".csv" => await plugin.ExportCsv(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false),
                _ => await plugin.ExportPdf(context, ct, path, null, null, dataset, layout, recordsJson, false, cpr, cr, 0, pageGrid, 0, specJson, title).ConfigureAwait(false)
            };

            var obj = JObject.Parse(json);
            if (obj["ok"]?.Value<bool>() == true && obj["relativePath"] != null)
            {
                result.Object = new GenericAgentExportResultDto { Path = obj["relativePath"].ToString() };
            }
            else
            {
                result.Object = new GenericAgentExportResultDto
                {
                    Error = obj["error"]?.ToString() ?? obj["message"]?.ToString() ?? "Export failed."
                };
            }
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "ExportResult",
                ValidationItemType.Error, ex.Message));
            result.Object = new GenericAgentExportResultDto { Error = ex.Message };
        }
        return result;
    }

    /// <summary>
    /// Result SpecJson often embeds full cardsHtml/kpiHtml. Export only needs polishedSpec + grid hints.
    /// </summary>
    private static string StripHeavyUiFromExportSpecJson(string specJson)
    {
        if (string.IsNullOrWhiteSpace(specJson)) return specJson;
        try
        {
            var obj = JObject.Parse(specJson);
            foreach (var key in new[]
                     {
                         "cardsHtml", "CardsHtml", "kpiHtml", "KpiHtml",
                         "chartHostHtml", "ChartHostHtml", "gridHostHtml", "GridHostHtml"
                     })
                obj.Remove(key);
            return obj.ToString(Newtonsoft.Json.Formatting.None);
        }
        catch
        {
            return specJson;
        }
    }

    [HttpGet]
    public IActionResult DownloadAgentFile(
        [FromQuery] string skillKey, [FromQuery] string sessionKey, [FromQuery] string path,
        [FromQuery] string scope = null)
    {
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai || ai.UserId == null)
            return Unauthorized();
        var companyId = ai.CurrentWorkingCompanyId != null ? Convert.ToInt32(ai.CurrentWorkingCompanyId) : 0;
        if (companyId <= 0) return BadRequest("Company id required.");
        var boxed = new OperationCallResult<object>();
        if (!AuthorizeAgentFiles(skillKey, sessionKey, scope, Convert.ToInt32(ai.UserId), boxed))
            return NotFound();
        try
        {
            var bytes = IsDefaultSourceScope(scope)
                ? GenericAgentFileBL.ReadDefaultSourceBytes(skillKey, path, companyId)
                : GenericAgentFileBL.ReadBytes(sessionKey, path, companyId);
            var name = Path.GetFileName(path) ?? "file";
            return File(bytes, "application/octet-stream", name);
        }
        catch
        {
            return NotFound();
        }
    }

    [HttpPost]
    public OperationCallResult<int> RestoreDefaultSourceFiles(
        [FromQuery] string skillKey, [FromQuery] string sessionKey)
    {
        var result = new OperationCallResult<int>();
        if (!TryFilesIdentity(out var ai, out var companyId, out var err))
        {
            result.ValidationResult = err.ValidationResult;
            return result;
        }
        var boxed = new OperationCallResult<object>();
        if (!AssertChatOwned(skillKey, sessionKey, Convert.ToInt32(ai.UserId), boxed))
        {
            result.ValidationResult = boxed.ValidationResult;
            return result;
        }
        try
        {
            GenericAgentFileBL.EnsureRoot(sessionKey, companyId, skillKey);
            result.Object = GenericAgentFileBL.CopyDefaultSourceToChat(skillKey, sessionKey, companyId, overwrite: true);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "Files_RestoreDefault",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpGet]
    public OperationCallResult<List<ActiveAgentDto>> GetActiveAgents()
    {
        var result   = new OperationCallResult<List<ActiveAgentDto>>();
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity ai) return result;

        var agents = ai.DataSourceId > 0
            ? SkillSetBL.GetAll(ai.DataSourceId)
            : SkillSetBL.GetAll();

        result.Object = agents
            .Where(a => a != null
                && !GeneralAgentConstants.IsGeneralAgentKey(a.SkillKey)
                && !FormAgentConstants.IsFormAgentKey(a.SkillKey)
                && !FormConfigConstants.IsFormConfigKey(a.SkillKey)
                && !AgentInstructionDesignerConstants.IsDesignerKey(a.SkillKey))
            .Select(a => new ActiveAgentDto
        {
            SkillKey  = a.SkillKey,
            AgentName = string.IsNullOrWhiteSpace(a.DisplayName) ? a.SkillKey : a.DisplayName
        }).ToList();
        return result;
    }

    [HttpPost]
    public async Task<OperationCallResult<UniversalSkillDraft>> DraftUniversalSkill(
        [FromBody] UniversalChatRefRequest request,
        CancellationToken ct)
    {
        var result = new OperationCallResult<UniversalSkillDraft>();
        if (!TryRequireUniversalChat(request?.SkillKey, request?.SessionKey, out var ai, out var error))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "DraftUniversalSkill",
                ValidationItemType.Error, error));
            return result;
        }
        try
        {
            result.Object = await UniversalAgentWorkflowBL.DraftSkillAsync(ai, request.SessionKey.Trim(), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "DraftUniversalSkill",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpPost]
    public OperationCallResult<UniversalSkillSaveResult> SaveUniversalSkill(
        [FromBody] UniversalSkillSaveRequest request)
    {
        var result = new OperationCallResult<UniversalSkillSaveResult>();
        if (!TryRequireUniversalChat(request?.SkillKey, request?.SessionKey, out var ai, out var error))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "SaveUniversalSkill",
                ValidationItemType.Error, error));
            return result;
        }
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.SkillContent))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "SaveUniversalSkill",
                ValidationItemType.Error, "Name and skill instructions are required."));
            return result;
        }
        try
        {
            result.Object = UniversalAgentWorkflowBL.SaveSkill(
                ai,
                request.SessionKey.Trim(),
                request.Name,
                request.Description,
                request.SkillContent,
                request.OverwriteExisting,
                request.SkillId);
            if (result.Object != null && result.Object.SkillId > 0)
            {
                SessionBL.SetSavedSkill(
                    request.SessionKey.Trim(),
                    request.SkillKey.Trim(),
                    Convert.ToInt32(ai.UserId),
                    ai.DataSourceId,
                    new GenericAgentSavedSkillDto
                    {
                        SkillKey = request.SkillKey.Trim(),
                        SessionKey = request.SessionKey.Trim(),
                        SkillId = result.Object.SkillId,
                        SkillName = result.Object.Name,
                        SavedAt = DateTime.UtcNow
                    });
            }
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "SaveUniversalSkill",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpPost]
    public async Task<OperationCallResult<UniversalHandoffResult>> CreateSpecialistHandoff(
        [FromBody] UniversalHandoffRequest request,
        CancellationToken ct)
    {
        var result = new OperationCallResult<UniversalHandoffResult>();
        // General → Specialist and Specialist → Specialist (new app tab).
        if (!TryRequireAgentChatForHandoff(request?.SkillKey, request?.SessionKey, out var ai, out var error))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "CreateSpecialistHandoff",
                ValidationItemType.Error, error));
            return result;
        }
        if (string.IsNullOrWhiteSpace(request.TargetSkillKey))
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "CreateSpecialistHandoff",
                ValidationItemType.Error, "Target Specialist is required."));
            return result;
        }
        try
        {
            result.Object = await UniversalAgentWorkflowBL.CreateHandoffAsync(
                ai,
                request.SessionKey.Trim(),
                request.TargetSkillKey,
                request.Reason,
                ct,
                request.SkillKey?.Trim(),
                request.ReturnToCaller,
                request.TargetSessionKey?.Trim()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(
                typeof(SharedAgentController), "CreateSpecialistHandoff",
                ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    private bool TryRequireUniversalChat(
        string skillKey,
        string sessionKey,
        out AppClientIdentity ai,
        out string error)
    {
        if (!TryRequireAgentChatForHandoff(skillKey, sessionKey, out ai, out error))
            return false;
        if (!GeneralAgentConstants.IsGeneralAgentKey(skillKey))
        {
            error = "This action is only available on General Agent.";
            return false;
        }
        return true;
    }

    /// <summary>Any owned chat (General or Specialist) may create a Specialist hand-off tab.</summary>
    private bool TryRequireAgentChatForHandoff(
        string skillKey,
        string sessionKey,
        out AppClientIdentity ai,
        out string error)
    {
        ai = default;
        error = "";
        var identity = ServerContext.Instance.CurrnetClientIdentity;
        if (identity is not AppClientIdentity current || current.UserId == null)
        {
            error = "User identity required.";
            return false;
        }
        ai = current;
        if (string.IsNullOrWhiteSpace(skillKey))
        {
            error = "SkillKey is required.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(sessionKey))
        {
            error = "Chat session is required.";
            return false;
        }
        var userId = Convert.ToInt32(current.UserId);
        var dsId = current.DataSourceId > 0
            ? current.DataSourceId
            : (App.BL.AppMgr.AiSkill.AppAISkillBL.GetDefaultDataSourceId() ?? 0);
        if (dsId <= 0)
        {
            error = "Data source is not available.";
            return false;
        }
        var key = skillKey.Trim();
        if (GeneralAgentConstants.IsGeneralAgentKey(key))
            key = GeneralAgentConstants.SkillKey;
        if (SessionBL.LoadBySessionKey(sessionKey.Trim(), key, userId, dsId) == null)
        {
            error = "Chat session was not found.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Cross-agent editor open: stamp caller on the target Ensure*Chat session so returnToCaller works.
    /// </summary>
    private static void TryStampCallerAfterEnsure(
        string ensuredKey,
        string targetSkillKey,
        int userId,
        int dataSourceId,
        string callerSessionKey,
        string callerSkillKey,
        string sessionKeyToStamp,
        string seedHint = null)
    {
        var callerSession = (callerSessionKey ?? "").Trim();
        if (string.IsNullOrWhiteSpace(callerSession))
            return;
        try
        {
            var stampKey = (sessionKeyToStamp ?? "").Trim();
            if (string.IsNullOrWhiteSpace(stampKey))
                stampKey = ensuredKey;
            SpecialistHandoffPlugin.StampChatOpenedFromCaller(
                stampKey,
                targetSkillKey,
                userId,
                dataSourceId,
                callerSession,
                callerSkillKey,
                seedHint);
        }
        catch
        {
            /* stamp must not block opening Configurator */
        }
    }
}

public class ActiveAgentDto
{
    public string SkillKey  { get; set; }
    public string AgentName { get; set; }
}

public class UniversalChatRefRequest
{
    public string SkillKey { get; set; }
    public string SessionKey { get; set; }
}

public class UniversalSkillSaveRequest
{
    public string SkillKey { get; set; }
    public string SessionKey { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public string SkillContent { get; set; }
    /// <summary>When set, update this skill (including a renamed name) instead of matching by name.</summary>
    public int SkillId { get; set; }
    /// <summary>When true, replace an existing AppAISkill with the same name (case-insensitive).</summary>
    public bool OverwriteExisting { get; set; }
}

public class UniversalHandoffRequest
{
    public string SkillKey { get; set; }
    public string SessionKey { get; set; }
    public string TargetSkillKey { get; set; }
    public string Reason { get; set; }
    /// <summary>When true, resume the existing caller chat (branch return) instead of creating a new Specialist.</summary>
    public bool ReturnToCaller { get; set; }
    /// <summary>Existing caller session key when ReturnToCaller is true.</summary>
    public string TargetSessionKey { get; set; }
}
