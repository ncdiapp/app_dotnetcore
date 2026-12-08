import React from 'react';
import SharedAgentChat from './SharedAgentChat';

interface Props {
  skillKey: string;
  testMode?: boolean;
  /** AppGenericAgentSession.SessionKey. Sidebar Chat Management passes a GUID; Agent Management Run omits it. */
  chatSessionKey?: string | null;
  chatTitle?: string | null;
  showChatListButton?: boolean;
  onOpenChatList?: () => void;
  onConversationChanged?: () => void;
  autoRunPendingUser?: boolean;
  onAutoRunStarted?: () => void;
  /** After LoadChat, if idle, send once (Import Setting list→editor continue). */
  autoContinueMessage?: string | null;
  /** When true, autoContinueMessage runs only if the chat has no real user turns yet. */
  autoContinueOnlyIfEmpty?: boolean;
  getHostContext?: () => string | undefined;
  onHostTool?: (toolName: string, args: any) => Promise<unknown>;
  onRunComplete?: () => void;
  squareChrome?: boolean;
  onHidePanel?: () => void;
  /** Stack the chat and activity panels for narrow embedded surfaces such as the global Tutor. */
  stackedLayout?: boolean;
}

/** Always Generic Chat. Extra panels come from subscribed tool libraries (see agentUiModules). */
const AgentUiChatHost: React.FC<Props> = ({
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
}) => (
  <SharedAgentChat
    skillKey={skillKey}
    testMode={testMode}
    chatSessionKey={chatSessionKey}
    chatTitle={chatTitle}
    showChatListButton={showChatListButton}
    onOpenChatList={onOpenChatList}
    onConversationChanged={onConversationChanged}
    autoRunPendingUser={autoRunPendingUser}
    onAutoRunStarted={onAutoRunStarted}
    autoContinueMessage={autoContinueMessage}
    autoContinueOnlyIfEmpty={autoContinueOnlyIfEmpty}
    getHostContext={getHostContext}
    onHostTool={onHostTool}
    onRunComplete={onRunComplete}
    squareChrome={squareChrome}
    onHidePanel={onHidePanel}
    stackedLayout={stackedLayout}
  />
);

export default AgentUiChatHost;
