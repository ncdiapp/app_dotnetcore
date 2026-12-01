/** Where CommandEditor is hosted — controls visibility (Angular directivOutercontrol / isCallFromWorkflow). */

export type CommandEditorHostContext = 'applicationFormBuilder' | 'workflowAutomation';

export function isWorkflowAutomationEditorContext(ctx: CommandEditorHostContext): boolean {
  return ctx === 'workflowAutomation';
}

/** Workflow Editor UI: Operation → Task. Form Command editor keeps Operation. */
export function commandEditorItemNoun(ctx: CommandEditorHostContext | undefined): 'Task' | 'Operation' {
  return isWorkflowAutomationEditorContext(ctx ?? 'applicationFormBuilder') ? 'Task' : 'Operation';
}

export function commandEditorItemNounPlural(ctx: CommandEditorHostContext | undefined): 'Tasks' | 'Operations' {
  return isWorkflowAutomationEditorContext(ctx ?? 'applicationFormBuilder') ? 'Tasks' : 'Operations';
}
