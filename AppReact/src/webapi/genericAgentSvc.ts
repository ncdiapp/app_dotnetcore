import { endpoints } from './endpoints';
import { getHeaders } from '../helper/apiServiceHelper';

export interface GenericAgentRunDto {
    SkillKey: string;
    UserMessage: string;
    SessionId?: string;
    /** Stable AppGenericAgentSession.SessionKey. Omit for fixed test key SkillKey:UserId. */
    ChatSessionKey?: string;
    Messages?: Array<{
        role: string;
        content: unknown;
        toolSteps?: Array<{ toolName: string; label?: string; args?: string; result?: string; isSuccess?: boolean; durationMs?: number }>;
        dataRenders?: DataRenderEvent[];
    }>;
    /** Open form snapshot. Injected into this turn only. */
    HostContextJson?: string;
}

export interface GenericAgentStartResult {
    SessionId: string;
    ChatSessionKey?: string;
    IsStarted: boolean;
}

export interface GenericAgentChatSummary {
    SessionKey: string;
    SkillKey: string;
    Title?: string | null;
    UpdatedAt: string;
    IsFixedTestSession: boolean;
}

export interface GenericAgentSavedSkill {
    SkillKey?: string;
    SessionKey?: string;
    SkillId: number;
    SkillName?: string | null;
    SavedAt?: string;
}

export interface UniversalSkillDraft {
    Name: string;
    Description: string;
    SkillContent: string;
}

export interface UniversalSkillSaveResult {
    SkillId: number;
    Name: string;
    Overwritten?: boolean;
}

export interface UniversalHandoffResult {
    TargetSkillKey: string;
    TargetSessionKey: string;
    TargetName: string;
    Summary: string;
    ReturnToCaller?: boolean;
    /** Backend sets true on Return so the Workflow dock must auto-continue (no typed CONTINUE). */
    PlatformContinuePending?: boolean;
    WorkflowTransactionId?: number;
    AgentPlanCurrentStepIndex?: number | null;
    NextAction?: string;
}

function firstValidationMessage(data: { ValidationResult?: { Items?: Array<{ Message?: string }> } } | null): string {
    const items = data?.ValidationResult?.Items;
    if (!Array.isArray(items)) return '';
    return items.map(i => (i?.Message || '').trim()).find(Boolean) || '';
}

export function genericAgentChatTitle(item?: { Title?: string | null } | null): string {
    const text = (item?.Title || '').trim();
    return text || 'New Chat';
}

export interface GenericAgentFile {
    RelativePath: string;
    SizeBytes: number;
    UpdatedAt: string;
    IsDirectory: boolean;
    /** Optional registered description from Default Source catalog. */
    Description?: string | null;
}

export interface AskUserField {
    Name: string;
    Label?: string;
    Required?: boolean;
    /** text (default) | select (dropdown) | radio — select/radio use Options */
    Type?: string;
    Options?: LookupItemDto[];
}

/** Matches APP.Components.Dto.LookupItemDto (Id + Display). */
export interface LookupItemDto {
    Id: string | number;
    Display?: string;
}

export interface AskUserEvent {
    Prompt: string;
    Mode: string;
    /** radio | button_group | dropdown — button_group one-click; dropdown = HTML select + Submit */
    Ui?: string;
    /** vertical (default) | horizontal — button_group layout */
    Layout?: string;
    Fields?: AskUserField[];
    Options?: LookupItemDto[];
    ContextKey?: string;
}

/** Non-blocking Result panel (legacy data_render fields + ui_render HTML). */
export interface DataRenderEvent {
    RenderId: string;
    Ui: string;
    Title?: string | null;
    DataJson?: string | null;
    ColumnsJson?: string | null;
    ChartConfigJson?: string | null;
    ActionsJson?: string | null;
    MetaJson?: string | null;
    BlocksJson?: string | null;
    RowCount?: number;
    Truncated?: boolean;
    Timestamp?: string;
    /** ui_render: NoneInteractive | Interactive */
    Mode?: string | null;
    /** ui_render: form | table | cards */
    Layout?: string | null;
    /** C#-merged HTML for Result iframe */
    Html?: string | null;
    /** Session-relative path when HTML was spilled to disk */
    HtmlPath?: string | null;
    /** Interactive Wijmo page URL (legacy CDN iframe). Prefer DataJson+SpecJson. */
    HtmlUrl?: string | null;
    /** Interactive dashboard spec (kpis/chart) for React Wijmo host */
    SpecJson?: string | null;
}

export interface UiRenderEvent {
    RenderId: string;
    Mode?: string | null;
    Layout?: string | null;
    Title?: string | null;
    Html?: string | null;
    HtmlPath?: string | null;
    HtmlUrl?: string | null;
    DataJson?: string | null;
    SpecJson?: string | null;
    /** AI polish column defs (field/header/dataType). */
    ColumnsJson?: string | null;
    ActionsJson?: string | null;
    RowCount?: number;
    Truncated?: boolean;
    Timestamp?: string;
}

