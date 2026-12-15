/**
 * Right-side Configurator chat for Search / Form design hosts.
 * - Search → app-search-view-config
 * - Form / TX → app-configurator
 * - Workflow → app-workflow-configurator (managed shared agent; Workflow Automation editor)
 *
 * A′ collaboration (TX / Search editors): if the design surface has unsaved memory changes,
 * block chat until Save or Discard+Reload so Agent DB writes cannot fight local draft.
 */
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useTheme } from '../../redux/hooks/useTheme';
import { useAlertConfirm } from '../common/AlertConfirmProvider';
import { genericAgentSvc } from '../../webapi/genericAgentSvc';
import { FORM_CONFIG_SKILL_KEY, buildFormConfigContext } from '../formMgt/FormAgent/formConfigHost';
import AgentUiChatHost from './AgentUiChatHost';
import { clearCallerStash, consumeOpenFromCaller } from './agentUiOpenHandoff';
import {
  consumeWorkflowConfigChatHandoff,
  peekWorkflowConfigChatHandoff,
} from './workflowConfigChatHandoff';

export const SEARCH_VIEW_CONFIG_SKILL_KEY = 'app-search-view-config';
export const WORKFLOW_CONFIG_SKILL_KEY = 'app-workflow-configurator';

/** After Agent Management → editor handoff via workflow_open / Import Setting Return. */
const WORKFLOW_EDITOR_AUTO_CONTINUE_IMPORT_RETURN =
  '[platform_continue] The Workflow editor is open on the left — keep configuring beside the task tree. ' +
  'Do not re-ask for the same trunk-plan approval. ' +
  'This chat just received Returned from Import Setting (branch complete): ' +
  'platform often already bound jsonImportSettingId — call request_workflow_reload so File / Import Settings shows it. ' +
  'If JsonImportSettingId is still 0, workflow_config_one_task optionsJson={jsonImportSettingId} immediately. ' +
  'Then MANDATORY FilePath gate: ask_user source type ' +
  '(server folder/file, file URL, FTP folder/file, App File MGT folder/file) → ' +
  'workflow_pick_live_import_source for App File/Folder OR ask_user text for path/URL/FTP → ' +
  'workflow_config_one_task filePath (+ ftp creds if needed), request_workflow_reload. ' +
  'Never invent FilePath. ✗ FORBIDDEN: propose returnToCaller or hand off Import Setting again. ' +
  '✗ FORBIDDEN: FinalResponse-only / ask user to type CONTINUE — act with tools THIS TURN. ' +
  'After bind+FilePath(+publish): platform advances agent plan and follows the plan Current step ' +
  '(finish, or Hand off whichever Specialist that step names — App Builder/Forms is only one possible example; or Workflow-owned work like schedule). ' +
  'When platform / workflow_publish_to_main_menu adds the Workflow: say only Added Workflow to Workflow Automation menu (Add To Main Menu). ' +
  '✗ FORBIDDEN: call that Created Search View for imported table data. ' +
  'Otherwise if Tasks has only a root Composition (no Import-type child 66/76/71): add_task Import-type, apply, reload, then hand off Import Setting (returnToCaller).';

/** After any non-Import Specialist Return — follow remaining plan; do not empty-handoff same branch. */
const WORKFLOW_EDITOR_AUTO_CONTINUE_SPECIALIST_RETURN =
  '[platform_continue] The Workflow editor is open on the left. ' +
  'This chat just received Returned from a Specialist (branch complete). ' +
  'Follow the Remaining agent plan (plan-driven): Done → finish; next Specialist → Hand off that ownerSkillKey; Workflow-owned → do it here. ' +
  '✗ FORBIDDEN: propose_specialist_handoff to the SAME Specialist that just returned (empty Hand off ping-pong). ' +
  '✗ FORBIDDEN: invent App Builder / Forms / Search / Scheduler unless the plan Current step asks for it. ' +
  '✗ FORBIDDEN: re-run Import Setting bind / FilePath gate as if Import just returned (unless Current is still Bind). ' +
  '✗ FORBIDDEN: FinalResponse-only / ask user to type CONTINUE — call tools or show Hand-off THIS TURN.';

