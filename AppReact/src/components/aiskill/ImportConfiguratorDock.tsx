/**
 * Right-side Configurator chat for Import Setting hosts → app-import-configurator.
 * HostContext: surface=import-setting, kind=json|api|excel, settingParameterId, dataSourceId, tablePrefix.
 */
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useSelector } from 'react-redux';
import type { RootState } from '../../redux/store';
import { useTheme } from '../../redux/hooks/useTheme';
import { useAlertConfirm } from '../common/AlertConfirmProvider';
import { useTabNavigation } from '../../redux/hooks/useTabNavigation';
import { genericAgentSvc } from '../../webapi/genericAgentSvc';
import AppFilePickOrUploadDialog from '../common/AppFilePickOrUploadDialog';
import AgentUiChatHost from './AgentUiChatHost';
import {
  clearCallerStash,
  consumeOpenFromCaller,
  stashOpenFromCaller,
  type AgentUiCaller,
} from './agentUiOpenHandoff';
import { stashImportConfigChatHandoff } from './importConfigChatHandoff';

export const IMPORT_CONFIG_SKILL_KEY = 'app-import-configurator';

const EDITOR_AUTO_CONTINUE =
  'Import Setting Editor is open. ' +
  'BRANCH — if this chat ALREADY finished mapping + Synchronize (ensure_tables ok) and optional Import/Preview: ' +
  'do NOT propose mapping plans again. Summarize Import Setting branch outcomes (settingParameterId + tables). ' +
  'REQUIRED: propose_specialist_handoff(returnToCaller=true, reason=Import Setting branch complete, seedGoal=outcomes + remaining Original trunk). STOP for Return card. ' +
  'Caller resumes the agent plan — do NOT invent Form/Workflow/Query/API on this branch. ' +
  'BRANCH — if mapping is NOT done yet: Propose 2-3 best mapping plans via ask_user. ' +
  'Use propose_mapping suggestedAskUserOptions Display as-is (multi-line: title then one table per line like "• products — Key: id"). ' +
  'Do NOT pack tables into one comma sentence. Last option: I will configure myself in the editor. Do not offer Open Import Setting Editor again. ' +
  'When the user picks a plan, call import_cfg_apply_mapping_patch with processMode + logicalKeys and confirmed=true immediately — ' +
  'do not ask Confirm Mapping Patches again. apply_mapping_patch reloads the left editor; wait until left shows Create Table + Logical Keys. ' +
  'Then briefly explain Logical Keys per table, and ONE ask_user: ' +
  '(A) Review/adjust tables, columns, Logical Keys in the left editor — wait for me; ' +
  '(B) Looks good — Synchronize Table Structure now; (C) Stop here. ' +
  'Never ask Review/Sync before the left mapping UI has been refreshed. ' +
  'If user skips Sync → STOP (do not offer Import or Preview). ' +
  'Only after Sync succeeds: optionally ask Execute Data Import. ' +
  'If Import fails (ok=false/Error): tell the user the error and STOP — do NOT ask Preview; do NOT patch Overwrite Type during Import. ' +
  'Fix mapping (bigint from sample) then Sync forceDrop then retry Import. ' +
  'Only after Import succeeds AND HostContext.mode=editor: optionally ask Open Preview Tables. ' +
  'If user chose Auto-suggest / stay in chat (no Import UI): ✗ FORBIDDEN Open Preview Tables — go straight to returnToCaller. ' +
  'After Sync/Import/Preview: returnToCaller so the trunk continues. Never default to App Builder on this branch. ' +
  'Never auto-run Sync/Import/Preview without ask_user.';

export type ImportHostContext = {
  surface?: string;
  kind?: 'json' | 'api' | 'excel' | string | null;
  settingParameterId?: number | null;
  /** Excel Import Setting uses DataSetId */
  dataSetId?: number | null;
  actionCode?: string | null;
  dataSourceId?: number | null;
  tablePrefix?: string | null;
  /** 'list' = management page; 'editor' = Import Setting editor already open (do not offer open). */
  mode?: 'list' | 'editor' | string | null;
};

export type ImportConfiguratorDockProps = {
  /** Stable chat scope, e.g. import:json:58, import:api:123, import:list:json, import:excel:9 */
  scope: string;
  /**
   * When opening the Import Setting editor from an existing Configurator chat (list → editor),
   * pass the same AppGenericAgentSession.SessionKey so the conversation continues.
   */
  continueChatKey?: string | null;
  banner?: string;
  hostContext: ImportHostContext;
  onReload?: () => void | Promise<void>;
  /** Open Tables Data Preview modal (editor host). */
  onOpenPreviewTables?: () => void | Promise<void>;
  onHidePanel?: () => void;
  isDirty?: boolean;
  onSaveDirty?: () => Promise<boolean>;
};

