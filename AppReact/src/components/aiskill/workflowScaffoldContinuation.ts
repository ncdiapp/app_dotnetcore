import { stashWorkflowConfigChatHandoff } from './workflowConfigChatHandoff';

export function workflowScaffoldFillMessage(workflowTransactionId: number): string {
  return `[platform_continue] Workflow ${workflowTransactionId} task skeleton is saved. Resume the remaining configuration with the fill tools now. Read the original request and current plan; complete the requested task settings, Iteration source/key, real child Workflow reference and input mapping, error policy and per-key outcome logging, or API/LLM/SQL bindings as applicable. Do not recreate the skeleton, report completion early, or return manual editor instructions for available tools. Verify saved configuration before finishing.`;
}

/** Called after the scaffold turn finishes, so the editor copies the saved transcript and plan. */
export function continueWorkflowAfterScaffold(options: {
  workflowTransactionId: number;
  hostContextJson?: string;
  chatSessionKey?: string | null;
  navigate: (route: string, title: string, params: any, closable: boolean) => void;
  continueFill: (message: string) => void;
}): void {
  const id = options.workflowTransactionId;
  if (!Number.isSafeInteger(id) || id <= 0) throw new Error('A saved Workflow ID is required to continue configuration.');
  let host: { mode?: string; workflowTransactionId?: number; transactionId?: number } = {};
  try { host = JSON.parse(options.hostContextJson || '{}') || {}; } catch { /* Unbound chats must open the editor. */ }
  const editorOpen = host.mode === 'workflow-config' || host.mode === 'editor';
  if (editorOpen && Number(host.workflowTransactionId ?? host.transactionId) === id) {
    options.continueFill(workflowScaffoldFillMessage(id));
    return;
  }

  const continueChatKey = (options.chatSessionKey || '').trim();
  if (!continueChatKey) throw new Error('The Workflow was saved, but its chat session is unavailable for opening the editor.');
  // The destination dock reads the stash on mount. Waking the list host here would start a second run.
  stashWorkflowConfigChatHandoff(continueChatKey, true, false);
  options.navigate('workflow-automation-editor', `Workflow ${id}`, {
    id: null,
    isCreateNewItem: false,
    transactionId: id,
    transactionType: null,
    dataSourceRegisterId: null,
    isCreateDtoDataModel: false,
    isCreateApiDataModel: false,
    isCreateDataModelView: false,
    modelName: null,
    continueChatKey,
    openConfigurator: true,
  }, true);
}
