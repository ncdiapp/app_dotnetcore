/**
 * Right-side Configurator chat for Workflow Automation hosts → app-workflow-configurator.
 * List host (Workflow Management): scope workflow:list, TransactionId=0, mode=list.
 * Editor continues to use ConfiguratorAgentDock (kind=workflow) with a bound Workflow id.
 */
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useTheme } from '../../redux/hooks/useTheme';
import { useTabNavigation } from '../../redux/hooks/useTabNavigation';
import { genericAgentSvc } from '../../webapi/genericAgentSvc';
import AgentUiChatHost from './AgentUiChatHost';
import { WORKFLOW_CONFIG_SKILL_KEY } from './ConfiguratorAgentDock';
import { stashBeforeOpenTargetUi } from './agentUiOpenHandoff';
import {
  consumeWorkflowConfigChatHandoff,
  peekWorkflowConfigChatHandoff,
  stashWorkflowConfigChatHandoff,
  WORKFLOW_CONFIG_HANDOFF_EVENT,
} from './workflowConfigChatHandoff';

const LIST_RETURN_AUTO_CONTINUE =
  '[platform_continue] Returned from a Specialist branch (Import Setting or other). ' +
  'Resume the Workflow trunk now: bind Import Setting if needed, FilePath gate, publish menu. ' +
  '✗ FORBIDDEN: hand off Import Setting again or propose returnToCaller. ' +
  '✗ FORBIDDEN: FinalResponse-only / ask the user to type CONTINUE — act with tools THIS TURN. ' +
  'Follow the Returned-from message and Remaining agent plan.';


export type WorkflowHostContext = {
  surface?: string;
  /** 'list' = Workflow Management; 'editor' / 'workflow-config' = editor dock. */
  mode?: 'list' | 'editor' | 'workflow-config' | string | null;
  workflowTransactionId?: number | null;
  workflowName?: string | null;
  saasApplicationId?: number | null;
};

export type WorkflowConfiguratorDockProps = {
  /** Stable chat scope, e.g. workflow:list */
  scope: string;
  banner?: string;
  hostContext: WorkflowHostContext;
  onReload?: () => void | Promise<void>;
  onHidePanel?: () => void;
};