const WORKFLOW_EDITOR_AUTO_CONTINUE_GENERIC =
  '[platform_continue] The Workflow editor is open on the left — keep configuring beside the task tree. ' +
  'Do not re-ask for the same trunk-plan approval. ' +
  'Resume only the next remaining trunk step (plan-driven). Do not re-do completed Specialist branches. ' +
  '✗ FORBIDDEN: FinalResponse-only idle — act THIS TURN.';

function latestAgentPlanIsDone(
  messages: Array<{ role?: string; content?: unknown; agentPlan?: any; AgentPlan?: any }> | null | undefined,
): boolean {
  if (!messages || messages.length === 0) return false;
  for (let i = messages.length - 1; i >= 0; i--) {
    const plan = messages[i]?.agentPlan ?? messages[i]?.AgentPlan;
    if (!plan || typeof plan !== 'object') continue;
    const steps = Array.isArray(plan.steps) ? plan.steps
      : Array.isArray(plan.Steps) ? plan.Steps : null;
    if (!steps || steps.length === 0) return true;
    const cur = Math.max(0, Number(plan.currentStepIndex ?? plan.CurrentStepIndex ?? 0));
    if (cur >= steps.length) return true;
    const s = steps[cur] || {};
    const kind = String(s.kind ?? s.Kind ?? '').toLowerCase();
    const title = String(s.title ?? s.Title ?? '');
    const owner = String(s.ownerSkillKey ?? s.OwnerSkillKey ?? '').trim();
    if (kind === 'finish' || kind === 'done') return true;
    if (!owner && /done/i.test(title)) return true;
    return false;
  }
  return false;
}

function pickWorkflowEditorAutoContinue(
  messages: Array<{ role?: string; content?: unknown; agentPlan?: any; AgentPlan?: any }> | null | undefined,
): string | null {
  if (messages && messages.length > 0) {
    for (let i = messages.length - 1; i >= 0; i--) {
      const c = typeof messages[i]?.content === 'string' ? String(messages[i].content) : '';
      if (!c || c.toLowerCase().indexOf('returned from') < 0) continue;
      const head = c.slice(0, 160).toLowerCase();
      if (head.indexOf('import setting') >= 0 || head.indexOf('app-import-configurator') >= 0) {
        return WORKFLOW_EDITOR_AUTO_CONTINUE_IMPORT_RETURN;
      }
      // App Builder / other Specialist return with plan already Done — skip auto-continue
      // (platform already advanced; starting another turn caused forever-Reasoning).
      if (latestAgentPlanIsDone(messages)) return null;
      if (head.indexOf('branch complete') >= 0 || head.indexOf('returned from') >= 0) {
        return WORKFLOW_EDITOR_AUTO_CONTINUE_SPECIALIST_RETURN;
      }
      break;
    }
  }
  return WORKFLOW_EDITOR_AUTO_CONTINUE_GENERIC;
}

const sleep = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

/** True when LoadChat has a real user turn or handoff card (not empty / welcome-only). */
function chatHasTranscript(messages: Array<{ role?: string; content?: unknown; handoffProposals?: unknown; HandoffProposals?: unknown; handoff?: unknown; Handoff?: unknown }> | null | undefined): boolean {
  if (!messages || messages.length === 0) return false;
  for (const m of messages) {
    if (!m) continue;
    const role = String(m.role || '').toLowerCase();
    const content = typeof m.content === 'string' ? m.content.trim() : String(m.content ?? '').trim();
    if (role === 'user' && content && content.toLowerCase() !== '[session_start]') return true;
    const proposals = m.handoffProposals ?? m.HandoffProposals;
    if (Array.isArray(proposals) && proposals.length > 0) return true;
    if (m.handoff || m.Handoff) return true;
  }
  return false;
}

