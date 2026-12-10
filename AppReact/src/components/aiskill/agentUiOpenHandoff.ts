/**
 * Platform handoff when any Agent opens another Agent's editor UI:
 * stash caller → target dock Ensure*Chat stamps sourceSessionKey → leaf returnToCaller.
 *
 * Two modes:
 * - continueChatKey: same-skill list→editor (reuse chat)
 * - fresh from caller: cross-skill open (new target chat + caller stamp + auto-continue)
 */
const CONTINUE_KEY = 'agentUiOpen.continueChatKey';
const AT = 'agentUiOpen.continueAt';
const AUTO = 'agentUiOpen.autoContinue';
const FRESH = 'agentUiOpen.freshOpenFromCaller';
const CALLER_SESSION = 'agentUiOpen.callerSessionKey';
const CALLER_SKILL = 'agentUiOpen.callerSkillKey';
const TTL_MS = 5 * 60 * 1000;

export type AgentUiCaller = {
  sessionKey: string;
  skillKey: string;
};

export type AgentUiOpenConsume = {
  continueChatKey: string | null;
  autoContinue: boolean;
  caller: AgentUiCaller | null;
  /** Cross-skill open (caller ≠ target). */
  fromOtherAgent: boolean;
};

function withinTtl(at: number): boolean {
  return !!at && Date.now() - at <= TTL_MS;
}

function clearCaller(): void {
  sessionStorage.removeItem(CALLER_SESSION);
  sessionStorage.removeItem(CALLER_SKILL);
}

function readCaller(): AgentUiCaller | null {
  const sessionKey = (sessionStorage.getItem(CALLER_SESSION) || '').trim();
  const skillKey = (sessionStorage.getItem(CALLER_SKILL) || '').trim();
  if (!sessionKey) return null;
  return { sessionKey, skillKey: skillKey || '' };
}

function writeCaller(caller?: AgentUiCaller | null): void {
  const ck = (caller?.sessionKey || '').trim();
  if (ck) {
    sessionStorage.setItem(CALLER_SESSION, ck);
    sessionStorage.setItem(CALLER_SKILL, (caller?.skillKey || '').trim());
  } else {
    clearCaller();
  }
}

/** Same-skill list → editor: continue the existing Configurator chat. */
export function stashSameSkillContinue(chatSessionKey: string, autoContinue = true): void {
  const key = (chatSessionKey || '').trim();
  if (!key) return;
  try {
    sessionStorage.setItem(CONTINUE_KEY, key);
    sessionStorage.setItem(AT, String(Date.now()));
    sessionStorage.setItem(AUTO, autoContinue ? '1' : '0');
    sessionStorage.removeItem(FRESH);
    clearCaller();
  } catch {
    /* private mode / quota */
  }
}

/**
 * Cross-skill: open target editor from caller Agent.
 * Do NOT pass caller chatSessionKey as continue — target Ensure*Chat creates its own key and stamps caller.
 */
export function stashOpenFromCaller(
  autoContinue = true,
  caller?: AgentUiCaller | null,
): void {
  try {
    sessionStorage.removeItem(CONTINUE_KEY);
    sessionStorage.setItem(FRESH, '1');
    sessionStorage.setItem(AT, String(Date.now()));
    sessionStorage.setItem(AUTO, autoContinue ? '1' : '0');
    writeCaller(caller);
  } catch {
    /* private mode / quota */
  }
}

export function peekContinueChatKey(): string | null {
  try {
    const key = (sessionStorage.getItem(CONTINUE_KEY) || '').trim();
    const at = Number(sessionStorage.getItem(AT) || 0);
    if (!key || !withinTtl(at)) return null;
    return key;
  } catch {
    return null;
  }
}

/**
 * Read handoff for target dock. Prefer continue (same skill); else fresh-from-caller.
 * Clears continue / fresh flags; caller keys cleared by clearCallerStash after Ensure stamps.
 */
export function consumeOpenFromCaller(): AgentUiOpenConsume {
  try {
    const continueChatKey = peekContinueChatKey();
    const autoFlag = sessionStorage.getItem(AUTO) === '1';
    const at = Number(sessionStorage.getItem(AT) || 0);
    const fresh = sessionStorage.getItem(FRESH) === '1';
    const caller = readCaller();

    if (continueChatKey) {
      sessionStorage.removeItem(CONTINUE_KEY);
      sessionStorage.removeItem(AT);
      sessionStorage.removeItem(AUTO);
      sessionStorage.removeItem(FRESH);
      clearCaller();
      return {
        continueChatKey,
        autoContinue: autoFlag,
        caller: null,
        fromOtherAgent: false,
      };
    }

    sessionStorage.removeItem(FRESH);
    if (!fresh) {
      clearCaller();
      return { continueChatKey: null, autoContinue: false, caller: null, fromOtherAgent: false };
    }
    if (at && !withinTtl(at)) {
      sessionStorage.removeItem(AT);
      sessionStorage.removeItem(AUTO);
      clearCaller();
      return { continueChatKey: null, autoContinue: false, caller: null, fromOtherAgent: false };
    }
    sessionStorage.removeItem(AT);
    sessionStorage.removeItem(AUTO);
    // Keep caller until Ensure*Chat stamps, then clearCallerStash().
    return {
      continueChatKey: null,
      autoContinue: autoFlag,
      caller,
      fromOtherAgent: true,
    };
  } catch {
    return { continueChatKey: null, autoContinue: false, caller: null, fromOtherAgent: false };
  }
}

export function clearCallerStash(): void {
  try {
    clearCaller();
  } catch {
    /* ignore */
  }
}

/**
 * Host helper: decide stash before navigating to target UI.
 * Same skill → continue; cross skill → open-from-caller with stamp.
 */
export function stashBeforeOpenTargetUi(opts: {
  isSameSkill: boolean;
  continueChatKey?: string | null;
  callerSessionKey?: string | null;
  callerSkillKey?: string | null;
  autoContinue?: boolean;
}): { continuedChat: boolean; fromOtherAgent: boolean } {
  const auto = opts.autoContinue !== false;
  const continueKey = (opts.continueChatKey || '').trim();
  if (opts.isSameSkill && continueKey) {
    stashSameSkillContinue(continueKey, auto);
    return { continuedChat: true, fromOtherAgent: false };
  }
  stashOpenFromCaller(auto, {
    sessionKey: (opts.callerSessionKey || continueKey || '').trim(),
    skillKey: (opts.callerSkillKey || '').trim(),
  });
  return { continuedChat: false, fromOtherAgent: true };
}
