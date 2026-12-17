import React from 'react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { PromptAiLlmSection } from './PromptAiLlmSection';
import { buildCommandFieldLookups } from '../commandFieldLookup';
import { getCommandTypeTaxonomyTree } from '../../transactionCommandTypeTaxonomy';
import { aiSkillSvc } from '../../../../webapi/aiSkillSvc';
import { adminSvc } from '../../../../webapi/adminsvc';

jest.mock('../../../../redux/hooks/useTheme', () => ({
  useTheme: () => ({ theme: { inputBox: '', button_default: '' } }),
}));
jest.mock('../../../../helper/apiServiceHelper', () => ({ getHeaders: () => ({}) }));
jest.mock('../../../../webapi/endpoints', () => ({ endpoints: { BASE_URL: '' } }));
jest.mock('../../../../webapi/aiSkillSvc', () => ({ aiSkillSvc: { GetDefaultDataSourceId: jest.fn(), GetAll: jest.fn() } }));
jest.mock('../../../../webapi/adminsvc', () => ({ adminSvc: { getDataSourceRegisterList: jest.fn() } }));

beforeEach(() => {
  (adminSvc.getDataSourceRegisterList as jest.Mock).mockResolvedValue({ ObjectList: [{ Id: 2100, DataSourceName: 'Tenant' }] });
  (aiSkillSvc.GetDefaultDataSourceId as jest.Mock).mockResolvedValue({ Object: 2100 });
  (aiSkillSvc.GetAll as jest.Mock).mockResolvedValue({ IsSuccessful: true, Object: [] });
});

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

test('inserts stable skill tokens from the selected data source without copying content', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: true, json: async () => ({
    IsSuccessful: true, Object: { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true },
  }) });
  (adminSvc.getDataSourceRegisterList as jest.Mock).mockResolvedValue({ ObjectList: [
    { Id: 2100, DataSourceName: 'Tenant' }, { Id: 2200, DataSourceName: 'Other' },
  ] });
  (aiSkillSvc.GetAll as jest.Mock).mockImplementation(async sourceId => ({ IsSuccessful: true, Object: sourceId === 2100 ? [
    { SkillId: 7, Name: 'Summarize', IsActive: true }, { SkillId: 8, Name: 'Inactive', IsActive: false },
  ] : [{ SkillId: 7, Name: 'Translate', IsActive: true }] }));
  const action: any = { ActionAttribute: { LlmPrompt: { PromptTemplate: 'Follow: ', ResultFieldId: 20 } } };
  const onMarkChange = jest.fn();
  const view = render(<PromptAiLlmSection action={action} fields={fields} onMarkChange={onMarkChange} />);
  expect(await screen.findByRole('option', { name: 'Summarize' })).toBeInTheDocument();
  expect(screen.queryByRole('option', { name: 'Inactive' })).not.toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Prompt skill'), { target: { value: '7' } });
  fireEvent.click(screen.getByRole('button', { name: 'Insert skill token' }));
  expect(action.ActionAttribute.LlmPrompt.PromptTemplate).toBe('Follow: {{Skill.2100.7}}');
  view.rerender(<PromptAiLlmSection action={action} fields={fields} onMarkChange={onMarkChange} />);
  fireEvent.change(screen.getByLabelText('Skill data source'), { target: { value: '2200' } });
  expect(screen.getByRole('button', { name: 'Insert skill token' })).toBeDisabled();
  expect(await screen.findByRole('option', { name: 'Translate' })).toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Prompt skill'), { target: { value: '7' } });
  fireEvent.click(screen.getByRole('button', { name: 'Insert skill token' }));
  expect(action.ActionAttribute.LlmPrompt.PromptTemplate).toBe('Follow: {{Skill.2100.7}}{{Skill.2200.7}}');
  expect(action.ActionAttribute.LlmPrompt.ResultFieldId).toBe(20);
});

test('reports skill loading errors and keeps insertion disabled', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: true, json: async () => ({
    IsSuccessful: true, Object: { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true },
  }) });
  (aiSkillSvc.GetAll as jest.Mock).mockResolvedValue({ IsSuccessful: false });
  render(<PromptAiLlmSection action={{}} fields={fields} onMarkChange={jest.fn()} />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Could not load skills.');
  expect(screen.getByRole('button', { name: 'Insert skill token' })).toBeDisabled();
});

test('falls back to an available skill source if the default cannot be loaded', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: true, json: async () => ({
    IsSuccessful: true, Object: { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true },
  }) });
  (aiSkillSvc.GetDefaultDataSourceId as jest.Mock).mockRejectedValue(new Error('Default unavailable'));
  (aiSkillSvc.GetAll as jest.Mock).mockResolvedValue({ IsSuccessful: true,
    Object: [{ SkillId: 7, Name: 'Summarize', IsActive: true }] });
  render(<PromptAiLlmSection action={{}} fields={fields} onMarkChange={jest.fn()} />);
  expect(await screen.findByRole('option', { name: 'Summarize' })).toBeInTheDocument();
  expect(screen.getByLabelText('Skill data source')).toHaveValue('2100');
  fireEvent.change(screen.getByLabelText('Prompt skill'), { target: { value: '7' } });
  fireEvent.change(screen.getByLabelText('Skill data source'), { target: { value: '' } });
  expect(screen.getByRole('button', { name: 'Insert skill token' })).toBeDisabled();
  expect(screen.queryByText('Loading skills…')).not.toBeInTheDocument();
});