export function uiRenderToDataRender(evt: UiRenderEvent): DataRenderEvent {
    const layout = (evt.Layout || '').toLowerCase();
    // SpecJson for cards/page carries { cardsPerRow } — adapters read cardsPerRow from MetaJson.
    const metaJson = (layout === 'cards' || layout === 'page') && evt.SpecJson ? evt.SpecJson : undefined;
    const ui = layout === 'cards' ? 'card'
        : layout === 'form' ? 'form'
        : layout === 'page' ? 'page'
        : layout === 'dashboard' || layout === 'kpi' || layout === 'chart' ? 'kpi_dashboard'
        : 'grid';
    return {
        RenderId: evt.RenderId,
        Ui: ui,
        Title: evt.Title,
        RowCount: evt.RowCount,
        Truncated: evt.Truncated,
        ActionsJson: evt.ActionsJson,
        Timestamp: evt.Timestamp,
        Mode: evt.Mode,
        Layout: evt.Layout,
        Html: evt.Html,
        HtmlPath: evt.HtmlPath,
        HtmlUrl: evt.HtmlUrl,
        DataJson: evt.DataJson,
        SpecJson: evt.SpecJson,
        ColumnsJson: evt.ColumnsJson ?? (evt as { columnsJson?: string }).columnsJson ?? null,
        MetaJson: metaJson,
    };
}

/** Interactive table/cards → React (app Wijmo grid / TemplateContent cards LAYOUT). HtmlPath = export twin. */
export function isInteractiveTabular(event: DataRenderEvent | null | undefined): boolean {
    if (!event) return false;
    if (!/^interactive$/i.test(String(event.Mode || ''))) return false;
    if (!event.DataJson) return false;
    const layout = String(event.Layout || '').toLowerCase();
    const ui = String(event.Ui || '').toLowerCase();
    return layout === 'table' || layout === 'cards' || ui === 'grid' || ui === 'card';
}

/** Interactive page → React stack (Wijmo grid + TemplateContent cards). HtmlPath = export twin. */
export function isInteractivePage(event: DataRenderEvent | null | undefined): boolean {
    if (!event) return false;
    if (!/^interactive$/i.test(String(event.Mode || ''))) return false;
    if (!event.DataJson) return false;
    const layout = String(event.Layout || '').toLowerCase();
    const ui = String(event.Ui || '').toLowerCase();
    return layout === 'page' || ui === 'page';
}

export function parsePageViews(specJson?: string | null): {
    views: Array<'table' | 'cards'>;
    cardsPerRow: number;
    title?: string;
    sectionTitles?: { table?: string; cards?: string; grid?: string; card?: string };
} {
    try {
        const o = specJson
            ? JSON.parse(specJson) as {
                views?: string[];
                Views?: string[];
                cardsPerRow?: number;
                title?: string;
                sectionTitles?: { table?: string; cards?: string; grid?: string; card?: string };
                SectionTitles?: { table?: string; cards?: string; grid?: string; card?: string };
            }
            : {};
        const raw = o.views ?? o.Views ?? ['table', 'cards'];
        const views = (Array.isArray(raw) ? raw : [])
            .map(v => String(v || '').toLowerCase())
            .map(v => (v === 'grid' || v === 'table' ? 'table' : v === 'card' || v === 'cards' ? 'cards' : null))
            .filter((v): v is 'table' | 'cards' => v != null);
        const cardsPerRow = typeof o.cardsPerRow === 'number' && o.cardsPerRow > 0 ? Math.min(6, o.cardsPerRow) : 3;
        const sectionTitles = o.sectionTitles ?? o.SectionTitles;
        return { views: views.length ? views : ['table', 'cards'], cardsPerRow, title: o.title, sectionTitles };
    } catch {
        return { views: ['table', 'cards'], cardsPerRow: 3 };
    }
}

export interface ConfirmAskUserDto {
    SessionId: string;
    Cancelled: boolean;
    Answers?: Record<string, string>;
    SelectedIds?: string[];
    FreeText?: string;
    SkillKey?: string;
    ChatSessionKey?: string;
    /** UI-computed question title — persisted even if server pending snapshot is missing. */
    QuestionSummary?: string;
    /** UI-computed answer text — persisted with askUserAnswer marker. */
    AnswerSummary?: string;
}

/** In-memory UI state so Agent Chat survives App-tab remount without restarting. */
export interface GenericAgentChatUiSnapshot {
    skillKey: string;
    chatSessionKey?: string | null;
    messages: Array<{
        role: 'user' | 'assistant';
        content: string;
        isStreaming?: boolean;
        toolSteps?: Array<{
            toolName: string;
            label?: string;
            args?: string;
            result?: string;
            isSuccess: boolean;
            durationMs?: number;
        }>;
        dataRenders?: DataRenderEvent[];
    }>;
    turnActivities: Array<{
        turnIndex: number;
        steps: Array<{
            toolName: string;
            label?: string;
            args?: string;
            result?: string;
            isSuccess: boolean;
            durationMs?: number;
        }>;
        isComplete: boolean;
    }>;
    currentTurnIndex: number;
    sessionId: string | null;
    pendingAskUser: AskUserEvent | null;
    pendingPlan: { PlanSummary: string } | null;
    pendingSchema?: SchemaConfirmEventDto | null;
    askAnswers: Record<string, string>;
    askSelectedIds: string[];
    askFreeText: string;
    isRunning: boolean;
    error: string | null;
    skillExecutionMode: string;
    /** Last skill name saved from this chat (MessagesJson universalSavedSkill). */
    chatSavedSkillName?: string | null;
    chatSavedSkillId?: number | null;
    /** Chat transcript scroll — survive App-tab / Hand-off remount (otherwise resets to top). */
    chatScrollTop?: number;
    /** When true, remount sticks to bottom; when false, restore chatScrollTop. */
    chatStickToBottom?: boolean;
}