const ImportConfiguratorDock: React.FC<ImportConfiguratorDockProps> = (props) => {
  const { theme } = useTheme();
  const { showConfirm, showAlert } = useAlertConfirm();
  const { addTabAndNavigate } = useTabNavigation();
  const [chatKey, setChatKey] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [dirtyBusy, setDirtyBusy] = useState(false);
  const [jsonUploadOpen, setJsonUploadOpen] = useState(false);
  const [uploadHint, setUploadHint] = useState<string | null>(null);
  const [autoContinueMessage, setAutoContinueMessage] = useState<string | null>(null);
  const [autoContinueOnlyIfEmpty, setAutoContinueOnlyIfEmpty] = useState(false);
  const pendingReloadRef = useRef(false);
  const uploadWaiterRef = useRef<{
    resolve: (v: unknown) => void;
  } | null>(null);
  const onReloadRef = useRef(props.onReload);
  onReloadRef.current = props.onReload;
  const onOpenPreviewTablesRef = useRef(props.onOpenPreviewTables);
  onOpenPreviewTablesRef.current = props.onOpenPreviewTables;
  const isDirty = !!props.isDirty;
  const onSaveDirtyRef = useRef(props.onSaveDirty);
  onSaveDirtyRef.current = props.onSaveDirty;

  const publicFileFolderId = useSelector((state: RootState) => {
    const raw = state.userSession?.userContext?.DictAppSetup?.PublicFileFolderId;
    return raw != null && raw !== '' ? Number(raw) : undefined;
  });

  const banner =
    props.banner ||
    props.hostContext.actionCode ||
    (props.hostContext.settingParameterId != null
      ? `Setting ${props.hostContext.settingParameterId}`
      : props.hostContext.dataSetId != null
        ? `Excel ${props.hostContext.dataSetId}`
        : props.scope);

  const chatKeyRef = useRef<string | null>(null);
  chatKeyRef.current = chatKey;

  useEffect(() => {
    let cancelled = false;
    /** If Strict Mode / dep re-run cancels before apply, put cross-agent open back. */
    let consumedFreshOpen = false;
    let appliedFreshOpen = false;
    let pendingCaller: AgentUiCaller | null = null;
    setChatKey(null);
    setError(null);
    setAutoContinueMessage(null);
    setAutoContinueOnlyIfEmpty(false);
    (async () => {
      try {
        const fromProp = (props.continueChatKey || '').trim();
        const open = consumeOpenFromCaller();
        if (open.fromOtherAgent && open.autoContinue) consumedFreshOpen = true;
        pendingCaller = open.caller;

        const continued = fromProp || (open.continueChatKey || '').trim();
        if (continued) {
          if (pendingCaller?.sessionKey) {
            try {
              await genericAgentSvc.EnsureImportConfigChat(props.scope, {
                callerSessionKey: pendingCaller.sessionKey,
                callerSkillKey: pendingCaller.skillKey,
                sessionKeyToStamp: continued,
              });
            } catch {
              /* stamp best-effort */
            }
          }
          if (!cancelled) {
            clearCallerStash();
            pendingCaller = null;
            setChatKey(continued);
            if (fromProp || open.autoContinue) {
              setAutoContinueMessage(EDITOR_AUTO_CONTINUE);
              setAutoContinueOnlyIfEmpty(false);
            }
            if (open.fromOtherAgent && open.autoContinue) appliedFreshOpen = true;
          }
          return;
        }
        // Cross-agent open — new Import chat + caller stamp for Return.
        const key = await genericAgentSvc.EnsureImportConfigChat(props.scope, {
          callerSessionKey: pendingCaller?.sessionKey,
          callerSkillKey: pendingCaller?.skillKey,
        });
        if (!cancelled) {
          clearCallerStash();
          pendingCaller = null;
          setChatKey(key);
          if (open.fromOtherAgent && open.autoContinue) {
            setAutoContinueMessage(EDITOR_AUTO_CONTINUE);
            setAutoContinueOnlyIfEmpty(false);
            appliedFreshOpen = true;
          }
        }
      } catch (e: any) {
        if (!cancelled) setError(e?.message || 'Could not open Import Setting Configurator chat.');
      }
    })();
    return () => {
      cancelled = true;
      if (consumedFreshOpen && !appliedFreshOpen) {
        stashOpenFromCaller(true, pendingCaller);
      }
    };
  }, [
    props.scope,
    props.continueChatKey,
    props.hostContext.kind,
    props.hostContext.mode,
    props.hostContext.settingParameterId,
  ]);

  const hostContextJson = useMemo(() => {
    const h = props.hostContext || {};
    // list pages set mode:'list'; editors set mode:'editor'. Agent must not offer "open editor" when already editor.
    const mode =
      h.mode ||
      (h.settingParameterId != null || h.dataSetId != null ? 'editor' : 'import-configurator');
    return JSON.stringify({
      surface: h.surface || 'import-setting',
      mode,
      kind: h.kind || undefined,
      settingParameterId: h.settingParameterId ?? undefined,
      dataSetId: h.dataSetId ?? undefined,
      actionCode: h.actionCode || undefined,
      dataSourceId: h.dataSourceId ?? undefined,
      tablePrefix: h.tablePrefix || undefined,
      editorAlreadyOpen: mode === 'editor',
    });
  }, [props.hostContext]);

  const finishUploadWait = useCallback((payload: unknown) => {
    const waiter = uploadWaiterRef.current;
    uploadWaiterRef.current = null;
    setJsonUploadOpen(false);
    setUploadHint(null);
    if (waiter) waiter.resolve(payload);
  }, []);

  const handleHostTool = useCallback(
    async (toolName: string, args: any) => {
      if (toolName === 'request_import_setting_reload') {
        if (!onReloadRef.current) {
          return { ok: false, error: 'Reload is not wired on this host.' };
        }
        const mode = String(props.hostContext.mode || '').toLowerCase();
        // Always reload immediately so mapping/Sync results appear on the left BEFORE the next ask_user
        // (deferred-until-run-end left the editor looking empty/Ignore while asking user to review).
        try {
          await onReloadRef.current();
          pendingReloadRef.current = false;
          return {
            ok: true,
            reloaded: true,
            immediate: true,
            surface: mode === 'list' ? 'list' : 'editor',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Reload failed.' };
        }
      }
      if (toolName === 'request_import_preview_tables') {
        const mode = String(props.hostContext.mode || '').toLowerCase();
        if (mode !== 'editor') {
          return {
            ok: false,
            error: 'Preview Tables only works when Import Setting editor is open (HostContext.mode=editor).',
          };
        }
        if (!onOpenPreviewTablesRef.current) {
          return { ok: false, error: 'Preview Tables is not wired on this host.' };
        }
        try {
          await onOpenPreviewTablesRef.current();
          return {
            ok: true,
            opened: true,
            note: 'Tables Data Preview popup opened.',
            next:
              'Import Setting branch outcomes ready. REQUIRED: propose_specialist_handoff(returnToCaller=true, reason=Import Setting branch complete, seedGoal=outcomes + remaining trunk). Caller resumes the trunk — do not invent Form/Workflow here.',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Could not open Preview Tables.' };
        }
      }
      if (toolName === 'import_cfg_pick_json_sample' || toolName === 'import_cfg_upload_json_file') {
        if (uploadWaiterRef.current) {
          return { ok: false, error: 'Another file upload is already in progress.' };
        }
        const suggested =
          typeof args?.suggestedPath === 'string'
            ? args.suggestedPath.trim()
            : typeof args?.localFilePath === 'string'
              ? args.localFilePath.trim()
              : '';
        const fileName = suggested
          ? suggested.replace(/^.*[\\/]/, '') || suggested
          : '';
        return await new Promise<unknown>((resolve) => {
          uploadWaiterRef.current = { resolve };
          setUploadHint(fileName || null);
          setJsonUploadOpen(true);
        });
      }
      if (toolName === 'import_cfg_open') {
        const kind = String(args?.kind || props.hostContext.kind || 'json').toLowerCase();
        const id = Number(args?.settingParameterId ?? args?.dataSetId ?? 0);
        if (!id || Number.isNaN(id)) {
          return { ok: false, error: 'settingParameterId / dataSetId required.' };
        }
        const hostId = Number(
          props.hostContext.settingParameterId ?? props.hostContext.dataSetId ?? 0,
        );
        const hostMode = String(props.hostContext.mode || '').toLowerCase();
        const alreadyOnThisEditor =
          hostMode === 'editor' &&
          hostId > 0 &&
          hostId === id &&
          (!props.hostContext.kind ||
            String(props.hostContext.kind).toLowerCase() === kind ||
            (kind === 'excel' && String(props.hostContext.kind).toLowerCase() === 'excel'));
        if (alreadyOnThisEditor) {
          return {
            ok: true,
            opened: false,
            alreadyOpen: true,
            kind,
            id,
            note: 'Import Setting editor is already open on the left. Do not offer "open editor" again; refine mapping in chat or tell the user to use the left pane.',
          };
        }
        const continueChatKey =
          (chatKeyRef.current || '').trim() ||
          (genericAgentSvc.currentChatSessionKey || '').trim() ||
          undefined;
        if (continueChatKey) {
          stashImportConfigChatHandoff(continueChatKey, true);
        }
        // Open editor AFTER returning host-tool result when possible would be ideal; navigate now but
        // handoff flag clears list Reasoning immediately (see SharedAgentChat handedOff).
        try {
          if (kind === 'excel') {
            addTabAndNavigate(
              'excel-table-import-editor',
              `Excel Import ${id}`,
              { id, continueChatKey: continueChatKey || undefined },
              true,
            );
          } else {
            const jsonFileImport = kind === 'json';
            addTabAndNavigate(
              'rest-api-import-editor',
              jsonFileImport ? `JSON Import ${id}` : `API Import ${id}`,
              { id, jsonFileImport, continueChatKey: continueChatKey || undefined },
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
            continuedChat: !!continueChatKey,
            note: continueChatKey
              ? 'Editor opened; list chat must stop. Editor Configurator will auto-continue with mapping plans. Do NOT call more tools on the list.'
              : 'Editor opened; conversation may start fresh if no prior chat key.',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Could not open editor.' };
        }
      }
      return { ok: false, error: `${toolName} is not an Import Setting host tool.` };
    },
    [
      addTabAndNavigate,
      props.hostContext.kind,
      props.hostContext.mode,
      props.hostContext.settingParameterId,
      props.hostContext.dataSetId,
    ],
  );

  const handleJsonSamplePicked = useCallback(
    (result: { fileId: number; fileName?: string; source: 'upload' | 'library' }) => {
      if (result.fileId == null) {
        finishUploadWait({ ok: false, error: 'No FileId returned.' });
        return;
      }
      finishUploadWait({
        ok: true,
        fileId: Number(result.fileId),
        fileName: result.fileName,
        source: result.source,
        next: 'IMMEDIATELY call import_cfg_create_from_json_file with this fileId — platform creates now (no Confirm card).',
      });
    },
    [finishUploadWait],
  );

  const handleRunComplete = useCallback(() => {
    if (!pendingReloadRef.current) return;
    pendingReloadRef.current = false;
    const reload = onReloadRef.current;
    if (!reload) return;
    void (async () => {
      if (isDirty) {
        const discardAndReload = await showConfirm(
          'Configurator updated the database, but this editor still has unsaved local changes. Discard local edits and reload from the database (recommended). Saving local first can overwrite agent changes.',
          {
            title: 'Reload from database',
            confirmLabel: 'Discard & Reload',
            cancelLabel: 'Keep local (Later)',
          },
        );
        if (discardAndReload) await reload();
        return;
      }

      const ok = await showConfirm(
        'Configuration has been changed. Reload this Import Setting page to apply it?',
        {
          title: 'Reload Import Setting',
          confirmLabel: 'Reload',
          cancelLabel: 'Later',
        },
      );
      if (ok) await reload();
    })();
  }, [showConfirm, isDirty]);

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
      <div className={`h-1 flex-auto min-h-0 overflow-hidden relative ${chatBlocked ? 'opacity-40 pointer-events-none' : ''}`}>
        {error && <div className={`p-3 text-xs ${theme.label}`}>{error}</div>}
        {!error && !chatKey && <div className={`p-3 text-xs ${theme.label}`}>Opening Configurator…</div>}
        {!error && chatKey && (
          <AgentUiChatHost
            skillKey={IMPORT_CONFIG_SKILL_KEY}
            chatSessionKey={chatKey}
            showChatListButton={false}
            squareChrome
            onHidePanel={props.onHidePanel}
            getHostContext={() => hostContextJson}
            onHostTool={handleHostTool}
            onRunComplete={handleRunComplete}
            autoContinueMessage={autoContinueMessage}
            autoContinueOnlyIfEmpty={autoContinueOnlyIfEmpty}
            onAutoRunStarted={() => {
              setAutoContinueMessage(null);
              setAutoContinueOnlyIfEmpty(false);
            }}
          />
        )}
      </div>

      <AppFilePickOrUploadDialog
        isOpen={jsonUploadOpen}
        onClose={() => {
          if (uploadWaiterRef.current) {
            finishUploadWait({ ok: false, cancelled: true, error: 'User cancelled file pick.' });
          } else {
            setJsonUploadOpen(false);
            setUploadHint(null);
          }
        }}
        title="JSON sample for Import Setting"
        hint={uploadHint}
        accept=".json,application/json,text/json,*/*"
        defaultFolderId={publicFileFolderId}
        queueLimit={1}
        preferUpload={false}
        onPicked={handleJsonSamplePicked}
      />
    </div>
  );
};

export default ImportConfiguratorDock;