type DirtyGateProps = {
  isDirty?: boolean;
  onSaveDirty?: () => Promise<boolean>;
};

export type ConfiguratorAgentDockProps =
  | ({
      kind: 'search';
      searchId: number;
      searchName?: string | null;
      searchViewId?: number | null;
      dataSetId?: number | null;
      saasApplicationId?: number | null;
      scope: string;
      onReload?: () => void | Promise<void>;
      onHidePanel?: () => void;
    } & DirtyGateProps)
  | ({
      kind: 'form';
      transactionId: number;
      transactionName?: string | null;
      transaction?: any;
      scope: string;
      onReload?: () => void | Promise<void>;
      onHidePanel?: () => void;
    } & DirtyGateProps)
  | ({
      kind: 'workflow';
      /** Saved Workflow (AppTransaction id, scope Workflow). */
      workflowTransactionId: number;
      workflowName?: string | null;
      saasApplicationId?: number | null;
      /**
       * Transaction that owns the currently selected Operations-tree command.
       * Same as workflowTransactionId for internal nodes; ExternalTransactionId for attach_external.
       * Form Config tools (Data Transfer / command detail) use this when the agent passes transactionId.
       */
      activeCommandOwnerTransactionId?: number | null;
      activeCommandOwnerTransactionName?: string | null;
      scope: string;
      onReload?: () => void | Promise<void>;
      onHidePanel?: () => void;
      /** Open the execution monitor (view monitor or logs). The editor stays open in its own tab. */
      onOpenView?: (view: 'monitor' | 'logs', args: { workflowTransactionId?: number; recordId?: string }) => void;
      /** Continue Agent Management chat after workflow_open (same session key). */
      continueChatKey?: string | null;
    } & DirtyGateProps);