export type SchemaConfirmEventDto = {
    Summary: string;
    SchemaJson: string;
    Tables: Array<{
        Name: string;
        Description?: string;
        IsLookup: boolean;
        ParentTable?: string;
        Columns: Array<{
            Name: string;
            DataType: string;
            IsPrimaryKey: boolean;
            IsNullable: boolean;
            IsAutoIncrement?: boolean;
            Length?: number;
            FKTargetTable?: string;
        }>;
    }>;
    CreateScript?: string;
};

export interface GenericAgentEventHandlers {
    onToken: (text: string) => void;
    onStep: (step: { Type: string; ToolName?: string; Description: string; Details?: string; IsSuccess: boolean }) => void;
    onPlan: (plan: { PlanSummary: string }) => void;
    onSchema?: (schema: SchemaConfirmEventDto) => void;
    onAskUser?: (ask: AskUserEvent) => void;
    onHostTool?: (evt: { RequestId?: string; ToolName?: string; ArgsJson?: string }) => Promise<unknown>;
    onDataRender?: (evt: DataRenderEvent) => void;
    onUiRender?: (evt: UiRenderEvent) => void;
    onDone: (done: { FinalResponse: string }) => void;
    onError: (message: string) => void;
    /** In-memory run gone (web recycle). History is still in the DB — do not treat as a hard error. */
    onSessionGone?: () => void;
}

const BASE = `${endpoints.BASE_URL}/webapi/GenericAgent`;

/** Cross-agent editor open: stamp caller so leaf can returnToCaller. */
export type EnsureChatCallerOpts = {
    callerSessionKey?: string | null;
    callerSkillKey?: string | null;
    sessionKeyToStamp?: string | null;
};

function callerLinkBody(opts?: EnsureChatCallerOpts): Record<string, string> {
    const body: Record<string, string> = {};
    const session = (opts?.callerSessionKey || '').trim();
    const skill = (opts?.callerSkillKey || '').trim();
    const stamp = (opts?.sessionKeyToStamp || '').trim();
    if (session) body.CallerSessionKey = session;
    if (skill) body.CallerSkillKey = skill;
    if (stamp) body.SessionKeyToStamp = stamp;
    return body;
}

class GenericAgentService {
    private pollTimer: ReturnType<typeof setInterval> | null = null;
    private activeHandlers: GenericAgentEventHandlers | null = null;
    currentSessionId: string | null = null;
    currentChatSessionKey: string | null = null;

