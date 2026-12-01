import React, { useEffect, useMemo, useRef, useState } from 'react';
import { useSelector } from 'react-redux';
import { useTheme } from '../../redux/hooks/useTheme';
import type { RootState } from '../../redux/store';
import { genericAgentSvc } from '../../webapi/genericAgentSvc';
import AgentUiChatHost from './AgentUiChatHost';

export const APP_BUILDER_TUTOR_SKILL_KEY = 'appbuilder-tutor';

interface Props {
  applicationId: string | null;
  applicationName?: string | null;
  section?: string;
  sectionId?: number;
  surface?: string;
  placement?: 'editor' | 'global';
  onClose: () => void;
}

const AppBuilderTutorPanel: React.FC<Props> = ({
  applicationId,
  applicationName,
  section = 'Workspace',
  sectionId = 0,
  surface = 'myApplicationEditor',
  placement = 'editor',
  onClose,
}) => {
  const { theme } = useTheme();
  const aiConfigured = useSelector(
    (state: RootState) => !!(
      state.userSession?.userContext?.IsAiConfigured
      ?? (state.userSession?.userContext as any)?.isAiConfigured
    ),
  );
  const [chatSessionKey, setChatSessionKey] = useState<string | null>(null);
  const [loadingChat, setLoadingChat] = useState(false);
  const [chatError, setChatError] = useState<string | null>(null);
  const createAttemptedRef = useRef(false);

  useEffect(() => {
    if (!aiConfigured || createAttemptedRef.current) return;
    createAttemptedRef.current = true;
    setLoadingChat(true);
    void genericAgentSvc.CreateChat(APP_BUILDER_TUTOR_SKILL_KEY)
      .then((created) => {
        if (!created?.SessionKey) {
          setChatError('The Tutor is not available yet. Ask an administrator to enable the App Builder Tutor.');
          return;
        }
        setChatSessionKey(created.SessionKey);
      })
      .catch(() => {
        setChatError('The Tutor could not be started. Please try again or contact an administrator.');
      })
      .finally(() => setLoadingChat(false));
  }, [aiConfigured, applicationId]);

  const hostContext = useMemo(() => ({
    surface,
    mode: 'tutor',
    saasApplicationId: applicationId ? Number(applicationId) : null,
    applicationName: applicationName || '',
    section,
    sectionId,
    learning: {
      course: 'first-business-app',
      lesson: 0,
      step: 1,
      mode: 'learn-with-me',
    },
  }), [applicationId, applicationName, section, sectionId, surface]);

  return (
    <aside className={(placement === 'global'
      ? 'absolute inset-0 '
      : 'absolute inset-y-0 right-0 w-[min(460px,calc(100%-100px))] '
    ) + 'z-30 flex flex-col border shadow-xl ' + theme.mainContentSection + ' ' + theme.label}>
      <div className={'shrink-0 border-b px-3 py-2 ' + theme.mainContentSection}>
        <div className="flex items-start justify-between gap-3">
          <div>
            <div className={'text-sm font-semibold ' + theme.title}>App Builder Tutor</div>
            <div className="mt-0.5 text-[11px] opacity-75">
              Learn with me · {applicationName || 'Current application'}
            </div>
          </div>
          <button
            type="button"
            className="px-2 py-1 text-xs rounded hover:bg-black/10"
            aria-label="Close App Builder Tutor"
            onClick={onClose}
          >
            <i className="fa-solid fa-xmark" aria-hidden />
          </button>
        </div>
        <div className="mt-2 rounded border border-blue-200 bg-blue-50 px-2 py-1.5 text-[11px] text-blue-900">
          No-vibe-coding: the Tutor explains each decision and helps you build without generating or maintaining code.
        </div>
      </div>

      {!aiConfigured ? (
        <div className="flex flex-1 items-center justify-center p-5 text-center text-sm">
          AI is not configured for this tenant. An administrator must enable AI before the Tutor can start.
        </div>
      ) : loadingChat ? (
        <div className="flex flex-1 items-center justify-center p-5 text-sm opacity-70">
          Starting your learning session…
        </div>
      ) : chatError ? (
        <div className="flex flex-1 flex-col items-center justify-center gap-3 p-5 text-center text-sm">
          <div>{chatError}</div>
          <button
            type="button"
            className={'rounded px-3 py-1.5 text-xs ' + theme.button_default}
            onClick={() => {
              createAttemptedRef.current = false;
              setChatError(null);
              setChatSessionKey(null);
            }}
          >
            Try again
          </button>
        </div>
      ) : chatSessionKey ? (
        <div className="min-h-0 flex-1 overflow-hidden">
          <AgentUiChatHost
            skillKey={APP_BUILDER_TUTOR_SKILL_KEY}
            chatSessionKey={chatSessionKey}
            chatTitle="App Builder Tutor"
            getHostContext={() => JSON.stringify(hostContext)}
            stackedLayout={placement === 'global'}
          />
        </div>
      ) : (
        <div className="flex flex-1 items-center justify-center p-5 text-sm opacity-70">
          Select an application to begin.
        </div>
      )}
    </aside>
  );
};

export default AppBuilderTutorPanel;
