/**
 * Import Setting aliases over platform agentUiOpenHandoff.
 * Prefer agentUiOpenHandoff for new docks.
 */
import { peekContinueChatKey } from './agentUiOpenHandoff';

export {
  clearCallerStash as clearImportEditorCallerStash,
  stashOpenFromCaller as stashImportEditorOpenFromOtherAgent,
  stashSameSkillContinue as stashImportConfigChatHandoff,
  type AgentUiCaller as ImportEditorCaller,
} from './agentUiOpenHandoff';

export function peekImportConfigContinueChatKey(): string | null {
  return peekContinueChatKey();
}
