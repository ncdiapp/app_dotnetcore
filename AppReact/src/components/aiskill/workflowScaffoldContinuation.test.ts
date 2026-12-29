import { continueWorkflowAfterScaffold } from './workflowScaffoldContinuation';
import {
  consumeWorkflowConfigChatHandoff,
  peekWorkflowConfigChatHandoff,
  stashWorkflowConfigChatHandoff,
  WORKFLOW_CONFIG_HANDOFF_EVENT,
} from './workflowConfigChatHandoff';

beforeEach(() => sessionStorage.clear());
afterEach(() => sessionStorage.clear());

function setup(hostContextJson?: string) {
  const navigate = jest.fn();
  const continueFill = jest.fn();
  const options = {
    workflowTransactionId: 2259,
    hostContextJson,
    chatSessionKey: 'workflow-config:15812:0:workflow:list',
    navigate,
    continueFill,
  };
  return { navigate, continueFill, options };
}

test('Management opens the saved Workflow editor with the original chat and leaves continuation to the destination', () => {
  const { options, navigate, continueFill } = setup(JSON.stringify({ mode: 'list', workflowTransactionId: 0 }));
  navigate.mockImplementation(() => {
    // The destination can recover the source chat even if route parameters are dropped.
    expect(peekWorkflowConfigChatHandoff()).toEqual({ chatKey: options.chatSessionKey, autoContinue: true });
  });
  const listWakeup = jest.fn();
  window.addEventListener(WORKFLOW_CONFIG_HANDOFF_EVENT, listWakeup);
  try {
    continueWorkflowAfterScaffold(options);
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenCalledWith('workflow-automation-editor', 'Workflow 2259', expect.objectContaining({
      transactionId: 2259,
      isCreateNewItem: false,
      continueChatKey: options.chatSessionKey,
      openConfigurator: true,
    }), true);
    expect(continueFill).not.toHaveBeenCalled();
    expect(listWakeup).not.toHaveBeenCalled();
    expect(consumeWorkflowConfigChatHandoff()).toEqual({ chatKey: options.chatSessionKey, autoContinue: true });
    expect(consumeWorkflowConfigChatHandoff().chatKey).toBeNull();
  } finally {
    window.removeEventListener(WORKFLOW_CONFIG_HANDOFF_EVENT, listWakeup);
  }
});

test.each([
  undefined,
  'invalid JSON',
  JSON.stringify({ mode: 'editor', workflowTransactionId: 2258 }),
  JSON.stringify({ mode: 'list', workflowTransactionId: 2259 }),
])('unbound or different hosts open the exact saved Workflow: %s', hostContextJson => {
  const { options, navigate, continueFill } = setup(hostContextJson);
  continueWorkflowAfterScaffold(options);
  expect(navigate).toHaveBeenCalledWith(expect.anything(), expect.anything(), expect.objectContaining({ transactionId: 2259 }), true);
  expect(continueFill).not.toHaveBeenCalled();
});

test.each([
  { mode: 'workflow-config', workflowTransactionId: 2259 },
  { mode: 'editor', workflowTransactionId: 2259 },
  { mode: 'workflow-config', transactionId: 2259 },
])('the target editor continues configuration once without reopening: %j', host => {
  const { options, navigate, continueFill } = setup(JSON.stringify(host));
  continueWorkflowAfterScaffold(options);
  expect(navigate).not.toHaveBeenCalled();
  expect(continueFill).toHaveBeenCalledTimes(1);
  expect(continueFill).toHaveBeenCalledWith(expect.stringContaining('Workflow 2259 task skeleton is saved'));
  expect(peekWorkflowConfigChatHandoff().chatKey).toBeNull();
});

test('missing chat identity stops instead of opening an editor without the original plan', () => {
  const { options, navigate, continueFill } = setup();
  options.chatSessionKey = '';
  expect(() => continueWorkflowAfterScaffold(options)).toThrow('chat session is unavailable');
  expect(navigate).not.toHaveBeenCalled();
  expect(continueFill).not.toHaveBeenCalled();
});

test('a navigation failure does not start a fill run on Management', () => {
  const { options, navigate, continueFill } = setup();
  navigate.mockImplementation(() => { throw new Error('Navigation failed'); });
  expect(() => continueWorkflowAfterScaffold(options)).toThrow('Navigation failed');
  expect(continueFill).not.toHaveBeenCalled();
});

test('existing specialist returns still notify the list host by default', () => {
  const listWakeup = jest.fn();
  window.addEventListener(WORKFLOW_CONFIG_HANDOFF_EVENT, listWakeup);
  try {
    stashWorkflowConfigChatHandoff('workflow-config:15812:0:workflow:list', true);
    expect(listWakeup).toHaveBeenCalledTimes(1);
  } finally {
    window.removeEventListener(WORKFLOW_CONFIG_HANDOFF_EVENT, listWakeup);
  }
});
