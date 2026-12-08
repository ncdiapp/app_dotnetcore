/**
 * Hand off Import Configurator chat from list → editor when opening via import_cfg_open.
 * URL params can drop continueChatKey; sessionStorage is the backup.
 */
const KEY = 'importConfig.continueChatKey';
const AT = 'importConfig.continueAt';
const AUTO = 'importConfig.autoContinue';
const TTL_MS = 5 * 60 * 1000;

export function stashImportConfigChatHandoff(chatSessionKey: string, autoContinue = true): void {
  const key = (chatSessionKey || '').trim();
  if (!key) return;
  try {
    sessionStorage.setItem(KEY, key);
    sessionStorage.setItem(AT, String(Date.now()));
    sessionStorage.setItem(AUTO, autoContinue ? '1' : '0');
  } catch {
    /* private mode / quota */
  }
}

export function peekImportConfigContinueChatKey(): string | null {
  try {
    const key = (sessionStorage.getItem(KEY) || '').trim();
    const at = Number(sessionStorage.getItem(AT) || 0);
    if (!key || !at || Date.now() - at > TTL_MS) return null;
    return key;
  } catch {
    return null;
  }
}

/** Read and clear handoff. Returns { chatKey, autoContinue }. */
export function consumeImportConfigChatHandoff(): {
  chatKey: string | null;
  autoContinue: boolean;
} {
  try {
    const chatKey = peekImportConfigContinueChatKey();
    const autoContinue = sessionStorage.getItem(AUTO) === '1';
    sessionStorage.removeItem(KEY);
    sessionStorage.removeItem(AT);
    sessionStorage.removeItem(AUTO);
    return { chatKey, autoContinue: !!chatKey && autoContinue };
  } catch {
    return { chatKey: null, autoContinue: false };
  }
}