const ConfiguratorAgentDock: React.FC<ConfiguratorAgentDockProps> = (props) => {
  const { theme } = useTheme();
  const { showConfirm, showAlert } = useAlertConfirm();
  const [chatKey, setChatKey] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [dirtyBusy, setDirtyBusy] = useState(false);
  const [autoContinueMessage, setAutoContinueMessage] = useState<string | null>(null);
  const pendingReloadRef = useRef(false);
  const onReloadRef = useRef(props.onReload);
  onReloadRef.current = props.onReload;
  const onOpenViewRef = useRef(props.kind === 'workflow' ? props.onOpenView : undefined);
  onOpenViewRef.current = props.kind === 'workflow' ? props.onOpenView : undefined;
  const isDirty = !!props.isDirty;
  const onSaveDirtyRef = useRef(props.onSaveDirty);
  onSaveDirtyRef.current = props.onSaveDirty;
  const continueChatKeyProp =
    props.kind === 'workflow' ? (props.continueChatKey || '').trim() : '';

  const skillKey =
    props.kind === 'search'
      ? SEARCH_VIEW_CONFIG_SKILL_KEY
      : props.kind === 'workflow'
        ? WORKFLOW_CONFIG_SKILL_KEY
        : FORM_CONFIG_SKILL_KEY;
  const banner =
    props.kind === 'search'
      ? `Search: ${props.searchName || props.searchId}`
      : props.kind === 'workflow'
        ? `Workflow: ${props.workflowName || props.workflowTransactionId}`
        : `TX: ${props.transactionName || props.transactionId}`;
  const targetId =
    props.kind === 'search'
      ? props.searchId
      : props.kind === 'workflow'
        ? props.workflowTransactionId
        : props.transactionId;

  useEffect(() => {
    let cancelled = false;
    setError(null);
    (async () => {
      try {
        if (props.kind === 'workflow') {
          // Peek first (do not consume yet) — Strict Mode / remount must still see the handoff key.
          const peeked = peekWorkflowConfigChatHandoff();
          const continued = continueChatKeyProp || (peeked.chatKey || '').trim();
          const wantAuto = !!(continueChatKeyProp || peeked.autoContinue);
          const wfId = Number(props.workflowTransactionId) || 0;

          if (continued) {
            // Bind the source transcript immediately (same as Import dock) so chat does not
            // flash empty welcome while Ensure/copy races CancelRun persist (~300ms).
            let autoMsg: string | null = null;
            if (wantAuto) {
              try {
                const loadedFirst = await genericAgentSvc.LoadChat(WORKFLOW_CONFIG_SKILL_KEY, continued);
                autoMsg = pickWorkflowEditorAutoContinue(loadedFirst?.Messages);
              } catch {
                autoMsg = WORKFLOW_EDITOR_AUTO_CONTINUE_GENERIC;
              }
            }
            if (!cancelled) {
              setChatKey(continued);
              setAutoContinueMessage(autoMsg);
            }

            const m = /^workflow-config:\d+:(\d+):/i.exec(continued);
            const continuedWfId = m ? Number(m[1]) : -1;
            // List/unbound continue key → editor-bound key (Import Return opens dock, not Agent chat).
            if (continuedWfId !== wfId && wfId > 0) {
              let editorKey: string | null = null;
              for (let i = 0; i < 10 && !cancelled; i++) {
                editorKey = await genericAgentSvc.EnsureWorkflowConfigChat(
                  wfId,
                  props.scope,
                  continued,
                );
                if (!editorKey) break;
                const loaded = await genericAgentSvc.LoadChat(WORKFLOW_CONFIG_SKILL_KEY, editorKey);
                if (wantAuto && !cancelled) {
                  setAutoContinueMessage(pickWorkflowEditorAutoContinue(loaded?.Messages));
                }
                if (chatHasTranscript(loaded?.Messages) || i === 9) break;
                await sleep(350);
              }
              if (!cancelled && editorKey && editorKey !== continued) {
                setChatKey(editorKey);
              }
              consumeWorkflowConfigChatHandoff();
              return;
            }

            consumeWorkflowConfigChatHandoff();
            return;
          }
        }

        // Fresh dock (no continue handoff): clear then Ensure empty/new session.
        // Cross-agent open stamps caller when agentUiOpenHandoff was set by the opener.
        if (!cancelled) {
          setChatKey(null);
          setAutoContinueMessage(null);
        }
        const open = consumeOpenFromCaller();
        const callerOpts = open.caller?.sessionKey
          ? {
              callerSessionKey: open.caller.sessionKey,
              callerSkillKey: open.caller.skillKey,
            }
          : undefined;
        const key =
          props.kind === 'search'
            ? await genericAgentSvc.EnsureSearchViewConfigChat(props.searchId, props.scope, callerOpts)
            : props.kind === 'workflow'
              ? await genericAgentSvc.EnsureWorkflowConfigChat(
                  props.workflowTransactionId,
                  props.scope,
                  undefined,
                  callerOpts,
                )
              : await genericAgentSvc.EnsureFormConfigChat(props.transactionId, props.scope, callerOpts);
        if (!cancelled) {
          clearCallerStash();
          setChatKey(key);
          if (open.fromOtherAgent && open.autoContinue) {
            setAutoContinueMessage(
              'Editor opened from caller Agent. Finish this branch, then propose_specialist_handoff(returnToCaller=true). STOP for the Return card.',
            );
          }
        }
      } catch (e: any) {
        if (!cancelled) setError(e?.message || 'Could not open Configurator chat.');
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [props.kind, props.scope, targetId, continueChatKeyProp]);

  const hostContextJson = useMemo(() => {
    if (props.kind === 'search') {
      return JSON.stringify({
        surface: 'search',
        mode: 'search-view-config',
        searchId: props.searchId,
        searchName: props.searchName || undefined,
        searchViewId: props.searchViewId ?? undefined,
        dataSetId: props.dataSetId ?? undefined,
        saasApplicationId: props.saasApplicationId ?? undefined,
      });
    }
    if (props.kind === 'workflow') {
      const workflowId = props.workflowTransactionId;
      const workflowName = props.workflowName || undefined;
      const ownerId =
        props.activeCommandOwnerTransactionId != null && Number(props.activeCommandOwnerTransactionId) > 0
          ? Number(props.activeCommandOwnerTransactionId)
          : workflowId;
      const ownerName =
        ownerId === workflowId
          ? workflowName
          : props.activeCommandOwnerTransactionName || undefined;
      const forms: Array<{ transactionId: number; transactionName?: string; formRole: string }> = [
        { transactionId: workflowId, transactionName: workflowName, formRole: 'workflow' },
      ];
      if (ownerId !== workflowId) {
        forms.push({
          transactionId: ownerId,
          transactionName: ownerName,
          formRole: 'external-command-owner',
        });
      }
      return JSON.stringify({
        surface: 'workflow-automation',
        mode: 'workflow-config',
        // Form Config tools resolve HostContext.transactionId / forms[] (Workflow is an AppTransaction).
        transactionId: workflowId,
        transactionName: workflowName,
        workflowTransactionId: workflowId,
        workflowName,
        activeCommandOwnerTransactionId: ownerId,
        activeCommandOwnerTransactionName: ownerName,
        forms,
        saasApplicationId: props.saasApplicationId ?? undefined,
      });
    }
    if (props.transaction) {
      return JSON.stringify(
        buildFormConfigContext({
          mode: 'master',
          transaction: props.transaction,
        }),
      );
    }
    return JSON.stringify({
      surface: 'form',
      mode: 'configurator',
      transactionId: props.transactionId,
      transactionName: props.transactionName || undefined,
    });
  }, [props]);

  const handleHostTool = useCallback(async (toolName: string, _args: any) => {
    if (toolName === 'request_sidebar_menu_reload') {
      // Handled in SharedAgentChat (refresh left Workflow Automation menu).
      return { ok: true, deferred: true };
    }
    const reloadTools =
      props.kind === 'search'
        ? ['request_search_reload']
        : props.kind === 'workflow'
          ? ['request_workflow_reload']
          : ['request_form_reload'];
    if (reloadTools.includes(toolName)) {
      if (!onReloadRef.current) {
        return { ok: false, error: 'Reload is not wired on this host.' };
      }
      pendingReloadRef.current = true;
      return { ok: true, deferredPrompt: true };
    }
    if (props.kind === 'workflow' && toolName === 'workflow_open') {
      const view = String(_args?.view || 'editor').toLowerCase();
      if (view === 'editor') return { ok: true, view: 'editor', alreadyOpen: true };
      if (view === 'monitor' || view === 'logs') {
        if (!onOpenViewRef.current) {
          return { ok: false, error: 'Opening the execution monitor is not wired on this host.' };
        }
        onOpenViewRef.current(view, {
          workflowTransactionId: _args?.workflowTransactionId != null ? Number(_args.workflowTransactionId) : undefined,
          recordId: _args?.recordId != null ? String(_args.recordId) : undefined,
        });
        return { ok: true, view, opened: 'workflow-execution-monitor' };
      }
      return { ok: false, error: 'view must be editor, monitor, or logs. A separate run form is not available.' };
    }
    return { ok: false, error: `${toolName} is not a configurator host tool.` };
  }, [props.kind]);

  const handleRunComplete = useCallback(() => {
    if (!pendingReloadRef.current) return;
    pendingReloadRef.current = false;
    const reload = onReloadRef.current;
    if (!reload) return;
    void (async () => {
      // Dirty editor after agent DB write: never "Save then Reload" — that pushes stale local
      // values (e.g. Data Transfer Setting = None) and wipes the agent's persisted bind.
      if (isDirty) {
        const discardAndReload = await showConfirm(
          'Configurator updated the database, but this editor still has unsaved local changes. Discard local edits and reload from the database (recommended). Saving local first can overwrite agent changes (e.g. clear Data Transfer Setting).',
          {
            title: 'Reload from database',
            confirmLabel: 'Discard & Reload',
            cancelLabel: 'Keep local (Later)',
          },
        );
        if (discardAndReload) await reload();
        return;
      }

      // Clean editor: reload immediately — no RELOAD confirm popup that steals focus
      // from the App Builder Hand-off card after Import bind + FilePath.
      await reload();
    })();
  }, [props.kind, showConfirm, showAlert, isDirty]);

  const handleSaveDirty = async () => {
    if (!onSaveDirtyRef.current) return;
    setDirtyBusy(true);
    try {
      const ok = await onSaveDirtyRef.current();
      if (!ok) showAlert?.('Save failed. Fix errors in the editor, then try again.');
    } finally {
      setDirtyBusy(false);
    }
  };

  const handleDiscardDirty = async () => {
    if (!onReloadRef.current) return;
    const ok = await showConfirm(
      'Discard unsaved local changes and reload from the database?',
      {
        title: 'Discard local changes',
        confirmLabel: 'Discard & Reload',
        cancelLabel: 'Cancel',
      },
    );
    if (!ok) return;
    setDirtyBusy(true);
    try {
      await onReloadRef.current();
    } finally {
      setDirtyBusy(false);
    }
  };

  const chatBlocked = isDirty;

  return (
    <div className={`h-full w-full flex flex-col overflow-hidden ${theme.mainContentSection}`}>
      <div className={`flex-none px-2 py-1.5 text-xs border-b ${theme.mainContentSection} ${theme.label}`}>
        <span className={`font-medium ${theme.title}`}>Configurator</span>
        <span className="mx-1">·</span>
        <span>{banner}</span>
      </div>
      {chatBlocked && (
        <div className={`flex-none px-2 py-2 text-xs border-b ${theme.mainContentSection} ${theme.label}`}>
          <div className="mb-2">
            Editor has unsaved changes. Save or discard them before using Configurator (Agent writes to the database).
          </div>
          <div className="flex gap-2">
            <button
              type="button"
              disabled={dirtyBusy || !props.onSaveDirty}
              className={`px-2 py-1 rounded-[4px] text-xs ${theme.button_default} disabled:opacity-50`}
              onClick={() => void handleSaveDirty()}
            >
              Save
            </button>
            <button
              type="button"
              disabled={dirtyBusy || !props.onReload}
              className={`px-2 py-1 rounded-[4px] text-xs ${theme.button_default} disabled:opacity-50`}
              onClick={() => void handleDiscardDirty()}
            >
              Discard &amp; Reload
            </button>
          </div>
        </div>
      )}
      <div className={`h-1 flex-auto min-h-0 overflow-hidden relative ${chatBlocked ? 'opacity-60' : ''}`}>
        {error && <div className={`p-3 text-xs ${theme.label}`}>{error}</div>}
        {!error && !chatKey && <div className={`p-3 text-xs ${theme.label}`}>Opening Configurator…</div>}
        {!error && chatKey && (
          // Dirty editor: skip auto-continue (avoids forever-Reasoning). Keep events so Stop works.
          <AgentUiChatHost
            skillKey={skillKey}
            chatSessionKey={chatKey}
            showChatListButton={false}
            squareChrome
            onHidePanel={props.onHidePanel}
            getHostContext={() => hostContextJson}
            onHostTool={handleHostTool}
            onRunComplete={handleRunComplete}
            autoContinueMessage={chatBlocked ? null : autoContinueMessage}
            autoContinueOnlyIfEmpty={false}
          />
        )}
      </div>
    </div>
  );
};

export default ConfiguratorAgentDock;
