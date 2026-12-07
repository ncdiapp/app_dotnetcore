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
import FileUploader from '../common/FileUploader';
import type { DataImageUploadResult } from '../../webapi/dataImageUploadSvc';
import AgentUiChatHost from './AgentUiChatHost';

export const IMPORT_CONFIG_SKILL_KEY = 'app-import-configurator';

export type ImportHostContext = {
  surface?: string;
  kind?: 'json' | 'api' | 'excel' | string | null;
  settingParameterId?: number | null;
  /** Excel Import Setting uses DataSetId */
  dataSetId?: number | null;
  actionCode?: string | null;
  dataSourceId?: number | null;
  tablePrefix?: string | null;
  mode?: string | null;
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
  const pendingReloadRef = useRef(false);
  const uploadWaiterRef = useRef<{
    resolve: (v: unknown) => void;
  } | null>(null);
  const onReloadRef = useRef(props.onReload);
  onReloadRef.current = props.onReload;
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
    setChatKey(null);
    setError(null);
    (async () => {
      try {
        // Inherit prior list/work chat when editor was opened via import_cfg_open.
        const continued = (props.continueChatKey || '').trim();
        if (continued) {
          if (!cancelled) setChatKey(continued);
          return;
        }
        const key = await genericAgentSvc.EnsureImportConfigChat(props.scope);
        if (!cancelled) setChatKey(key);
      } catch (e: any) {
        if (!cancelled) setError(e?.message || 'Could not open Import Setting Configurator chat.');
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [props.scope, props.continueChatKey]);

  const hostContextJson = useMemo(() => {
    const h = props.hostContext || {};
    return JSON.stringify({
      surface: h.surface || 'import-setting',
      mode: h.mode || 'import-configurator',
      kind: h.kind || undefined,
      settingParameterId: h.settingParameterId ?? undefined,
      dataSetId: h.dataSetId ?? undefined,
      actionCode: h.actionCode || undefined,
      dataSourceId: h.dataSourceId ?? undefined,
      tablePrefix: h.tablePrefix || undefined,
    });
  }, [props.hostContext]);

  const finishUploadWait = useCallback((payload: unknown) => {
    const waiter = uploadWaiterRef.current;
    uploadWaiterRef.current = null;
    setJsonUploadOpen(false);
    if (waiter) waiter.resolve(payload);
  }, []);

  const handleHostTool = useCallback(
    async (toolName: string, args: any) => {
      if (toolName === 'request_import_setting_reload') {
        if (!onReloadRef.current) {
          return { ok: false, error: 'Reload is not wired on this host.' };
        }
        pendingReloadRef.current = true;
        return { ok: true, deferredPrompt: true };
      }
      if (toolName === 'import_cfg_pick_json_sample' || toolName === 'import_cfg_upload_json_file') {
        if (uploadWaiterRef.current) {
          return { ok: false, error: 'Another file upload is already in progress.' };
        }
        return await new Promise<unknown>((resolve) => {
          uploadWaiterRef.current = { resolve };
          setJsonUploadOpen(true);
        });
      }
      if (toolName === 'import_cfg_open') {
        const kind = String(args?.kind || props.hostContext.kind || 'json').toLowerCase();
        const id = Number(args?.settingParameterId ?? args?.dataSetId ?? 0);
        if (!id || Number.isNaN(id)) {
          return { ok: false, error: 'settingParameterId / dataSetId required.' };
        }
        const continueChatKey = chatKeyRef.current || undefined;
        try {
          if (kind === 'excel') {
            addTabAndNavigate(
              'excel-table-import-editor',
              `Excel Import ${id}`,
              { id, continueChatKey },
              true,
            );
          } else {
            const jsonFileImport = kind === 'json';
            addTabAndNavigate(
              'rest-api-import-editor',
              jsonFileImport ? `JSON Import ${id}` : `API Import ${id}`,
              { id, jsonFileImport, continueChatKey },
              true,
            );
          }
          return {
            ok: true,
            opened: true,
            kind,
            id,
            continuedChat: !!continueChatKey,
            note: continueChatKey
              ? 'Editor opened with the same Configurator conversation.'
              : 'Editor opened; conversation may start fresh if no prior chat key.',
          };
        } catch (e: any) {
          return { ok: false, error: e?.message || 'Could not open editor.' };
        }
      }
      return { ok: false, error: `${toolName} is not an Import Setting host tool.` };
    },
    [addTabAndNavigate, props.hostContext.kind],
  );

  const handleJsonUploaded = useCallback(
    (result: DataImageUploadResult) => {
      const fileId = result.FileId;
      if (fileId == null) {
        finishUploadWait({ ok: false, error: 'Upload did not return a FileId.' });
        return;
      }
      finishUploadWait({
        ok: true,
        fileId: Number(fileId),
        fileName: result.FileOrgPath || result.ResultMessage || undefined,
        next: 'Call import_cfg_create_from_json_file with this fileId (preview → ask_user → confirmed=true).',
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
          />
        )}
      </div>

      <FileUploader
        isOpen={jsonUploadOpen}
        onClose={() => {
          if (uploadWaiterRef.current) {
            finishUploadWait({ ok: false, cancelled: true, error: 'User cancelled file upload.' });
          } else {
            setJsonUploadOpen(false);
          }
        }}
        mode="appFile"
        appFileCallingFrom="File"
        targetFolderId={publicFileFolderId}
        accept=".json,application/json,text/json,*/*"
        title="Upload JSON sample for Import Setting"
        queueLimit={1}
        onUploaded={handleJsonUploaded}
      />
    </div>
  );
};

export default ImportConfiguratorDock;
