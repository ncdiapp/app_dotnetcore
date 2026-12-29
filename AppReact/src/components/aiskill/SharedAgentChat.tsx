import React, { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useSelector } from 'react-redux';
import { useTheme } from '../../redux/hooks/useTheme';
import type { RootState } from '../../redux/store';
import { AskUserEvent, DataRenderEvent, genericAgentSvc, isInteractivePage, isInteractiveTabular, uiRenderToDataRender, type GenericAgentChatUiSnapshot, type LookupItemDto, type SchemaConfirmEventDto, type UiRenderEvent } from '../../webapi/genericAgentSvc';
import { SchemaConfirmCard } from './SchemaConfirmCard';
import { agentSkillSetSvc } from '../../webapi/agentSkillSetSvc';
import { aiSkillSvc } from '../../webapi/aiSkillSvc';
import { registerTabDataSaver, unregisterTabDataSaver, useTabNavigation } from '../../redux/hooks/useTabNavigation';
import {
    clearAgentChatTabCache,
    getActiveTabKey,
    loadAgentChatFromTabCache,
    saveAgentChatToTabCache,
} from './agentChatTabCache';
import GenericAgentFilesPanel from './GenericAgentFilesPanel';
import AgentMemoryPanel from './AgentMemoryPanel';
import { chatModulesFromEnabledTools, chatModulesFromLibraries, type AgentChatUiModule } from './agentUiModules';
import { DataRenderPanel } from './dataRender';
import { ResultChrome } from './ResultChrome';
import InteractiveDashboardPanel, { isInteractiveDashboard } from './InteractiveDashboardPanel';
import InteractivePagePanel from './InteractivePagePanel';
import UiRenderFrame, { hasUiHtml } from './UiRenderFrame';
import { placeRender, renderKey } from './dataRender/placeRender';
import { RenderBuilding, RenderChip } from './dataRender/RenderChrome';
import { ReasoningLoopPanel, type ThinkingStep } from './dataRender/ReasoningLoopPanel';
import { AgentMarkdown, FollowupChips, splitFollowups, type AgentFileLink } from './AgentMarkdown';
import { GENERAL_AGENT_KEY, HANDOFF_CONFIRM_CONTEXT_KEY, isGeneralAgentKey, STAY_IN_GENERAL_MARKER } from './generalAgent';
import { FormAgentResultSlotContext, FormGroupDockSlotContext, formGroupDockShowsNav } from '../formMgt/FormAgent/formGroupDock';
import { MicButton } from '../common/MicButton';
import AppFilePickOrUploadDialog from '../common/AppFilePickOrUploadDialog';
import { stashBeforeOpenTargetUi } from './agentUiOpenHandoff';
import { stashWorkflowConfigChatHandoff } from './workflowConfigChatHandoff';
import { continueWorkflowAfterScaffold } from './workflowScaffoldContinuation';
import AgentPlanRail, { formatAgentPlanPointer } from './AgentPlanRail';
import { CollapsibleChatText, shouldCollapseChatText } from './CollapsibleChatText';
import { refreshUserTreeMenu } from '../../helper/userMenuHelper';
import { store } from '../../redux/store';
import { incrementMenuRefreshTick } from '../../redux/features/ui/navigation/sidebarSlice';

const SESSION_START = '[session_start]';
const RUN_IN_PROGRESS = '[run_in_progress]';
const IMPORT_CONFIG_SKILL_KEY = 'app-import-configurator';
const WORKFLOW_CONFIG_SKILL_KEY = 'app-workflow-configurator';

/** User-visible / platform Resume text when Return auto-continue stalls. */
export const PLATFORM_TRUNK_RESUME_MESSAGE =
    '[platform_continue] Resume the Workflow trunk now. '
    + 'Follow the Remaining agent plan Current step (bind / FilePath / Hand off / Workflow-owned work). '
    + '✗ FORBIDDEN: idle FinalResponse or ask the user to type CONTINUE.';

type StoredChatMessage = {
    role: string;
    content?: string;
    thinking?: string;
    Thinking?: string;
    thinkingSteps?: ThinkingStep[];
    ThinkingSteps?: ThinkingStep[];
    toolSteps?: Array<{ toolName: string; label?: string; args?: string; result?: string; isSuccess?: boolean; durationMs?: number }>;
    dataRenders?: DataRenderEvent[];
    DataRenders?: DataRenderEvent[];
    pendingAskUser?: AskUserEvent;
    PendingAskUser?: AskUserEvent;
    runSessionId?: string;
    RunSessionId?: string;
    askUserSummary?: boolean;
    AskUserSummary?: boolean;
    askUserAnswer?: boolean;
    AskUserAnswer?: boolean;
    handoffProposals?: HandoffProposal[];
    HandoffProposals?: HandoffProposal[];
    handoff?: HandoffMarker;
    Handoff?: HandoffMarker;
    handoffStayHere?: boolean;
    HandoffStayHere?: boolean;
    sourceAgent?: string;
    SourceAgent?: string;
    agentPlan?: unknown;
    AgentPlan?: unknown;
    trunkPlan?: unknown;
    TrunkPlan?: unknown;
    branchReturn?: boolean;
    BranchReturn?: boolean;
    platformContinue?: boolean;
    PlatformContinue?: boolean;
    platformContinueNonce?: string;
    PlatformContinueNonce?: string;
};

/** Normalize persisted Ui/Layout to DataRenderPanel keys (server often stores Layout in Ui, e.g. "cards"). */
const normalizeStoredRenderUi = (uiRaw: string, layoutRaw: string): string => {
    const layout = (layoutRaw || '').toLowerCase();
    let ui = (uiRaw || '').toLowerCase();
    if (!ui) ui = layout;
    if (ui === 'cards' || layout === 'cards') return 'card';
    if (ui === 'page' || layout === 'page') return 'page';
    if (ui === 'kpi' || ui === 'dashboard' || ui === 'kpi_dashboard'
        || layout === 'kpi' || layout === 'dashboard') return 'kpi_dashboard';
    if (ui === 'form' || layout === 'form') return 'form';
    if (ui === 'chart' || layout === 'chart') return 'chart';
    if (ui === 'card' || ui === 'grid') return ui;
    return ui || 'grid';
};

/** Persisted chat may deserialize SpecJson/DataJson as objects — keep string for Result chrome / Export. */
const coerceJsonField = (v: unknown): string | null => {
    if (v == null) return null;
    if (typeof v === 'string') return v;
    if (typeof v === 'object') {
        try { return JSON.stringify(v); } catch { return null; }
    }
    return String(v);
};

const parseStoredDataRenders = (m: StoredChatMessage): DataRenderEvent[] | undefined => {
    const raw = m.dataRenders ?? m.DataRenders;
    if (!Array.isArray(raw) || raw.length === 0) return undefined;
    return raw.map((dr: any) => {
        const layout = String(dr?.Layout ?? dr?.layout ?? '');
        const ui = normalizeStoredRenderUi(String(dr?.Ui ?? dr?.ui ?? ''), layout);
        const specJson = coerceJsonField(dr?.SpecJson ?? dr?.specJson ?? null);
        const metaJson = coerceJsonField(dr?.MetaJson ?? dr?.metaJson)
            ?? ((ui === 'card' || ui === 'page') && specJson ? specJson : null);
        return {
            RenderId: String(dr?.RenderId ?? dr?.renderId ?? ''),
            Ui: ui,
            Title: dr?.Title ?? dr?.title ?? null,
            DataJson: coerceJsonField(dr?.DataJson ?? dr?.dataJson ?? null),
            ColumnsJson: coerceJsonField(dr?.ColumnsJson ?? dr?.columnsJson ?? null),
            ChartConfigJson: coerceJsonField(dr?.ChartConfigJson ?? dr?.chartConfigJson ?? null),
            ActionsJson: coerceJsonField(dr?.ActionsJson ?? dr?.actionsJson ?? null),
            MetaJson: metaJson,
            BlocksJson: coerceJsonField(dr?.BlocksJson ?? dr?.blocksJson ?? null),
            RowCount: dr?.RowCount ?? dr?.rowCount,
            Truncated: !!(dr?.Truncated ?? dr?.truncated),
            Timestamp: dr?.Timestamp ?? dr?.timestamp,
            Mode: dr?.Mode ?? dr?.mode ?? null,
            Layout: layout || null,
            Html: dr?.Html ?? dr?.html ?? null,
            HtmlPath: dr?.HtmlPath ?? dr?.htmlPath ?? null,
            HtmlUrl: dr?.HtmlUrl ?? dr?.htmlUrl ?? null,
            SpecJson: specJson,
        };
    }).filter(dr => dr.Ui || dr.Html || dr.HtmlPath || dr.DataJson);
};

const asLookupItems = (raw: unknown): LookupItemDto[] => {
    if (!Array.isArray(raw)) return [];
    return raw
        .map((x: any) => ({
            Id: String(x?.Id ?? x?.id ?? ''),
            Display: String(x?.Display ?? x?.display ?? x?.label ?? x?.Id ?? x?.id ?? ''),
        }))
        .filter(x => x.Id);
};

/** Phase A *Ok / proceed / importMode: LLM often omits options → UI would show a text box. */
const resolveAskUserField = (field: any): {
    name: string; label: string; required: boolean;
    isSelect: boolean; isRadio: boolean; options: LookupItemDto[];
} => {
    const name = String(field?.Name ?? field?.name ?? '');
    let options = asLookupItems(field?.Options ?? field?.options);
    let type = String(field?.Type ?? field?.type ?? 'text').toLowerCase();
    if (type === 'ddl' || type === 'dropdown' || type === 'combobox') type = 'select';
    if (type === 'radiobutton' || type === 'radio_button' || type === 'radios') type = 'radio';
    if (options.length === 0) {
        if (/ok$/i.test(name) || /_ok$/i.test(name)) {
            options = [{ Id: 'ok', Display: 'OK' }, { Id: 'revise', Display: 'Revise' }];
            type = 'select';
        } else if (/^(proceed|action)$/i.test(name)) {
            options = [
                { Id: 'approve', Display: 'Approve — proceed to Phase B' },
                { Id: 'revise', Display: 'Revise' },
                { Id: 'cancel', Display: 'Cancel' },
            ];
            type = 'select';
        } else if (/^(importMode|import_mode)$/i.test(name)) {
            options = [
                { Id: 'APPEND', Display: 'APPEND' },
                { Id: 'REPLACE', Display: 'REPLACE' },
            ];
            type = 'select';
        } else if (/^(recommendedOption|attachOption|muOption|massUpdateOption)$/i.test(name)) {
            options = [
                { Id: 'A', Display: 'A — Single table update' },
                { Id: 'B1', Display: 'B1 — Hierarchical, use existing ListEdit' },
                { Id: 'B2', Display: 'B2 — Hierarchical, create new ListEdit' },
                { Id: 'C', Display: 'C — Do not attach this Mass Update View' },
            ];
            type = 'select';
        }
    } else if (type !== 'select' && type !== 'radio') {
        // Options present but type omitted/unknown → dropdown (not radio).
        type = 'select';
    }
    return {
        name,
        label: String(field?.Label ?? field?.label ?? name),
        required: !!(field?.Required ?? field?.required),
        isSelect: type === 'select' && options.length > 0,
        isRadio: type === 'radio' && options.length > 0,
        options,
    };
};

const parseAskUser = (raw: unknown): AskUserEvent | null => {
    if (!raw || typeof raw !== 'object') return null;
    const o = raw as Record<string, unknown>;
    const prompt = (o.Prompt ?? o.prompt) as string | undefined;
    if (typeof prompt !== 'string' && !o.Mode && !o.mode) return null;
    return {
        Prompt: String(prompt ?? ''),
        Mode: String(o.Mode ?? o.mode ?? 'text'),
        Ui: o.Ui != null || o.ui != null ? String(o.Ui ?? o.ui) : undefined,
        Layout: o.Layout != null || o.layout != null ? String(o.Layout ?? o.layout) : undefined,
        Fields: (o.Fields ?? o.fields) as AskUserEvent['Fields'],
        Options: (o.Options ?? o.options) as AskUserEvent['Options'],
        ContextKey: (o.ContextKey ?? o.contextKey) as string | undefined,
    };
};

const findPendingAskUser = (messages: StoredChatMessage[]): AskUserEvent | null => {
    for (let i = messages.length - 1; i >= 0; i--) {
        const ask = parseAskUser(messages[i]?.pendingAskUser ?? messages[i]?.PendingAskUser);
        if (ask) return ask;
    }
    return null;
};

const findRunSessionId = (messages: StoredChatMessage[]): string | null => {
    for (let i = messages.length - 1; i >= 0; i--) {
        const m = messages[i];
        const sid = (m?.runSessionId ?? m?.RunSessionId ?? '').trim();
        if (sid) return sid;
        const content = typeof m?.content === 'string' ? m.content : '';
        if ((m?.role || '').toLowerCase() === 'system' && content === RUN_IN_PROGRESS) {
            const fromContent = (m as StoredChatMessage).runSessionId || (m as StoredChatMessage).RunSessionId;
            if (fromContent) return String(fromContent);
        }
    }
    return null;
};

interface ChatMessage {
    role: 'user' | 'assistant';
    content: string;
    isStreaming?: boolean;
    /** Reasoning loop narrative (tool choice / recovery) — not raw tool dumps. */
    thinking?: string;
    /** Per-step description + expandable SQL/JSON detail. */
    thinkingSteps?: ThinkingStep[];
    /** Persisted with session; restored into Tool Activity on reload. */
    toolSteps?: ToolStep[];
    /** Non-blocking data_render panels attached to this assistant turn. */
    dataRenders?: DataRenderEvent[];
    handoffProposals?: HandoffProposal[];
    handoff?: HandoffMarker;
    handoffStayHere?: boolean;
    /** Multi-step agent plan (approve before Step-1 hand-off). */
    agentPlan?: AgentPlanView;
    /** Read-only ask_user question bubble (controls dismissed). */
    askUserSummary?: boolean;
    /** Read-only ask_user answer bubble on the user side. */
    askUserAnswer?: boolean;
    sourceAgent?: string;
    /** True when this user turn is a Specialist → caller Return. */
    branchReturn?: boolean;
    /** Platform requested an automatic trunk continue after Return. */
    platformContinue?: boolean;
}

interface AgentPlanSubStepView {
    index: number;
    title: string;
    detail?: string;
    doneWhen?: string;
}

interface AgentPlanStepView {
    index: number;
    title: string;
    detail?: string;
    ownerSkillKey?: string;
    ownerName?: string;
    doneWhen?: string;
    kind?: string;
    /** Workflow Automation task key this step fills. */
    taskKey?: string;
    /** Workflow task display name in the editor tree. */
    taskName?: string;
    workflowKey?: string;
    workflowName?: string;
    /** e.g. each tab in the template — repeated fill pattern. */
    repeatFor?: string;
    subSteps?: AgentPlanSubStepView[];
}

interface AgentPlanView {
    title: string;
    summary?: string;
    currentStepIndex: number;
    /** 1-based sub-step on Current; 0 = whole step. */
    currentSubStepIndex?: number;
    steps: AgentPlanStepView[];
}

interface HandoffProposal {
    targetSkillKey: string;
    name: string;
    reason?: string;
    description?: string;
    score?: number;
    /** Resume existing caller chat (branch return) instead of opening a new Specialist. */
    returnToCaller?: boolean;
    targetSessionKey?: string;
    /**
     * When true, the secondary card is Cancel (dismiss) — this chat cannot finish the work.
     * Used for Workflow → Import Setting / App Builder required handoffs.
     */
    stayAsCancel?: boolean;
}

interface HandoffMarker {
    targetSkillKey: string;
    targetSessionKey: string;
    targetName?: string;
    summary?: string;
    returnToCaller?: boolean;
}

interface ToolStep {
    toolName: string;
    /** Optional label from server (e.g. "call_agent → excel-read-agent"). */
    label?: string;
    args?: string;      // Details from tool_call
    result?: string;    // Details from tool_result
    isSuccess: boolean;
    durationMs?: number;
}

/** File names this turn wrote. Cap list — prefer Result chrome Export for galleries. */
const exportFileLinks = (steps?: ToolStep[]): AgentFileLink[] => {
    const byName = new Map<string, string>();
    for (const s of steps ?? []) {
        const raw = s.result || '';
        const re = /"relativePath"\s*:\s*"([^"\\]+)"/g;
        let m: RegExpExecArray | null;
        while ((m = re.exec(raw)) !== null) {
            const path = m[1].replace(/\\/g, '/');
            // Skip render twin HTML under render/ — Print/Export lives in Result chrome.
            if (path.startsWith('render/')) continue;
            const name = path.split('/').filter(Boolean).pop();
            if (name) byName.set(name, path);
        }
    }
    const all = Array.from(byName.entries()).map(([name, path]) => ({ name, path }));
    // Keep chat tidy: at most 2 file links in-thread.
    return all.slice(0, 2);
};

interface TurnActivity {
    turnIndex: number;  // which user message this belongs to
    steps: ToolStep[];
    isComplete: boolean;
}

interface SaveSkillDraft {
    name: string;
    description: string;
    content: string;
}

function chatSavedSkillFromSession(
    loaded: {
        SavedSkill?: { SkillId?: number; skillId?: number; SkillName?: string | null; skillName?: string | null } | null;
        savedSkill?: { SkillId?: number; skillId?: number; SkillName?: string | null; skillName?: string | null } | null;
    } | null,
): { skillId: number; skillName: string } | null {
    const ss = loaded?.SavedSkill ?? loaded?.savedSkill;
    const skillName = (ss?.SkillName ?? ss?.skillName ?? '').trim();
    if (!skillName) return null;
    const skillId = Number(ss?.SkillId ?? ss?.skillId ?? 0);
    return { skillId: Number.isFinite(skillId) && skillId > 0 ? skillId : 0, skillName };
}

interface PlanEvent {
    PlanSummary: string;
}

interface Props {
    skillKey: string;
    testMode?: boolean;
    /** AppGenericAgentSession.SessionKey. Sidebar Chat Management passes a GUID; Agent Management Run omits it. */
    chatSessionKey?: string | null;
    chatTitle?: string | null;
    showChatListButton?: boolean;
    onOpenChatList?: () => void;
    onConversationChanged?: () => void;
    /** After a confirmed hand-off, run the seeded user summary once. */
    autoRunPendingUser?: boolean;
    onAutoRunStarted?: () => void;
    /** After LoadChat, if idle, send once (e.g. Import Setting editor handoff). */
    autoContinueMessage?: string | null;
    /** When true, autoContinueMessage runs only if the chat has no real user turns yet. */
    autoContinueOnlyIfEmpty?: boolean;
    getHostContext?: () => string | undefined;
    onHostTool?: (toolName: string, args: any) => Promise<unknown>;
    /** Fired when a run ends (Done / Error) — polling already stopped. */
    onRunComplete?: () => void;
    /** Form dock: square panel chrome. Full Agent Chat page stays rounded. */
    squareChrome?: boolean;
    onHidePanel?: () => void;
    /** Stack chat and activity vertically for narrow embedded surfaces. */
    stackedLayout?: boolean;
}

const snippet = (s?: string | null, max = 300) =>
    !s ? '' : s.length > max ? s.slice(0, max) + '…' : s;