const WorkflowConfiguratorDock: React.FC<WorkflowConfiguratorDockProps> = (props) => {
  const { theme } = useTheme();
  const { addTabAndNavigate } = useTabNavigation();
  const [chatKey, setChatKey] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [autoContinueMessage, setAutoContinueMessage] = useState<string | null>(null);
  const [handoffTick, setHandoffTick] = useState(0);
  const chatKeyRef = useRef<string | null>(null);
  chatKeyRef.current = chatKey;
  const onReloadRef = useRef(props.onReload);
  onReloadRef.current = props.onReload;

  const banner = props.banner || props.hostContext.workflowName || props.scope;

  useEffect(() => {
    const onHandoff = () => setHandoffTick((n) => n + 1);
    window.addEventListener(WORKFLOW_CONFIG_HANDOFF_EVENT, onHandoff);
    return () => window.removeEventListener(WORKFLOW_CONFIG_HANDOFF_EVENT, onHandoff);
  }, []);

  useEffect(() => {
    let cancelled = false;
    setError(null);
    (async () => {
      try {
        const peeked = peekWorkflowConfigChatHandoff();
        const wantAuto = peeked.autoContinue;
        const continued = (peeked.chatKey || '').trim();
        // TransactionId 0 = unbound list chat (EnsureWorkflowConfigChat allows >= 0).
        const key = continued
          || (await genericAgentSvc.EnsureWorkflowConfigChat(0, props.scope));
        if (continued) consumeWorkflowConfigChatHandoff();
        if (!cancelled) {
          setChatKey(key);
          setAutoContinueMessage(wantAuto ? LIST_RETURN_AUTO_CONTINUE : null);
        }
      } catch (e: any) {
        if (!cancelled) setError(e?.message || 'Could not open Workflow Configurator chat.');
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [props.scope, handoffTick]);

  const hostContextJson = useMemo(() => {
    const h = props.hostContext || {};
    const mode = h.mode || 'list';
    const workflowId =
      h.workflowTransactionId != null && Number(h.workflowTransactionId) > 0
        ? Number(h.workflowTransactionId)
        : undefined;
    return JSON.stringify({
      surface: h.surface || 'workflow-automation',
      mode,
      workflowTransactionId: workflowId,
      workflowName: h.workflowName || undefined,
      saasApplicationId: h.saasApplicationId ?? undefined,
      editorAlreadyOpen: mode === 'editor' || mode === 'workflow-config',
    });
  }, [props.hostContext]);

  const handleHostTool = useCallback(
    async (toolName: string, args: any) => {
      if (toolName === 'request_workflow_reload') {
        if (!onReloadRef.current) {
          return { ok: false, error: 'Reload is not wired on this host.' };
        }
        try {
          await onReloadRef.current();
          return {
            ok: true,
            reloaded: true,
            immediate: true,
            surface: 'list',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Reload failed.' };
        }
      }
      // Open API/JSON Import Setting editor from Workflow chat (GATE: Open Editor).
      // Do not reuse Workflow chatSessionKey — Import editor starts its own Import Setting chat.
      if (toolName === 'import_cfg_open') {
        const kind = String(args?.kind || 'api').toLowerCase();
        const id = Number(args?.settingParameterId ?? args?.dataSetId ?? 0);
        if (!id || Number.isNaN(id)) {
          return { ok: false, error: 'settingParameterId / dataSetId required.' };
        }
        const callerSession =
          (chatKeyRef.current || '').trim()
          || (genericAgentSvc.currentChatSessionKey || '').trim();
        stashBeforeOpenTargetUi({
          isSameSkill: false,
          callerSessionKey: callerSession,
          callerSkillKey: WORKFLOW_CONFIG_SKILL_KEY,
        });
        try {
          if (kind === 'excel') {
            addTabAndNavigate(
              'excel-table-import-editor',
              `Excel Import ${id}`,
              { id },
              true,
            );
          } else {
            const jsonFileImport = kind === 'json';
            addTabAndNavigate(
              'rest-api-import-editor',
              jsonFileImport ? `JSON Import ${id}` : `API Import ${id}`,
              { id, jsonFileImport },
              true,
            );
          }
          return {
            ok: true,
            opened: true,
            handedOff: true,
            endListRun: true,
            kind,
            id,
            fromWorkflow: true,
            note:
              'Import Setting Editor opened. STOP this Workflow turn — continue mapping in the Import Setting tab.',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Could not open Import Setting editor.' };
        }
      }
      if (toolName === 'workflow_open') {
        const view = String(args?.view || 'editor').toLowerCase();
        const id = Number(args?.workflowTransactionId ?? args?.transactionId ?? 0);
        if (!id || Number.isNaN(id)) {
          return { ok: false, error: 'workflowTransactionId is required when opening from Workflow Management.' };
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
          (chatKeyRef.current || '').trim() ||
          (genericAgentSvc.currentChatSessionKey || '').trim() ||
          undefined;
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
          return {
            ok: true,
            opened: true,
            handedOff: true,
            endListRun: true,
            view: 'editor',
            workflowTransactionId: id,
            continuedChat: !!continueChatKey,
            note: continueChatKey
              ? 'Workflow editor opened; list chat must stop. Editor Configurator will continue beside the tree.'
              : 'Workflow editor opened.',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Could not open Workflow editor.' };
        }
      }
      return { ok: false, error: `${toolName} is not a Workflow Management host tool.` };
    },
    [addTabAndNavigate],
  );

  return (
    <div className={`h-full w-full flex flex-col overflow-hidden ${theme.mainContentSection}`}>
      <div className={`flex-none px-2 py-1.5 text-xs border-b ${theme.mainContentSection} ${theme.label}`}>
        <span className={`font-medium ${theme.title}`}>Configurator</span>
        <span className="mx-1">·</span>
        <span>{banner}</span>
      </div>
      <div className="h-1 flex-auto min-h-0 overflow-hidden relative">
        {error && <div className={`p-3 text-xs ${theme.label}`}>{error}</div>}
        {!error && !chatKey && <div className={`p-3 text-xs ${theme.label}`}>Opening Configurator…</div>}
        {!error && chatKey && (
          <AgentUiChatHost
            skillKey={WORKFLOW_CONFIG_SKILL_KEY}
            chatSessionKey={chatKey}
            showChatListButton={false}
            squareChrome
            onHidePanel={props.onHidePanel}
            getHostContext={() => hostContextJson}
            onHostTool={handleHostTool}
            autoContinueMessage={autoContinueMessage}
            autoContinueOnlyIfEmpty={false}
          />
        )}
      </div>
    </div>
  );
};

export default WorkflowConfiguratorDock;
