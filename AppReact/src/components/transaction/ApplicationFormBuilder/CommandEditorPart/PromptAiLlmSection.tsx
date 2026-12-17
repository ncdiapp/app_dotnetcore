import React, { useEffect, useState } from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';
import { endpoints } from '../../../../webapi/endpoints';
import { getHeaders } from '../../../../helper/apiServiceHelper';
import { resolveTransactionFieldToken } from './sqlQueryBuilderTokens';

export function PromptAiLlmSection(props: { action: any; fields: any[]; onMarkChange: () => void }) {
  const { action, fields, onMarkChange } = props;
  const { theme } = useTheme();
  const [llm, setLlm] = useState<{ Provider: string; Model: string; IsConfigured: boolean } | null>(null);
  const [error, setError] = useState('');
  const [fieldToken, setFieldToken] = useState('');
  useEffect(() => {
    let active = true;
    fetch(`${endpoints.BASE_URL}/webapi/CommandAi/GetLlmInfo`, { headers: getHeaders() })
      .then(async r => { if (!r.ok) throw new Error('Could not load tenant LLM settings.'); return r.json(); })
      .then(r => {
        if (!r.IsSuccessful || !r.Object) throw new Error('Could not load tenant LLM settings.');
        if (active) setLlm(r.Object);
      }).catch(e => { if (active) setError(String(e.message ?? e)); });
    return () => { active = false; };
  }, []);
  const cfg = { TimeoutSeconds: 120, ...(action.ActionAttribute?.LlmPrompt ?? {}) };
  const patch = (next: any) => {
    action.ActionAttribute = { ...(action.ActionAttribute ?? {}), LlmPrompt: { ...cfg, ...next } };
    onMarkChange();
  };
  const appendToken = (token: string) => patch({ PromptTemplate: (cfg.PromptTemplate ?? '') + token });
  const textFields = fields.filter(f => [2, 4].includes(Number(f.ControlType)) && !f.IsPrimaryKey && !f.IsLinkToParentPrimaryKey
    && (f.DataType == null || [1, 16].includes(Number(f.DataType))));
  const selectedAvailable = textFields.some(f => Number(f.Id) === Number(cfg.ResultFieldId));
  const inputClass = `w-full border p-2 text-xs ${theme.inputBox}`;
  return <div className="flex flex-col gap-3 text-xs">
    <div>LLM: {llm ? `${llm.Provider} / ${llm.Model}` : error ? 'Unavailable' : 'Loading tenant settings…'}</div>
    {error && <div role="alert" className="text-red-600">{error}</div>}
    {llm && !llm.IsConfigured && <div role="alert" className="text-red-600">Configure the tenant LLM API key in AI Settings before running this command.</div>}
    <label>Prompt Text (required)
      <textarea className={`${inputClass} font-mono`} rows={9} value={cfg.PromptTemplate ?? ''}
        onChange={e => patch({ PromptTemplate: e.target.value })} />
    </label>
    <div className="flex flex-wrap items-center gap-2">
      {['[LOOPKEY]', '{{Transaction.Id}}', '{{Record.Id}}'].map(t =>
        <button key={t} type="button" className={`border px-2 py-1 ${theme.button_default}`} onClick={() => appendToken(t)}>{t}</button>)}
      <select aria-label="Prompt field" className={`border p-1 ${theme.inputBox}`} value={fieldToken} onChange={e => setFieldToken(e.target.value)}>
        <option value="">Select a field token</option>
        {fields.map(f => <option key={f.Id} value={resolveTransactionFieldToken(f)}>{f.ShortDisplay || f.Display || f.DataBaseFieldName}</option>)}
      </select>
      <button type="button" disabled={!fieldToken} className={`border px-2 py-1 ${theme.button_default}`} onClick={() => appendToken(fieldToken)}>Insert field</button>
    </div>
    <label>Result Field (required)
      <select className={inputClass} value={cfg.ResultFieldId ?? ''} onChange={e => patch({ ResultFieldId: e.target.value ? Number(e.target.value) : null })}>
        <option value="">Select a text field</option>
        {cfg.ResultFieldId && !selectedAvailable && <option value={cfg.ResultFieldId}>Field {cfg.ResultFieldId} (unavailable or incompatible)</option>}
        {textFields.map(f => <option key={f.Id} value={f.Id}>{f.ShortDisplay || f.Display || f.DataBaseFieldName}</option>)}
      </select>
    </label>
    <label>Timeout (seconds)
      <input className={inputClass} type="number" min={1} max={86400} value={cfg.TimeoutSeconds}
        onChange={e => patch({ TimeoutSeconds: Number(e.target.value) })} />
    </label>
    <div>The complete reply replaces the selected field. Add a Save command to persist it.</div>
  </div>;
}
