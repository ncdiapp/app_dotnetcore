import React from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { PromptAiLlmSection } from './PromptAiLlmSection';
import { buildCommandFieldLookups } from '../commandFieldLookup';
import { getCommandTypeTaxonomyTree } from '../../transactionCommandTypeTaxonomy';

jest.mock('../../../../redux/hooks/useTheme', () => ({
  useTheme: () => ({ theme: { inputBox: '', button_default: '' } }),
}));
jest.mock('../../../../helper/apiServiceHelper', () => ({ getHeaders: () => ({}) }));
jest.mock('../../../../webapi/endpoints', () => ({ endpoints: { BASE_URL: '' } }));

const fields = buildCommandFieldLookups({
  Id: 1,
  AppTransactionUnitList: [{ Id: 1, AppTransactionFieldList: [
    { Id: 10, DataBaseFieldName: 'Source', ControlType: 2, DataType: 1 },
    { Id: 20, DataBaseFieldName: 'Reply', ControlType: 4, DataType: 16 },
    { Id: 30, DataBaseFieldName: 'Key', ControlType: 2, DataType: 1, IsPrimaryKey: true },
    { Id: 40, DataBaseFieldName: 'Number', ControlType: 2, DataType: 2 },
  ] }],
}, { checkbox: 6, ddl: 3 }).rootLevelTransFieldLookUpList;

const originalFetch = global.fetch;
afterEach(() => { global.fetch = originalFetch; });

test('configures a prompt with field tokens, text destination and tenant model', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: true, json: async () => ({
    IsSuccessful: true, Object: { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true },
  }) });
  const action: any = { ActionType: 88, ActionAttribute: { IsLogCommandStartEnd: true } };
  const onMarkChange = jest.fn();
  const view = render(<PromptAiLlmSection action={action} fields={fields} onMarkChange={onMarkChange} />);
  expect(await screen.findByText('LLM: Gemini / tenant-model')).toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Prompt Text (required)'), { target: { value: 'Summarize ' } });
  view.rerender(<PromptAiLlmSection action={action} fields={fields} onMarkChange={onMarkChange} />);
  fireEvent.change(screen.getByLabelText('Prompt field'), { target: { value: '[TF_10_Source]' } });
  fireEvent.click(screen.getByRole('button', { name: 'Insert field' }));
  view.rerender(<PromptAiLlmSection action={action} fields={fields} onMarkChange={onMarkChange} />);
  const result = screen.getByLabelText('Result Field (required)') as HTMLSelectElement;
  expect(Array.from(result.options).map(o => o.value)).toEqual(['', '10', '20']);
  fireEvent.change(result, { target: { value: '20' } });
  expect(action.ActionAttribute.LlmPrompt).toEqual({
    PromptTemplate: 'Summarize [TF_10_Source]', ResultFieldId: 20, TimeoutSeconds: 120,
  });
  expect(action.ActionAttribute.IsLogCommandStartEnd).toBe(true);
  expect(onMarkChange).toHaveBeenCalled();
});

test('shows tenant settings errors', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: false });
  render(<PromptAiLlmSection action={{}} fields={fields} onMarkChange={jest.fn()} />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Could not load tenant LLM settings');
});

test.each(['workflowEmbedded', 'masterDetail', 'listEdit'] as const)('offers the AI group in %s', context => {
  const ai = getCommandTypeTaxonomyTree(context).find(c => c.id === 'ai');
  expect(ai?.label).toBe('AI');
  expect(ai?.children.map(c => c.kind === 'type' ? [c.actionTypeId, c.display] : null)).toEqual([
    [88, 'Prompt AI LLM'],
  ]);
});
