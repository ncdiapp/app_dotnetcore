import React from 'react';
import { render, waitFor } from '@testing-library/react';
import ConfiguratorAgentDock from './ConfiguratorAgentDock';
import AgentUiChatHost from './AgentUiChatHost';
import { genericAgentSvc } from '../../webapi/genericAgentSvc';
import { continueWorkflowAfterScaffold } from './workflowScaffoldContinuation';

jest.mock('../../redux/hooks/useTheme', () => ({ useTheme: () => ({ theme: {} }) }));
jest.mock('../common/AlertConfirmProvider', () => ({ useAlertConfirm: () => ({ showConfirm: jest.fn(), showAlert: jest.fn() }) }));
jest.mock('../../webapi/genericAgentSvc', () => ({ genericAgentSvc: {
  EnsureWorkflowConfigChat: jest.fn(),
  LoadChat: jest.fn(),
} }));
jest.mock('./AgentUiChatHost', () => ({ __esModule: true, default: jest.fn(() => null) }));

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
});
afterEach(() => sessionStorage.clear());

test('the destination binds the editor chat to the saved Workflow and requests copying the source transcript and plan before continuing', async () => {
  const sourceKey = 'workflow-config:15812:0:workflow:list';
  const editorKey = 'workflow-config:15812:2259:editor:workflow:2259';
  const navigate = jest.fn();
  const sourceFill = jest.fn();
  continueWorkflowAfterScaffold({
    workflowTransactionId: 2259,
    hostContextJson: JSON.stringify({ mode: 'list' }),
    chatSessionKey: sourceKey,
    navigate,
    continueFill: sourceFill,
  });
  const params = navigate.mock.calls[0][2];
  (genericAgentSvc.EnsureWorkflowConfigChat as jest.Mock).mockResolvedValue(editorKey);
  (genericAgentSvc.LoadChat as jest.Mock).mockResolvedValue({ Messages: [
    { role: 'user', content: 'Create the Workflow and fully configure its iteration.' },
    { role: 'assistant', agentPlan: { currentStepIndex: 1, steps: [
      { title: 'Create Automation + placeholder tasks' },
      { title: 'Configure Iteration', ownerSkillKey: 'app-workflow-configurator' },
    ] } },
  ] });

  render(<ConfiguratorAgentDock kind="workflow" workflowTransactionId={params.transactionId}
    continueChatKey={params.continueChatKey} scope="editor:workflow:2259" />);

  await waitFor(() => {
    expect(AgentUiChatHost).toHaveBeenCalledWith(expect.objectContaining({
      chatSessionKey: editorKey,
      autoContinueMessage: expect.stringContaining('[platform_continue]'),
    }), expect.anything());
  });
  expect(genericAgentSvc.EnsureWorkflowConfigChat).toHaveBeenCalledWith(2259, 'editor:workflow:2259', sourceKey);
  expect(genericAgentSvc.LoadChat).toHaveBeenCalledWith('app-workflow-configurator', editorKey);
  const props = (AgentUiChatHost as jest.Mock).mock.calls.slice(-1)[0][0];
  expect(JSON.parse(props.getHostContext())).toMatchObject({ mode: 'workflow-config', workflowTransactionId: 2259 });
  expect(sourceFill).not.toHaveBeenCalled();
});
