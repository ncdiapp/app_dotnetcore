/**
 * Hand off Workflow Configurator chat from Agent Management → Workflow editor
 * when opening via workflow_open (after create_workflow / apply).
 * URL params can drop continueChatKey; sessionStorage is the backup.
 */
const KEY = 'workflowConfig.continueChatKey';
const AT = 'workflowConfig.continueAt';
const AUTO = 'workflowConfig.autoContinue';
const NONCE = 'workflowConfig.continueNonce';
const TTL_MS = 10 * 60 * 1000;

export const WORKFLOW_CONFIG_HANDOFF_EVENT = 'workflowConfigHandoff';

export function stashWorkflowConfigChatHandoff(chatSessionKey: string, autoContinue = true, notifyHosts = true): void {
  const key = (chatSessionKey || '').trim();
  if (!key) return;
  try {
    sessionStorage.setItem(KEY, key);
    sessionStorage.setItem(AT, String(Date.now()));
    sessionStorage.setItem(AUTO, autoContinue ? '1' : '0');
    sessionStorage.setItem(NONCE, `${Date.now()}-${Math.random().toString(36).slice(2, 10)}`);
    if (notifyHosts) {
      try {
        window.dispatchEvent(new CustomEvent(WORKFLOW_CONFIG_HANDOFF_EVENT));
      } catch {
        /* ignore */
      }
    }
  } catch {
    /* private mode / quota */
  }
}

export function peekWorkflowConfigContinueChatKey(): string | null {
  try {
    const key = (sessionStorage.getItem(KEY) || '').trim();
    const at = Number(sessionStorage.getItem(AT) || 0);
    if (!key || !at || Date.now() - at > TTL_MS) return null;
    return key;
  } catch {
    return null;
  }
}

/** Peek without clearing (safe for Strict Mode / remount). */
export function peekWorkflowConfigChatHandoff(): {
  chatKey: string | null;
  autoContinue: boolean;
} {
  try {
    const chatKey = peekWorkflowConfigContinueChatKey();
    const autoContinue = sessionStorage.getItem(AUTO) === '1';
    return { chatKey, autoContinue: !!chatKey && autoContinue };
  } catch {
    return { chatKey: null, autoContinue: false };
  }
}

/** Read and clear handoff. Returns { chatKey, autoContinue }. */
export function consumeWorkflowConfigChatHandoff(): {
  chatKey: string | null;
  autoContinue: boolean;
} {
  try {
    const peeked = peekWorkflowConfigChatHandoff();
    sessionStorage.removeItem(KEY);
    sessionStorage.removeItem(AT);
    sessionStorage.removeItem(AUTO);
    sessionStorage.removeItem(NONCE);
    return peeked;
  } catch {
    return { chatKey: null, autoContinue: false };
  }
}