test('searches, saves and removes named selected skills independently of prompt text', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: true, json: async () => ({
    IsSuccessful: true, Object: { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true },
  }) });
  (aiSkillSvc.GetAll as jest.Mock).mockResolvedValue({ IsSuccessful: true, Object: [
    { SkillId: 7, Name: 'Summarize', Description: 'Short answers', IsActive: true },
    { SkillId: 8, Name: 'Translate', IsActive: true },
  ] });
  const action: any = { ActionAttribute: { LlmPrompt: { PromptTemplate: 'Hello', ResultFieldId: 20 } } };
  const view = render(<PromptAiLlmSection action={action} fields={fields} onMarkChange={jest.fn()} />);
  await screen.findByRole('option', { name: 'Summarize' });
  fireEvent.change(screen.getByLabelText('Search skills'), { target: { value: 'short' } });
  expect(screen.queryByRole('option', { name: 'Translate' })).not.toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Prompt skill'), { target: { value: '7' } });
  fireEvent.click(screen.getByRole('button', { name: 'Add skill' }));
  expect(action.ActionAttribute.LlmPrompt.Skills).toEqual([{ DataSourceId: 2100, SkillId: 7, Name: 'Summarize' }]);
  expect(action.ActionAttribute.LlmPrompt.PromptTemplate).toBe('Hello');
  view.rerender(<PromptAiLlmSection action={action} fields={fields} onMarkChange={jest.fn()} />);
  expect(screen.getByRole('button', { name: 'Add skill' })).toBeDisabled();
  fireEvent.click(screen.getByRole('button', { name: 'Remove skill Summarize' }));
  expect(action.ActionAttribute.LlmPrompt.Skills).toEqual([]);
});

test('previews sample values and selected skill references without a result field or LLM request', async () => {
  const resolved = 'Use this skill:\nName: Summarize\nContent:\nRules\n\nItem 94: sample';
  global.fetch = jest.fn().mockImplementation(async (_url, request) => ({ ok: true, json: async () => ({
    IsSuccessful: true, Object: request?.method === 'POST'
      ? { Prompt: resolved, Skills: [{ DataSourceId: 2100, SkillId: 7, Name: 'Summarize', ContentHash: 'hash' }] }
      : { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true },
  }) }));
  const action: any = { CommandTransactionId: 123, ActionAttribute: { LlmPrompt: {
    PromptTemplate: 'Item [LOOPKEY]: {{Field.10}}', Skills: [{ DataSourceId: 2100, SkillId: 7, Name: 'Summarize' }],
  } } };
  const onMarkChange = jest.fn();
  render(<PromptAiLlmSection action={action} fields={fields} onMarkChange={onMarkChange} />);
  await screen.findByText('LLM: Gemini / tenant-model');
  fireEvent.click(screen.getByRole('button', { name: 'Preview resolved prompt' }));
  fireEvent.change(screen.getByLabelText('Sample LoopKey'), { target: { value: '94' } });
  fireEvent.change(screen.getByLabelText('Sample Source'), { target: { value: 'sample' } });
  fireEvent.click(screen.getByRole('button', { name: 'Resolve preview' }));
  expect(await screen.findByLabelText('Resolved prompt')).toHaveValue(resolved);
  const [url, request] = (global.fetch as jest.Mock).mock.calls.find(([, options]) => options?.method === 'POST');
  expect(url).toBe('/webapi/CommandAi/PreviewPrompt');
  expect(JSON.parse(request.body)).toMatchObject({ LoopKey: '94', TransactionId: 123, FieldValues: { 10: 'sample' },
    Setting: { Skills: [{ DataSourceId: 2100, SkillId: 7 }] } });
  expect(onMarkChange).not.toHaveBeenCalled();
});

test('discards a preview response if its sample values changed during the request', async () => {
  let finish: (result: any) => void = () => {};
  global.fetch = jest.fn().mockImplementation((_url, request) => request?.method === 'POST'
    ? new Promise(resolve => { finish = resolve; })
    : Promise.resolve({ ok: true, json: async () => ({ IsSuccessful: true,
      Object: { Provider: 'Gemini', Model: 'tenant-model', IsConfigured: true } }) }));
  render(<PromptAiLlmSection action={{ ActionAttribute: { LlmPrompt: { PromptTemplate: '[LOOPKEY]' } } }} fields={fields} onMarkChange={jest.fn()} />);
  await screen.findByText('LLM: Gemini / tenant-model');
  fireEvent.click(screen.getByRole('button', { name: 'Preview resolved prompt' }));
  fireEvent.click(screen.getByRole('button', { name: 'Resolve preview' }));
  fireEvent.change(screen.getByLabelText('Sample LoopKey'), { target: { value: 'new sample' } });
  await act(async () => { finish({ ok: true, json: async () => ({ IsSuccessful: true, Object: { Prompt: 'stale', Skills: [] } }) }); });
  expect(screen.queryByLabelText('Resolved prompt')).not.toBeInTheDocument();
});

test.each(['workflowEmbedded', 'masterDetail', 'listEdit'] as const)('offers the AI group in %s', context => {
  const ai = getCommandTypeTaxonomyTree(context).find(c => c.id === 'ai');
  expect(ai?.label).toBe('AI');
  expect(ai?.children.map(c => c.kind === 'type' ? [c.actionTypeId, c.display] : null)).toEqual([
    [88, 'Prompt AI LLM'],
  ]);
});