/** Strip leading LLM junk before a step title like [Linear]… (not before TODO [x] lines). */
const sanitizeAgentDisplayText = (raw?: string | null): string => {
    if (!raw) return '';
    let s = raw.trim();
    // ###[Title] at start → [Title]
    if (/^#{1,6}\s*\[/.test(s)) {
        s = s.replace(/^#{1,6}\s*/, '').trim();
    }
    // Inline junk before first [StepTitle] on the same line (e.g. "巧妙 eyes0123…###[Linear] …")
    const m = s.match(/^([^\n[\]]{1,80}?)((?:#{1,6}\s*)?\[[A-Za-z][^\]]{1,80}\])/);
    if (m && m[1] && !/^\s*$/.test(m[1])) {
        return (m[2].replace(/^#{1,6}\s*/, '') + s.slice(m[0].length)).trim();
    }
    return s;
};

/** Format ask_user answers so Q&A stays in the chat after the Question card closes. */
const formatAskUserAnswerSummary = (
    ask: AskUserEvent,
    answers: Record<string, string>,
    selectedIds: string[],
    freeText: string,
    cancelled: boolean,
): string => {
    if (cancelled) return '(cancelled)';
    const mode = (ask.Mode || 'text').toLowerCase();
    if (mode === 'single_choice' || mode === 'multi_choice') {
        const opts = ask.Options ?? [];
        const labels = selectedIds.map(id => {
            const opt = opts.find(o => String(o.Id ?? '') === id);
            return opt?.Display || id;
        });
        return labels.length > 0 ? labels.join(', ') : '(no selection)';
    }
    if (ask.Fields && ask.Fields.length > 0) {
        const lines = ask.Fields.map(field => {
            const resolved = resolveAskUserField(field);
            const raw = answers[resolved.name] ?? '';
            if (!raw) return `${resolved.label}: (empty)`;
            if (resolved.isSelect || resolved.isRadio) {
                const opt = resolved.options.find(o => String(o.Id ?? '') === raw);
                return `${resolved.label}: ${opt?.Display || raw}`;
            }
            return `${resolved.label}: ${raw}`;
        });
        return lines.join('\n');
    }
    return freeText.trim() || '(empty)';
};

/** Normalize ask_user option Display so multi-line lists render (real newlines or literal \n). */
const formatAskUserOptionDisplay = (raw?: string | null, fallback = ''): string => {
    let s = (raw ?? fallback ?? '').replace(/\r\n/g, '\n').replace(/\\n/g, '\n');
    // Model sometimes wraps preferred options in **bold** / __bold__ — peer choices must look equal.
    s = s.replace(/\*\*(.+?)\*\*/g, '$1').replace(/__(.+?)__/g, '$1');
    return s.trimEnd();
};

/** Short title / first line for long ask_user prompts (expand UI later). */
const formatAskUserQuestionSummary = (prompt?: string | null, maxLen = 220): string => {
    if (!prompt || !prompt.trim()) return '(question)';
    const s = prompt.trim().replace(/\r\n/g, '\n');
    const titleMatch = s.match(/^(?:#{1,6}\s*)?(\[[^\]]{1,80}\])/m);
    let line = titleMatch?.[1]?.trim()
        ?? (s.includes('\n') ? s.slice(0, s.indexOf('\n')).trim() : s);
    if (line.length > maxLen) line = `${line.slice(0, maxLen).trimEnd()}…`;
    return line || '(question)';
};

/** Try parse a string that may be JSON (including truncated / double-escaped blobs). */
const tryParseJsonish = (s: string): unknown | undefined => {
    const t = s.trim();
    if (!t) return undefined;
    try { return JSON.parse(t); } catch { /* continue */ }
    // Truncated with … — try closing braces/brackets for partial display
    if (/[…\u2026]$/.test(t) || t.endsWith('...')) {
        const base = t.replace(/[…\u2026]+$/, '').replace(/\.\.\.$/, '');
        for (const suffix of ['}', '"]}', '"}]}', ']', '" ] }']) {
            try { return JSON.parse(base + suffix); } catch { /* try next */ }
        }
    }
    return undefined;
};

/** Recursively expand stringified JSON fields (e.g. valueJson / value). */
const deepExpandJson = (v: unknown, depth = 0): unknown => {
    if (depth > 6 || v == null) return v;
    if (typeof v === 'string') {
        const parsed = tryParseJsonish(v);
        if (parsed !== undefined && (typeof parsed === 'object'))
            return deepExpandJson(parsed, depth + 1);
        // Unescape common sequences for readability when still a plain string
        if (v.includes('\\n') || v.includes('\\t') || v.includes('\\"'))
            return v.replace(/\\n/g, '\n').replace(/\\t/g, '\t').replace(/\\"/g, '"');
        return v;
    }
    if (Array.isArray(v)) return v.map(x => deepExpandJson(x, depth + 1));
    if (typeof v === 'object') {
        const out: Record<string, unknown> = {};
        for (const [k, val] of Object.entries(v as Record<string, unknown>)) {
            // Prefer "value" over legacy double-encoded "valueJson"
            if ((k === 'valueJson' || k === 'value') && typeof val === 'string') {
                const parsed = tryParseJsonish(val);
                out[k === 'valueJson' ? 'value' : k] = parsed !== undefined
                    ? deepExpandJson(parsed, depth + 1)
                    : deepExpandJson(val, depth + 1);
                continue;
            }
            out[k] = deepExpandJson(val, depth + 1);
        }
        return out;
    }
    return v;
};

/** Pretty-print tool Args/Result for human reading. */
const formatToolPayload = (raw?: string | null, max = 4000): string => {
    if (raw == null || raw === '' || raw === 'null') return '';
    const parsed = tryParseJsonish(raw);
    if (parsed !== undefined) {
        const pretty = JSON.stringify(deepExpandJson(parsed), null, 2);
        return snippet(pretty, max);
    }
    // Not JSON — unescape common sequences for readability
    const unescaped = raw.replace(/\\n/g, '\n').replace(/\\t/g, '\t').replace(/\\"/g, '"');
    return snippet(unescaped, max);
};

/** Split backend ## SQL / ## Input / ## Output (or ## Error) sections for labeled Tool Activity. */
const parseIoSections = (raw?: string | null): Array<{ label: string; body: string }> => {
    if (raw == null || raw === '' || raw === 'null') return [];
    const text = raw.replace(/\r\n/g, '\n').trim();
    const re = /^##\s+(SQL|Input|Output|Error)\s*$/gim;
    const matches: Array<{ label: string; index: number; headerLen: number }> = [];
    let m: RegExpExecArray | null;
    while ((m = re.exec(text)) !== null) {
        matches.push({ label: (m[1] || '').trim(), index: m.index, headerLen: m[0].length });
    }
    if (matches.length === 0) return [];
    const sections: Array<{ label: string; body: string }> = [];
    for (let i = 0; i < matches.length; i++) {
        const cur = matches[i];
        const start = cur.index + cur.headerLen;
        const end = i + 1 < matches.length ? matches[i + 1].index : text.length;
        let body = text.slice(start, end).trim();
        // Strip fenced code wrappers from ToolIoFormatter
        const fence = body.match(/^```(?:sql|json)?\s*\n?([\s\S]*?)\n?```$/i);
        if (fence) body = fence[1].trim();
        if (cur.label && body) sections.push({ label: cur.label, body });
    }
    return sections;
};

const renderIoPayload = (
    raw: string | null | undefined,
    themeLabel: string,
    fallbackLabel: string,
): React.ReactNode => {
    const sections = parseIoSections(raw);
    if (sections.length > 0) {
        return (
            <>
                {sections.map((sec, i) => (
                    <div key={`${sec.label}-${i}`}>
                        <div className="text-xs opacity-40 mb-0.5">{sec.label}</div>
                        <pre className={`text-xs whitespace-pre-wrap break-all opacity-70 ${themeLabel}`}>
                            {formatToolPayload(sec.body)}
                        </pre>
                    </div>
                ))}
            </>
        );
    }
    if (!raw) return null;
    return (
        <div>
            <div className="text-xs opacity-40 mb-0.5">{fallbackLabel}</div>
            <pre className={`text-xs whitespace-pre-wrap break-all opacity-70 ${themeLabel}`}>
                {formatToolPayload(raw)}
            </pre>
        </div>
    );
};

/** Normalize tool result text — literal "null" from void tools is not useful. */
const displayResult = (result?: string | null) => {
    if (result == null || result === '' || result === 'null') return null;
    return result;
};

const parseHandoffProposal = (raw: unknown): HandoffProposal | null => {
    if (!raw || typeof raw !== 'object') return null;
    const o = raw as Record<string, unknown>;
    const targetSkillKey = String(o.targetSkillKey ?? o.TargetSkillKey ?? '').trim();
    if (!targetSkillKey) return null;
    const reason = o.reason ?? o.Reason;
    const description = o.description ?? o.Description;
    const scoreRaw = o.score ?? o.Score;
    const score = typeof scoreRaw === 'number' ? scoreRaw : Number(scoreRaw);
    const returnToCaller = !!(o.returnToCaller ?? o.ReturnToCaller);
    const targetSessionKey = String(o.targetSessionKey ?? o.TargetSessionKey ?? '').trim();
    const stayAsCancel = !!(o.stayAsCancel ?? o.StayAsCancel);
    return {
        targetSkillKey,
        name: String(o.name ?? o.Name ?? targetSkillKey),
        reason: reason == null ? undefined : String(reason),
        description: description == null ? undefined : String(description),
        score: Number.isFinite(score) ? score : undefined,
        returnToCaller: returnToCaller || undefined,
        targetSessionKey: targetSessionKey || undefined,
        stayAsCancel: stayAsCancel || undefined,
    };
};

const parseHandoffMarker = (raw: unknown): HandoffMarker | undefined => {
    if (!raw || typeof raw !== 'object') return undefined;
    const o = raw as Record<string, unknown>;
    const targetSkillKey = String(o.targetSkillKey ?? o.TargetSkillKey ?? '').trim();
    const targetSessionKey = String(o.targetSessionKey ?? o.TargetSessionKey ?? '').trim();
    if (!targetSkillKey || !targetSessionKey) return undefined;
    const targetName = o.targetName ?? o.TargetName ?? o.name ?? o.Name;
    const summary = o.summary ?? o.Summary;
    return {
        targetSkillKey,
        targetSessionKey,
        targetName: targetName == null ? undefined : String(targetName),
        summary: summary == null ? undefined : String(summary),
        returnToCaller: !!(o.returnToCaller ?? o.ReturnToCaller) || undefined,
    };
};

const parseStoredHandoffProposals = (stored: StoredChatMessage): HandoffProposal[] | undefined => {
    const raw = stored.handoffProposals ?? stored.HandoffProposals;
    if (!Array.isArray(raw)) return undefined;
    const list = raw.map(parseHandoffProposal).filter((x): x is HandoffProposal => !!x);
    return list.length > 0 ? list : undefined;
};

const parseAgentPlan = (raw: unknown): AgentPlanView | undefined => {
    if (!raw) return undefined;
    let o: Record<string, unknown> | null = null;
    if (typeof raw === 'string') {
        try { o = JSON.parse(raw) as Record<string, unknown>; } catch { return undefined; }
    } else if (typeof raw === 'object') {
        o = raw as Record<string, unknown>;
    }
    if (!o) return undefined;
    const stepsRaw = o.steps ?? o.Steps;
    if (!Array.isArray(stepsRaw) || stepsRaw.length === 0) return undefined;
    const steps: AgentPlanStepView[] = stepsRaw.map((s, i) => {
        const step = (s && typeof s === 'object') ? s as Record<string, unknown> : {};
        const indexRaw = step.index ?? step.Index ?? i;
        const index = typeof indexRaw === 'number' ? indexRaw : Number(indexRaw);
        // Prefer one array; if both camel + Pascal were stored, concat then dedupe (LLM often repeats 2.1/2.2/2.3).
        const subCamel = Array.isArray(step.subSteps) ? step.subSteps as unknown[] : [];
        const subPascal = Array.isArray(step.SubSteps) ? step.SubSteps as unknown[] : [];
        const subRaw = subCamel.length > 0
            ? (subPascal.length > 0 && subPascal !== subCamel ? [...subCamel, ...subPascal] : subCamel)
            : subPascal;
        const mappedSubs = subRaw.map((ss, j) => {
            const sub = (ss && typeof ss === 'object') ? ss as Record<string, unknown> : {};
            const siRaw = sub.index ?? sub.Index ?? (j + 1);
            const si = typeof siRaw === 'number' ? siRaw : Number(siRaw);
            return {
                index: Number.isFinite(si) ? si : (j + 1),
                title: String(sub.title ?? sub.Title ?? `Sub-step ${j + 1}`).trim() || `Sub-step ${j + 1}`,
                detail: (() => {
                    const d = sub.detail ?? sub.Detail;
                    return d == null || !String(d).trim() ? undefined : String(d).trim();
                })(),
                doneWhen: (() => {
                    const d = sub.doneWhen ?? sub.DoneWhen;
                    return d == null || !String(d).trim() ? undefined : String(d).trim();
                })(),
            };
        });
        const seenSub = new Set<string>();
        const subSteps: AgentPlanSubStepView[] | undefined = mappedSubs.length > 0
            ? mappedSubs.filter((sub) => {
                const key = `${sub.title}\n${sub.detail ?? ''}`;
                if (seenSub.has(key)) return false;
                seenSub.add(key);
                return true;
            }).slice(0, 8).map((sub, j) => ({ ...sub, index: j + 1 }))
            : undefined;
        return {
            index: Number.isFinite(index) ? index : i,
            title: String(step.title ?? step.Title ?? `Step ${i + 1}`).trim() || `Step ${i + 1}`,
            detail: (() => {
                const d = step.detail ?? step.Detail;
                return d == null || !String(d).trim() ? undefined : String(d).trim();
            })(),
            ownerSkillKey: (() => {
                const k = step.ownerSkillKey ?? step.OwnerSkillKey;
                return k == null || !String(k).trim() ? undefined : String(k).trim();
            })(),
            ownerName: (() => {
                const n = step.ownerName ?? step.OwnerName;
                return n == null || !String(n).trim() ? undefined : String(n).trim();
            })(),
            doneWhen: (() => {
                const d = step.doneWhen ?? step.DoneWhen;
                return d == null || !String(d).trim() ? undefined : String(d).trim();
            })(),
            kind: (() => {
                const k = step.kind ?? step.Kind;
                return k == null || !String(k).trim() ? undefined : String(k).trim().toLowerCase();
            })(),
            taskKey: (() => {
                const k = step.taskKey ?? step.TaskKey;
                return k == null || !String(k).trim() ? undefined : String(k).trim();
            })(),
            taskName: (() => {
                const n = step.taskName ?? step.TaskName;
                return n == null || !String(n).trim() ? undefined : String(n).trim();
            })(),
            workflowKey: (() => {
                const k = step.workflowKey ?? step.WorkflowKey;
                return k == null || !String(k).trim() ? undefined : String(k).trim();
            })(),
            workflowName: (() => {
                const n = step.workflowName ?? step.WorkflowName;
                return n == null || !String(n).trim() ? undefined : String(n).trim();
            })(),
            repeatFor: (() => {
                const r = step.repeatFor ?? step.RepeatFor;
                return r == null || !String(r).trim() ? undefined : String(r).trim();
            })(),
            subSteps: subSteps && subSteps.length > 0 ? subSteps : undefined,
        };
    });
    const curRaw = o.currentStepIndex ?? o.CurrentStepIndex ?? 0;
    const currentStepIndex = typeof curRaw === 'number' ? curRaw : Number(curRaw);
    const subCurRaw = o.currentSubStepIndex ?? o.CurrentSubStepIndex ?? 0;
    const currentSubStepIndex = typeof subCurRaw === 'number' ? subCurRaw : Number(subCurRaw);
    return {
        title: String(o.title ?? o.Title ?? 'Plan').trim() || 'Plan',
        summary: (() => {
            const s = o.summary ?? o.Summary;
            return s == null || !String(s).trim() ? undefined : String(s).trim();
        })(),
        currentStepIndex: Number.isFinite(currentStepIndex) ? currentStepIndex : 0,
        currentSubStepIndex: Number.isFinite(currentSubStepIndex) ? currentSubStepIndex : 0,
        steps,
    };
};

const parseStoredAgentPlan = (stored: StoredChatMessage): AgentPlanView | undefined =>
    parseAgentPlan(stored.agentPlan ?? stored.AgentPlan ?? stored.trunkPlan ?? stored.TrunkPlan);

const latestAgentPlanFromMessages = (msgs: ChatMessage[] | null | undefined): AgentPlanView | undefined => {
    if (!msgs || msgs.length === 0) return undefined;
    for (let i = msgs.length - 1; i >= 0; i--) {
        const p = msgs[i]?.agentPlan;
        if (p && (p.steps?.length ?? 0) > 0) return p;
    }
    return undefined;
};

/** True when the last trunk signal is a Return that still needs a real continue turn. */
const needsPlatformTrunkResume = (
    msgs: ChatMessage[] | null | undefined,
    isRunningNow: boolean,
): boolean => {
    if (isRunningNow || !msgs || msgs.length === 0) return false;
    let returnIdx = -1;
    for (let i = msgs.length - 1; i >= 0; i--) {
        const m = msgs[i];
        if (!m || m.role !== 'user' || m.askUserAnswer) continue;
        const c = (m.content || '').trim();
        if (m.branchReturn || m.platformContinue || /^returned from\b/i.test(c)) {
            returnIdx = i;
            break;
        }
        // Stop at the first real user turn that is not a return.
        if (c && c !== SESSION_START && !c.startsWith('[platform_continue]')) break;
    }
    if (returnIdx < 0) return false;
    for (let i = returnIdx + 1; i < msgs.length; i++) {
        const m = msgs[i];
        if (!m || m.role !== 'assistant') continue;
        const c = (m.content || '').trim();
        // Plan snapshot alone does not count as trunk work.
        if ((/agent plan updated after return/i.test(c) || /agent plan carried from/i.test(c))
            && !(m.toolSteps?.length) && !(m.handoffProposals?.length)) {
            continue;
        }
        if ((m.toolSteps?.length ?? 0) > 0) return false;
        if ((m.handoffProposals?.length ?? 0) > 0) return false;
        if (m.handoff) return false;
        if (c && !/agent plan updated after return/i.test(c)) return false;
    }
    return true;
};

const findSkillKeyInValue = (v: unknown, depth = 0): string | undefined => {
    if (depth > 4 || v == null) return undefined;
    if (typeof v === 'string') {
        const t = v.trim();
        if (t && !t.includes(' ') && t.length < 100 && /^[a-zA-Z0-9][\w.-]*$/.test(t)) {
            // likely a skill key when found under a target* property — caller filters
            return t;
        }
        return undefined;
    }
    if (Array.isArray(v)) {
        for (const item of v) {
            const f = findSkillKeyInValue(item, depth + 1);
            if (f) return f;
        }
        return undefined;
    }
    if (typeof v === 'object') {
        const obj = v as Record<string, unknown>;
        for (const [k, val] of Object.entries(obj)) {
            if (/target.*skill|skill.*key|skillKey/i.test(k) && typeof val === 'string' && val.trim())
                return val.trim();
        }
        for (const val of Object.values(obj)) {
            const f = findSkillKeyInValue(val, depth + 1);
            if (f) return f;
        }
    }
    return undefined;
};

/** Extract call_agent targetSkillKey from serialized tool args. */
const parseCallAgentTarget = (args?: string | null, knownKeys?: Record<string, string>): string | undefined => {
    if (!args) return undefined;
    try {
        const o = JSON.parse(args);
        const fromProp = findSkillKeyInValue(o);
        if (fromProp) return fromProp;
    } catch { /* ignore */ }
    const m = /targetSkillKey["']?\s*[:=]\s*["']([^"']+)/i.exec(args);
    if (m?.[1]?.trim()) return m[1].trim();
    if (knownKeys) {
        for (const key of Object.keys(knownKeys)) {
            if (new RegExp(`["']${key.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}["']`).test(args))
                return key;
        }
    }
    return undefined;
};

/** "call_agent → excel-read-agent" or "call_agent → excel-read-agent — done (9s)" */
const extractCallAgentKeyFromLabel = (label?: string | null): string | undefined => {
    if (!label || !/call_agent\s*→/i.test(label)) return undefined;
    const after = label.split('→')[1];
    if (!after) return undefined;
    return after.split('—')[0].split('|')[0].trim() || undefined;
};

const toolTitle = (toolName: string, args?: string | null, skillNames?: Record<string, string>, label?: string) => {
    const fromLabel = extractCallAgentKeyFromLabel(label);
    if (fromLabel) {
        const display = skillNames?.[fromLabel];
        return display && display !== fromLabel ? `call_agent: ${display}` : `call_agent: ${fromLabel}`;
    }
    if (!/^call_agent$/i.test(toolName)) return toolName;
    const key = parseCallAgentTarget(args, skillNames);
    if (!key) return toolName;
    const display = skillNames?.[key];
    return display && display !== key ? `call_agent: ${display}` : `call_agent: ${key}`;
};

/** Runtime-injected platform tools (not from library subscription or private ToolRegister). */
const isSystemBuiltInTool = (toolName: string) => /^ask_user$/i.test(toolName || '');

const toolTooltip = (toolName: string, args?: string | null, skillNames?: Record<string, string>, label?: string) => {
    if (isSystemBuiltInTool(toolName)) {
        return 'ask_user — system built-in (auto-injected for Interactive agents). No tool set subscription or private tool registration needed.';
    }
    let key = extractCallAgentKeyFromLabel(label);
    if (!key && /^call_agent$/i.test(toolName))
        key = parseCallAgentTarget(args, skillNames);
    if (!key) return toolName;
    const display = skillNames?.[key];
    if (display && display !== key) return `SkillKey: ${key}\nDisplayName: ${display}`;
    return `SkillKey: ${key}`;
};

const SharedAgentChat: React.FC<Props> = ({
    skillKey,
    testMode,
    chatSessionKey,
    chatTitle,
    showChatListButton,
    onOpenChatList,
    onConversationChanged,
    autoRunPendingUser,
    onAutoRunStarted,
    autoContinueMessage,
    autoContinueOnlyIfEmpty,
    getHostContext,
    onHostTool,
    onRunComplete,
    squareChrome,
    onHidePanel,
    stackedLayout,
}) => {
    const { addTabAndNavigate } = useTabNavigation();
    const { theme, t } = useTheme();
    const displayName = useSelector((s: RootState) => String(s.userSession?.userContext?.DisplayName || ''));
    const [messages, setMessages] = useState<ChatMessage[]>([]);
    /** Canonical plan for sticky Plan Rail (updated on agent_plan OnStep + message restore). */
    const [liveAgentPlan, setLiveAgentPlan] = useState<AgentPlanView | undefined>(undefined);
    const [resumeBusy, setResumeBusy] = useState(false);
    const [turnActivities, setTurnActivities] = useState<TurnActivity[]>([]);
    const [currentTurnIndex, setCurrentTurnIndex] = useState(0);
    const [input, setInput] = useState('');
    const [composerFocus, setComposerFocus] = useState(false);
    const [openRenderKey, setOpenRenderKey] = useState<string | null>(null);
    const [openRender, setOpenRender] = useState<DataRenderEvent | null>(null);
    const autoOpenedRender = useRef<string | null>(null);
    const liveResultOpen = useRef(false);
    const [isRunning, setIsRunning] = useState(false);
    /** False until tab-cache / LoadChat (or LoadSession) hydration finishes — locks composer + welcome. */
    const [historyReady, setHistoryReady] = useState(false);
    const historyReadyRef = useRef(false);
    historyReadyRef.current = historyReady;
    const [pendingPlan, setPendingPlan] = useState<PlanEvent | null>(null);
    const [pendingSchema, setPendingSchema] = useState<SchemaConfirmEventDto | null>(null);
    const [pendingAskUser, setPendingAskUser] = useState<AskUserEvent | null>(null);
    const [askAnswers, setAskAnswers] = useState<Record<string, string>>({});
    const [askSelectedIds, setAskSelectedIds] = useState<string[]>([]);
    const [askFreeText, setAskFreeText] = useState('');
    const [sessionId, setSessionId] = useState<string | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [sidebarOpen, setSidebarOpen] = useState(() => !squareChrome);
    const [dockSection, setDockSection] = useState<'chat' | 'tools' | 'files' | 'plan'>('chat');
    const [dockFullscreen, setDockFullscreen] = useState(false);
    const [filesDot, setFilesDot] = useState(false);
    const [overlayMax, setOverlayMax] = useState(false);
    const resultSlotEl = useContext(FormAgentResultSlotContext);
    const formGroupDockEl = useContext(FormGroupDockSlotContext);
    const wasRunningRef = useRef(false);
    const [toolsWidth, setToolsWidth] = useState(288);
    const [renderWidth, setRenderWidth] = useState<number | null>(() => {
        const stored = Number(localStorage.getItem('agentRenderPanelPx'));
        return stored >= 280 ? stored : null;
    });
    const toolsDragRef = useRef(false);
    const composerRef = useRef<HTMLTextAreaElement | null>(null);
    const chatRootRef = useRef<HTMLDivElement | null>(null);
    const [showEarlierTurns, setShowEarlierTurns] = useState(false);
    const [rightTab, setRightTab] = useState<'result' | 'tools' | 'files' | 'memory'>('tools');
    const [resultFullscreen, setResultFullscreen] = useState(false);
    const [uiModules, setUiModules] = useState<Set<AgentChatUiModule>>(() => new Set());
    const [fileSessionKey, setFileSessionKey] = useState<string | null>(null);
    const [expandedTools, setExpandedTools] = useState<Set<string>>(new Set());
    const [skillDisplayNames, setSkillDisplayNames] = useState<Record<string, string>>({});
    const [skillExecutionMode, setSkillExecutionMode] = useState<string>('Interactive');
    const [saveSkillOpen, setSaveSkillOpen] = useState(false);
    const [saveSkillPhase, setSaveSkillPhase] = useState<'choose' | 'form'>('form');
    const [saveSkillMode, setSaveSkillMode] = useState<'create' | 'edit' | 'regenerate'>('create');
    const [saveSkillDraft, setSaveSkillDraft] = useState<SaveSkillDraft | null>(null);
    const [saveSkillBusy, setSaveSkillBusy] = useState(false);
    const [saveSkillError, setSaveSkillError] = useState<string | null>(null);
    const [saveSkillDone, setSaveSkillDone] = useState<string | null>(null);
    const [saveSkillOverwritePending, setSaveSkillOverwritePending] = useState(false);
    const saveSkillExistingNamesRef = useRef<Set<string>>(new Set());
    const chatSavedSkillNameRef = useRef<string | null>(null);
    const chatSavedSkillIdRef = useRef(0);
    const [handoffBusyKey, setHandoffBusyKey] = useState<string | null>(null);
    const scrollRef = useRef<HTMLDivElement | null>(null);
    // Track in-progress tool calls (call event received, result pending)
    const pendingCallRef = useRef<Map<string, { args?: string; startedAt: number }>>(new Map());
    const sessionStartFiredRef = useRef(false);
    const skillExecutionModeRef = useRef('Interactive');
    const runAgentTurnRef = useRef<(opts: {
        userMessage: string;
        hideUserBubble?: boolean;
        historyBase?: ChatMessage[];
    }) => Promise<void>>(async () => {});
    const messagesRef = useRef<ChatMessage[]>([]);
    const sessionIdRef = useRef<string | null>(null);
    const currentTurnIndexRef = useRef(0);
    const isRunningRef = useRef(false);
    const pendingAskUserRef = useRef<AskUserEvent | null>(null);
    /** Synchronous re-entry guard: a second click before the first answer is processed must be ignored. */
    const askSubmittingRef = useRef(false);
    const pendingPlanRef = useRef<PlanEvent | null>(null);
    const pendingSchemaRef = useRef<SchemaConfirmEventDto | null>(null);
    const pendingScaffoldFillRef = useRef<string | null>(null);
    const pendingBuilderTransactionRef = useRef<{ transactionId: number; name: string } | null>(null);
    const mountedRef = useRef(true);
    const turnActivitiesRef = useRef<TurnActivity[]>([]);
    const skillKeyRef = useRef(skillKey);
    const tabKeyRef = useRef<string | null>(null);
    const askAnswersRef = useRef<Record<string, string>>({});
    const askSelectedIdsRef = useRef<string[]>([]);
    const askFreeTextRef = useRef('');

    messagesRef.current = messages;
    sessionIdRef.current = sessionId;
    currentTurnIndexRef.current = currentTurnIndex;
    isRunningRef.current = isRunning;
    pendingAskUserRef.current = pendingAskUser;
    pendingPlanRef.current = pendingPlan;
    pendingSchemaRef.current = pendingSchema;
    skillExecutionModeRef.current = skillExecutionMode;
    turnActivitiesRef.current = turnActivities;
    skillKeyRef.current = skillKey;
    askAnswersRef.current = askAnswers;
    askSelectedIdsRef.current = askSelectedIds;
    askFreeTextRef.current = askFreeText;
    const chatSessionKeyRef = useRef<string | null>(chatSessionKey ?? null);
    chatSessionKeyRef.current = chatSessionKey ?? null;
    const autoRunPendingUserRef = useRef(!!autoRunPendingUser);
    autoRunPendingUserRef.current = !!autoRunPendingUser;
    const autoContinueMessageRef = useRef((autoContinueMessage || '').trim());
    autoContinueMessageRef.current = (autoContinueMessage || '').trim();
    const autoContinueOnlyIfEmptyRef = useRef(!!autoContinueOnlyIfEmpty);
    autoContinueOnlyIfEmptyRef.current = !!autoContinueOnlyIfEmpty;
    const autoContinueFiredRef = useRef(false);
    const lastAutoContinueMsgRef = useRef('');
    const onAutoRunStartedRef = useRef(onAutoRunStarted);
    onAutoRunStartedRef.current = onAutoRunStarted;
    const isGeneralAgent = isGeneralAgentKey(skillKey);

    const railPlan = useMemo(
        () => liveAgentPlan || latestAgentPlanFromMessages(messages),
        [liveAgentPlan, messages],
    );
    const firstAgentPlanMsgIdx = useMemo(() => {
        for (let i = 0; i < messages.length; i++) {
            if ((messages[i]?.agentPlan?.steps?.length ?? 0) > 0) return i;
        }
        return -1;
    }, [messages]);
    const showTrunkResume = useMemo(
        () => needsPlatformTrunkResume(messages, isRunning),
        [messages, isRunning],
    );
    const openPlanTab = useCallback(() => setDockSection('plan'), []);

    useEffect(() => {
        const fromMsgs = latestAgentPlanFromMessages(messages);
        if (fromMsgs) setLiveAgentPlan(fromMsgs);
    }, [messages]);

    const handleResumeTrunk = () => {
        if (resumeBusy || isRunningRef.current) return;
        setResumeBusy(true);
        void runAgentTurnRef.current({
            userMessage: PLATFORM_TRUNK_RESUME_MESSAGE,
            hideUserBubble: true,
        }).finally(() => {
            setResumeBusy(false);
        });
    };

    // Late-arriving autoContinue (e.g. Return stash while Workflow list dock already mounted).
    useEffect(() => {
        const msg = (autoContinueMessage || '').trim();
        if (!msg || msg === lastAutoContinueMsgRef.current) return;
        if (!historyReadyRef.current) return;
        if (isRunningRef.current || pendingAskUserRef.current || genericAgentSvc.isPolling()) return;
        lastAutoContinueMsgRef.current = msg;
        autoContinueFiredRef.current = true;
        queueMicrotask(() => {
            void runAgentTurnRef.current({
                userMessage: msg,
                hideUserBubble: true,
            });
        });
    }, [autoContinueMessage]);

    const historyRenderKeys = useRef<Set<string>>(new Set());

    const collectPanelKeys = (list: ChatMessage[]) => {
        const keys: string[] = [];
        list.forEach(m => {
            if (m.role !== 'assistant' || !m.dataRenders?.length) return;
            m.dataRenders.forEach((dr, r) => {
                const placed = placeRender(dr);
                if (placed.panel) keys.push(renderKey(placed.panel, r));
            });
        });
        return keys;
    };

    useEffect(() => {
        setOpenRender(null);
        setOpenRenderKey(null);
        setRightTab('tools');
        autoOpenedRender.current = null;
        liveResultOpen.current = false;
        historyRenderKeys.current = new Set();
    }, [chatSessionKey, skillKey]);

    useEffect(() => {
        for (let i = messages.length - 1; i >= 0; i--) {
            const m = messages[i];
            if (m.role !== 'assistant') continue;
            if (exportFileLinks(m.toolSteps).length === 0) return;
            setUiModules(prev => {
                if (prev.has('files')) return prev;
                const next = new Set(prev);
                next.add('files');
                return next;
            });
            if (!squareChrome || dockFullscreen) {
                setRightTab('files');
                setSidebarOpen(true);
            }
            return;
        }
    }, [messages, squareChrome, dockFullscreen]);

    useEffect(() => {
        if (!liveResultOpen.current) {
            historyRenderKeys.current = new Set(collectPanelKeys(messages));
            return;
        }
        for (let i = messages.length - 1; i >= 0; i--) {
            const m = messages[i];
            if (m.role !== 'assistant' || !m.dataRenders?.length) continue;
            for (let r = 0; r < m.dataRenders.length; r++) {
                const placed = placeRender(m.dataRenders[r]);
                if (!placed.panel) continue;
                const key = renderKey(placed.panel, r);
                if (historyRenderKeys.current.has(key)) continue;
                if (autoOpenedRender.current === key) return;
                autoOpenedRender.current = key;
                setOpenRenderKey(key);
                setOpenRender(placed.panel);
                if (!squareChrome || dockFullscreen) {
                    setRightTab('result');
                    setSidebarOpen(true);
                }
                return;
            }
        }
    }, [messages, squareChrome, dockFullscreen]);
    const onConversationChangedRef = useRef(onConversationChanged);
    onConversationChangedRef.current = onConversationChanged;
    const getHostContextRef = useRef(getHostContext);
    getHostContextRef.current = getHostContext;
    const onHostToolRef = useRef(onHostTool);
    onHostToolRef.current = onHostTool;
    const onRunCompleteRef = useRef(onRunComplete);
    onRunCompleteRef.current = onRunComplete;

    /** Fallback when Import Setting Agent runs outside the Import Configurator dock (e.g. Agent Management). */
    const [importPickOpen, setImportPickOpen] = useState(false);
    const [importPickHint, setImportPickHint] = useState<string | null>(null);
    const importPickWaiterRef = useRef<{ resolve: (v: unknown) => void } | null>(null);
    /** Workflow live Import FilePath — App File MGT file/folder pick. */
    const [workflowPickOpen, setWorkflowPickOpen] = useState(false);
    const [workflowPickMode, setWorkflowPickMode] = useState<'file' | 'folder'>('file');
    const workflowPickWaiterRef = useRef<{ resolve: (v: unknown) => void } | null>(null);
    const publicFileFolderId = useSelector((state: RootState) => {
        const raw = state.userSession?.userContext?.DictAppSetup?.PublicFileFolderId;
        return raw != null && raw !== '' ? Number(raw) : undefined;
    });

    const finishImportPickWait = (payload: unknown) => {
        const waiter = importPickWaiterRef.current;
        importPickWaiterRef.current = null;
        setImportPickOpen(false);
        setImportPickHint(null);
        if (waiter) waiter.resolve(payload);
    };

    const finishWorkflowPickWait = (payload: unknown) => {
        const waiter = workflowPickWaiterRef.current;
        workflowPickWaiterRef.current = null;
        setWorkflowPickOpen(false);
        if (waiter) waiter.resolve(payload);
    };

    const chatScrollTopRef = useRef(0);
    const stickChatToBottomRef = useRef(true);

    const appendDataRender = (evt: DataRenderEvent) => {
        setMessages(prev => {
            const last = prev[prev.length - 1];
            if (last?.role === 'assistant') {
                const dataRenders = [...(last.dataRenders ?? []), evt];
                return [...prev.slice(0, -1), { ...last, dataRenders }];
            }
            return [...prev, { role: 'assistant', content: '', isStreaming: true, dataRenders: [evt] }];
        });
    };

    const handleDataRenderAction = (evt: DataRenderEvent, actionId: string, selectionJson?: string) => {
        if (isRunningRef.current || pendingAskUserRef.current) return;
        const useUiPrefix = hasUiHtml(evt) || !!(evt.Mode || evt.Layout);
        const lines = [
            useUiPrefix ? '[ui_render_action]' : '[data_render_action]',
            `actionId=${actionId}`,
            `renderId=${evt.RenderId || ''}`,
            `ui=${evt.Ui || evt.Layout || ''}`,
            `mode=${evt.Mode || ''}`,
        ];
        if (selectionJson) lines.push(`selectionJson=${selectionJson}`);
        void runAgentTurnRef.current({ userMessage: lines.join('\n') });
    };

    const appendUiRender = (evt: UiRenderEvent) => {
        appendDataRender(uiRenderToDataRender(evt));
    };

    useEffect(() => {
        if (rightTab === 'files' && !uiModules.has('files')) setRightTab('tools');
        if (rightTab === 'memory' && !uiModules.has('memory')) setRightTab('tools');
        if ((rightTab === 'result' && !openRender)) setRightTab('tools');
    }, [rightTab, uiModules, openRender]);

    useEffect(() => {
        if (!openRender || rightTab !== 'result') setResultFullscreen(false);
    }, [openRender, rightTab]);

    useEffect(() => {
        if (!resultFullscreen) return;
        const onKey = (e: KeyboardEvent) => {
            if (e.key === 'Escape') setResultFullscreen(false);
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, [resultFullscreen]);

    useEffect(() => {
        if (squareChrome && wasRunningRef.current && !isRunning) {
            for (let i = messages.length - 1; i >= 0; i--) {
                if (messages[i].role !== 'assistant') continue;
                if (exportFileLinks(messages[i].toolSteps).length > 0) {
                    setFilesDot(true);
                    break;
                }
            }
        }
        wasRunningRef.current = isRunning;
    }, [isRunning, messages, squareChrome]);

    useEffect(() => {
        if (!squareChrome || dockFullscreen || !openRender) return;
        const onKey = (e: KeyboardEvent) => {
            if (e.key !== 'Escape') return;
            setOpenRender(null);
            setOpenRenderKey(null);
            setOverlayMax(false);
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, [squareChrome, dockFullscreen, openRender]);

    useEffect(() => {
        if (!openRender) setOverlayMax(false);
    }, [openRender]);

    const scrollChatToBottom = () => {
        stickChatToBottomRef.current = true;
        const apply = () => {
            const node = scrollRef.current;
            if (!node) return;
            node.scrollTop = node.scrollHeight;
        };
        // Double rAF: wait for remount + message layout before scrolling.
        requestAnimationFrame(() => requestAnimationFrame(apply));
    };

    const buildSnapshot = (): GenericAgentChatUiSnapshot => ({
        skillKey: skillKeyRef.current,
        chatSessionKey: chatSessionKeyRef.current,
        messages: messagesRef.current.map(m => ({
            ...m,
            thinking: m.thinking || undefined,
            thinkingSteps: m.thinkingSteps?.length ? m.thinkingSteps.map(s => ({ ...s })) : undefined,
            toolSteps: m.toolSteps ? [...m.toolSteps] : undefined,
            dataRenders: m.dataRenders ? [...m.dataRenders] : undefined,
        })),
        turnActivities: turnActivitiesRef.current.map(t => ({
            ...t,
            steps: t.steps.map(s => ({ ...s })),
        })),
        currentTurnIndex: currentTurnIndexRef.current,
        sessionId: sessionIdRef.current,
        pendingAskUser: pendingAskUserRef.current,
        pendingPlan: pendingPlanRef.current,
        pendingSchema: pendingSchemaRef.current,
        askAnswers: { ...askAnswersRef.current },
        askSelectedIds: [...askSelectedIdsRef.current],
        askFreeText: askFreeTextRef.current,
        isRunning: isRunningRef.current,
        error: null,
        skillExecutionMode: skillExecutionModeRef.current,
        chatSavedSkillName: chatSavedSkillNameRef.current,
        chatSavedSkillId: chatSavedSkillIdRef.current || null,
        chatStickToBottom: true,
    });

    const persistSnapshotToTab = () => {
        const tabKey = tabKeyRef.current ?? getActiveTabKey();
        if (!tabKey) return;
        tabKeyRef.current = tabKey;
        saveAgentChatToTabCache(tabKey, buildSnapshot());
    };

    const findLastIdx = <T,>(arr: T[], pred: (item: T) => boolean): number => {
        for (let i = arr.length - 1; i >= 0; i--) if (pred(arr[i])) return i;
        return -1;
    };

    const addStep = (turnIdx: number, patch: Partial<ToolStep> & { toolName: string }) => {
        setTurnActivities(prev => {
            const existing = prev.find(t => t.turnIndex === turnIdx);
            if (existing) {
                const steps = [...existing.steps];
                const idx = findLastIdx(steps, s => s.toolName === patch.toolName && s.result === undefined);
                if (idx >= 0 && (patch.result !== undefined || patch.durationMs !== undefined)) {
                    steps[idx] = { ...steps[idx], ...patch };
                } else {
                    steps.push({ isSuccess: true, ...patch });
                }
                return prev.map(t => t.turnIndex === turnIdx ? { ...t, steps } : t);
            }
            return [...prev, { turnIndex: turnIdx, steps: [{ isSuccess: true, ...patch }], isComplete: false }];
        });
    };

    const buildLiveHandlers = (_turnIdx: number) => ({
        onToken: (token: string) => {
            if (!mountedRef.current) return;
                    setMessages(prev => {
                        const last = prev[prev.length - 1];
                        if (last?.role === 'assistant' && last.isStreaming) {
                            return [...prev.slice(0, -1), { ...last, content: last.content + token }];
                        }
                return [...prev, { role: 'assistant' as const, content: token, isStreaming: true }];
                    });
                },
        onStep: (step: { Type: string; ToolName?: string; Description: string; IsSuccess: boolean; Details?: string }) => {
            if (!mountedRef.current) return;
            const s = step;
            const idx = currentTurnIndexRef.current;
            const appendThinking = (line: string, details?: string) => {
                const bit = (line || '').trim();
                if (!bit && !(details || '').trim()) return;
                const stepItem: ThinkingStep = {
                    description: bit || '…',
                    ...(details?.trim() ? { details: details.trim() } : {}),
                };
                setMessages(prev => {
                    const last = prev[prev.length - 1];
                    if (last?.role === 'assistant' && (last.isStreaming || isRunningRef.current)) {
                        const prevThink = (last.thinking || '').trim();
                        const prevSteps = last.thinkingSteps ? [...last.thinkingSteps] : [];
                        // Only skip exact consecutive duplicates — same tool retries often share
                        // the same one-line description (e.g. "Querying… FROM table") but have
                        // different Details (fixed SQL / success after soft failure).
                        const prevLast = prevSteps[prevSteps.length - 1];
                        const sameAsLast = !!prevLast
                            && prevLast.description === stepItem.description
                            && (prevLast.details || '') === (stepItem.details || '');
                        if (sameAsLast) {
                            return last.isStreaming ? prev : [...prev.slice(0, -1), { ...last, isStreaming: true }];
                        }
                        const nextThink = prevThink ? (bit ? `${prevThink}\n\n${bit}` : prevThink) : bit;
                        const nextSteps = [...prevSteps, stepItem];
                        return [...prev.slice(0, -1), {
                            ...last,
                            thinking: nextThink || last.thinking,
                            thinkingSteps: nextSteps,
                            isStreaming: true,
                        }];
                    }
                    return [...prev, {
                        role: 'assistant' as const,
                        content: '',
                        thinking: bit || undefined,
                        thinkingSteps: [stepItem],
                        isStreaming: true,
                    }];
                });
            };
            if (s.Type === 'builder_transaction_ready' && skillKeyRef.current === 'app-builder' && s.IsSuccess) {
                try {
                    const target = JSON.parse(s.Details || '{}');
                    if (Number(target.transactionId) > 0) pendingBuilderTransactionRef.current = target;
                } catch { /* invalid completion event must not navigate */ }
                return;
            }
            if (s.Type === 'workflow_scaffold_ready') {
                const workflowId = Number(s.Details);
                if (s.IsSuccess && Number.isSafeInteger(workflowId) && workflowId > 0)
                    pendingScaffoldFillRef.current = String(workflowId);
                return;
            }
            if (s.Type === 'agent_plan' || s.Type === 'trunk_plan') {
                const plan = parseAgentPlan((() => {
                    try { return s.Details ? JSON.parse(s.Details) : null; } catch { return null; }
                })());
                if (!plan) return;
                setLiveAgentPlan(plan);
                setMessages(prev => {
                    const last = prev[prev.length - 1];
                    if (last?.role === 'assistant' && (last.isStreaming || isRunningRef.current)) {
                        return [...prev.slice(0, -1), {
                            ...last,
                            agentPlan: plan,
                            isStreaming: true,
                        }];
                    }
                    return [...prev, {
                        role: 'assistant' as const,
                        content: '',
                        agentPlan: plan,
                        isStreaming: true,
                    }];
                });
                return;
            }
            if (s.Type === 'handoff_proposal') {
                const proposal = parseHandoffProposal((() => {
                    try { return s.Details ? JSON.parse(s.Details) : null; } catch { return null; }
                })());
                if (!proposal) return;
                setMessages(prev => {
                    const last = prev[prev.length - 1];
                    const already = (last?.handoffProposals ?? []).some(x => x.targetSkillKey === proposal.targetSkillKey);
                    if (last?.role === 'assistant' && (last.isStreaming || isRunningRef.current)) {
                        if (already) return prev;
                        return [...prev.slice(0, -1), {
                            ...last,
                            handoffProposals: [...(last.handoffProposals ?? []), proposal],
                            isStreaming: true,
                        }];
                    }
                    return [...prev, {
                        role: 'assistant' as const,
                        content: '',
                        handoffProposals: [proposal],
                        isStreaming: true,
                    }];
                });
                return;
            }
            if (s.Type === 'thinking') {
                appendThinking(s.Description || '', s.Details);
                return;
            }
            if (!s.ToolName) return;
            if (s.Type === 'tool_call') {
                // Pre-tool streamed prose: fold into Reasoning only when Think is already active this turn.
                setMessages(prev => {
                    const last = prev[prev.length - 1];
                    if (!(last?.role === 'assistant' && last.isStreaming)) return prev;
                    const draft = (last.content || '').trim();
                    if (!draft) return prev;
                    const prevThink = (last.thinking || '').trim();
                    const prevSteps = last.thinkingSteps;
                    if (!prevThink && !(prevSteps?.length)) {
                        return [...prev.slice(0, -1), { ...last, content: '' }];
                    }
                    const nextThink = prevThink.includes(draft) ? prevThink : `${prevThink}\n\n${draft}`;
                    const nextSteps = prevThink.includes(draft)
                        ? prevSteps
                        : [...(prevSteps || []), { description: draft }];
                    return [...prev.slice(0, -1), {
                        ...last,
                        thinking: nextThink,
                        thinkingSteps: nextSteps,
                        content: '',
                    }];
                });
                pendingCallRef.current.set(s.ToolName, { args: s.Details, startedAt: Date.now() });
                addStep(idx, { toolName: s.ToolName, label: s.Description, args: s.Details, isSuccess: true });
            } else if (s.Type === 'tool_result') {
                const pending = pendingCallRef.current.get(s.ToolName);
                const durationMs = pending ? Date.now() - pending.startedAt : undefined;
                pendingCallRef.current.delete(s.ToolName);
                const resultLabel = extractCallAgentKeyFromLabel(s.Description)
                    ? s.Description.split('—')[0].trim()
                    : undefined;
                addStep(idx, {
                    toolName: s.ToolName,
                    result: s.Details,
                    isSuccess: s.IsSuccess,
                    durationMs,
                    ...(resultLabel ? { label: resultLabel } : {}),
                });
            }
        },
        onPlan: (plan: PlanEvent) => {
            if (!mountedRef.current) return;
            setPendingPlan(plan);
        },
        onSchema: (schema: SchemaConfirmEventDto) => {
            if (!mountedRef.current) return;
            setPendingSchema(schema);
            setIsRunning(true);
            isRunningRef.current = true;
        },
        onHostTool: async (evt: { RequestId?: string; ToolName?: string; ArgsJson?: string }) => {
            const args = (() => {
                try { return evt.ArgsJson ? JSON.parse(evt.ArgsJson) : {}; } catch { return {}; }
            })();
            const toolNameEarly = String(evt.ToolName || '');
            // Import Setting editor open — handle even when Workflow/Form dock supplies onHostTool
            // (WorkflowConfiguratorDock previously returned "not a Workflow host tool" and never opened UI).
            if (toolNameEarly === 'api_cfg_open') {
                const id = Number(args?.settingParameterId ?? args?.apiOperationId ?? 0);
                if (!id || Number.isNaN(id)) {
                    return { ok: false, error: 'settingParameterId is required.' };
                }
                try {
                    addTabAndNavigate(
                        'third-party-api-editor',
                        `API ${id}`,
                        { id },
                        true,
                    );
                    const openResult = {
                        ok: true,
                        opened: true,
                        settingParameterId: id,
                        note: 'Third-Party API editor opened. Fix & Save, then return to chat for capture_sample → create_from_api.',
                    };
                    const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                    setPendingAskUser(null);
                    setPendingPlan(null);
                    setPendingSchema(null);
                    setIsRunning(false);
                    isRunningRef.current = false;
                    setMessages(prev => {
                        const last = prev[prev.length - 1];
                        if (last?.role === 'assistant' && last.isStreaming) {
                            return [...prev.slice(0, -1), {
                                ...last,
                                isStreaming: false,
                                content: (last.content || '').trim()
                                    || `Opened API editor #${id} — fix & Save, then continue in chat.`,
                            }];
                        }
                        return prev;
                    });
                    window.setTimeout(() => {
                        void genericAgentSvc.CancelRun(sid).catch(() => {});
                    }, 300);
                    return openResult;
                } catch (e: any) {
                    return { ok: false, error: e?.message || 'Could not open Third-Party API editor.' };
                }
            }
            if (toolNameEarly === 'import_cfg_open') {
                const kind = String(args?.kind || 'json').toLowerCase();
                const id = Number(args?.settingParameterId ?? args?.dataSetId ?? 0);
                if (!id || Number.isNaN(id)) {
                    return { ok: false, error: 'settingParameterId / dataSetId required.' };
                }
                const isImportSkill =
                    skillKey === IMPORT_CONFIG_SKILL_KEY || skillKey.indexOf('import') >= 0;
                const continueChatKey =
                    (chatSessionKey || '').trim()
                    || (genericAgentSvc.currentChatSessionKey || '').trim()
                    || undefined;
                try {
                    // Same skill → continue chat; cross-skill → stamp caller for returnToCaller.
                    const openMeta = stashBeforeOpenTargetUi({
                        isSameSkill: isImportSkill,
                        continueChatKey,
                        callerSessionKey: continueChatKey,
                        callerSkillKey: skillKey,
                    });
                    if (kind === 'excel') {
                        addTabAndNavigate(
                            'excel-table-import-editor',
                            `Excel Import ${id}`,
                            {
                                id,
                                ...(openMeta.continuedChat && continueChatKey
                                    ? { continueChatKey }
                                    : {}),
                            },
                            true,
                        );
                    } else {
                        const jsonFileImport = kind === 'json';
                        addTabAndNavigate(
                            'rest-api-import-editor',
                            jsonFileImport ? `JSON Import ${id}` : `API Import ${id}`,
                            {
                                id,
                                jsonFileImport,
                                ...(openMeta.continuedChat && continueChatKey
                                    ? { continueChatKey }
                                    : {}),
                            },
                            true,
                        );
                    }
                    const openResult = {
                        ok: true,
                        opened: true,
                        handedOff: true,
                        endListRun: true,
                        kind,
                        id,
                        fromWorkflowOrOtherAgent: openMeta.fromOtherAgent,
                        continuedChat: openMeta.continuedChat,
                        note: openMeta.continuedChat
                            ? 'Editor opened; this Import chat must stop. Editor Configurator continues mapping.'
                            : 'Import Setting Editor opened from caller Agent. STOP this turn — continue mapping in the Import Setting tab; Return when branch is done.',
                    };
                    const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                    setPendingAskUser(null);
                    setPendingPlan(null);
                    setPendingSchema(null);
                    setIsRunning(false);
                    isRunningRef.current = false;
                    setMessages(prev => {
                        const last = prev[prev.length - 1];
                        if (last?.role === 'assistant' && last.isStreaming) {
                            return [...prev.slice(0, -1), {
                                ...last,
                                isStreaming: false,
                                content: (last.content || '').trim()
                                    || 'Opened Import Setting Editor — continue mapping in that tab.',
                            }];
                        }
                        return prev;
                    });
                    window.setTimeout(() => {
                        void genericAgentSvc.CancelRun(sid).catch(() => {});
                    }, 300);
                    return openResult;
                } catch (e: any) {
                    return { ok: false, error: e?.message || 'Could not open Import Setting editor.' };
                }
            }
            // Workflow live Import FilePath — handle here even when Configurator dock supplies onHostTool.
            if (
                toolNameEarly === 'workflow_pick_live_import_source'
                && (skillKey === WORKFLOW_CONFIG_SKILL_KEY || skillKey.indexOf('workflow') >= 0)
            ) {
                if (workflowPickWaiterRef.current) {
                    return { ok: false, error: 'Another App File pick is already in progress.' };
                }
                const modeRaw = String(args?.mode || 'file').toLowerCase();
                if (modeRaw === 'folder') {
                    return {
                        ok: false,
                        needAskUser: true,
                        mode: 'folder',
                        error:
                            'Folder picker UI is not available. ask_user(mode=text) for the App File Management folder Id (number), then set filePath=appfilefolder:{folderId}.',
                    };
                }
                return await new Promise<unknown>((resolve) => {
                    workflowPickWaiterRef.current = { resolve };
                    setWorkflowPickMode('file');
                    setWorkflowPickOpen(true);
                });
            }
            if (!onHostToolRef.current) {
                const tool = toolNameEarly;
                // Soft no-op for API dock reload when chat is not hosted in API MANAGEMENT.
                if (tool === 'request_api_mgmt_reload') {
                    return {
                        ok: true,
                        skipped: true,
                        reloadRequested: false,
                        message: 'Reload skipped — open API MANAGEMENT Configurator dock to refresh the list.',
                    };
                }
                // Import Setting Agent: File MGT pick/upload works without the Import page dock.
                if (
                    (tool === 'import_cfg_pick_json_sample' || tool === 'import_cfg_upload_json_file')
                    && (skillKey === IMPORT_CONFIG_SKILL_KEY || skillKey.indexOf('import') >= 0)
                ) {
                    if (importPickWaiterRef.current) {
                        return { ok: false, error: 'Another file pick is already in progress.' };
                    }
                    const suggested =
                        typeof args?.suggestedPath === 'string'
                            ? args.suggestedPath.trim()
                            : typeof args?.localFilePath === 'string'
                                ? args.localFilePath.trim()
                                : '';
                    const fileName = suggested ? suggested.replace(/^.*[\\/]/, '') || suggested : '';
                    return await new Promise<unknown>((resolve) => {
                        importPickWaiterRef.current = { resolve };
                        setImportPickHint(fileName || null);
                        setImportPickOpen(true);
                    });
                }
                if (tool === 'request_import_setting_reload') {
                    return {
                        ok: true,
                        skipped: true,
                        reloaded: false,
                        message:
                            'Reload skipped — open JSON/API Import Setting Management (Configurator dock) to refresh the list. Continue create/mapping here with import_cfg_*.',
                    };
                }
                if (tool === 'api_cfg_open') {
                    const id = Number(args?.settingParameterId ?? args?.apiOperationId ?? 0);
                    if (!id || Number.isNaN(id)) {
                        return { ok: false, error: 'settingParameterId is required.' };
                    }
                    try {
                        addTabAndNavigate(
                            'third-party-api-editor',
                            `API ${id}`,
                            { id },
                            true,
                        );
                        const openResult = {
                            ok: true,
                            opened: true,
                            settingParameterId: id,
                            note: 'Third-Party API editor opened. Fix & Save, then return to chat for capture_sample → create_from_api.',
                        };
                        const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                        setPendingAskUser(null);
                        setPendingPlan(null);
                        setPendingSchema(null);
                        setIsRunning(false);
                        isRunningRef.current = false;
                        setMessages(prev => {
                            const last = prev[prev.length - 1];
                            if (last?.role === 'assistant' && last.isStreaming) {
                                return [...prev.slice(0, -1), {
                                    ...last,
                                    isStreaming: false,
                                    content: (last.content || '').trim()
                                        || `Opened API editor #${id} — fix & Save, then continue in chat.`,
                                }];
                            }
                            return prev;
                        });
                        window.setTimeout(() => {
                            void genericAgentSvc.CancelRun(sid).catch(() => {});
                        }, 300);
                        return openResult;
                    } catch (e: any) {
                        return { ok: false, error: e?.message || 'Could not open Third-Party API editor.' };
                    }
                }
                if (tool === 'import_cfg_open') {
                    const kind = String(args?.kind || 'json').toLowerCase();
                    const id = Number(args?.settingParameterId ?? args?.dataSetId ?? 0);
                    if (!id || Number.isNaN(id)) {
                        return { ok: false, error: 'settingParameterId / dataSetId required.' };
                    }
                    const isImportSkill =
                        skillKey === IMPORT_CONFIG_SKILL_KEY || skillKey.indexOf('import') >= 0;
                    const continueChatKey =
                        (chatSessionKey || '').trim()
                        || (genericAgentSvc.currentChatSessionKey || '').trim()
                        || undefined;
                    const openMeta = stashBeforeOpenTargetUi({
                        isSameSkill: isImportSkill,
                        continueChatKey,
                        callerSessionKey: continueChatKey,
                        callerSkillKey: skillKey,
                    });
                    try {
                        if (kind === 'excel') {
                            addTabAndNavigate(
                                'excel-table-import-editor',
                                `Excel Import ${id}`,
                                {
                                    id,
                                    ...(openMeta.continuedChat && continueChatKey
                                        ? { continueChatKey }
                                        : {}),
                                },
                                true,
                            );
                        } else {
                            const jsonFileImport = kind === 'json';
                            addTabAndNavigate(
                                'rest-api-import-editor',
                                jsonFileImport ? `JSON Import ${id}` : `API Import ${id}`,
                                {
                                    id,
                                    jsonFileImport,
                                    ...(openMeta.continuedChat && continueChatKey
                                        ? { continueChatKey }
                                        : {}),
                                },
                                true,
                            );
                        }
                        const openResult = {
                            ok: true,
                            opened: true,
                            handedOff: true,
                            endListRun: true,
                            kind,
                            id,
                            fromWorkflowOrOtherAgent: openMeta.fromOtherAgent,
                            continuedChat: openMeta.continuedChat,
                            note: openMeta.continuedChat
                                ? 'Editor opened; this chat must stop. Editor Configurator will auto-continue with mapping plans.'
                                : 'Import Setting Editor opened from caller Agent. STOP this turn — continue in the Import tab; Return when branch is done.',
                        };
                        // Same handedOff cleanup as dock path below.
                        const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                        setPendingAskUser(null);
                        setPendingPlan(null);
                        setPendingSchema(null);
                        setIsRunning(false);
                        isRunningRef.current = false;
                        setMessages(prev => {
                            const last = prev[prev.length - 1];
                            if (last?.role === 'assistant' && last.isStreaming) {
                                return [...prev.slice(0, -1), {
                                    ...last,
                                    isStreaming: false,
                                    content: (last.content || '').trim() || 'Opened Import Setting Editor — continue in that tab.',
                                }];
                            }
                            return prev;
                        });
                        window.setTimeout(() => {
                            void genericAgentSvc.CancelRun(sid).catch(() => {});
                        }, 300);
                        return openResult;
                    } catch (e: any) {
                        return { ok: false, error: e?.message || 'Could not open Import Setting editor.' };
                    }
                }
                if (tool === 'request_import_preview_tables') {
                    return {
                        ok: false,
                        error:
                            'Preview Tables needs the Import Setting editor open. Call import_cfg_open first, then Preview from the editor Configurator.',
                    };
                }
                if (tool === 'workflow_open') {
                    const view = String(args?.view || 'editor').toLowerCase();
                    const id = Number(args?.workflowTransactionId ?? args?.transactionId ?? 0);
                    if (!id || Number.isNaN(id)) {
                        return { ok: false, error: 'workflowTransactionId is required when opening from Agent chat.' };
                    }
                    const recordId =
                        args?.recordId != null && String(args.recordId).trim()
                            ? String(args.recordId).trim()
                            : undefined;
                    if (view === 'monitor' || view === 'logs') {
                        try {
                            addTabAndNavigate(
                                'workflow-execution-monitor',
                                view === 'logs' ? 'Workflow Logs' : 'Workflow Monitor',
                                { id, ...(recordId ? { param1: recordId } : {}) },
                                true,
                            );
                            return { ok: true, opened: true, view, workflowTransactionId: id };
                        } catch (e: any) {
                            return { ok: false, error: e?.message || 'Could not open Workflow monitor.' };
                        }
                    }
                    if (view !== 'editor') {
                        return { ok: false, error: 'view must be editor, monitor, or logs.' };
                    }
                    const continueChatKey =
                        (chatSessionKey || '').trim()
                        || (genericAgentSvc.currentChatSessionKey || '').trim()
                        || undefined;
                    if (continueChatKey) {
                        stashWorkflowConfigChatHandoff(continueChatKey, true);
                    }
                    try {
                        addTabAndNavigate(
                            'workflow-automation-editor',
                            `Workflow ${id}`,
                            {
                                id: null,
                                isCreateNewItem: false,
                                transactionId: id,
                                transactionType: null,
                                dataSourceRegisterId: null,
                                isCreateDtoDataModel: false,
                                isCreateApiDataModel: false,
                                isCreateDataModelView: false,
                                modelName: null,
                                continueChatKey: continueChatKey || undefined,
                                openConfigurator: true,
                            },
                            true,
                        );
                        const openResult = {
                            ok: true,
                            opened: true,
                            handedOff: true,
                            endListRun: true,
                            view: 'editor',
                            workflowTransactionId: id,
                            continuedChat: !!continueChatKey,
                            note: continueChatKey
                                ? 'Workflow editor opened; this chat must stop. Editor Configurator will continue beside the tree.'
                                : 'Workflow editor opened.',
                        };
                        const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                        setPendingAskUser(null);
                        setPendingPlan(null);
                        setPendingSchema(null);
                        setIsRunning(false);
                        isRunningRef.current = false;
                        setMessages(prev => {
                            const last = prev[prev.length - 1];
                            if (last?.role === 'assistant' && last.isStreaming) {
                                return [...prev.slice(0, -1), {
                                    ...last,
                                    isStreaming: false,
                                    content: (last.content || '').trim()
                                        || 'Opened Workflow Editor — continue in that tab beside the task tree.',
                                }];
                            }
                            return prev;
                        });
                        window.setTimeout(() => {
                            void genericAgentSvc.CancelRun(sid).catch(() => {});
                        }, 300);
                        return openResult;
                    } catch (e: any) {
                        return { ok: false, error: e?.message || 'Could not open Workflow editor.' };
                    }
                }
                if (tool === 'request_workflow_reload') {
                    return {
                        ok: true,
                        skipped: true,
                        reloaded: false,
                        message:
                            'Reload skipped — open the Workflow editor (workflow_open) so the Configurator dock can reload the tree.',
                    };
                }
                if (tool === 'request_sidebar_menu_reload') {
                    try {
                        await refreshUserTreeMenu();
                        store.dispatch(incrementMenuRefreshTick());
                        return { ok: true, reloaded: true };
                    } catch (e: any) {
                        return { ok: false, error: e?.message || 'Could not refresh sidebar menu.' };
                    }
                }
                return { ok: false, error: `Host tool "${tool || 'unknown'}" is not available in this chat (no page host).` };
            }
            // Sidebar menu refresh works from any chat (after Add To Main Menu / publish).
            if (String(evt.ToolName || '') === 'request_sidebar_menu_reload') {
                try {
                    await refreshUserTreeMenu();
                    store.dispatch(incrementMenuRefreshTick());
                    return { ok: true, reloaded: true };
                } catch (e: any) {
                    return { ok: false, error: e?.message || 'Could not refresh sidebar menu.' };
                }
            }
            const result = await onHostToolRef.current(String(evt.ToolName || ''), args);
            // Import Setting list → editor: clear list "Reasoning…" immediately.
            // Editor may resumePolling the same run and steal the Done event — never wait on Done here.
            const handedOff =
                result != null
                && typeof result === 'object'
                && (result as { handedOff?: boolean }).handedOff === true;
            if (handedOff) {
                const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                setPendingAskUser(null);
                setPendingPlan(null);
                setPendingSchema(null);
                setIsRunning(false);
                isRunningRef.current = false;
                setMessages(prev => {
                    const last = prev[prev.length - 1];
                    if (last?.role === 'assistant' && last.isStreaming) {
                        return [...prev.slice(0, -1), {
                            ...last,
                            isStreaming: false,
                            content: (last.content || '').trim() || 'Opened Import Setting Editor — continue in that tab.',
                        }];
                    }
                    return prev;
                });
                window.setTimeout(() => {
                    void genericAgentSvc.CancelRun(sid).catch(() => {});
                }, 300);
            }
            return result;
        },
        onAskUser: (ask: AskUserEvent) => {
            if (!mountedRef.current) return;
            // Freeze any in-flight assistant bubble so post-answer Q&A / tokens don't merge into it.
            setMessages(prev => {
                const last = prev[prev.length - 1];
                if (last?.role === 'assistant' && last.isStreaming) {
                    return [...prev.slice(0, -1), { ...last, isStreaming: false }];
                }
                return prev;
            });
            setPendingAskUser(ask);
            setAskAnswers({});
            setAskSelectedIds([]);
            setAskFreeText('');
            setIsRunning(true);
            isRunningRef.current = true;
        },
        onDataRender: (evt: DataRenderEvent) => {
            if (!mountedRef.current || !evt) return;
            appendDataRender(evt);
        },
        onUiRender: (evt: UiRenderEvent) => {
            if (!mountedRef.current || !evt) return;
            appendUiRender(evt);
        },
        onDone: (done: { FinalResponse: string }) => {
            // Always clear running refs even when unmounted (tab switch) so remount cache is not stuck on Reasoning.
            const idx = currentTurnIndexRef.current;
            const stopped = /stopped by user/i.test(done?.FinalResponse || '');
            if (stopped) {
                pendingAskUserRef.current = null;
                pendingPlanRef.current = null;
                pendingSchemaRef.current = null;
            }
            isRunningRef.current = false;
            pendingAskUserRef.current = null;
            if (!mountedRef.current) {
                const tabKey = tabKeyRef.current;
                if (tabKey) {
                    try {
                        const msgs = messagesRef.current;
                        const last = msgs[msgs.length - 1];
                        const incoming = (done?.FinalResponse || '').trim();
                        if (last?.role === 'assistant') {
                            messagesRef.current = [...msgs.slice(0, -1), {
                                ...last,
                                content: incoming || last.content,
                                isStreaming: false,
                            }];
                        } else if (incoming) {
                            messagesRef.current = [...msgs, { role: 'assistant' as const, content: done.FinalResponse }];
                        }
                        saveAgentChatToTabCache(tabKey, buildSnapshot());
                    } catch { /* ignore */ }
                }
                return;
            }
            if (stopped) {
                setPendingAskUser(null);
                setPendingPlan(null);
                setPendingSchema(null);
            }
            setTurnActivities(prev => {
                const turn = prev.find(t => t.turnIndex === idx);
                const stepsForMsg = turn?.steps ? [...turn.steps] : [];
                setMessages(msgs => {
                    const last = msgs[msgs.length - 1];
                    const incoming = (done.FinalResponse || '').trim();
                    if (last?.role === 'assistant') {
                        const already = (last.content || '').trim();
                        const hasCards = (last.handoffProposals?.length ?? 0) > 0 || !!last.handoff;
                        if (last.isStreaming || hasCards || (incoming.length > 0 && incoming === already)) {
                            return [...msgs.slice(0, -1), {
                                ...last,
                                content: incoming || last.content,
                                isStreaming: false,
                                thinking: last.thinking || undefined,
                                toolSteps: stepsForMsg.length > 0 ? (last.toolSteps ?? stepsForMsg) : last.toolSteps,
                                dataRenders: last.dataRenders,
                            }];
                        }
                    }
                    if (incoming) {
                        return [...msgs, {
                            role: 'assistant' as const,
                            content: done.FinalResponse,
                            toolSteps: stepsForMsg.length > 0 ? stepsForMsg : undefined,
                        }];
                    }
                    return msgs;
                });
                return prev.map(t => t.turnIndex === idx ? { ...t, isComplete: true } : t);
            });
            setCurrentTurnIndex(i => {
                const next = i + 1;
                currentTurnIndexRef.current = next;
                return next;
            });
            setPendingAskUser(null);
            setIsRunning(false);
            isRunningRef.current = false;
            onConversationChangedRef.current?.();
            try { onRunCompleteRef.current?.(); } catch { /* ignore */ }
            const completedTransaction = pendingBuilderTransactionRef.current;
            pendingBuilderTransactionRef.current = null;
            if (!stopped && completedTransaction) {
                window.setTimeout(() => {
                    if (!mountedRef.current) return;
                    addTabAndNavigate('application-form-builder', completedTransaction.name, {
                        id: null,
                        defaultSectionCode: 'TransactionCommandActionSetting',
                        isCreateNewItem: false,
                        transactionId: Number(completedTransaction.transactionId),
                        modelName: completedTransaction.name,
                    }, true);
                }, 0);
            }
            const scaffoldWorkflowId = pendingScaffoldFillRef.current;
            pendingScaffoldFillRef.current = null;
            if (!stopped && scaffoldWorkflowId && skillKeyRef.current === 'app-workflow-configurator') {
                window.setTimeout(() => {
                    if (!mountedRef.current || isRunningRef.current || pendingAskUserRef.current || pendingPlanRef.current || pendingSchemaRef.current) return;
                    try {
                        continueWorkflowAfterScaffold({
                            workflowTransactionId: Number(scaffoldWorkflowId),
                            hostContextJson: getHostContextRef.current?.(),
                            chatSessionKey: chatSessionKeyRef.current || genericAgentSvc.currentChatSessionKey,
                            navigate: addTabAndNavigate,
                            continueFill: userMessage => {
                                void runAgentTurnRef.current({ userMessage, hideUserBubble: true });
                            },
                        });
                    } catch (e: any) {
                        setError(e?.message || 'Could not open the Workflow editor to continue configuration.');
                    }
                }, 0);
            }
        },
        onError: (m: string) => {
            pendingBuilderTransactionRef.current = null;
            pendingScaffoldFillRef.current = null;
            isRunningRef.current = false;
            pendingAskUserRef.current = null;
            if (!mountedRef.current) {
                const tabKey = tabKeyRef.current;
                if (tabKey) {
                    try { saveAgentChatToTabCache(tabKey, buildSnapshot()); } catch { /* ignore */ }
                }
                return;
            }
            setError(m);
            setPendingAskUser(null);
            setIsRunning(false);
            isRunningRef.current = false;
            try { onRunCompleteRef.current?.(); } catch { /* ignore */ }
        },
        onSessionGone: () => {
            sessionIdRef.current = null;
            // Keep pending question + history. The in-memory run died with the web process.
            if (!pendingAskUserRef.current) {
                isRunningRef.current = false;
            }
            if (!mountedRef.current) {
                const tabKey = tabKeyRef.current;
                if (tabKey) {
                    try { saveAgentChatToTabCache(tabKey, buildSnapshot()); } catch { /* ignore */ }
                }
                return;
            }
            setSessionId(null);
            if (!pendingAskUserRef.current) {
                setIsRunning(false);
                isRunningRef.current = false;
                setError(
                    'The agent run stopped when the server restarted. History is kept — send Continue to resume.',
                );
            }
        },
    });

    useEffect(() => {
        let cancelled = false;
        mountedRef.current = true;
        setHistoryReady(false);
        historyReadyRef.current = false;
        autoContinueFiredRef.current = false;
        lastAutoContinueMsgRef.current = '';

        const markHistoryReady = () => {
            if (cancelled) return;
            historyReadyRef.current = true;
            setHistoryReady(true);
        };

        const maybeAutoContinue = (attempt = 0) => {
            if (cancelled || autoContinueFiredRef.current) return;
            const msg = autoContinueMessageRef.current;
            if (!msg) return;
            // List→upload seed: only on an empty chat (no real user turns yet).
            if (autoContinueOnlyIfEmptyRef.current) {
                const hasUserTurn = (messagesRef.current || []).some(
                    (m) => m.role === 'user' && !m.askUserAnswer && (m.content || '').trim(),
                );
                if (hasUserTurn) {
                    autoContinueFiredRef.current = true;
                    return;
                }
            }
            // Stale Reasoning from a turn abandoned when the user Handed off away (snapshot isRunning
            // but polling already dead). Clear so Return → Workflow auto-continue can start;
            // otherwise we wait forever and the dock stays on "Reasoning…".
            if (isRunningRef.current && !genericAgentSvc.isPolling() && !pendingAskUserRef.current) {
                isRunningRef.current = false;
                setIsRunning(false);
                setSessionId(null);
                sessionIdRef.current = null;
            }
            // List run may still be cancelling after import_cfg_open handoff — retry briefly.
            if (pendingAskUserRef.current || isRunningRef.current || genericAgentSvc.isPolling()) {
                if (attempt < 40) {
                    window.setTimeout(() => maybeAutoContinue(attempt + 1), 250);
                    return;
                }
                // Give up waiting: force-clear leftover run so we never leave Reasoning forever.
                const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
                isRunningRef.current = false;
                setIsRunning(false);
                setPendingAskUser(null);
                setSessionId(null);
                sessionIdRef.current = null;
                if (sid) void genericAgentSvc.CancelRun(sid).catch(() => {});
            }
            autoContinueFiredRef.current = true;
            lastAutoContinueMsgRef.current = msg;
            queueMicrotask(() => {
                if (cancelled) return;
                void runAgentTurnRef.current({
                    userMessage: msg,
                    hideUserBubble: true,
                });
            });
        };

        const applySnapshot = (): boolean => {
            if (testMode) return false;
            const tabKey = getActiveTabKey();
            tabKeyRef.current = tabKey;
            const snap = loadAgentChatFromTabCache(tabKey, skillKey, chatSessionKey ?? null);
            if (!snap) return false;
            const hasUi =
                (snap.messages?.length ?? 0) > 0
                || !!snap.pendingAskUser
                || !!snap.pendingPlan
                || !!snap.pendingSchema
                || snap.isRunning;
            if (!hasUi) return false;

            sessionStartFiredRef.current = true;
            messagesRef.current = snap.messages as ChatMessage[];
            setMessages(messagesRef.current);
            setTurnActivities(snap.turnActivities as TurnActivity[]);
            setCurrentTurnIndex(snap.currentTurnIndex);
            currentTurnIndexRef.current = snap.currentTurnIndex;
            setSessionId(snap.sessionId);
            sessionIdRef.current = snap.sessionId;
            setPendingAskUser(snap.pendingAskUser);
            setPendingPlan(snap.pendingPlan);
            setPendingSchema(snap.pendingSchema ?? null);
            setAskAnswers(snap.askAnswers || {});
            setAskSelectedIds(snap.askSelectedIds || []);
            setAskFreeText(snap.askFreeText || '');
            setIsRunning(!!snap.isRunning || !!snap.pendingAskUser || !!snap.pendingSchema);
            isRunningRef.current = !!snap.isRunning || !!snap.pendingAskUser || !!snap.pendingSchema;
            setSkillExecutionMode(snap.skillExecutionMode || 'Interactive');
            skillExecutionModeRef.current = snap.skillExecutionMode || 'Interactive';
            chatSavedSkillNameRef.current = snap.chatSavedSkillName?.trim() || null;
            chatSavedSkillIdRef.current = Number(snap.chatSavedSkillId) > 0 ? Number(snap.chatSavedSkillId) : 0;
            // App-tab / Hand-off remount: always land at bottom (latest messages).
            stickChatToBottomRef.current = true;
            if (snap.error) setError(snap.error);
            if (snap.sessionId && (genericAgentSvc.isPolling() || snap.isRunning || snap.pendingAskUser || snap.pendingSchema)) {
                // Tab remount: rebind live handlers. If we only resume without reattach while
                // already polling, Done/tokens keep going to the unmounted instance → stuck Reasoning.
                if (
                    genericAgentSvc.isPolling()
                    && genericAgentSvc.currentSessionId === snap.sessionId
                ) {
                    genericAgentSvc.reattachHandlers(buildLiveHandlers(snap.currentTurnIndex));
                } else {
                    genericAgentSvc.resumePolling(snap.sessionId, buildLiveHandlers(snap.currentTurnIndex), chatSessionKey ?? null);
                }
            }
            return true;
        };

        const restored = applySnapshot();

        // Register tab flush saver so switching App tabs writes Redux tabKey cache.
        const tabKeyForSaver = tabKeyRef.current ?? getActiveTabKey();
        if (tabKeyForSaver && !testMode) {
            tabKeyRef.current = tabKeyForSaver;
            registerTabDataSaver(tabKeyForSaver, () => persistSnapshotToTab(), 'agent-chat');
        }

        if (!restored) {
            sessionStartFiredRef.current = false;
            setIsRunning(false);
            isRunningRef.current = false;
            setMessages([]);
            setTurnActivities([]);
            setCurrentTurnIndex(0);
            currentTurnIndexRef.current = 0;
            setSessionId(null);
            sessionIdRef.current = null;
            setPendingPlan(null);
            setPendingSchema(null);
            setPendingAskUser(null);
            setAskAnswers({});
            setAskSelectedIds([]);
            setAskFreeText('');
            setError(null);
            setSkillExecutionMode('Interactive');
            skillExecutionModeRef.current = 'Interactive';
            chatSavedSkillNameRef.current = null;
            chatSavedSkillIdRef.current = 0;
        }

        if (chatSessionKey) {
            setFileSessionKey(chatSessionKey);
        } else {
            genericAgentSvc.GetFixedSessionKey(skillKey).then(key => {
                if (!cancelled) setFileSessionKey(key);
            });
        }

        // Empty / New Chat / Reset: show welcome chips only — do not auto-run [session_start]
        // (that produced misleading "Request: [session_start]" Reasoning steps).
        const fireSessionStartIfAllowed = (_mode: string, _allowFirstTurn: boolean) => {
            if (cancelled || sessionStartFiredRef.current) return;
            sessionStartFiredRef.current = true;
        };

        const boot = async () => {
            let mode = 'Interactive';
            let allowFirstTurn = false;
            try {
                const [res, subRes] = await Promise.all([
                    agentSkillSetSvc.GetAllSkillSets(),
                    agentSkillSetSvc.GetSubscriptions(skillKey).catch(() => null),
                ]);
                if (cancelled) return;
                const map: Record<string, string> = {};
                for (const s of res?.Object ?? []) {
                    const code = s?.AgentCode || s?.SkillKey;
                    if (code) map[code] = s.DisplayName || code;
                    if (code === skillKey) {
                        mode = s.ExecutionMode || 'Interactive';
                        allowFirstTurn = !!s.AllowAgentFirstTurn;
                    }
                }
                if (isGeneralAgent) map[GENERAL_AGENT_KEY] = 'General Agent';
                setSkillDisplayNames(map);
                if (isGeneralAgent) {
                    setUiModules(new Set<AgentChatUiModule>(['files']));
                    mode = 'Interactive';
                    allowFirstTurn = false;
                } else {
                    const libraryKeys = (subRes?.Object ?? []).map(s => s.LibraryKey);
                    const fileLibs = libraryKeys.filter(k => chatModulesFromLibraries([k]).has('files'));
                    if (fileLibs.length === 0) {
                        setUiModules(new Set());
                    } else {
                        try {
                            const [exclRes, ...toolRes] = await Promise.all([
                                agentSkillSetSvc.GetToolExclusions(skillKey),
                                ...fileLibs.map(k => agentSkillSetSvc.GetLibraryTools(k)),
                            ]);
                            const excluded = new Set(
                                (exclRes?.Object ?? []).map(e => `${e.LibraryKey}\u0001${e.ToolName}`),
                            );
                            const toolsByLibrary = fileLibs.map((k, i) => ({
                                libraryKey: k,
                                toolNames: (toolRes[i]?.Object ?? [])
                                    .filter(t => t.IsActive !== false)
                                    .map(t => t.ToolName),
                            }));
                            setUiModules(chatModulesFromEnabledTools(libraryKeys, toolsByLibrary, excluded));
                        } catch {
                            setUiModules(chatModulesFromLibraries(libraryKeys));
                        }
                    }
                }
                if (!restored) {
                    setSkillExecutionMode(mode);
                    skillExecutionModeRef.current = mode;
                }
            } catch {
                if (isGeneralAgent) {
                    setSkillDisplayNames({ [GENERAL_AGENT_KEY]: 'General Agent' });
                    setUiModules(new Set<AgentChatUiModule>(['files']));
                }
            }

            if (cancelled) return;

            // Mid-run tab switch: keep live cache (tokens not yet in DB).
            // Completed / reopen: always LoadChat so ask_user Q&A + data_renders come from MessagesJson.
            const keepLiveCache = restored
                && (isRunningRef.current || !!pendingAskUserRef.current)
                && genericAgentSvc.isPolling();
            if (keepLiveCache) {
                // Critical: polling was left running against the previous (unmounted) handlers.
                // Without reattach, Done/tokens are ignored → Reasoning forever after tab switch-back.
                genericAgentSvc.reattachHandlers(buildLiveHandlers(currentTurnIndexRef.current));
                markHistoryReady();
                return;
            }
            if (restored && !chatSessionKey) {
                markHistoryReady();
                return;
            }

            if (testMode && !chatSessionKey) {
                fireSessionStartIfAllowed(mode, allowFirstTurn);
                markHistoryReady();
                return;
            }

            try {
                const loaded = chatSessionKey
                    ? await genericAgentSvc.LoadChat(skillKey, chatSessionKey)
                    : null;
                if (chatSessionKey && loaded) {
                    const linked = chatSavedSkillFromSession(loaded);
                    chatSavedSkillNameRef.current = linked?.skillName ?? null;
                    chatSavedSkillIdRef.current = linked?.skillId ?? 0;
                }
                const prior = chatSessionKey
                    ? loaded?.Messages ?? []
                    : await genericAgentSvc.LoadSession(skillKey);
                if (cancelled) return;
                const meaningful = (prior ?? []).filter(m => {
                    const role = (m.role || '').toLowerCase();
                    const content = typeof m.content === 'string' ? m.content : String(m.content ?? '');
                    if (role === 'system') return false;
                    if (role === 'user' && content === SESSION_START) return false;
                    return true;
                });
                const hasRealUser = meaningful.some(m => {
                    if ((m.role || '').toLowerCase() !== 'user') return false;
                    const sm = m as StoredChatMessage;
                    if (sm.askUserAnswer ?? sm.AskUserAnswer) return false;
                    const content = typeof m.content === 'string' ? m.content : String(m.content ?? '');
                    return !!(content || '').trim();
                });
                const stored = (prior ?? []) as StoredChatMessage[];
                const pendingFromStore = findPendingAskUser(stored);
                const runSid = findRunSessionId(stored);
                // Only session_start greeting / think left → same UI as New Chat
                if (!hasRealUser && !pendingFromStore && !runSid) {
                    setMessages([]);
                    setTurnActivities([]);
                    setCurrentTurnIndex(0);
                    currentTurnIndexRef.current = 0;
                    fireSessionStartIfAllowed(mode, allowFirstTurn);
                } else if (meaningful.length > 0 || pendingFromStore || runSid) {
                    sessionStartFiredRef.current = true;
                    const restoredMsgs: ChatMessage[] = [];
                    const restoredActs: TurnActivity[] = [];
                    let userTurn = -1;
                    for (const m of meaningful) {
                        const content = typeof m.content === 'string' ? m.content : String(m.content ?? '');
                        const steps: ToolStep[] | undefined =
                            m.role === 'assistant' && Array.isArray(m.toolSteps) && m.toolSteps.length > 0
                                ? m.toolSteps
                                    .filter(s => s && s.toolName)
                                    .map(s => ({
                                        toolName: s.toolName,
                                        label: s.label,
                                        args: s.args,
                                        result: s.result,
                                        isSuccess: s.isSuccess !== false,
                                        durationMs: s.durationMs,
                                    }))
                                : undefined;
                        const storedMsg = m as StoredChatMessage;
                        const isAskSummary = !!(storedMsg.askUserSummary ?? storedMsg.AskUserSummary);
                        const isAskAnswer = !!(storedMsg.askUserAnswer ?? storedMsg.AskUserAnswer);
                        if (m.role === 'user') {
                            // ask_user answer bubbles are not agent turns — don't advance turn index.
                            if (!isAskAnswer) userTurn++;
                            restoredMsgs.push({
                                role: 'user',
                                content,
                                askUserAnswer: isAskAnswer || undefined,
                                sourceAgent: String(storedMsg.sourceAgent ?? storedMsg.SourceAgent ?? '') || undefined,
                                branchReturn: !!(storedMsg.branchReturn ?? storedMsg.BranchReturn)
                                    || /^returned from\b/i.test(content),
                                platformContinue: !!(storedMsg.platformContinue ?? storedMsg.PlatformContinue)
                                    || !!(storedMsg.branchReturn ?? storedMsg.BranchReturn)
                                    || /^returned from\b/i.test(content),
                            });
                        } else if (m.role === 'assistant') {
                            const pendingOnMsg = parseAskUser(
                                storedMsg.pendingAskUser ?? storedMsg.PendingAskUser,
                            );
                            // Pending ask is shown as the live Question card — don't duplicate in history.
                            // Finalized askUserSummary keeps its bubble after pendingAskUser is cleared.
                            const skipPendingPlaceholder = !!pendingOnMsg && !isAskSummary;
                            if (!skipPendingPlaceholder) {
                                const dataRenders = parseStoredDataRenders(storedMsg);
                                const thinkingText = String(storedMsg.thinking ?? storedMsg.Thinking ?? '').trim();
                                const rawSteps = storedMsg.thinkingSteps ?? storedMsg.ThinkingSteps;
                                const thinkingSteps = Array.isArray(rawSteps)
                                    ? rawSteps
                                        .map((x: any) => ({
                                            description: String(x?.description ?? x?.Description ?? '').trim(),
                                            details: String(x?.details ?? x?.Details ?? '').trim() || undefined,
                                        }))
                                        .filter(x => x.description)
                                    : undefined;
                                restoredMsgs.push({
                                    role: 'assistant',
                                    content: isAskSummary
                                        ? formatAskUserQuestionSummary(content)
                                        : content,
                                    thinking: thinkingText || undefined,
                                    thinkingSteps: thinkingSteps?.length ? thinkingSteps : undefined,
                                    toolSteps: steps,
                                    dataRenders,
                                    handoffProposals: parseStoredHandoffProposals(storedMsg),
                                    handoff: parseHandoffMarker(storedMsg.handoff ?? storedMsg.Handoff),
                                    handoffStayHere: !!(storedMsg.handoffStayHere ?? storedMsg.HandoffStayHere),
                                    agentPlan: parseStoredAgentPlan(storedMsg),
                                    askUserSummary: isAskSummary || undefined,
                                });
                            }
                            if (steps && steps.length > 0) {
                                restoredActs.push({
                                    turnIndex: Math.max(0, userTurn),
                                    isComplete: true,
                                    steps,
                                });
                            }
                        }
                    }
                    // Drop duplicate original-user rows appended by older PersistTurnDone after Approve.
                    const seenUserContent = new Set<string>();
                    const dedupedMsgs = restoredMsgs.filter((row) => {
                        if (row.role !== 'user' || row.askUserAnswer) return true;
                        const key = (row.content || '').trim();
                        if (!key) return true;
                        if (seenUserContent.has(key)) return false;
                        seenUserContent.add(key);
                        return true;
                    });
                    const userTurns = dedupedMsgs.filter(m => {
                        if (m.role !== 'user') return false;
                        return !m.askUserAnswer;
                    }).length;
                    // autoContinue runs in a microtask, before React necessarily renders this state.
                    messagesRef.current = dedupedMsgs;
                    setMessages(dedupedMsgs);
                    setTurnActivities(restoredActs);
                    setCurrentTurnIndex(userTurns);
                    currentTurnIndexRef.current = userTurns;
                    // Return-to-caller appends user(branchReturn) then assistant("Agent plan updated…").
                    // Auto-run must skip that trailing plan assistant or the trunk never resumes.
                    let handoffSeedIdx = -1;
                    for (let i = dedupedMsgs.length - 1; i >= 0; i--) {
                        const row = dedupedMsgs[i];
                        if (!row) continue;
                        if (row.role === 'assistant') {
                            const ac = (row.content || '').trim();
                            // Skip plan snapshots; keep scanning for the Return user turn.
                            if (!ac || /agent plan updated after return/i.test(ac)
                                || /agent plan carried from/i.test(ac)
                                || (!!(row.agentPlan?.steps?.length) && !(row.toolSteps?.length)
                                    && !(row.handoffProposals?.length) && !row.handoff)) {
                                continue;
                            }
                            break;
                        }
                        if (row.role === 'user'
                            && !row.askUserAnswer
                            && (row.content || '').trim()
                            && (row.branchReturn
                                || row.platformContinue
                                || !!(row.sourceAgent || '').trim()
                                || /^returned from\b/i.test(row.content || ''))) {
                            handoffSeedIdx = i;
                        }
                        break;
                    }
                    const handoffSeed = handoffSeedIdx >= 0 ? dedupedMsgs[handoffSeedIdx] : null;
                    // Prefer dock autoContinueMessage when present; otherwise platform-continue the Return seed.
                    const shouldAutoRunSeed = !!handoffSeed
                        && !!(handoffSeed.content || '').trim()
                        && (autoRunPendingUserRef.current
                            || !!handoffSeed.platformContinue
                            || !!handoffSeed.branchReturn
                            || /^returned from\b/i.test(handoffSeed.content || ''))
                        && !pendingFromStore
                        && !runSid
                        && !autoContinueMessageRef.current;
                    if (shouldAutoRunSeed && handoffSeed) {
                        // Include the Return user turn in history; send a SHORT platform continue
                        // as UserMessage. Re-sending the multi-KB Returned-from blob as the active
                        // turn (plus conflicting FilePath rules) often stalls forever on Reasoning.
                        const historyBase = dedupedMsgs.slice(0, handoffSeedIdx + 1);
                        const userMessage = skillKeyRef.current === WORKFLOW_CONFIG_SKILL_KEY
                            ? PLATFORM_TRUNK_RESUME_MESSAGE
                            : '[platform_continue] Continue this specialist branch using the complete original request and known outcomes in this chat. '
                                + 'Finish and verify every requested configuration. Return to the caller only after the branch is complete.';
                        queueMicrotask(() => {
                            if (cancelled) return;
                            autoRunPendingUserRef.current = false;
                            onAutoRunStartedRef.current?.();
                            void runAgentTurnRef.current({
                                userMessage,
                                hideUserBubble: true,
                                historyBase,
                            });
                        });
                    }
                    const handoffContinue = !!autoContinueMessageRef.current;
                    if (pendingFromStore && !handoffContinue) {
                        setPendingAskUser(pendingFromStore);
                        setIsRunning(true);
                        isRunningRef.current = true;
                        if (runSid) {
                            setSessionId(runSid);
                            sessionIdRef.current = runSid;
                            genericAgentSvc.resumePolling(runSid, buildLiveHandlers(Math.max(0, userTurns)), chatSessionKey ?? null);
                        }
                    } else if (runSid && !handoffContinue) {
                        setSessionId(runSid);
                        sessionIdRef.current = runSid;
                        setIsRunning(true);
                        isRunningRef.current = true;
                        genericAgentSvc.resumePolling(runSid, buildLiveHandlers(0), chatSessionKey ?? null);
                    } else if (runSid && handoffContinue) {
                        // List→editor / Specialist Return: do not steal an old abandoned run.
                        // Clear stale Reasoning so autoContinue can start a fresh turn.
                        setSessionId(null);
                        sessionIdRef.current = null;
                        setIsRunning(false);
                        isRunningRef.current = false;
                        setPendingAskUser(null);
                    } else if (handoffContinue && (isRunningRef.current || !!pendingAskUserRef.current)) {
                        // Snapshot restored isRunning from pre-Hand-off turn with no live runSid.
                        setSessionId(null);
                        sessionIdRef.current = null;
                        setIsRunning(false);
                        isRunningRef.current = false;
                        setPendingAskUser(null);
                    }
                } else {
                    fireSessionStartIfAllowed(mode, allowFirstTurn);
                }
            } catch {
                if (!cancelled) fireSessionStartIfAllowed(mode, allowFirstTurn);
            } finally {
                markHistoryReady();
                // Remount / App-tab switch / Return: scroll to latest.
                scrollChatToBottom();
                // List→editor handoff: resume proposing mapping after history is ready.
                queueMicrotask(() => maybeAutoContinue());
            }
        };

        void boot();

        // Snapshot path (no LoadChat finally): still scroll to bottom after first paint.
        if (restored) {
            scrollChatToBottom();
        }

        return () => {
            cancelled = true;
            mountedRef.current = false;
            const tabKey = tabKeyRef.current ?? getActiveTabKey();
            if (tabKey) {
                unregisterTabDataSaver(tabKey, 'agent-chat');
                saveAgentChatToTabCache(tabKey, buildSnapshot());
            }
            if (!isRunningRef.current && !pendingAskUserRef.current) {
                genericAgentSvc.disconnect();
            }
        };
    }, [skillKey, testMode, chatSessionKey]);

    const runAgentTurn = async (opts: {
        userMessage: string;
        hideUserBubble?: boolean;
        historyBase?: ChatMessage[];
    }) => {
        const msg = opts.userMessage.trim();
        if (!msg || isRunningRef.current || !historyReadyRef.current) return;
        liveResultOpen.current = true;
        setError(null);
        setIsRunning(true);
        isRunningRef.current = true;
        const turnIdx = currentTurnIndexRef.current;
        pendingCallRef.current.clear();
        if (!opts.hideUserBubble) {
            setMessages(prev => [...prev, { role: 'user', content: msg }]);
        }

        try {
            const base = opts.historyBase ?? messagesRef.current;
            const history = base
                .filter(m => !m.isStreaming)
                .map(m => ({
                    role: m.role === 'user' ? 'user' : 'assistant',
                    content: m.content,
                    ...(m.role === 'assistant' && m.thinking ? { thinking: m.thinking } : {}),
                    ...(m.role === 'assistant' && m.thinkingSteps && m.thinkingSteps.length > 0
                        ? { thinkingSteps: m.thinkingSteps }
                        : {}),
                    ...(m.role === 'assistant' && m.toolSteps && m.toolSteps.length > 0
                        ? { toolSteps: m.toolSteps }
                        : {}),
                }));

            const sid = await genericAgentSvc.RunAgent(
                {
                    SkillKey: skillKey,
                    UserMessage: msg,
                    SessionId: sessionIdRef.current ?? undefined,
                    ChatSessionKey: chatSessionKeyRef.current || undefined,
                    Messages: history,
                    HostContextJson: getHostContextRef.current?.(),
                },
                buildLiveHandlers(turnIdx),
            );
            setSessionId(sid);
            sessionIdRef.current = sid;
            if (msg !== SESSION_START) onConversationChangedRef.current?.();
        } catch (e: unknown) {
            setError(e instanceof Error ? e.message : String(e));
            setPendingAskUser(null);
            setIsRunning(false);
            isRunningRef.current = false;
        }
    };
    runAgentTurnRef.current = runAgentTurn;

    const handleSend = async () => {
        const msg = input.trim();
        if (!msg || isRunning) return;
        setInput('');
        await runAgentTurn({ userMessage: msg });
    };

    const handleStop = async () => {
        const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
        if (!sid && !isRunning && !pendingAskUser && !pendingSchema) return;
        await genericAgentSvc.CancelRun(sid);
        // Optimistic UI clear; server also emits done "Stopped by user."
        setPendingAskUser(null);
        setPendingPlan(null);
        setPendingSchema(null);
        setIsRunning(false);
        isRunningRef.current = false;
        setMessages(prev => {
            const last = prev[prev.length - 1];
            if (last?.role === 'assistant' && last.isStreaming) {
                return [...prev.slice(0, -1), {
                    ...last,
                    content: last.content || 'Stopped by user.',
                    isStreaming: false,
                }];
            }
            return [...prev, { role: 'assistant' as const, content: 'Stopped by user.' }];
        });
    };

    const handleConfirmPlan = async (confirmed: boolean) => {
        setPendingPlan(null);
        if (sessionId) await genericAgentSvc.ConfirmPlan(sessionId, confirmed);
    };

    const handleConfirmSchema = async (confirmed: boolean, schemaJson?: string, feedback?: string) => {
        setPendingSchema(null);
        if (sessionId) await genericAgentSvc.ConfirmSchema(sessionId, confirmed, schemaJson, feedback);
    };

    const handleConfirmAskUser = async (
        cancelled: boolean,
        overrideSelectedIds?: string[],
    ) => {
        if (askSubmittingRef.current || !pendingAskUserRef.current) return;
        askSubmittingRef.current = true;
        try {
            await submitAskUser(cancelled, overrideSelectedIds);
        } finally {
            askSubmittingRef.current = false;
        }
    };

    const submitAskUser = async (
        cancelled: boolean,
        overrideSelectedIds?: string[],
    ) => {
        const ask = pendingAskUserRef.current;
        // Snapshot before the Q&A bubbles are appended, so a fallback run does not add them twice.
        const baseMessages = messagesRef.current;
        const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
        const answers = { ...askAnswers };
        const selectedIds = overrideSelectedIds ?? [...askSelectedIds];
        const freeText = askFreeText;
        const mode = (ask?.Mode || 'text').toLowerCase();

        const answerText = ask
            ? formatAskUserAnswerSummary(ask, answers, selectedIds, freeText, cancelled)
            : cancelled
                ? '(cancelled)'
                : '';
        const questionText = formatAskUserQuestionSummary(ask?.Prompt);

        const appendQaAndClearCard = () => {
            if (ask) {
                setMessages(prev => {
                    // Avoid duplicate Q&A if Confirm already restored or double-click.
                    const last = prev[prev.length - 1];
                    const prevQ = prev[prev.length - 2];
                    if (
                        last?.role === 'user'
                        && last.askUserAnswer
                        && last.content === answerText
                        && prevQ?.role === 'assistant'
                        && prevQ.askUserSummary
                    ) {
                        return prev;
                    }
                    return [
                        ...prev,
                        { role: 'assistant', content: questionText, askUserSummary: true },
                        { role: 'user', content: answerText, askUserAnswer: true },
                    ];
                });
            }
            setPendingAskUser(null);
            // Card is gone: later clicks are ignored by the null check (no waiting for the re-render); free the
            // re-entry guard so a NEW ask_user in a follow-up run can be answered while this run is still going.
            pendingAskUserRef.current = null;
            askSubmittingRef.current = false;
            setAskAnswers({});
            setAskSelectedIds([]);
            setAskFreeText('');
        };

        if (!sid) {
            appendQaAndClearCard();
            isRunningRef.current = false;
            setIsRunning(false);
            setError(null);
            const historyBase = [
                ...baseMessages,
                ...(ask
                    ? [
                        { role: 'assistant' as const, content: questionText, askUserSummary: true },
                        { role: 'user' as const, content: answerText, askUserAnswer: true },
                    ]
                    : []),
            ];
            await runAgentTurnRef.current({
                userMessage: answerText || 'Continue',
                hideUserBubble: true,
                historyBase,
            });
            return;
        }

        // Immediate feedback: close the card (Q&A bubbles appear) and show the running state BEFORE the round trip.
        setIsRunning(true);
        isRunningRef.current = true;
        appendQaAndClearCard();

        const ok = await genericAgentSvc.ConfirmAskUser(sid, {
            SessionId: sid,
            Cancelled: cancelled,
            SkillKey: skillKeyRef.current,
            ChatSessionKey: chatSessionKeyRef.current || genericAgentSvc.currentChatSessionKey || undefined,
            QuestionSummary: questionText,
            AnswerSummary: answerText,
            ...(cancelled
                ? {}
                : mode === 'single_choice' || mode === 'multi_choice'
                    ? { SelectedIds: selectedIds }
                    : (ask?.Fields && ask.Fields.length > 0)
                        ? { Answers: answers }
                        : { FreeText: freeText }),
        });

        if (!ok) {
            // Live run died (web restart / timeout). Q&A is already shown; start a new run with the answer.
            isRunningRef.current = false;
            setIsRunning(false);
            setError(null);
            const historyBase = [
                ...baseMessages,
                ...(ask
                    ? [
                        { role: 'assistant' as const, content: questionText, askUserSummary: true },
                        { role: 'user' as const, content: answerText, askUserAnswer: true },
                    ]
                    : []),
            ];
            await runAgentTurnRef.current({
                userMessage: answerText || 'Continue',
                hideUserBubble: true,
                historyBase,
            });
            return;
        }
    };

    const handleClear = async () => {
        genericAgentSvc.disconnect();
        // Sync-clear refs before any await so App-tab switch cannot re-persist old history
        // into Redux tab cache while ClearSession is in flight.
        messagesRef.current = [];
        turnActivitiesRef.current = [];
        currentTurnIndexRef.current = 0;
        isRunningRef.current = false;
        sessionIdRef.current = null;
        pendingAskUserRef.current = null;
        pendingPlanRef.current = null;
        pendingSchemaRef.current = null;
        askAnswersRef.current = {};
        askSelectedIdsRef.current = [];
        askFreeTextRef.current = '';
        chatSavedSkillNameRef.current = null;
        chatSavedSkillIdRef.current = 0;
        clearAgentChatTabCache(tabKeyRef.current ?? getActiveTabKey(), chatSessionKeyRef.current);
        persistSnapshotToTab();
        setIsRunning(false);
        setMessages([]);
        setLiveAgentPlan(undefined);
        setResumeBusy(false);
        setTurnActivities([]);
        setCurrentTurnIndex(0);
        setSessionId(null);
        setError(null);
        setPendingPlan(null);
        setPendingSchema(null);
        setPendingAskUser(null);
        setAskAnswers({});
        setAskSelectedIds([]);
        setAskFreeText('');
        // Clear Result panel (ui_render / data_render) with the chat
        setOpenRender(null);
        setOpenRenderKey(null);
        liveResultOpen.current = false;
        setRightTab('tools');
        const clearKey = chatSessionKeyRef.current || undefined;
        if (!testMode) await genericAgentSvc.ClearSession(skillKey, clearKey);
        sessionStartFiredRef.current = true;
        // Same as New Chat: welcome chips only — no [session_start] agent turn.
    };

    const rememberChatSkill = (skillId: number, skillName: string) => {
        chatSavedSkillNameRef.current = skillName;
        chatSavedSkillIdRef.current = skillId > 0 ? skillId : chatSavedSkillIdRef.current;
    };

    const loadExistingNames = async () => {
        saveSkillExistingNamesRef.current = new Set();
        try {
            const dsRes = await aiSkillSvc.GetDefaultDataSourceId();
            const dsId = dsRes?.Object;
            if (dsId && dsId > 0) {
                const allRes = await aiSkillSvc.GetAll(dsId);
                const names = (allRes?.Object ?? [])
                    .map(s => (s.Name || '').trim().toLowerCase())
                    .filter(Boolean);
                saveSkillExistingNamesRef.current = new Set(names);
                return { dsId, skills: allRes?.Object ?? [] };
            }
        } catch {
            /* optional — overwrite confirm falls back to server error */
        }
        return { dsId: 0, skills: [] as Array<{ SkillId: number; Name: string }> };
    };

    const findLinkedSkill = async () => {
        const skillName = chatSavedSkillNameRef.current?.trim() || '';
        const linkedId = chatSavedSkillIdRef.current;
        const { dsId, skills } = await loadExistingNames();
        if (!dsId) throw new Error('Data source is not available.');
        const byId = linkedId > 0 ? skills.find(s => s.SkillId === linkedId) : undefined;
        const byName = skillName
            ? skills.find(s => (s.Name || '').trim().toLowerCase() === skillName.toLowerCase())
            : undefined;
        const skillId = byId?.SkillId || byName?.SkillId || 0;
        if (skillId <= 0) return null;
        const res = await aiSkillSvc.GetById(dsId, skillId);
        const skill = res?.Object;
        if (!skill?.SkillId || !(skill.Name || '').trim()) return null;
        return skill;
    };

    const forgetLinkedSkill = () => {
        chatSavedSkillNameRef.current = null;
        chatSavedSkillIdRef.current = 0;
        persistSnapshotToTab();
    };

    const draftNewSkill = async (sessionKey: string) => {
        setSaveSkillPhase('form');
        setSaveSkillMode('create');
        setSaveSkillOverwritePending(false);
        setSaveSkillDraft(null);
        setSaveSkillBusy(true);
        try {
            await loadExistingNames();
            const draft = await genericAgentSvc.DraftUniversalSkill(skillKeyRef.current, sessionKey);
            setSaveSkillDraft({
                name: draft.Name || '',
                description: draft.Description || '',
                content: draft.SkillContent || '',
            });
        } catch (e: any) {
            setSaveSkillError(e?.message || 'Could not draft a skill from this chat.');
        } finally {
            setSaveSkillBusy(false);
        }
    };

    const openSaveSkill = async () => {
        const sessionKey = chatSessionKeyRef.current;
        if (!sessionKey) {
            setError('Open a Universal chat before saving a skill.');
            return;
        }
        setSaveSkillError(null);
        setSaveSkillDone(null);
        setSaveSkillOverwritePending(false);
        setSaveSkillDraft(null);
        const existingName = chatSavedSkillNameRef.current?.trim();
        if (existingName) {
            setSaveSkillBusy(true);
            try {
                const skill = await findLinkedSkill();
                if (!skill) {
                    forgetLinkedSkill();
                } else {
                    rememberChatSkill(skill.SkillId, skill.Name.trim());
                    setSaveSkillOpen(true);
                    setSaveSkillPhase('choose');
                    setSaveSkillMode('edit');
                    return;
                }
            } catch (e: any) {
                setSaveSkillOpen(true);
                setSaveSkillPhase('choose');
                setSaveSkillMode('edit');
                setSaveSkillError(e?.message || 'Could not check whether this skill still exists.');
                return;
            } finally {
                setSaveSkillBusy(false);
            }
        }
        setSaveSkillOpen(true);
        await draftNewSkill(sessionKey);
    };

    const continueEditSavedSkill = async () => {
        const skillName = chatSavedSkillNameRef.current?.trim();
        if (!skillName) return;
        setSaveSkillError(null);
        setSaveSkillDone(null);
        setSaveSkillBusy(true);
        try {
            const skill = await findLinkedSkill();
            if (!skill) {
                forgetLinkedSkill();
                const sessionKey = chatSessionKeyRef.current;
                if (!sessionKey) return;
                await draftNewSkill(sessionKey);
                return;
            }
            rememberChatSkill(skill.SkillId, (skill.Name || skillName).trim());
            setSaveSkillPhase('form');
            setSaveSkillMode('edit');
            setSaveSkillOverwritePending(true);
            setSaveSkillDraft({
                name: (skill.Name || skillName).trim(),
                description: skill.Description || '',
                content: skill.SkillContent || '',
            });
        } catch (e: any) {
            setSaveSkillError(e?.message || 'Could not load the saved skill.');
        } finally {
            setSaveSkillBusy(false);
        }
    };

    const regenerateSavedSkill = async () => {
        const sessionKey = chatSessionKeyRef.current;
        const skillName = chatSavedSkillNameRef.current?.trim();
        if (!sessionKey || !skillName) return;
        setSaveSkillError(null);
        setSaveSkillDone(null);
        setSaveSkillBusy(true);
        try {
            const skill = await findLinkedSkill();
            if (!skill) {
                forgetLinkedSkill();
                await draftNewSkill(sessionKey);
                return;
            }
            rememberChatSkill(skill.SkillId, skill.Name.trim());
            setSaveSkillPhase('form');
            setSaveSkillMode('regenerate');
            setSaveSkillDraft(null);
            setSaveSkillOverwritePending(true);
            await loadExistingNames();
            const draft = await genericAgentSvc.DraftUniversalSkill(skillKeyRef.current, sessionKey);
            setSaveSkillDraft({
                name: skill.Name.trim(),
                description: draft.Description || '',
                content: draft.SkillContent || '',
            });
        } catch (e: any) {
            setSaveSkillError(e?.message || 'Could not draft a skill from this chat.');
        } finally {
            setSaveSkillBusy(false);
        }
    };

    const updateSaveSkillDraft = (field: keyof SaveSkillDraft, value: string) => {
        setSaveSkillDraft(prev => prev ? { ...prev, [field]: value } : prev);
        setSaveSkillError(null);
        setSaveSkillDone(null);
        if (saveSkillMode === 'create') setSaveSkillOverwritePending(false);
    };

    const handleSaveSkill = async () => {
        const draft = saveSkillDraft;
        const sessionKey = chatSessionKeyRef.current;
        if (!draft || !sessionKey) return;
        if (!draft.name.trim()) {
            setSaveSkillError('Skill name is required.');
            return;
        }
        if (!draft.content.trim()) {
            setSaveSkillError('Skill instructions are required.');
            return;
        }
        const nameTrim = draft.name.trim();
        const nameKey = nameTrim.toLowerCase();
        const nameExists = saveSkillExistingNamesRef.current.has(nameKey);
        const replacingChatSkill = saveSkillMode === 'edit' || saveSkillMode === 'regenerate';
        const overwrite = replacingChatSkill || saveSkillOverwritePending || !nameExists;
        if (nameExists && !overwrite) {
            setSaveSkillOverwritePending(true);
            setSaveSkillError(`A skill named "${nameTrim}" already exists. Click Save again to replace it.`);
            return;
        }

        setSaveSkillBusy(true);
        setSaveSkillError(null);
        setSaveSkillDone(null);
        try {
            const saved = await genericAgentSvc.SaveUniversalSkill(
                skillKeyRef.current,
                sessionKey,
                nameTrim,
                draft.description.trim(),
                draft.content.trim(),
                replacingChatSkill || (overwrite && nameExists),
                replacingChatSkill ? chatSavedSkillIdRef.current : 0,
            );
            const verb = saved.Overwritten ? 'Updated' : 'Saved';
            setSaveSkillDone(`${verb} skill "${saved.Name}". General Agent can use it on a later chat.`);
            setSaveSkillOverwritePending(false);
            rememberChatSkill(saved.SkillId, saved.Name);
            saveSkillExistingNamesRef.current.add(saved.Name.trim().toLowerCase());
            persistSnapshotToTab();
        } catch (e: any) {
            const msg = e?.message || 'Could not save skill.';
            if (/already exists/i.test(msg) && saveSkillMode === 'create') {
                setSaveSkillOverwritePending(true);
            }
            setSaveSkillError(msg);
        } finally {
            setSaveSkillBusy(false);
        }
    };

    const isHandoffGateAsk = (ask?: AskUserEvent | null) =>
        (ask?.ContextKey || '').trim().toLowerCase() === HANDOFF_CONFIRM_CONTEXT_KEY;

    const resolveHandoffGate = async (selectedId: string) => {
        const ask = pendingAskUserRef.current;
        const sid = sessionIdRef.current || genericAgentSvc.currentSessionId;
        if (!sid || !isHandoffGateAsk(ask)) return;
        await genericAgentSvc.ConfirmAskUser(sid, {
            SessionId: sid,
            Cancelled: false,
            SkillKey: skillKeyRef.current,
            ChatSessionKey: chatSessionKeyRef.current || genericAgentSvc.currentChatSessionKey || undefined,
            SelectedIds: [selectedId],
        });
        setPendingAskUser(null);
    };

    const parseWorkflowIdFromHandoff = (created: {
        TargetSkillKey?: string;
        TargetSessionKey?: string;
        Summary?: string;
    }, proposal: HandoffProposal): number => {
        const key = String(created.TargetSessionKey || proposal.targetSessionKey || '');
        // workflow-config:{userId}:{workflowTransactionId}:{scope}
        const m = /^workflow-config:\d+:(\d+):/i.exec(key);
        if (m) {
            const id = Number(m[1]);
            if (id > 0) return id;
        }
        const hay = `${created.Summary || ''} ${proposal.reason || ''}`;
        const m2 = /Workflow(?:\s+Transaction)?\s*ID[:\s#]*(\d+)/i.exec(hay)
            || /workflowTransactionId[=:\s]*(\d+)/i.exec(hay);
        if (m2) {
            const id = Number(m2[1]);
            if (id > 0) return id;
        }
        return 0;
    };

    const confirmHandoff = async (proposal: HandoffProposal) => {
        const sessionKey = chatSessionKeyRef.current;
        if (!sessionKey) {
            setError('Open a Universal chat before handing off.');
            return;
        }
        setHandoffBusyKey(proposal.targetSkillKey);
        setError(null);
        // Stop this chat's run immediately so remount / Return does not restore forever-Reasoning
        // from a snapshot with isRunning=true while polling is already dead.
        const abandonSid = sessionIdRef.current || genericAgentSvc.currentSessionId;
        setIsRunning(false);
        isRunningRef.current = false;
        setPendingAskUser(null);
        setPendingPlan(null);
        setPendingSchema(null);
        persistSnapshotToTab();
        if (abandonSid) {
            window.setTimeout(() => {
                void genericAgentSvc.CancelRun(abandonSid).catch(() => {});
            }, 200);
        }
        try {
            const created = await genericAgentSvc.CreateSpecialistHandoff(
                skillKeyRef.current,
                sessionKey,
                proposal.targetSkillKey,
                proposal.reason || '',
                {
                    returnToCaller: !!proposal.returnToCaller,
                    targetSessionKey: proposal.targetSessionKey || '',
                },
            );
            await resolveHandoffGate(proposal.targetSkillKey);

            // Return to Workflow: open the Workflow editor dock (not Agent Management list chat).
            const targetSkill = String(created.TargetSkillKey || proposal.targetSkillKey || '');
            const isWorkflowTarget = targetSkill === 'app-workflow-configurator'
                || targetSkill.toLowerCase().indexOf('workflow') >= 0;
            if (created.ReturnToCaller && isWorkflowTarget) {
                const wfId = Number(created.WorkflowTransactionId) > 0
                    ? Number(created.WorkflowTransactionId)
                    : parseWorkflowIdFromHandoff(created, proposal);
                let continueKey = String(created.TargetSessionKey || '').trim();
                // Always stash + autoContinue so Workflow dock resumes without typed CONTINUE.
                const wantAuto = created.PlatformContinuePending !== false;
                if (continueKey) stashWorkflowConfigChatHandoff(continueKey, wantAuto);
                if (wfId > 0) {
                    // Prefer editor-bound key when return still points at list chat (:0:).
                    const m = /^workflow-config:\d+:(\d+):(.+)$/i.exec(continueKey);
                    const keyWf = m ? Number(m[1]) : -1;
                    if (keyWf !== wfId) {
                        try {
                            const scope = m?.[2] || 'default';
                            continueKey = await genericAgentSvc.EnsureWorkflowConfigChat(
                                wfId,
                                scope,
                                continueKey || undefined,
                            );
                            if (continueKey) stashWorkflowConfigChatHandoff(continueKey, wantAuto);
                        } catch {
                            // keep original continueKey; ConfiguratorAgentDock will adopt on open
                        }
                    }
                    addTabAndNavigate(
                        'workflow-automation-editor',
                        created.TargetName || `Workflow ${wfId}`,
                        {
                            id: null,
                            isCreateNewItem: false,
                            transactionId: wfId,
                            continueChatKey: continueKey || undefined,
                            openConfigurator: true,
                        },
                        true,
                    );
                    return;
                }
                // List-bound Workflow caller (:0:): resume Management dock Configurator (event + stash).
                addTabAndNavigate(
                    'workflow-automation-management',
                    created.TargetName || 'Workflow Automation',
                    { openConfigurator: true, resumeAt: Date.now() },
                    true,
                );
                return;
            }

            const q = new URLSearchParams({
                skillKey: created.TargetSkillKey,
                chat: created.TargetSessionKey,
                handoffRun: '1',
            });
            const tabTitle = created.ReturnToCaller
                ? (created.TargetName || 'General Agent')
                : (created.TargetName || proposal.name || created.TargetSkillKey);
            addTabAndNavigate(
                `/agent-chat?${q.toString()}`,
                tabTitle,
                {},
            );
        } catch (e: any) {
            setError(e?.message || 'Could not hand off to the Specialist.');
        } finally {
            setHandoffBusyKey(null);
        }
    };

    const isGeneralSkillKey = (key: string | null | undefined) => {
        const k = (key || '').trim().toLowerCase();
        return k === '__general_agent__' || k === '__universal_agent__';
    };

    const stayInCurrentChat = async (messageIndex: number) => {
        const gated = isHandoffGateAsk(pendingAskUserRef.current);
        if (isRunningRef.current && !gated) return;
        setHandoffBusyKey('__stay__');
        setError(null);
        setMessages(prev => prev.map((row, idx) => (
            idx === messageIndex ? { ...row, handoffStayHere: true } : row
        )));
        persistSnapshotToTab();
        try {
            if (gated) {
                await resolveHandoffGate(STAY_IN_GENERAL_MARKER);
                return;
            }
            // Specialist → Specialist: declining the card is enough (no General stay-marker re-run).
            if (!isGeneralSkillKey(skillKeyRef.current))
                return;
            const original = [...messagesRef.current]
                .reverse()
                .find(m => m.role === 'user'
                    && (m.content || '').trim()
                    && (m.content || '').trim() !== SESSION_START
                    && !(m.content || '').includes(STAY_IN_GENERAL_MARKER))
                ?.content?.trim() || '';
            await runAgentTurn({
                userMessage: `${STAY_IN_GENERAL_MARKER}\nUser declined specialist hand-off. Stay in this General Agent chat and complete the request:\n${original}`,
                hideUserBubble: true,
            });
        } finally {
            setHandoffBusyKey(null);
        }
    };

    const openHandedOffChat = (marker: HandoffMarker) => {
        const q = new URLSearchParams({
            skillKey: marker.targetSkillKey,
            chat: marker.targetSessionKey,
        });
        addTabAndNavigate(
            `/agent-chat?${q.toString()}`,
            marker.targetName || marker.targetSkillKey,
            {},
        );
    };

    const toggleExpand = (key: string) =>
        setExpandedTools(prev => { const n = new Set(prev); n.has(key) ? n.delete(key) : n.add(key); return n; });

    const btn = `px-3 py-1.5 text-sm rounded-[4px] border ${theme.button_default}`;
    /** Peer ask_user choices — same weight for every option (no first-item bold). */
    const choiceCardBase =
        `w-full text-left px-3 py-2.5 text-sm font-normal rounded-[4px] border transition-colors ${theme.button_default}`;

    const regionBorder = t('border_mainContentSection');
    const allActivities = turnActivities;
    const hasAnyTools = allActivities.some(t => t.steps.length > 0);
    const askMode = (pendingAskUser?.Mode || 'text').toLowerCase();
    const askUi = (pendingAskUser?.Ui || 'radio').toLowerCase();
    const askLayout = (pendingAskUser?.Layout || 'vertical').toLowerCase();
    const isButtonGroup =
        askMode === 'single_choice'
        && askUi === 'button_group'
        && (pendingAskUser?.Options?.length ?? 0) > 0;
    const blocked = !historyReady || isRunning || !!pendingAskUser || !!pendingPlan || !!pendingSchema;
    const handoffGate = isHandoffGateAsk(pendingAskUser);
    const skillLabel = isGeneralAgent ? 'General Agent' : (skillDisplayNames[skillKey] || skillKey || 'Agent');
    const hasRealUserTurn = messages.some(m =>
        m.role === 'user'
        && (m.content || '').trim() !== SESSION_START
        && !m.askUserAnswer
        && !!(m.content || '').trim());
    const hasConversation = hasRealUserTurn || messages.some(m => {
        if (m.askUserSummary || m.isStreaming) return true;
        if ((m.dataRenders?.length ?? 0) > 0) return true;
        // Handoff / Return cards alone mean this is not a blank welcome chat.
        if ((m.handoffProposals?.length ?? 0) > 0 || !!m.handoff) return true;
        return false;
    });
    const showWelcome = historyReady
        && !hasConversation
        && !isRunning
        && !pendingAskUser
        && !pendingPlan
        && !pendingSchema;
    const hour = new Date().getHours();
    const greetingWord = hour < 12 ? 'Good morning' : hour < 17 ? 'Good afternoon' : 'Good evening';
    const firstName = (displayName || '').trim().split(/\s+/)[0];
    const starterPrompts = [
        'What can you help me with?',
        'Which tools can you use?',
        'Give me a short example of a request I can make.',
        'What should I tell you to get started?',
    ];

    const formDock = !!squareChrome;
    const formDockHeaderCls = formGroupDockShowsNav(formGroupDockEl)
        ? `flex shrink-0 items-center gap-1 px-2 py-1 text-xs border-b ${theme.mainHeader}`
        : `flex items-center gap-1 px-2 h-10 flex-shrink-0 box-border border-b ${t('border_mainContentSection')} ${theme.mainContentSection}`;
    const dockTabCls = (on: boolean) =>
        `px-2 py-1 text-xs rounded-[4px] ${on ? `${theme.tab_active} font-medium` : theme.tab}`;
    const dockCompact = formDock && !dockFullscreen;
    const dockMsgCls = dockCompact ? 'text-xs leading-5' : 'text-sm leading-6';
    const dockScrollCls = dockCompact ? 'px-2 py-2' : 'px-6 py-4';
    const dockListGap = dockCompact ? 'gap-2' : 'gap-3';
    const dockComposerWrap = dockCompact ? 'px-2 pb-2 pt-1 shrink-0 w-full' : 'px-6 pb-2 pt-1 shrink-0 w-full max-w-3xl mx-auto';
    const dockComposerBox = dockCompact
        ? `relative min-h-[72px] px-2.5 pt-1.5 pb-1.5 rounded-[8px] border ${theme.inputBox}`
        : `relative min-h-[100px] px-3 pt-2 pb-2 rounded-[8px] border ${theme.inputBox}`;
    const dockComposerMinPx = dockCompact ? 48 : 56;
    const dockIconBtn = dockCompact ? 'w-6 h-6 rounded-[4px] text-xs' : 'w-8 h-8 rounded-[4px] text-sm';
    // Keep Chat mounted when switching Chat↔Tools in compact dock — unmount resets scroll to top.
    const chatColumnVisible = !dockCompact || dockSection === 'chat';
    const showChatColumn = true;
    const showDockSectionPanel = dockCompact && dockSection !== 'chat';
    const showSideRail = !stackedLayout && ((!formDock && sidebarOpen) || (formDock && dockFullscreen));
    const showToolPanel = stackedLayout || showSideRail || showDockSectionPanel;
    const lastTurnSteps = allActivities[allActivities.length - 1]?.steps ?? [];
    const filesPulse = isRunning && lastTurnSteps.some(s =>
        /file|write|export|document/i.test(s.toolName)
        || /relativePath/.test(`${s.args || ''}${s.result || ''}`));
    const windowCard = `flex flex-col overflow-hidden min-w-0 min-h-0 ${squareChrome ? 'rounded-none' : 'rounded-[8px] shadow-sm'} ${theme.mainContentSection}`;

    useEffect(() => {
        const el = scrollRef.current;
        if (!el) return;
        // Don't jump while Chat is hidden behind Tools/Files (would fight restored scroll).
        if (dockCompact && dockSection !== 'chat') return;
        if (!stickChatToBottomRef.current) return;
        el.scrollTop = el.scrollHeight;
    }, [messages, turnActivities, pendingAskUser, dockCompact, dockSection]);

    useEffect(() => {
        if (!dockCompact) return;
        if (dockSection !== 'chat') return;
        // Chat↔Tools or remount: always show latest messages.
        scrollChatToBottom();
    }, [dockSection, dockCompact]);

    useEffect(() => {
        const ta = composerRef.current;
        if (!ta) return;
        ta.style.height = 'auto';
        // Dock compact used to collapse to ~1 line at the bottom of min-h box (looked "locked").
        const next = Math.max(dockComposerMinPx, Math.min(ta.scrollHeight, 200));
        ta.style.height = next + 'px';
        ta.style.overflowY = ta.scrollHeight > 200 ? 'auto' : 'hidden';
    }, [input, dockComposerMinPx]);

    const startToolsResize = (e: React.PointerEvent<HTMLDivElement>) => {
        e.preventDefault();
        e.stopPropagation();
        const handle = e.currentTarget;
        try { handle.setPointerCapture(e.pointerId); } catch { /* ignore */ }

        toolsDragRef.current = true;
        const startX = e.clientX;
        const host = chatRootRef.current;
        const hostW = host?.clientWidth ?? 900;
        const usingResult = openRender != null;
        const startW = usingResult
            ? (renderWidth ?? Math.max(280, Math.round((hostW - 8) / 2)))
            : toolsWidth;
        document.body.style.cursor = 'col-resize';
        document.body.style.userSelect = 'none';

        // Result iframe / Wijmo steal pointermove/up once the cursor enters the panel.
        // Disable hit-testing on the side panel for the drag duration.
        host?.setAttribute('data-panel-resizing', '1');
        const side = host?.querySelector('[data-agent-side-panel]') as HTMLElement | null;
        const sidePrevPe = side?.style.pointerEvents ?? '';
        if (side) side.style.pointerEvents = 'none';
        const iframes = host ? Array.from(host.querySelectorAll('iframe')) : [];
        const iframePrevPe = iframes.map(f => f.style.pointerEvents);
        iframes.forEach(f => { f.style.pointerEvents = 'none'; });

        let nextW = startW;
        const onMove = (ev: PointerEvent) => {
            if (!toolsDragRef.current) return;
            const max = Math.max(320, hostW - 280);
            nextW = Math.min(max, Math.max(280, startW - (ev.clientX - startX)));
            if (usingResult) setRenderWidth(nextW);
            else setToolsWidth(nextW);
        };
        const end = () => {
            if (!toolsDragRef.current) return;
            toolsDragRef.current = false;
            document.body.style.cursor = '';
            document.body.style.userSelect = '';
            host?.removeAttribute('data-panel-resizing');
            if (side) side.style.pointerEvents = sidePrevPe;
            iframes.forEach((f, i) => { f.style.pointerEvents = iframePrevPe[i] ?? ''; });
            window.removeEventListener('pointermove', onMove);
            window.removeEventListener('pointerup', end);
            window.removeEventListener('pointercancel', end);
            try { handle.releasePointerCapture(e.pointerId); } catch { /* ignore */ }
            if (usingResult) localStorage.setItem('agentRenderPanelPx', String(nextW));
        };
        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', end);
        window.addEventListener('pointercancel', end);
    };

    const handedOffByKey = new Map<string, HandoffMarker>();
    for (const msg of messages) {
        if (msg.handoff?.targetSkillKey && msg.handoff.targetSessionKey)
            handedOffByKey.set(msg.handoff.targetSkillKey, msg.handoff);
    }

    return (
        <div
            ref={chatRootRef}
            className={`w-full h-full ${stackedLayout ? 'flex flex-col' : 'flex flex-row'} overflow-hidden${formDock && dockFullscreen ? ` fixed inset-0 z-[11000] p-2 ${theme.default}` : ''}`}
        >
            {/* ── Left: chat ── */}
            {showChatColumn && (
            <div className={`${stackedLayout ? 'w-full flex-1 min-h-0' : 'w-1 flex-auto'} min-w-0 ${formDock ? '' : `border ${regionBorder}`} ${windowCard}${!chatColumnVisible ? ' hidden' : ''}`}>
                <div className={formDock ? formDockHeaderCls : `flex items-center gap-1 px-2 py-1.5 border-b shrink-0 ${regionBorder}`}>
                    {formDock ? (
                        <>
                            <button
                                type="button"
                                className={dockTabCls(dockSection === 'chat' && dockCompact)}
                                onClick={() => { setDockFullscreen(false); setDockSection('chat'); }}
                            >
                                Chat
                            </button>
                            {railPlan && (
                                <button
                                    type="button"
                                    className={`px-2 py-1 text-xs rounded-[4px] ${dockTabCls(dockSection === 'plan' && dockCompact)}`}
                                    onClick={() => {
                                        setDockFullscreen(false);
                                        setDockSection('plan');
                                    }}
                                    title="Full agent plan (read-only)"
                                >
                                    Plan
                                </button>
                            )}
                            <button
                                type="button"
                                className={`px-2 py-1 text-xs rounded-[4px] ${dockTabCls(dockSection === 'tools' && dockCompact)}${isRunning ? ' animate-pulse' : ''}`}
                                onClick={() => {
                                    setDockFullscreen(false);
                                    setDockSection('tools');
                                    setRightTab('tools');
                                }}
                            >
                                Tools
                            </button>
                            {uiModules.has('files') && (
                                <button
                                    type="button"
                                    className={`relative px-2 py-1 text-xs rounded-[4px] ${dockTabCls(dockSection === 'files' && dockCompact)}${filesPulse ? ' animate-pulse' : ''}`}
                                    onClick={() => {
                                        setDockFullscreen(false);
                                        setDockSection('files');
                                        setRightTab('files');
                                        setFilesDot(false);
                                    }}
                                >
                                    Files
                                    {filesDot && !filesPulse && (
                                        <span className="absolute -top-0.5 -right-0.5 w-1.5 h-1.5 rounded-full bg-blue-500" aria-hidden />
                                    )}
                                </button>
                            )}
                            <div className="ml-auto flex items-center gap-1 shrink-0">
                                {(messages.length > 0 || pendingAskUser) && (
                                    <button
                                        type="button"
                                        className={`w-6 h-6 rounded-[4px] text-xs ${theme.button_default}`}
                                        onClick={() => { void handleClear(); }}
                                        title="Clear conversation"
                                    >
                                        <i className="fa-solid fa-rotate-left" aria-hidden />
                                    </button>
                                )}
                                {onHidePanel && !dockFullscreen && (
                                    <button
                                        type="button"
                                        className={`w-6 h-6 rounded-[4px] text-xs ${theme.button_default}`}
                                        title="Collapse panel"
                                        aria-label="Collapse panel"
                                        onClick={onHidePanel}
                                    >
                                        <i className="fa-solid fa-angles-right" aria-hidden />
                                    </button>
                                )}
                            </div>
                        </>
                    ) : (
                        <>
                    {showChatListButton && (
                        <button
                            type="button"
                            className={`w-6 h-6 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
                            title="Chats"
                            onClick={onOpenChatList}
                        >
                            <i className="fa-solid fa-bars" aria-hidden />
                        </button>
                    )}
                    <div className={`min-w-0 w-1 flex-auto truncate text-xs leading-none ${t('text_default')}`}>
                        <span className="font-medium">{chatTitle || 'New Conversation'}</span>
                        {skillLabel ? <span className={`ml-1.5 font-normal ${theme.label}`}>{skillLabel}</span> : null}
                    </div>
                    <div className="ml-auto flex items-center gap-1 shrink-0">
                        {isGeneralAgent && hasConversation && (
                            <button
                                type="button"
                                className={`h-6 px-2 rounded-[4px] text-xs ${theme.button_default}`}
                                onClick={() => { void openSaveSkill(); }}
                                disabled={saveSkillBusy}
                                title="Save this conversation as a reusable skill"
                            >
                                <i className={`fa-solid ${saveSkillBusy && !saveSkillOpen ? 'fa-spinner fa-spin' : 'fa-bookmark'} mr-1`} aria-hidden />
                                Save as Skill
                            </button>
                        )}
                        {(messages.length > 0 || pendingAskUser) && (
                            <button
                                type="button"
                                className={`w-6 h-6 rounded-[4px] text-xs ${theme.button_default}`}
                                onClick={() => { void handleClear(); }}
                                title="Clear conversation"
                            >
                                <i className="fa-solid fa-rotate-left" aria-hidden />
                            </button>
                        )}
                            <button
                                type="button"
                                className={`w-6 h-6 rounded-[4px] text-xs ${theme.button_default}${sidebarOpen ? ' font-medium' : ' opacity-70'}`}
                                onClick={() => setSidebarOpen(o => !o)}
                                title="Tool activity"
                            >
                                <i className="fa-solid fa-timeline" aria-hidden />
                            </button>
                    </div>
                        </>
                    )}
                </div>
                {railPlan && dockSection !== 'plan' && (
                    <AgentPlanRail
                        plan={railPlan}
                        compact={dockCompact}
                        onRequestFullPlan={dockCompact ? openPlanTab : undefined}
                        showResume={showTrunkResume}
                        resumeBusy={resumeBusy}
                        onResume={handleResumeTrunk}
                    />
                )}
                {!railPlan && showTrunkResume && (
                    <div className={`w-full shrink-0 border-b px-2 py-1.5 flex items-center justify-between gap-2 ${theme.mainContentSection}`}>
                        <span className={`text-xs ${theme.label}`}>
                            Trunk paused after Return — resume to continue the plan.
                        </span>
                        <button
                            type="button"
                            className={`px-2 py-1 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
                            disabled={resumeBusy || isRunning}
                            onClick={handleResumeTrunk}
                        >
                            {resumeBusy ? (
                                <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden />
                            ) : (
                                <i className="fa-solid fa-play mr-1" aria-hidden />
                            )}
                            Resume
                        </button>
                    </div>
                )}
                <div
                    ref={scrollRef}
                    className={`w-full h-1 flex-auto overflow-auto flex flex-col ${dockScrollCls}`}
                    onScroll={() => {
                        const node = scrollRef.current;
                        if (!node) return;
                        chatScrollTopRef.current = node.scrollTop;
                        stickChatToBottomRef.current =
                            node.scrollHeight - node.scrollTop - node.clientHeight < 80;
                    }}
                >
                    {!historyReady && !hasConversation && !pendingAskUser && !pendingPlan && !pendingSchema && (
                        <div className={`w-full max-w-3xl mx-auto h-1 flex-auto flex flex-col items-center justify-center ${dockCompact ? 'gap-2 py-4' : 'gap-3 py-8'}`}>
                            <i className={`fa-solid fa-spinner fa-spin ${dockCompact ? 'text-sm' : 'text-lg'} ${theme.label}`} aria-hidden />
                            <div className={`${dockCompact ? 'text-xs' : 'text-sm'} ${theme.label}`}>
                                Loading conversation…
                            </div>
                        </div>
                    )}
                    {showWelcome && (
                        <div className={`w-full max-w-3xl mx-auto h-1 flex-auto flex flex-col items-center justify-center ${dockCompact ? 'gap-3 py-4' : 'gap-6 py-8'}`}>
                            <div className={`${dockCompact ? 'w-9 h-9 rounded-xl text-sm' : 'w-14 h-14 rounded-2xl text-xl'} flex items-center justify-center ${theme.button_default}`}>
                                <i className="fa-solid fa-robot" aria-hidden />
                            </div>
                            <div className="text-center">
                                <div className={`${dockCompact ? 'text-sm' : 'text-xl'} font-medium ${t('text_default')}`}>
                                    {greetingWord}{firstName ? `, ${firstName}` : ''}
                                </div>
                                <div className={`mt-2 ${dockCompact ? 'text-xs' : 'text-sm'} ${theme.label}`}>
                                    {skillLabel} is ready. Pick a starting point or type below.
                                </div>
                            </div>
                            <div className="grid grid-cols-2 gap-2 w-full">
                                {starterPrompts.map(prompt => (
                                    <button
                                        key={prompt}
                                        type="button"
                                        className={`text-left px-3 py-2.5 ${dockCompact ? 'text-xs' : 'text-sm'} leading-relaxed rounded-[8px] border ${theme.mainContentSection} ${t('text_mainContentSection')} ${regionBorder}`}
                                        onClick={() => { void runAgentTurn({ userMessage: prompt }); }}
                                    >
                                        {prompt}
                                    </button>
                                ))}
                            </div>
                        </div>
                    )}
                    <div className={`w-full flex flex-col ${dockListGap}`}>
                    {!showWelcome && messages.map((m, i) => {
                        const split = m.role === 'assistant'
                            ? splitFollowups(sanitizeAgentDisplayText(m.content), m.isStreaming)
                            : { body: m.content, followups: [] as string[] };
                        const showBubble = !!(split.body || m.isStreaming || m.askUserSummary || m.askUserAnswer);
                        const hasRenders = m.role === 'assistant' && (m.dataRenders?.length ?? 0) > 0;
                        const thinkingLooksLikeSessionStart = /\[session_start\]/i.test(m.thinking || '')
                            || (m.thinkingSteps ?? []).some(s => /\[session_start\]/i.test(s.description || ''));
                        const showThinking = m.role === 'assistant' && !thinkingLooksLikeSessionStart && !!(
                            m.thinking?.trim()
                            || (m.thinkingSteps?.length ?? 0) > 0
                            || (m.isStreaming && isRunning && !split.body)
                        );
                        // Soft chips only after analysis this turn (data_analyze or KPI confirm).
                        const turnHasAnalysis = (m.toolSteps ?? []).some(s => {
                            const n = (s.toolName || '').toLowerCase();
                            if (n === 'data_analyze') return true;
                            if (n === 'ask_user') {
                                const a = (s.args || '') + (s.result || '');
                                return /kpi_dashboard/i.test(a);
                            }
                            return false;
                        });
                        const hasFollowups = m.role === 'assistant' && !m.isStreaming
                            && turnHasAnalysis && split.followups.length > 0;
                        const largeOpen = hasRenders && m.dataRenders!.some(dr => placeRender(dr).panel);
                        const hasAgentPlan = m.role === 'assistant' && (m.agentPlan?.steps?.length ?? 0) > 0;
                        const hasHandoffCards = m.role === 'assistant'
                            && ((m.handoffProposals?.length ?? 0) > 0 || !!m.handoff);
                        if (!showBubble && !hasRenders && !hasFollowups && !showThinking && !hasAgentPlan && !hasHandoffCards) return null;
                        return (
                        <div key={i} className={`flex ${m.role === 'user' ? 'justify-end' : 'justify-start'}`}>
                            {(() => {
                                const collapseUser = m.role === 'user'
                                    && shouldCollapseChatText(m.content || '', {
                                        sourceAgent: m.sourceAgent,
                                        askUserAnswer: m.askUserAnswer,
                                        askUserSummary: m.askUserSummary,
                                    });
                                // Collapsible handoff/user blobs need full bubble width — do not shrink-wrap.
                                const userWrapCls = collapseUser
                                    ? 'w-full max-w-xl min-w-0'
                                    : 'max-w-xl';
                                return (
                            <div className={m.role === 'user' ? userWrapCls : 'w-full min-w-0 flex flex-col gap-2'}>
                            {showThinking && (
                                <ReasoningLoopPanel
                                    text={m.thinking || ''}
                                    steps={m.thinkingSteps}
                                    isLive={!!(m.isStreaming || (i === messages.length - 1 && isRunning && !pendingAskUser))}
                                />
                            )}
                            {showBubble && (
                                    <div className={
                                        m.role === 'user'
                                            ? `${collapseUser ? 'w-full min-w-0 ' : ''}${dockCompact ? 'px-2.5 py-1.5 rounded-[6px]' : 'px-3 py-2 rounded-tl-[8px] rounded-tr-[8px] rounded-bl-[8px] rounded-br-none'} border ${dockMsgCls} ${t('text_default')} ${regionBorder}`
                                            : `w-full ${dockMsgCls} ${t('text_default')}`
                                    }>
                                        {(m.askUserSummary || m.askUserAnswer) && (
                                            <div className={`text-xs mb-1 ${theme.label}`}>
                                                {m.askUserSummary ? 'Question' : 'Answer'}
                                            </div>
                                        )}
                                        {m.role === 'assistant' && !m.askUserSummary ? (
                                            <AgentMarkdown
                                                content={split.body}
                                                className={dockMsgCls}
                                                fileLinks={exportFileLinks(m.toolSteps)}
                                                onFileDownload={(path) => {
                                                    if (fileSessionKey) void genericAgentSvc.DownloadAgentFile(skillKey, fileSessionKey, path);
                                                }}
                                            />
                                        ) : collapseUser ? (
                                            <CollapsibleChatText
                                                content={m.content || ''}
                                                className="leading-relaxed"
                                            />
                                        ) : (
                                            <div className="whitespace-pre-wrap leading-relaxed">
                                                {m.role === 'assistant' ? split.body : m.content}
                                            </div>
                                        )}
                                        {m.isStreaming && !largeOpen && <span className="inline-block w-0.5 h-4 ml-0.5 align-middle animate-pulse">|</span>}
                                    </div>
                            )}
                            {hasAgentPlan && m.agentPlan && (() => {
                                // Rail (+ Plan tab) is canonical — never paint a second full step tree in the transcript.
                                const liveCur = railPlan?.currentStepIndex ?? m.agentPlan.currentStepIndex;
                                const isFirstPlan = i === firstAgentPlanMsgIdx;
                                const awaitingApprove = isFirstPlan && liveCur === 0;
                                const pointer = formatAgentPlanPointer(m.agentPlan);
                                const bodyAlreadyExplains = !!(split.body || '').trim();
                                if (railPlan && !awaitingApprove) {
                                    if (bodyAlreadyExplains) return null;
                                    return (
                                        <button
                                            type="button"
                                            className={`w-full max-w-xl text-left rounded-[6px] border px-2.5 py-1.5 text-xs ${theme.mainContentSection} ${regionBorder}`}
                                            title="Full plan is in the Plan rail / Plan tab (read-only)"
                                            onClick={() => { if (dockCompact) openPlanTab(); }}
                                        >
                                            <span className={`font-medium ${t('text_default')}`}>Plan updated</span>
                                            {pointer ? (
                                                <span className={`ml-1 ${theme.label}`}>{pointer}</span>
                                            ) : null}
                                        </button>
                                    );
                                }
                                if (railPlan && awaitingApprove) {
                                    return (
                                        <div className={`w-full max-w-xl rounded-[8px] border px-3 py-2.5 ${theme.mainContentSection} ${regionBorder}`}>
                                            <div className="flex items-start gap-2">
                                                <div className={`w-7 h-7 rounded-[4px] flex items-center justify-center shrink-0 ${theme.button_default}`}>
                                                    <i className="fa-solid fa-diagram-project" aria-hidden />
                                                </div>
                                                <div className="min-w-0 w-1 flex-auto">
                                                    <div className={`text-xs font-medium ${t('text_default')}`}>Agent plan</div>
                                                    <div className={`text-sm mt-0.5 ${t('text_default')}`}>{m.agentPlan.title}</div>
                                                    {m.agentPlan.summary && (
                                                        <div className={`text-xs mt-1 ${theme.label}`}>{m.agentPlan.summary}</div>
                                                    )}
                                                    <div className={`text-xs mt-1 ${theme.label}`}>
                                                        Approve this plan in chat, then Step 1 starts (Create Automation + placeholder tasks). Full steps stay in the Plan rail / Plan tab.
                                                    </div>
                                                    {dockCompact && (
                                                        <button
                                                            type="button"
                                                            className={`mt-2 px-2 py-1 text-xs rounded-[4px] ${theme.button_default}`}
                                                            onClick={openPlanTab}
                                                        >
                                                            View full plan
                                                        </button>
                                                    )}
                                                </div>
                                            </div>
                                        </div>
                                    );
                                }
                                // Fallback when rail is not mounted yet: keep a compact title/summary only (no step tree).
                                return (
                                    <div className={`w-full max-w-xl rounded-[8px] border px-3 py-2.5 ${theme.mainContentSection} ${regionBorder}`}>
                                        <div className={`text-xs font-medium ${t('text_default')}`}>Agent plan</div>
                                        <div className={`text-sm mt-0.5 ${t('text_default')}`}>{m.agentPlan.title}</div>
                                        {m.agentPlan.summary && (
                                            <div className={`text-xs mt-1 ${theme.label}`}>{m.agentPlan.summary}</div>
                                        )}
                                        {pointer && (
                                            <div className={`text-xs mt-1 ${theme.label}`}>{pointer}</div>
                                        )}
                                    </div>
                                );
                            })()}
                            {m.role === 'assistant' && ((m.handoffProposals?.length ?? 0) > 0 || !!m.handoff) && (
                                <div className="w-full max-w-xl flex flex-col gap-2">
                                    {(m.handoffProposals ?? []).slice().sort((a, b) => (b.score ?? 0) - (a.score ?? 0)).map(s => {
                                        // Pending proposal on this bubble: always offer Hand off — do not reuse an
                                        // earlier handoff marker for the same skill (e.g. Import Setting) or Open
                                        // reopens the wrong chat when the next step is App Builder.
                                        const pendingOnThisMsg = !m.handoff && (m.handoffProposals?.length ?? 0) > 0;
                                        const done = pendingOnThisMsg
                                            ? undefined
                                            : (m.handoff?.targetSkillKey === s.targetSkillKey
                                                ? m.handoff
                                                : handedOffByKey.get(s.targetSkillKey));
                                        const busy = handoffBusyKey === s.targetSkillKey;
                                        const stayChosen = !!m.handoffStayHere;
                                        return (
                                            <div
                                                key={s.targetSkillKey}
                                                className={`rounded-[8px] border px-3 py-2 ${theme.mainContentSection} ${regionBorder}`}
                                            >
                                                <div className="flex items-start gap-2">
                                                    <div className={`w-7 h-7 rounded-[4px] flex items-center justify-center shrink-0 ${theme.button_default}`}>
                                                        <i className="fa-solid fa-route" aria-hidden />
                                                    </div>
                                                    <div className="min-w-0 w-1 flex-auto">
                                                        <div className={`text-xs font-medium ${t('text_default')}`}>
                                                            {done
                                                                ? (s.returnToCaller ? 'Returned' : 'Handed off')
                                                                : (s.returnToCaller ? 'Return to caller?' : 'Hand off to a Specialist?')}
                                                        </div>
                                                        <div className={`text-sm mt-0.5 ${t('text_default')}`}>{s.name || s.targetSkillKey}</div>
                                                        {s.score != null && (
                                                            <div className={`text-xs mt-0.5 ${theme.label}`}>
                                                                Match {s.score}/100
                                                            </div>
                                                        )}
                                                        {(s.reason || s.description) && (
                                                            <div className={`text-xs mt-1 ${theme.label}`}>
                                                                {s.reason || s.description}
                                                            </div>
                                                        )}
                                                    </div>
                                                    {done ? (
                                                        <button
                                                            type="button"
                                                            className={`px-2.5 py-1.5 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
                                                            onClick={() => openHandedOffChat(done)}
                                                        >
                                                            Open
                                                        </button>
                                                    ) : (
                                                        <button
                                                            type="button"
                                                            className={`px-2.5 py-1.5 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
                                                            disabled={busy || stayChosen || (isRunning && !handoffGate)}
                                                            onClick={() => { void confirmHandoff(s); }}
                                                        >
                                                            {busy ? <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden /> : null}
                                                            {s.returnToCaller ? 'Return' : 'Hand off'}
                                                        </button>
                                                    )}
                                                </div>
                                            </div>
                                        );
                                    })}
                                    {(m.handoffProposals?.length ?? 0) > 0 && !m.handoff && (() => {
                                        // Branch return: only Return — Cancel dismisses nothing useful.
                                        const onlyReturnToCaller = (m.handoffProposals ?? []).every(p => !!p.returnToCaller);
                                        if (onlyReturnToCaller) return null;

                                        const sk = (skillKey || '').trim().toLowerCase();
                                        const isWorkflowCaller = sk === WORKFLOW_CONFIG_SKILL_KEY || sk.includes('workflow');
                                        const isImportCaller = sk === IMPORT_CONFIG_SKILL_KEY || sk.includes('import');
                                        const isApiCaller = sk === 'app-api-configurator' || sk.includes('api-config');
                                        const isGeneralCaller = isGeneralSkillKey(skillKey);
                                        const stayAsCancel = (m.handoffProposals ?? []).some(p => {
                                            if (p.stayAsCancel) return true;
                                            // Fallback when payload predates stayAsCancel / new required targets.
                                            const t = (p.targetSkillKey || '').trim().toLowerCase();
                                            if (isGeneralCaller) {
                                                return t === WORKFLOW_CONFIG_SKILL_KEY
                                                    || t === IMPORT_CONFIG_SKILL_KEY
                                                    || t === 'app-builder'
                                                    || t === 'app-api-configurator'
                                                    || t === 'app-search-view-config';
                                            }
                                            if (isWorkflowCaller) {
                                                return t === IMPORT_CONFIG_SKILL_KEY
                                                    || t === 'app-builder'
                                                    || t === 'app-api-configurator'
                                                    || t === 'app-search-view-config';
                                            }
                                            if (isImportCaller) {
                                                return t === WORKFLOW_CONFIG_SKILL_KEY
                                                    || t === 'app-builder'
                                                    || t === 'app-api-configurator';
                                            }
                                            if (isApiCaller) {
                                                return t === WORKFLOW_CONFIG_SKILL_KEY
                                                    || t === IMPORT_CONFIG_SKILL_KEY;
                                            }
                                            return false;
                                        });
                                        // Required handoff: hide Stay/Continue — only Hand off can finish the step.
                                        // Optional handoff keeps both cards (Hand off + Stay/Continue).
                                        if (stayAsCancel) return null;

                                        return (
                                        <div className={`rounded-[8px] border px-3 py-2 ${theme.mainContentSection} ${regionBorder}`}>
                                            <div className="flex items-start gap-2">
                                                <div className={`w-7 h-7 rounded-[4px] flex items-center justify-center shrink-0 ${theme.button_default}`}>
                                                    <i className={`fa-solid ${stayAsCancel ? 'fa-xmark' : 'fa-comments'}`} aria-hidden />
                                                </div>
                                                <div className="min-w-0 w-1 flex-auto">
                                                    <div className={`text-xs font-medium ${t('text_default')}`}>
                                                        {m.handoffStayHere
                                                            ? (stayAsCancel ? 'Cancelled' : 'Staying in this chat')
                                                            : (stayAsCancel ? 'Cancel hand-off' : 'Stay in this chat')}
                                                    </div>
                                                    <div className={`text-sm mt-0.5 ${t('text_default')}`}>
                                                        {stayAsCancel
                                                            ? 'Dismiss'
                                                            : (isGeneralSkillKey(skillKey) ? 'General Agent' : 'This chat')}
                                                    </div>
                                                    <div className={`text-xs mt-1 ${theme.label}`}>
                                                        {stayAsCancel
                                                            ? 'This chat cannot finish that step — Hand off is required. Cancel only dismisses this card.'
                                                            : 'Do not switch. Continue here and handle the request in this conversation.'}
                                                    </div>
                                                </div>
                                                {m.handoffStayHere ? (
                                                    <span className={`px-2.5 py-1.5 rounded-[4px] text-xs shrink-0 ${theme.label}`}>Selected</span>
                                                ) : (
                                                    <button
                                                        type="button"
                                                        className={`px-2.5 py-1.5 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
                                                        disabled={!!handoffBusyKey || (isRunning && !handoffGate)}
                                                        onClick={() => { void stayInCurrentChat(i); }}
                                                    >
                                                        {handoffBusyKey === '__stay__' ? <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden /> : null}
                                                        {stayAsCancel ? 'Cancel' : 'Continue'}
                                                    </button>
                                                )}
                                            </div>
                                        </div>
                                        );
                                    })()}
                                    {m.handoff && !(m.handoffProposals ?? []).some(p => p.targetSkillKey === m.handoff?.targetSkillKey) && (
                                        <div className={`rounded-[8px] border px-3 py-2 ${theme.mainContentSection} ${regionBorder}`}>
                                            <div className="flex items-center gap-2">
                                                <div className="min-w-0 w-1 flex-auto">
                                                    <div className={`text-xs font-medium ${t('text_default')}`}>Handed off</div>
                                                    <div className={`text-sm mt-0.5 ${t('text_default')}`}>{m.handoff.targetName || m.handoff.targetSkillKey}</div>
                                                </div>
                                                <button
                                                    type="button"
                                                    className={`px-2.5 py-1.5 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
                                                    onClick={() => openHandedOffChat(m.handoff!)}
                                                >
                                                    Open
                                                </button>
                                            </div>
                                        </div>
                                    )}
                                </div>
                            )}
                            {hasRenders && (
                                <div className="w-full flex flex-col gap-2">
                                    {m.dataRenders!.map((dr, r) => {
                                        const placed = placeRender(dr);
                                        const key = renderKey(dr, r);
                                        return (
                                            <React.Fragment key={key}>
                                                {placed.inline && (
                                                    <DataRenderPanel
                                                        event={placed.inline}
                                                        disabled={blocked}
                                                        onAction={(actionId, selectionJson) => handleDataRenderAction(dr, actionId, selectionJson)}
                                                    />
                                                )}
                                                {placed.panel && (
                                                    <RenderChip
                                                        event={placed.panel}
                                                        open={openRenderKey === key}
                                                        onOpen={() => {
                                                            setOpenRenderKey(key);
                                                            setOpenRender(placed.panel!);
                                                            if (!formDock || dockFullscreen) {
                                                                setRightTab('result');
                                                                setSidebarOpen(true);
                                                            }
                                                        }}
                                                    />
                                                )}
                                            </React.Fragment>
                                        );
                                    })}
                                </div>
                            )}
                            {m.role === 'assistant' && m.isStreaming && !hasRenders && (m.toolSteps?.some(s => /data_render|render_none_interactive|render_interactive/i.test(s.toolName)) ?? false) && (
                                <RenderBuilding />
                            )}
                            {hasFollowups && (
                                <FollowupChips
                                    items={split.followups}
                                    disabled={blocked}
                                    onSelect={(text) => { void runAgentTurn({ userMessage: text }); }}
                                />
                            )}
                            </div>
                                );
                            })()}
                        </div>
                        );
                    })}

                    {isRunning && !pendingAskUser && (
                        <div className={`flex items-center gap-2 text-xs ${theme.label}`}>
                            {!(messages[messages.length - 1]?.role === 'assistant' && messages[messages.length - 1]?.thinking) && (
                                <>
                                    <i className="fa-solid fa-spinner fa-spin" />
                                    <span>Reasoning…</span>
                                </>
                            )}
                            <button
                                type="button"
                                className={`${btn} ml-1`}
                                onClick={() => { void handleStop(); }}
                                title="Stop current agent run"
                            >
                                <i className="fa-solid fa-stop mr-1" />Stop
                            </button>
                        </div>
                    )}

                    {pendingPlan && (
                        <div className={`mx-2 p-3 rounded border ${theme.mainContentSection} flex flex-col gap-2`}>
                            <div className={`text-xs font-medium ${t('text_default')}`}>Plan Review</div>
                            <div className={`text-xs ${theme.label} whitespace-pre-wrap`}>{pendingPlan.PlanSummary}</div>
                            <div className="flex gap-2">
                                <button className={btn} onClick={() => handleConfirmPlan(true)}><i className="fa-solid fa-check mr-1" />Approve</button>
                                <button className={btn} onClick={() => handleConfirmPlan(false)}><i className="fa-solid fa-xmark mr-1" />Reject</button>
                            </div>
                        </div>
                    )}

                    {pendingSchema && (
                        <SchemaConfirmCard
                            schema={pendingSchema}
                            onApprove={(schemaJson) => { void handleConfirmSchema(true, schemaJson); }}
                            onReject={(feedback) => { void handleConfirmSchema(false, undefined, feedback); }}
                        />
                    )}

                    {pendingAskUser && !handoffGate && (
                        <div className={`mx-2 p-3 rounded border ${theme.mainContentSection} flex flex-col gap-2`}>
                            <div className={`text-xs font-medium ${t('text_default')}`}>Question</div>
                            <div className={`text-xs ${theme.label} whitespace-pre-wrap`}>{sanitizeAgentDisplayText(pendingAskUser.Prompt)}</div>

                            {isButtonGroup && (
                                <div
                                    className={
                                        askLayout === 'horizontal'
                                            ? 'flex flex-row flex-nowrap gap-2 w-full items-stretch'
                                            : 'flex flex-col gap-2 w-full max-w-xl items-stretch'
                                    }
                                >
                                    {pendingAskUser.Options!.map((opt) => {
                                        const id = String(opt.Id ?? '');
                                        const isCancelish = /^(cancel|done|stop)$/i.test(id);
                                        const cardClass = askLayout === 'horizontal'
                                            ? `${btn} ${isCancelish ? 'opacity-80' : ''} whitespace-pre-wrap text-left font-normal`
                                            : `${choiceCardBase}${isCancelish ? ' opacity-80' : ''} whitespace-pre-wrap text-left`;
                                        return (
                                            <button
                                                key={id}
                                                type="button"
                                                className={cardClass}
                                                onClick={() => handleConfirmAskUser(false, [id])}
                                            >
                                                {formatAskUserOptionDisplay(opt.Display, id)}
                                            </button>
                                        );
                                    })}
                                </div>
                            )}

                            {askMode === 'single_choice' && askUi === 'dropdown' && (pendingAskUser.Options?.length ?? 0) > 0 && (
                                <select
                                    className={`w-full max-w-xl h-8 px-2 text-xs border rounded-[4px] ${theme.inputBox} focus:outline-none`}
                                    value={askSelectedIds[0] || ''}
                                    onChange={e => setAskSelectedIds(e.target.value ? [e.target.value] : [])}
                                >
                                    <option value="">— select —</option>
                                    {pendingAskUser.Options!.map(opt => {
                                        const id = String(opt.Id ?? '');
                                        return (
                                            <option key={id} value={id}>{formatAskUserOptionDisplay(opt.Display, id).replace(/\n/g, ' · ')}</option>
                                        );
                                    })}
                                </select>
                            )}

                            {askMode === 'single_choice' && !isButtonGroup && askUi !== 'dropdown' && (pendingAskUser.Options?.length ?? 0) > 0 && (
                                <div className="flex flex-col gap-1.5">
                                    {pendingAskUser.Options!.map(opt => {
                                        const id = String(opt.Id ?? '');
                                        return (
                                        <label key={id} className={`flex items-start gap-2 text-xs cursor-pointer ${theme.label}`}>
                                            <input
                                                type="radio"
                                                name="ask-user-single"
                                                className="mt-0.5"
                                                checked={askSelectedIds[0] === id}
                                                onChange={() => setAskSelectedIds([id])}
                                            />
                                            <span className="whitespace-pre-wrap text-left">{formatAskUserOptionDisplay(opt.Display, id)}</span>
                                        </label>
                                        );
                                    })}
                                </div>
                            )}

                            {askMode === 'multi_choice' && (pendingAskUser.Options?.length ?? 0) > 0 && (
                                <div className="flex flex-col gap-1.5">
                                    {pendingAskUser.Options!.map(opt => {
                                        const id = String(opt.Id ?? '');
                                        const checked = askSelectedIds.includes(id);
                                        return (
                                            <label key={id} className={`flex items-start gap-2 text-xs cursor-pointer ${theme.label}`}>
                                                <input
                                                    type="checkbox"
                                                    className="mt-0.5"
                                                    checked={checked}
                                                    onChange={() => setAskSelectedIds(prev =>
                                                        checked ? prev.filter(x => x !== id) : [...prev, id]
                                                    )}
                                                />
                                                <span className="whitespace-pre-wrap text-left">{formatAskUserOptionDisplay(opt.Display, id)}</span>
                                            </label>
                                        );
                                    })}
                                </div>
                            )}

                            {(askMode === 'text' || (askMode !== 'single_choice' && askMode !== 'multi_choice')) && (
                                (pendingAskUser.Fields && pendingAskUser.Fields.length > 0) ? (
                                    <div className="flex flex-col gap-2">
                                        {pendingAskUser.Fields.map(field => {
                                            const resolved = resolveAskUserField(field);
                                            return (
                                            <div key={resolved.name} className={`flex gap-2 ${resolved.isRadio ? 'items-start' : 'items-center'}`}>
                                                <label className={`w-40 text-xs shrink-0 ${theme.label}${resolved.isRadio ? ' pt-0.5' : ''}`}>
                                                    {resolved.label}
                                                    {resolved.required ? ' *' : ''}
                                                </label>
                                                {resolved.isRadio ? (
                                                    <div className="w-1 flex-auto flex flex-col gap-1">
                                                        {resolved.options.map(opt => {
                                                            const id = String(opt.Id ?? '');
                                                            return (
                                                                <label key={id} className={`flex items-center gap-2 text-xs cursor-pointer ${theme.label}`}>
                                                                    <input
                                                                        type="radio"
                                                                        name={`ask-field-${resolved.name}`}
                                                                        checked={(askAnswers[resolved.name] || '') === id}
                                                                        onChange={() => setAskAnswers(prev => ({ ...prev, [resolved.name]: id }))}
                                                                    />
                                                                    <span>{opt.Display || id}</span>
                                                                </label>
                                                            );
                                                        })}
                                                    </div>
                                                ) : resolved.isSelect ? (
                                                    <select
                                                        className={`w-1 flex-auto h-7 px-2 text-xs border rounded-[4px] ${theme.inputBox} focus:outline-none`}
                                                        value={askAnswers[resolved.name] || ''}
                                                        onChange={e => setAskAnswers(prev => ({ ...prev, [resolved.name]: e.target.value }))}
                                                    >
                                                        <option value="">{resolved.required ? '— select —' : '— skip —'}</option>
                                                        {resolved.options.map(opt => {
                                                            const id = String(opt.Id ?? '');
                                                            return (
                                                            <option key={id} value={id}>{opt.Display || id}</option>
                                                            );
                                                        })}
                                                    </select>
                                                ) : (
                                                    <input
                                                        className={`w-1 flex-auto h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
                                                        value={askAnswers[resolved.name] || ''}
                                                        onChange={e => setAskAnswers(prev => ({ ...prev, [resolved.name]: e.target.value }))}
                                                    />
                                                )}
                                            </div>
                                            );
                                        })}
                                    </div>
                                ) : (
                                    <textarea
                                        className={`w-full px-2 py-1 text-xs border rounded-[4px] resize-none ${theme.inputBox} focus:outline-none`}
                                        rows={3}
                                        value={askFreeText}
                                        placeholder="Your answer…"
                                        onChange={e => setAskFreeText(e.target.value)}
                                    />
                                )
                            )}

                            {/* button_group is one-click; options already include Cancel — do not add a second Cancel row. */}
                            {!isButtonGroup && (
                                <div className="flex gap-2">
                                    <button className={btn} onClick={() => handleConfirmAskUser(false)}>
                                        <i className="fa-solid fa-check mr-1" />Submit
                                    </button>
                                    <button className={btn} onClick={() => handleConfirmAskUser(true)}>
                                        <i className="fa-solid fa-xmark mr-1" />Cancel
                                    </button>
                                </div>
                            )}
                        </div>
                    )}

                    {error && (
                        <div className="mx-2 px-3 py-2 text-xs text-red-600 bg-red-50 border border-red-200 rounded">
                            {error}<button className="ml-2 font-bold" onClick={() => setError(null)}>x</button>
                        </div>
                    )}
                    </div>
                </div>

                <div className={dockComposerWrap}>
                    <div className={`flex items-stretch gap-1.5 ${dockComposerBox}${composerFocus ? ' ring-1' : ''}`}>
                    <textarea
                        ref={composerRef}
                        className={`w-1 flex-auto self-stretch px-0 py-1 ${dockMsgCls} bg-transparent border-0 focus:outline-none resize-none`}
                        style={{ minHeight: dockComposerMinPx }}
                        rows={dockCompact ? 2 : 2}
                        value={input}
                        placeholder={historyReady ? 'Type your request here...' : 'Loading conversation…'}
                        onChange={e => setInput(e.target.value)}
                        onFocus={() => setComposerFocus(true)}
                        onBlur={() => setComposerFocus(false)}
                        onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); handleSend(); } }}
                        disabled={blocked}
                    />
                    <div className="flex items-center gap-1 shrink-0 self-end pb-0.5">
                    <MicButton
                        onTranscript={t => {
                            setInput(prev => (prev ? `${prev} ${t}` : t));
                            composerRef.current?.focus();
                        }}
                        disabled={blocked}
                        className={dockIconBtn}
                    />
                    {(isRunning || pendingAskUser) && (
                        <button
                            type="button"
                            className={`${dockIconBtn} ${theme.button_default}`}
                            onClick={() => { void handleStop(); }}
                            title="Stop current agent run"
                        >
                            <i className="fa-solid fa-stop" />
                        </button>
                    )}
                    <button
                        type="button"
                        className={`${dockIconBtn} ${theme.button_default}`}
                        onClick={handleSend}
                        disabled={blocked || !input.trim()}
                        title={historyReady ? 'Send' : 'Loading conversation…'}
                    >
                        {!historyReady || isRunning
                            ? <i className="fa-solid fa-spinner fa-spin" />
                            : <i className="fa-solid fa-paper-plane" />}
                    </button>
                    </div>
                    </div>
                    <p className={`${dockCompact ? 'hidden' : 'hidden md:block'} text-center text-xs mt-2 ${theme.label}`}>The agent can be wrong about people, places, and facts.</p>
                </div>
            </div>
            )}

            {showSideRail && (
                <div
                    role="separator"
                    aria-orientation="vertical"
                    title="Drag to resize"
                    className="w-2 shrink-0 cursor-col-resize touch-none"
                    onPointerDown={startToolsResize}
                />
            )}
            {showToolPanel && (
                <div
                    data-agent-side-panel
                    style={resultFullscreen || showDockSectionPanel ? undefined : {
                        width: stackedLayout ? undefined : (openRender ? (renderWidth ?? Math.max(280, Math.round(((chatRootRef.current?.clientWidth ?? 900) - 8) / 2))) : toolsWidth),
                        maxWidth: '100%',
                        minWidth: 0,
                    }}
                    className={
                        resultFullscreen
                            ? `fixed inset-0 z-[12000] border flex flex-col min-w-0 min-h-0 overflow-hidden shadow-xl ${regionBorder} ${theme.mainContentSection}`
                            : `${stackedLayout ? 'w-full h-44 shrink-0' : (showDockSectionPanel ? 'w-1 flex-auto' : 'shrink-0')} flex flex-col min-w-0 min-h-0 overflow-hidden ${formDock && !dockFullscreen ? '' : `border ${regionBorder}`} ${windowCard}`
                    }
                    role={resultFullscreen ? 'dialog' : undefined}
                    aria-modal={resultFullscreen ? true : undefined}
                    aria-label={resultFullscreen ? 'Result full screen' : undefined}
                >
                    {!resultFullscreen && (
                    <div className={formDock ? formDockHeaderCls : `flex items-center gap-1 px-2 py-1.5 border-b ${regionBorder}`}>
                        {showDockSectionPanel ? (
                            <>
                                <button
                                    type="button"
                                    className={dockTabCls(false)}
                                    onClick={() => setDockSection('chat')}
                                >
                                    Chat
                                </button>
                                {railPlan && (
                                    <button
                                        type="button"
                                        className={`px-2 py-1 text-xs rounded-[4px] ${dockTabCls(dockSection === 'plan')}`}
                                        onClick={() => setDockSection('plan')}
                                        title="Full agent plan (read-only)"
                                    >
                                        Plan
                                    </button>
                                )}
                                <button
                                    type="button"
                                    className={`px-2 py-1 text-xs rounded-[4px] ${dockTabCls(dockSection === 'tools')}${isRunning ? ' animate-pulse' : ''}`}
                                    onClick={() => { setDockSection('tools'); setRightTab('tools'); }}
                                >
                                    Tools
                                </button>
                                {uiModules.has('files') && (
                                    <button
                                        type="button"
                                        className={`relative px-2 py-1 text-xs rounded-[4px] ${dockTabCls(dockSection === 'files')}${filesPulse ? ' animate-pulse' : ''}`}
                                        onClick={() => { setDockSection('files'); setRightTab('files'); setFilesDot(false); }}
                                    >
                                        Files
                                        {filesDot && !filesPulse && (
                                            <span className="absolute -top-0.5 -right-0.5 w-1.5 h-1.5 rounded-full bg-blue-500" aria-hidden />
                                        )}
                                    </button>
                                )}
                                {onHidePanel && !dockFullscreen && (
                                    <button
                                        type="button"
                                        className={`ml-auto w-6 h-6 rounded-[4px] text-xs ${theme.button_default}`}
                                        title="Collapse panel"
                                        aria-label="Collapse panel"
                                        onClick={onHidePanel}
                                    >
                                        <i className="fa-solid fa-angles-right" aria-hidden />
                                    </button>
                                )}
                            </>
                        ) : (
                        <>
                        <button
                            type="button"
                            className={`px-2 py-1 text-xs rounded-[4px] ${theme.button_default}${rightTab === 'tools' ? ' font-medium' : ' opacity-70'}`}
                            onClick={() => setRightTab('tools')}
                        >
                            Tool Activity
                        </button>
                        {uiModules.has('files') && (
                        <button
                            type="button"
                            className={`px-2 py-1 text-xs rounded-[4px] ${theme.button_default}${rightTab === 'files' ? ' font-medium' : ' opacity-70'}`}
                            onClick={() => setRightTab('files')}
                        >
                            Files
                        </button>
                        )}
                        {uiModules.has('memory') && (
                        <button
                            type="button"
                            className={`px-2 py-1 text-xs rounded-[4px] ${theme.button_default}${rightTab === 'memory' ? ' font-semibold' : ' opacity-70'}`}
                            onClick={() => setRightTab('memory')}
                        >
                            Memory
                        </button>
                        )}
                        {openRender && (
                        <button
                            type="button"
                            className={`px-2 py-1 text-xs rounded-[4px] ${theme.button_default}${rightTab === 'result' ? ' font-medium' : ' opacity-70'}`}
                            onClick={() => setRightTab('result')}
                        >
                            Result
                        </button>
                        )}
                        <div className="ml-auto flex items-center gap-1 shrink-0">
                            {rightTab === 'result' && openRender && (
                                <button
                                    type="button"
                                    className={`rounded-[4px] p-1.5 text-xs ${theme.button_default}`}
                                    onClick={() => setResultFullscreen(true)}
                                    title="Full screen"
                                    aria-label="Full screen"
                                >
                                    <i className="fa-solid fa-expand" aria-hidden />
                                </button>
                            )}
                            {!(formDock && dockFullscreen) && (
                            <button
                                type="button"
                                className="text-xs opacity-50 hover:opacity-100 px-1"
                                title="Close panel"
                                onClick={() => setSidebarOpen(false)}
                            >
                                <i className="fa-solid fa-xmark" />
                            </button>
                            )}
                        </div>
                        </>
                        )}
                    </div>
                    )}

                    {dockSection === 'plan' && railPlan ? (
                        <div className="w-full h-1 flex-auto overflow-y-auto min-h-0 p-1">
                            <AgentPlanRail
                                plan={railPlan}
                                forceExpanded
                                showResume={showTrunkResume}
                                resumeBusy={resumeBusy}
                                onResume={handleResumeTrunk}
                            />
                        </div>
                    ) : rightTab === 'result' && openRender && !dockCompact ? (
                        <div className="w-full h-1 flex-auto overflow-hidden min-w-0 min-h-0 max-w-full p-2 box-border">
                            <ResultChrome
                                event={openRender}
                                skillKey={skillKey}
                                sessionKey={fileSessionKey}
                                disabled={blocked}
                                fullscreen={resultFullscreen}
                                onExitFullscreen={() => setResultFullscreen(false)}
                                onCloseFullscreen={() => { setResultFullscreen(false); setSidebarOpen(false); }}
                            >
                                {(filteredEvent) => (
                                    isInteractiveDashboard(filteredEvent) ? (
                                        <div className="w-full h-full min-w-0 max-w-full overflow-hidden">
                                            <InteractiveDashboardPanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        </div>
                                    ) : isInteractivePage(filteredEvent) ? (
                                        <div className="w-full h-full min-w-0 max-w-full overflow-hidden">
                                            <InteractivePagePanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        </div>
                                    ) : isInteractiveTabular(filteredEvent) ? (
                                        <div className="w-full h-full min-w-0 max-w-full overflow-hidden">
                                            <DataRenderPanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        </div>
                                    ) : hasUiHtml(filteredEvent) ? (
                                        <div className="w-full h-full min-w-0 max-w-full overflow-hidden">
                                            <UiRenderFrame
                                                event={filteredEvent}
                                                skillKey={skillKey}
                                                sessionKey={fileSessionKey}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        </div>
                                    ) : (
                                        <div className="w-full h-full min-w-0 max-w-full overflow-auto">
                                            <DataRenderPanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        </div>
                                    )
                                )}
                            </ResultChrome>
                        </div>
                    ) : rightTab === 'memory' && uiModules.has('memory') ? (
                        <div className="w-full h-1 flex-auto overflow-hidden min-h-0">
                            <AgentMemoryPanel skillKey={skillKey} sessionKey={fileSessionKey} />
                        </div>
                    ) : rightTab === 'files' && uiModules.has('files') ? (
                        <div className="w-full h-1 flex-auto overflow-hidden min-h-0">
                            <GenericAgentFilesPanel skillKey={skillKey} sessionKey={fileSessionKey} />
                        </div>
                    ) : (
                        <div className="w-full h-1 flex-auto overflow-y-auto flex flex-col gap-0 p-2">
                            {!hasAnyTools && !isRunning && messages.length > 0 && (
                                <div className={`p-3 rounded text-xs ${theme.label} flex flex-col gap-1`}>
                                    <div className="flex items-center gap-2 opacity-70">
                                        <i className="fa-solid fa-circle-info" />
                                        <span className="font-medium">No tools used</span>
                                    </div>
                                    <p className="opacity-60 leading-relaxed">
                                        This answer did not need a tool. When the agent searches, reads files, creates results, or calls another capability, the steps will appear here.
                                    </p>
                                </div>
                            )}

                            {allActivities.length > 1 && (
                                <button
                                    type="button"
                                    className={`mb-2 px-1 text-xs text-left ${theme.label}`}
                                    onClick={() => setShowEarlierTurns(v => !v)}
                                >
                                    {showEarlierTurns ? 'Hide earlier turns' : `Earlier turns (${allActivities.length - 1})`}
                                </button>
                            )}
                            {(showEarlierTurns ? allActivities : allActivities.slice(-1)).map((turn) => (
                                <div key={turn.turnIndex} className="mb-3">
                                    {allActivities.length > 1 && (
                                        <div className={`text-xs opacity-40 px-1 mb-1 ${theme.label}`}>Turn {turn.turnIndex + 1}</div>
                                    )}

                                    {turn.steps.length === 0 && turn.isComplete && (
                                        <div className={`px-2 py-1.5 text-xs rounded flex items-center gap-2 opacity-50 ${theme.label}`}>
                                            <i className="fa-solid fa-circle-minus" />
                                            No tools called
                                        </div>
                                    )}

                                    {(() => {
                                        const paired: Array<{ call?: ToolStep; result?: ToolStep; key: string }> = [];
                                        turn.steps.forEach((s, idx) => {
                                            // Merged step (args + result on one object) — keep args visible for titles
                                            if (s.result !== undefined && s.args !== undefined) {
                                                paired.push({ call: s, result: s, key: `${s.toolName}-${idx}` });
                                                return;
                                            }
                                            if (s.result !== undefined) {
                                                const callIdx = findLastIdx(paired, p => p.call?.toolName === s.toolName && !p.result);
                                                if (callIdx >= 0) {
                                                    paired[callIdx] = { ...paired[callIdx], result: s };
                                                } else {
                                                    paired.push({ call: s, result: s, key: `${s.toolName}-${idx}` });
                                                }
                                            } else {
                                                paired.push({ call: s, key: `${s.toolName}-${idx}` });
                                            }
                                        });
                                        return paired.map((pair, pi) => {
                                            const toolName = pair.call?.toolName ?? pair.result?.toolName ?? '';
                                            const argsText = pair.call?.args ?? pair.result?.args;
                                            const labelText = pair.call?.label ?? pair.result?.label;
                                            const isSuccess = pair.result ? pair.result.isSuccess : true;
                                            const hasResult = pair.result !== undefined;
                                            const expandKey = `${turn.turnIndex}-${pi}`;
                                            const isExpanded = expandedTools.has(expandKey);
                                            const resultText = displayResult(pair.result?.result);
                                            const hasDetails = !!(argsText || resultText);
                                            const title = toolTitle(toolName, argsText, skillDisplayNames, labelText);
                                            const tip = toolTooltip(toolName, argsText, skillDisplayNames, labelText);
                                            return (
                                                <div key={pair.key} className={`mb-1 rounded-[4px] overflow-hidden border ${regionBorder}`}>
                                                    <button
                                                        type="button"
                                                        title={tip}
                                                        className="w-full flex items-center gap-2 px-2.5 py-2 text-xs text-left"
                                                        onClick={() => hasDetails && toggleExpand(expandKey)}
                                                    >
                                                        <i className={`fa-solid ${!hasResult ? `fa-spinner fa-spin ${t('text_default_active')}` : isSuccess ? `fa-circle-check ${t('text_default_active')}` : 'fa-circle-xmark text-red-600'}`} />
                                                        <span className={`font-mono font-medium truncate ${t('text_default')}`}>{title}</span>
                                                        {isSystemBuiltInTool(toolName) && (
                                                            <span
                                                                className={`text-[10px] px-1.5 py-0.5 rounded shrink-0 opacity-70 border ${regionBorder} ${theme.label}`}
                                                                title="System built-in — auto-injected; no tool set or private tool needed"
                                                            >
                                                                built-in
                                                            </span>
                                                        )}
                                                        <span className="flex-auto" />
                                                        {(pair.result?.durationMs ?? 0) > 0 && (
                                                            <span className={`shrink-0 ${theme.label}`}>{pair.result!.durationMs}ms</span>
                                                        )}
                                                        {hasDetails && (
                                                            <i className={`fa-solid fa-chevron-${isExpanded ? 'up' : 'down'} opacity-40 shrink-0`} />
                                                        )}
                                                    </button>
                                                    {isExpanded && (
                                                        <div className="px-2 py-1.5 flex flex-col gap-1.5">
                                                            {argsText && renderIoPayload(argsText, theme.label, 'Args')}
                                                            {resultText && renderIoPayload(
                                                                resultText,
                                                                theme.label,
                                                                isSuccess ? 'Result' : 'Error',
                                                            )}
                                                            {!resultText && hasResult && isSuccess && (
                                                                <div className={`text-xs opacity-50 ${theme.label}`}>Completed (see Args for written values).</div>
                                                            )}
                                                        </div>
                                                    )}
                                                </div>
                                            );
                                        });
                                    })()}
                                </div>
                            ))}

                            {isRunning && turnActivities.find(t => t.turnIndex === currentTurnIndex) === undefined && (
                                <div className={`px-2 py-1.5 text-xs opacity-50 ${theme.label} flex items-center gap-2`}>
                                    <i className="fa-solid fa-spinner fa-spin" />
                                    Working on the answer...
                                </div>
                            )}
                        </div>
                    )}
                </div>
            )}
            {formDock && !dockFullscreen && openRender && resultSlotEl
                ? createPortal(
                    <div className="absolute inset-0 z-30 flex items-center justify-center bg-black/20">
                        <div
                            role="dialog"
                            aria-label="Result"
                            className={`flex flex-col overflow-hidden border shadow-xl ${regionBorder} ${theme.mainContentSection} ${
                                overlayMax ? 'w-full h-full' : 'w-[min(960px,calc(100%-2rem))] h-[min(80%,calc(100%-2rem))]'
                            }`}
                        >
                            <div className={`flex items-center gap-1 px-2 py-1.5 border-b shrink-0 ${regionBorder}`}>
                                <span className={`text-xs font-medium ${t('text_default')}`}>Result</span>
                                <div className="ml-auto flex items-center gap-1">
                                    <button
                                        type="button"
                                        className={`rounded-[4px] p-1.5 text-xs ${theme.button_default}`}
                                        title={overlayMax ? 'Restore' : 'Full screen'}
                                        onClick={() => setOverlayMax(v => !v)}
                                    >
                                        <i className={`fa-solid ${overlayMax ? 'fa-compress' : 'fa-expand'}`} aria-hidden />
                                    </button>
                                    <button
                                        type="button"
                                        className="text-xs opacity-50 hover:opacity-100 px-1"
                                        title="Close"
                                        onClick={() => { setOpenRender(null); setOpenRenderKey(null); setOverlayMax(false); }}
                                    >
                                        <i className="fa-solid fa-xmark" />
                                    </button>
                                </div>
                            </div>
                            <div className="w-full h-1 flex-auto overflow-hidden min-w-0 min-h-0 p-2 box-border">
                                <ResultChrome
                                    event={openRender}
                                    skillKey={skillKey}
                                    sessionKey={fileSessionKey}
                                    disabled={blocked}
                                    fullscreen={overlayMax}
                                    onExitFullscreen={() => setOverlayMax(false)}
                                    onCloseFullscreen={() => { setOpenRender(null); setOpenRenderKey(null); setOverlayMax(false); }}
                                >
                                    {(filteredEvent) => (
                                        isInteractiveDashboard(filteredEvent) ? (
                                            <InteractiveDashboardPanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        ) : isInteractivePage(filteredEvent) ? (
                                            <InteractivePagePanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        ) : hasUiHtml(filteredEvent) ? (
                                            <UiRenderFrame
                                                event={filteredEvent}
                                                skillKey={skillKey}
                                                sessionKey={fileSessionKey}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        ) : (
                                            <DataRenderPanel
                                                event={filteredEvent}
                                                disabled={blocked}
                                                onAction={(actionId, selectionJson) => handleDataRenderAction(filteredEvent, actionId, selectionJson)}
                                            />
                                        )
                                    )}
                                </ResultChrome>
                            </div>
                        </div>
                    </div>,
                    resultSlotEl,
                )
                : null}
            {saveSkillOpen && (
                <div className="fixed inset-0 z-[13000] flex items-center justify-center bg-black/30 px-4">
                    <div className={`w-full ${saveSkillPhase === 'choose' ? 'max-w-lg' : 'max-w-3xl'} max-h-[86vh] flex flex-col rounded-[8px] border shadow-xl ${regionBorder} ${theme.mainContentSection}`}>
                        <div className={`flex items-center gap-2 px-4 py-3 border-b ${regionBorder}`}>
                            {saveSkillPhase === 'choose' ? (
                                <div className={`min-w-0 w-1 flex-auto text-sm ${t('text_default')}`}>This skill already exists. How do you want to continue?</div>
                            ) : (
                                <>
                                    <div className={`font-medium text-sm shrink-0 ${t('text_default')}`}>Save as Skill</div>
                                    <div className={`text-xs ${theme.label}`}>
                                        {saveSkillMode === 'edit'
                                            ? 'These are the saved instructions. Save writes your edits back to this skill.'
                                            : saveSkillMode === 'regenerate'
                                                ? 'Review the new draft. Save replaces this skill.'
                                                : 'Review the draft before saving. Same name replaces the existing skill after you confirm.'}
                                    </div>
                                </>
                            )}
                            <button
                                type="button"
                                className={`ml-auto w-7 h-7 rounded-[4px] shrink-0 ${theme.button_default}`}
                                onClick={() => setSaveSkillOpen(false)}
                                title="Close"
                            >
                                <i className="fa-solid fa-xmark" aria-hidden />
                            </button>
                        </div>
                        <div className="p-4 overflow-auto flex flex-col gap-3">
                            {saveSkillPhase === 'choose' && (
                                <>
                                    <div className={`text-sm truncate ${t('text_default')}`} title={chatSavedSkillNameRef.current || ''}>
                                        <span className={theme.label}>Skill Name: </span>
                                        <span className="font-medium">{chatSavedSkillNameRef.current}</span>
                                    </div>
                                    <button type="button" className={choiceCardBase} disabled={saveSkillBusy} onClick={() => { void continueEditSavedSkill(); }}>
                                        <div className={`font-medium ${t('text_default')}`}>Continue editing</div>
                                        <div className={`mt-1 text-xs ${theme.label}`}>
                                            Open the saved description and instructions and change them yourself. This chat is not used to rewrite the skill.
                                        </div>
                                    </button>
                                    <button type="button" className={choiceCardBase} disabled={saveSkillBusy} onClick={() => { void regenerateSavedSkill(); }}>
                                        <div className={`font-medium ${t('text_default')}`}>Regenerate from this chat</div>
                                        <div className={`mt-1 text-xs ${theme.label}`}>
                                            Draft new instructions from the current conversation and replace what is saved. You review the draft before it overwrites the skill.
                                        </div>
                                    </button>
                                </>
                            )}
                            {saveSkillPhase === 'form' && saveSkillBusy && !saveSkillDraft && (
                                <div className={`text-sm flex items-center gap-2 ${theme.label}`}>
                                    <i className="fa-solid fa-spinner fa-spin" aria-hidden />
                                    {saveSkillMode === 'edit' ? 'Loading the saved skill...' : 'Drafting a skill from this chat...'}
                                </div>
                            )}
                            {saveSkillDraft && (
                                <>
                                    <label className="flex flex-col gap-1 text-xs">
                                        <span className={theme.label}>Name</span>
                                        <input
                                            className={`px-2 py-1.5 text-sm rounded-[4px] border ${theme.inputBox}`}
                                            value={saveSkillDraft.name}
                                            onChange={e => updateSaveSkillDraft('name', e.target.value)}
                                            disabled={saveSkillBusy}
                                        />
                                    </label>
                                    <label className="flex flex-col gap-1 text-xs">
                                        <span className={theme.label}>Description</span>
                                        <input
                                            className={`px-2 py-1.5 text-sm rounded-[4px] border ${theme.inputBox}`}
                                            value={saveSkillDraft.description}
                                            onChange={e => updateSaveSkillDraft('description', e.target.value)}
                                            disabled={saveSkillBusy}
                                        />
                                    </label>
                                    <label className="flex flex-col gap-1 text-xs">
                                        <span className={theme.label}>Skill Instructions</span>
                                        <textarea
                                            className={`min-h-[260px] px-2 py-2 text-sm font-mono rounded-[4px] border ${theme.inputBox}`}
                                            value={saveSkillDraft.content}
                                            onChange={e => updateSaveSkillDraft('content', e.target.value)}
                                            disabled={saveSkillBusy}
                                        />
                                    </label>
                                    <div className={`text-xs ${theme.label}`}>
                                        {saveSkillMode === 'regenerate'
                                            ? 'Saving replaces the instructions, description, and audit ref of this skill.'
                                            : saveSkillMode === 'edit'
                                                ? 'Saving writes your edits back to this skill.'
                                                : saveSkillOverwritePending
                                                    ? 'This will overwrite the existing skill with the same name (instructions, description, and audit ref).'
                                                    : 'If the name matches an existing skill, Save will ask you to confirm overwrite. Audit text is stored as _source_context.md and is not loaded into later chats.'}
                                    </div>
                                </>
                            )}
                            {saveSkillError && <div className="text-xs text-red-600">{saveSkillError}</div>}
                            {saveSkillDone && <div className="text-xs text-green-700">{saveSkillDone}</div>}
                        </div>
                        <div className={`flex items-center justify-end gap-2 px-4 py-3 border-t ${regionBorder}`}>
                            {saveSkillPhase === 'form' && saveSkillMode !== 'create' && !saveSkillDone && (
                                <button
                                    type="button"
                                    className={`mr-auto px-3 py-1.5 text-sm rounded-[4px] border ${theme.button_default}`}
                                    onClick={() => {
                                        setSaveSkillPhase('choose');
                                        setSaveSkillDraft(null);
                                        setSaveSkillError(null);
                                        setSaveSkillBusy(false);
                                        setSaveSkillOverwritePending(false);
                                    }}
                                    disabled={saveSkillBusy}
                                >
                                    Back
                                </button>
                            )}
                            <button
                                type="button"
                                className={`px-3 py-1.5 text-sm rounded-[4px] border ${theme.button_default}`}
                                onClick={() => setSaveSkillOpen(false)}
                                disabled={saveSkillBusy}
                            >
                                Close
                            </button>
                            {saveSkillPhase === 'form' && (
                            <button
                                type="button"
                                className={`px-3 py-1.5 text-sm rounded-[4px] border ${theme.button_default}`}
                                onClick={() => { void handleSaveSkill(); }}
                                disabled={saveSkillBusy || !saveSkillDraft || !!saveSkillDone}
                            >
                                {saveSkillBusy ? <i className="fa-solid fa-spinner fa-spin mr-1" /> : <i className="fa-solid fa-floppy-disk mr-1" />}
                                {saveSkillMode === 'regenerate' || (saveSkillMode === 'create' && saveSkillOverwritePending) ? 'Replace Skill' : 'Save Skill'}
                            </button>
                            )}
                        </div>
                    </div>
                </div>
            )}

            <AppFilePickOrUploadDialog
                isOpen={importPickOpen}
                onClose={() => {
                    if (importPickWaiterRef.current) {
                        finishImportPickWait({
                            ok: false,
                            cancelled: true,
                            error: 'User cancelled file pick.',
                        });
                    } else {
                        setImportPickOpen(false);
                        setImportPickHint(null);
                    }
                }}
                title="JSON sample for Import Setting"
                hint={importPickHint}
                accept=".json,application/json,text/json,*/*"
                defaultFolderId={publicFileFolderId}
                queueLimit={1}
                preferUpload={false}
                onPicked={(result) => {
                    finishImportPickWait({
                        ok: true,
                        fileId: Number(result.fileId),
                        fileName: result.fileName,
                        source: result.source,
                        next: 'IMMEDIATELY call import_cfg_create_from_json_file with this fileId — platform creates now (no Confirm card).',
                    });
                }}
            />

            <AppFilePickOrUploadDialog
                isOpen={workflowPickOpen}
                onClose={() => {
                    if (workflowPickWaiterRef.current) {
                        finishWorkflowPickWait({
                            ok: false,
                            cancelled: true,
                            error: 'User cancelled App File pick.',
                        });
                    } else {
                        setWorkflowPickOpen(false);
                    }
                }}
                title="Live import file (App File Management)"
                hint="Sets Import task FilePath to appfile:{fileId}."
                accept="*/*"
                defaultFolderId={publicFileFolderId}
                queueLimit={1}
                preferUpload={false}
                onPicked={(result) => {
                    const fileId = Number(result.fileId);
                    finishWorkflowPickWait({
                        ok: true,
                        mode: workflowPickMode,
                        fileId,
                        fileName: result.fileName,
                        source: result.source,
                        filePath: `appfile:${fileId}`,
                        next: 'Call workflow_config_one_task with optionsJson.filePath=this filePath (and jsonImportSettingId/excelImportSettingId if binding). Then request_workflow_reload.',
                    });
                }}
            />
        </div>
    );
};

export default SharedAgentChat;