    async RunAgent(dto: GenericAgentRunDto, handlers: GenericAgentEventHandlers): Promise<string> {
        this.stopPolling();
        const res = await fetch(`${BASE}/RunAgent`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify(dto),
        });
        if (!res.ok) throw new Error(`RunAgent failed (${res.status})`);
        const data = await res.json();
        const err = data?.ValidationResult?.Items?.find((i: { Message: string }) => i.Message);
        if (data?.ValidationResult?.IsValid === false && err) throw new Error(err.Message);
        const sessionId: string = data?.Object?.SessionId;
        if (!sessionId) throw new Error('No session ID returned');
        this.currentSessionId = sessionId;
        this.currentChatSessionKey = data?.Object?.ChatSessionKey ?? dto.ChatSessionKey ?? null;
        this.startPolling(sessionId, handlers);
        return sessionId;
    }

    /** Stop the in-flight run (LLM / tools / nested call_agent / pending ask_user). */
    async CancelRun(sessionId?: string | null): Promise<void> {
        const id = (sessionId || this.currentSessionId || '').trim();
        if (!id) return;
        try {
            await fetch(`${BASE}/CancelRun`, {
                method: 'POST',
                headers: getHeaders(),
                body: JSON.stringify({ SessionId: id }),
            });
        } catch { /* best-effort */ }
        // Polling will receive done "Stopped by user." — keep polling briefly so UI clears.
    }

    getStreamUrl(sessionId: string): string {
        return `${endpoints.BASE_URL}/webapi/GenericAgent/StreamEvents?sessionId=${encodeURIComponent(sessionId)}`;
    }

    async PollEvents(sessionId: string): Promise<unknown> {
        const res = await fetch(`${BASE}/PollEvents?sessionId=${encodeURIComponent(sessionId)}`, {
            headers: getHeaders(),
        });
        if (!res.ok) throw new Error(`PollEvents failed (${res.status})`);
        return res.json();
    }

    async ConfirmPlan(sessionId: string, confirmed: boolean): Promise<void> {
        await fetch(`${BASE}/ConfirmPlan`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ sessionId, confirmed }),
        }).catch(() => {});
    }

    async ConfirmSchema(
        sessionId: string,
        confirmed: boolean,
        schemaJson?: string | null,
        feedback?: string | null,
    ): Promise<void> {
        await fetch(`${BASE}/ConfirmSchema`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SessionId: sessionId,
                Confirmed: confirmed,
                SchemaJson: schemaJson ?? null,
                Feedback: feedback ?? null,
            }),
        }).catch(() => {});
    }

    async EnsureFormHostChat(transactionId: number, scope: string): Promise<string> {
        const res = await fetch(`${BASE}/EnsureFormHostChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ TransactionId: transactionId, Scope: scope }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open the form agent chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async EnsureFormConfigChat(
        transactionId: number,
        scope: string,
        opts?: EnsureChatCallerOpts,
    ): Promise<string> {
        const res = await fetch(`${BASE}/EnsureFormConfigChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                TransactionId: transactionId,
                Scope: scope,
                ...callerLinkBody(opts),
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open the configurator chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async EnsureWorkflowConfigChat(
        workflowTransactionId: number,
        scope: string,
        sourceSessionKey?: string | null,
        opts?: EnsureChatCallerOpts,
    ): Promise<string> {
        const res = await fetch(`${BASE}/EnsureWorkflowConfigChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                TransactionId: workflowTransactionId,
                Scope: scope,
                SourceSessionKey: (sourceSessionKey || '').trim() || undefined,
                ...callerLinkBody(opts),
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open the Workflow configurator chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }
    async EnsureSearchViewConfigChat(
        searchId: number,
        scope: string,
        opts?: EnsureChatCallerOpts,
    ): Promise<string> {
        const res = await fetch(`${BASE}/EnsureSearchViewConfigChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SearchId: searchId,
                Scope: scope,
                ...callerLinkBody(opts),
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open Search View Config chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async EnsureApiProviderConfigChat(
        scope: string,
        opts?: EnsureChatCallerOpts,
    ): Promise<string> {
        const res = await fetch(`${BASE}/EnsureApiProviderConfigChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                Scope: scope,
                ...callerLinkBody(opts),
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open API Provider Configurator chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async EnsureImportConfigChat(
        scope: string,
        opts?: EnsureChatCallerOpts,
    ): Promise<string> {
        const res = await fetch(`${BASE}/EnsureImportConfigChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                Scope: scope,
                ...callerLinkBody(opts),
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open Import Setting Configurator chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async EnsureAppBuilderEditorChat(
        saasApplicationId: number,
        scope: string,
        opts?: EnsureChatCallerOpts,
    ): Promise<string> {
        const res = await fetch(`${BASE}/EnsureAppBuilderEditorChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SaasApplicationId: saasApplicationId,
                Scope: scope,
                ...callerLinkBody(opts),
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open App Builder editor chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async EnsureInstructionDesignerChat(args: {
        targetAgentCode?: string | null;
        clientDraftId?: string | null;
    }): Promise<string> {
        const res = await fetch(`${BASE}/EnsureInstructionDesignerChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                TargetAgentCode: args.targetAgentCode || '',
                ClientDraftId: args.clientDraftId || '',
            }),
        });
        const data = await res.json();
        if (!res.ok || data?.ValidationResult?.IsValid === false) {
            const msg = data?.ValidationResult?.Items?.[0]?.Message || 'Could not open Instruction Designer chat.';
            throw new Error(msg);
        }
        return String(data?.Object || '');
    }

    async ConfirmHostTool(sessionId: string, resultJson: string): Promise<void> {
        await fetch(`${BASE}/ConfirmHostTool`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ SessionId: sessionId, ResultJson: resultJson }),
        });
    }

    async ConfirmAskUser(sessionId: string, body: ConfirmAskUserDto): Promise<boolean> {
        try {
            const res = await fetch(`${BASE}/ConfirmAskUser`, {
                method: 'POST',
                headers: getHeaders(),
                body: JSON.stringify({ ...body, SessionId: body.SessionId || sessionId }),
            });
            if (!res.ok) return false;
            const data = await res.json();
            // Object=true when pending TCS was found and completed.
            return data?.Object === true;
        } catch {
            return false;
        }
    }

    async GetFixedSessionKey(skillKey: string): Promise<string | null> {
        try {
            const res = await fetch(`${BASE}/GetFixedSessionKey?skillKey=${encodeURIComponent(skillKey)}`, {
                headers: getHeaders(),
            });
            if (!res.ok) return null;
            const data = await res.json();
            return data?.Object ?? null;
        } catch {
            return null;
        }
    }

    /** Fixed test session: SessionKey = SkillKey:UserId. toolSteps optional on assistant messages. */
    async LoadSession(skillKey: string): Promise<Array<{
        role: string;
        content: string;
        toolSteps?: Array<{ toolName: string; label?: string; args?: string; result?: string; isSuccess?: boolean; durationMs?: number }>;
        dataRenders?: DataRenderEvent[];
        DataRenders?: DataRenderEvent[];
        pendingAskUser?: AskUserEvent;
        PendingAskUser?: AskUserEvent;
        runSessionId?: string;
        RunSessionId?: string;
    }> | null> {
        try {
            const res = await fetch(`${BASE}/LoadSession?skillKey=${encodeURIComponent(skillKey)}`, {
                headers: getHeaders(),
            });
            if (!res.ok) return null;
            const data = await res.json();
            return data?.Object ?? null;
        } catch {
            return null;
        }
    }

    async LoadChat(skillKey: string, sessionKey: string): Promise<{
        SessionKey: string;
        Title?: string | null;
        SavedSkill?: GenericAgentSavedSkill | null;
        Messages: Array<{
            role: string;
            content: string;
            toolSteps?: Array<{ toolName: string; label?: string; args?: string; result?: string; isSuccess?: boolean; durationMs?: number }>;
            dataRenders?: DataRenderEvent[];
            DataRenders?: DataRenderEvent[];
            pendingAskUser?: AskUserEvent;
            PendingAskUser?: AskUserEvent;
            runSessionId?: string;
            RunSessionId?: string;
        }>;
    } | null> {
        try {
            const res = await fetch(
                `${BASE}/LoadChat?skillKey=${encodeURIComponent(skillKey)}&sessionKey=${encodeURIComponent(sessionKey)}`,
                { headers: getHeaders() }
            );
            if (!res.ok) return null;
            const data = await res.json();
            return data?.Object ?? null;
        } catch {
            return null;
        }
    }

    async ListChats(skillKey: string): Promise<GenericAgentChatSummary[]> {
        try {
            const res = await fetch(`${BASE}/ListChats?skillKey=${encodeURIComponent(skillKey)}`, {
                headers: getHeaders(),
            });
            if (!res.ok) return [];
            const data = await res.json();
            return data?.Object ?? [];
        } catch {
            return [];
        }
    }

    async CreateChat(skillKey: string): Promise<GenericAgentChatSummary | null> {
        try {
            const res = await fetch(`${BASE}/CreateChat?skillKey=${encodeURIComponent(skillKey)}`, {
                method: 'POST',
                headers: getHeaders(),
            });
            if (!res.ok) return null;
            const data = await res.json();
            return data?.Object ?? null;
        } catch {
            return null;
        }
    }

    async ClearSession(skillKey: string, sessionKey?: string): Promise<void> {
        const q = new URLSearchParams({ skillKey: skillKey || '' });
        if (sessionKey) q.set('sessionKey', sessionKey);
        await fetch(`${BASE}/ClearSession?${q.toString()}`, {
            method: 'POST',
            headers: getHeaders(),
        }).catch(() => {});
    }

    async DeleteChat(skillKey: string, sessionKey: string): Promise<void> {
        await fetch(
            `${BASE}/DeleteChat?skillKey=${encodeURIComponent(skillKey)}&sessionKey=${encodeURIComponent(sessionKey)}`,
            { method: 'POST', headers: getHeaders() }
        ).catch(() => {});
    }

    async RenameChat(skillKey: string, sessionKey: string, title: string): Promise<boolean> {
        const res = await fetch(`${BASE}/RenameChat`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SkillKey: skillKey || '',
                SessionKey: sessionKey || '',
                Title: title || '',
            }),
        });
        if (!res.ok) throw new Error('Failed to rename chat');
        const data = await res.json();
        return !!data?.Object;
    }

    async SetSavedSkill(skillKey: string, sessionKey: string, skillId: number, skillName: string): Promise<boolean> {
        const res = await fetch(`${BASE}/SetSavedSkill`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SkillKey: skillKey || '',
                SessionKey: sessionKey || '',
                SkillId: skillId,
                SkillName: skillName || '',
                SavedAt: new Date().toISOString(),
            }),
        });
        if (!res.ok) throw new Error('Failed to save chat skill link');
        const data = await res.json();
        return !!data?.Object;
    }

    async DraftUniversalSkill(skillKey: string, sessionKey: string): Promise<UniversalSkillDraft> {
        const res = await fetch(`${BASE}/DraftUniversalSkill`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ SkillKey: skillKey || '', SessionKey: sessionKey || '' }),
        });
        const data = await res.json().catch(() => null);
        const draft = data?.Object as UniversalSkillDraft | undefined;
        if (!res.ok || !draft?.SkillContent) {
            throw new Error(firstValidationMessage(data) || 'Could not draft a skill from this chat.');
        }
        return draft;
    }

    async SaveUniversalSkill(
        skillKey: string,
        sessionKey: string,
        name: string,
        description: string,
        skillContent: string,
        overwriteExisting = false,
        skillId = 0,
    ): Promise<UniversalSkillSaveResult> {
        const res = await fetch(`${BASE}/SaveUniversalSkill`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SkillKey: skillKey || '',
                SessionKey: sessionKey || '',
                Name: name || '',
                Description: description || '',
                SkillContent: skillContent || '',
                OverwriteExisting: overwriteExisting,
                SkillId: skillId > 0 ? skillId : 0,
            }),
        });
        const data = await res.json().catch(() => null);
        const saved = data?.Object as UniversalSkillSaveResult | undefined;
        if (!res.ok || !saved?.SkillId) {
            throw new Error(firstValidationMessage(data) || 'Could not save skill.');
        }
        return saved;
    }

    async CreateSpecialistHandoff(
        skillKey: string,
        sessionKey: string,
        targetSkillKey: string,
        reason: string,
        opts?: { returnToCaller?: boolean; targetSessionKey?: string },
    ): Promise<UniversalHandoffResult> {
        const res = await fetch(`${BASE}/CreateSpecialistHandoff`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                SkillKey: skillKey || '',
                SessionKey: sessionKey || '',
                TargetSkillKey: targetSkillKey || '',
                Reason: reason || '',
                ReturnToCaller: !!opts?.returnToCaller,
                TargetSessionKey: opts?.targetSessionKey || '',
            }),
        });
        const data = await res.json().catch(() => null);
        const created = data?.Object as UniversalHandoffResult | undefined;
        if (!res.ok || !created?.TargetSessionKey) {
            throw new Error(firstValidationMessage(data) || 'Could not hand off to the Specialist.');
        }
        return created;
    }

    fileScopeQuery(skillKey: string, sessionKey: string | null | undefined, path?: string, fileScope?: string): URLSearchParams {
        const q = new URLSearchParams({
            skillKey: skillKey || '',
            sessionKey: sessionKey || '',
            path: path || '',
            scope: fileScope || '',
        });
        return q;
    }

    async ListAgentFiles(skillKey: string, sessionKey: string | null | undefined, path?: string, fileScope?: string): Promise<GenericAgentFile[]> {
        const q = this.fileScopeQuery(skillKey, sessionKey, path, fileScope);
        const res = await fetch(`${BASE}/ListAgentFiles?${q}`, { headers: getHeaders() });
        if (!res.ok) return [];
        const data = await res.json();
        return data?.Object ?? [];
    }

    async ReadAgentFile(skillKey: string, sessionKey: string | null | undefined, path: string, fileScope?: string): Promise<{ Content: string; Truncated?: boolean } | null> {
        const q = this.fileScopeQuery(skillKey, sessionKey, path, fileScope);
        const res = await fetch(`${BASE}/ReadAgentFile?${q}`, { headers: getHeaders() });
        if (!res.ok) return null;
        const data = await res.json();
        return data?.Object ?? null;
    }

    /** Mint short-lived token URL for Result iframe (Wijmo license / filter popups). */
    async IssueAgentUiHtmlToken(
        html: string,
        renderId?: string | null,
        sessionKey?: string | null,
    ): Promise<{ Token: string; HtmlUrl: string } | null> {
        const res = await fetch(`${BASE}/IssueAgentUiHtmlToken`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({
                Html: html,
                RenderId: renderId || '',
                SessionKey: sessionKey || '',
            }),
        });
        if (!res.ok) return null;
        const data = await res.json();
        const obj = data?.Object ?? data?.object;
        if (!obj) return null;
        return {
            Token: String(obj.Token ?? obj.token ?? ''),
            HtmlUrl: String(obj.HtmlUrl ?? obj.htmlUrl ?? ''),
        };
    }

    async WriteAgentFile(skillKey: string, sessionKey: string | null | undefined, relativePath: string, content: string, fileScope?: string): Promise<void> {
        const q = new URLSearchParams({ skillKey: skillKey || '', scope: fileScope || '' });
        await fetch(`${BASE}/WriteAgentFile?${q}`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ SessionKey: sessionKey || '', RelativePath: relativePath, Content: content }),
        });
    }

    async MkdirAgentFile(skillKey: string, sessionKey: string | null | undefined, relativePath: string, fileScope?: string): Promise<void> {
        const q = new URLSearchParams({ skillKey: skillKey || '', scope: fileScope || '' });
        await fetch(`${BASE}/MkdirAgentFile?${q}`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ SessionKey: sessionKey || '', RelativePath: relativePath }),
        });
    }

    async RenameAgentFile(skillKey: string, sessionKey: string | null | undefined, relativePath: string, newPath: string, fileScope?: string): Promise<void> {
        const q = new URLSearchParams({ skillKey: skillKey || '', scope: fileScope || '' });
        await fetch(`${BASE}/RenameAgentFile?${q}`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ SessionKey: sessionKey || '', RelativePath: relativePath, NewPath: newPath }),
        });
    }

    async DeleteAgentFile(skillKey: string, sessionKey: string | null | undefined, relativePath: string, fileScope?: string): Promise<void> {
        const q = new URLSearchParams({ skillKey: skillKey || '', scope: fileScope || '' });
        await fetch(`${BASE}/DeleteAgentFile?${q}`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ SessionKey: sessionKey || '', RelativePath: relativePath }),
        });
    }

    /** Upsert Default Source file description (empty clears). Chat scope is not supported. */
    async SetAgentFileDescription(skillKey: string, relativePath: string, description: string): Promise<void> {
        const q = new URLSearchParams({ skillKey: skillKey || '', scope: 'defaultSource' });
        const res = await fetch(`${BASE}/SetAgentFileDescription?${q}`, {
            method: 'POST',
            headers: getHeaders(),
            body: JSON.stringify({ RelativePath: relativePath, Description: description ?? '' }),
        });
        if (!res.ok) throw new Error(`Set description failed (${res.status})`);
        const data = await res.json();
        const err = data?.ValidationResult?.Items?.find((i: any) => i.Type === 'Error' || i.ItemType === 1 || i.ValidationItemType === 1);
        if (err?.Message) throw new Error(err.Message);
        if (data?.Object === false) throw new Error('Set description failed.');
    }

    async UploadAgentFile(skillKey: string, sessionKey: string | null | undefined, path: string, file: File, fileScope?: string): Promise<void> {
        const q = this.fileScopeQuery(skillKey, sessionKey, path, fileScope);
        const form = new FormData();
        form.append('file', file);
        // Let the browser set multipart boundary — do not copy JSON Content-Type from getHeaders().
        const headers = new Headers(getHeaders());
        headers.delete('Content-Type');
        await fetch(`${BASE}/UploadAgentFile?${q}`, { method: 'POST', headers, body: form });
    }

    downloadAgentFileUrl(skillKey: string, sessionKey: string | null | undefined, path: string, fileScope?: string): string {
        const q = this.fileScopeQuery(skillKey, sessionKey, path, fileScope);
        return `${BASE}/DownloadAgentFile?${q}`;
    }

    async RestoreDefaultSourceFiles(skillKey: string, sessionKey: string): Promise<number> {
        const q = new URLSearchParams({ skillKey: skillKey || '', sessionKey: sessionKey || '' });
        const res = await fetch(`${BASE}/RestoreDefaultSourceFiles?${q}`, {
            method: 'POST',
            headers: getHeaders(),
        });
        if (!res.ok) throw new Error(`Restore failed (${res.status})`);
        const data = await res.json();
        return data?.Object ?? 0;
    }

    /**
     * Fetch AgentOutput bytes with CurrentUserSessionId (not iframe/navigation — those omit the header → 401).
     */
    async FetchAgentFileBlob(
        skillKey: string,
        sessionKey: string | null | undefined,
        relativePath: string,
        fileScope?: string,
    ): Promise<{ blob: Blob; fileName: string }> {
        const url = this.downloadAgentFileUrl(skillKey, sessionKey, relativePath, fileScope);
        // GET must not send Content-Type: application/json from getHeaders().
        const headers = new Headers(getHeaders());
        headers.delete('Content-Type');
        const res = await fetch(url, { headers, credentials: 'include' });
        if (!res.ok) throw new Error(`Download failed (${res.status})`);
        const ct = (res.headers.get('content-type') || '').toLowerCase();
        const blob = await res.blob();
        // Error pages are JSON; real files are octet-stream (or typed). Reject JSON error bodies.
        if (ct.includes('application/json')) {
            throw new Error('Download failed (server returned an error page).');
        }
        if (blob.size < 32) {
            throw new Error('Download failed (empty file).');
        }
        const fileName = relativePath.split(/[/\\]/).pop() || 'agent-file';
        return { blob, fileName };
    }

    /**
     * Fetch with session header → &lt;a download&gt; (all Export formats + Tool Activity).
     * Force application/octet-stream so Chrome does not inline-preview PDF/HTML instead of saving.
     */
    async DownloadAgentFile(
        skillKey: string,
        sessionKey: string | null | undefined,
        relativePath: string,
        fileScope?: string,
    ): Promise<void> {
        const { blob, fileName } = await this.FetchAgentFileBlob(skillKey, sessionKey, relativePath, fileScope);
        // Same path for pdf/html/docx/… — octet-stream + download=filename triggers Save, not a tab.
        const saveBlob = new Blob([await blob.arrayBuffer()], { type: 'application/octet-stream' });
        const objectUrl = URL.createObjectURL(saveBlob);
        try {
            const a = document.createElement('a');
            a.href = objectUrl;
            a.download = fileName || 'agent-file';
            a.rel = 'noopener';
            a.style.display = 'none';
            document.body.appendChild(a);
            a.click();
            a.remove();
        } finally {
            setTimeout(() => URL.revokeObjectURL(objectUrl), 8000);
        }
    }

    /** Read AgentOutput text (e.g. none-interactive render twin HTML for Print). */
    async ReadAgentFileText(skillKey: string, sessionKey: string | null | undefined, relativePath: string): Promise<string> {
        const res = await fetch(this.downloadAgentFileUrl(skillKey, sessionKey, relativePath), {
            headers: getHeaders(),
        });
        if (!res.ok) throw new Error(`Read failed (${res.status})`);
        return await res.text();
    }

    /**
     * Result chrome Export / Print-as-PDF — server GENERATE via AgentDocumentPlugin (session polish when present).
     */
    async ExportResult(args: {
        skillKey: string;
        sessionKey: string;
        format: string;
        layout?: string;
        title?: string;
        datasetName?: string;
        /** Columns per page (e.g. 2 for 2×2). */
        cardsPerRow?: number;
        /** Rows per page (e.g. 2 for 2×2). */
        cardRows?: number;
        /** Optional "2x2" / "4x4"; overrides when parseable. */
        pageGrid?: string;
        /** Required for kpi/chart/dashboard export (from Result SpecJson). */
        specJson?: string;
        /** Result rows JSON — required after chat reopen when server dataset cache is empty. */
        recordsJson?: string;
    }): Promise<{ path?: string; error?: string }> {
        // Headers is not a plain object — `{ ...getHeaders() }` drops CurrentUserSessionId → 401/500.
        const headers = new Headers(getHeaders());
        headers.set('Content-Type', 'application/json');
        const res = await fetch(`${BASE}/ExportResult`, {
            method: 'POST',
            headers,
            credentials: 'include',
            body: JSON.stringify({
                SkillKey: args.skillKey,
                SessionKey: args.sessionKey,
                Format: args.format,
                Layout: args.layout || 'cards',
                Title: args.title || '',
                DatasetName: args.datasetName || '',
                CardsPerRow: args.cardsPerRow && args.cardsPerRow > 0 ? args.cardsPerRow : 0,
                CardRows: args.cardRows && args.cardRows > 0 ? args.cardRows : 0,
                PageGrid: args.pageGrid || '',
                SpecJson: args.specJson || '',
                RecordsJson: args.recordsJson || '',
            }),
        });
        if (!res.ok) {
            let detail = `Export failed (${res.status})`;
            try {
                const errBody = await res.json();
                const m = errBody?.message || errBody?.Message;
                if (typeof m === 'string' && m.trim()) {
                    detail = /unauthorized/i.test(m)
                        ? 'Session expired — sign in again, then retry Print/Export.'
                        : m.trim();
                }
            } catch { /* ignore */ }
            return { error: detail };
        }
        const data = await res.json();
        const obj = data?.Object;
        if (obj?.Path) return { path: String(obj.Path) };
        const err = data?.ValidationResult?.Items?.[0]?.Message || obj?.Error || 'Export failed.';
        return { error: String(err) };
    }

    async GetActiveAgents(): Promise<Array<{ SkillKey: string; AgentName: string }>> {
        try {
            const res = await fetch(`${BASE}/GetActiveAgents`, { headers: getHeaders() });
            if (!res.ok) return [];
            const data = await res.json();
            return data?.Object ?? [];
        } catch {
            return [];
        }
    }

    disconnect(): void {
        this.stopPolling();
        this.activeHandlers = null;
    }

    /** True while PollEvents loop is active for the current RunAgent session. */
    isPolling(): boolean {
        return this.pollTimer !== null;
    }

    /** Rebind UI handlers after remount without starting a new RunAgent. */
    reattachHandlers(handlers: GenericAgentEventHandlers): void {
        this.activeHandlers = handlers;
    }

    /** Resume PollEvents for a live HITL / in-progress run after switching chats. */
    resumePolling(sessionId: string, handlers: GenericAgentEventHandlers, chatSessionKey?: string | null): void {
        if (!sessionId) return;
        this.stopPolling();
        this.currentSessionId = sessionId;
        this.currentChatSessionKey = chatSessionKey ?? this.currentChatSessionKey;
        void this.probeAndResume(sessionId, handlers);
    }

    async probeSession(sessionId: string): Promise<boolean> {
        if (!sessionId) return false;
        try {
            const data = (await this.PollEvents(sessionId)) as { SessionExists?: boolean };
            return data?.SessionExists !== false;
        } catch {
            return false;
        }
    }

    private async probeAndResume(sessionId: string, handlers: GenericAgentEventHandlers): Promise<void> {
        const alive = await this.probeSession(sessionId);
        if (!alive) {
            this.currentSessionId = null;
            handlers.onSessionGone?.();
            return;
        }
        this.startPolling(sessionId, handlers);
    }

    private startPolling(sessionId: string, handlers: GenericAgentEventHandlers): void {
        let consecutiveFailures = 0;
        const MAX_FAILURES = 10;
        this.activeHandlers = handlers;

        this.pollTimer = setInterval(async () => {
            const h = this.activeHandlers;
            if (!h) return;
            try {
                const data: {
                    SessionExists?: boolean;
                    Events?: {
                        EventType: string;
                        Token?: string;
                        Step?: unknown;
                        Plan?: unknown;
                        Schema?: SchemaConfirmEventDto;
                        AskUser?: AskUserEvent;
                        HostTool?: { RequestId?: string; ToolName?: string; ArgsJson?: string };
                        DataRender?: DataRenderEvent;
                        UiRender?: UiRenderEvent;
                        Done?: { FinalResponse: string };
                        Error?: string;
                    }[];
                } = (await this.PollEvents(sessionId)) as never;
                if (data?.SessionExists === false) {
                    this.stopPolling();
                    this.currentSessionId = null;
                    if (h.onSessionGone) h.onSessionGone();
                    else h.onError('Session not found. Server may have restarted.');
                    return;
                }
                consecutiveFailures = 0;
                for (const evt of data?.Events ?? []) {
                    if (evt.EventType === 'token' && evt.Token) h.onToken(evt.Token);
                    if (evt.EventType === 'step' && evt.Step) h.onStep(evt.Step as never);
                    if (evt.EventType === 'plan' && evt.Plan) h.onPlan(evt.Plan as never);
                    if (evt.EventType === 'schema' && evt.Schema) h.onSchema?.(evt.Schema as SchemaConfirmEventDto);
                    if (evt.EventType === 'ask_user' && evt.AskUser) h.onAskUser?.(evt.AskUser);
                    if (evt.EventType === 'host_tool' && evt.HostTool) {
                        const toolEvt = evt.HostTool;
                        const reply = h.onHostTool
                            ? await h.onHostTool(toolEvt).catch((err: unknown) => ({ ok: false, error: err instanceof Error ? err.message : String(err) }))
                            : { ok: false, error: 'This tool only runs inside an open transaction form.' };
                        await this.ConfirmHostTool(sessionId, JSON.stringify(reply ?? { ok: false }));
                    }
                    if (evt.EventType === 'data_render' && evt.DataRender) h.onDataRender?.(evt.DataRender);
                    if (evt.EventType === 'ui_render' && evt.UiRender) {
                        if (h.onUiRender) h.onUiRender(evt.UiRender);
                        else h.onDataRender?.(uiRenderToDataRender(evt.UiRender));
                    }
                    if (evt.EventType === 'done') {
                        this.stopPolling();
                        h.onDone(evt.Done ?? { FinalResponse: '' });
                        return;
                    }
                    if (evt.EventType === 'error') {
                        this.stopPolling();
                        h.onError(evt.Error ?? 'Unknown error');
                        return;
                    }
                }
            } catch {
                consecutiveFailures++;
                if (consecutiveFailures >= MAX_FAILURES) {
                    this.stopPolling();
                    h.onError('Lost connection to server after multiple retries.');
                }
            }
        }, 500);
    }

    private stopPolling(): void {
        if (this.pollTimer !== null) {
            clearInterval(this.pollTimer);
            this.pollTimer = null;
        }
    }
}

export const genericAgentSvc = new GenericAgentService();
