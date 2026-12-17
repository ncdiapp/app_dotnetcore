import React, { useEffect, useState } from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';
import { agentSkillSetSvc, AppAgentSkillSetDto } from '../../../../webapi/agentSkillSetSvc';
import { resolveTransactionFieldToken } from './sqlQueryBuilderTokens';

export function CallAiAgentSection(props: { action: any; fields: any[]; onMarkChange: () => void }) {
  const { action, fields, onMarkChange } = props;
  const { theme } = useTheme();
  const [agents, setAgents] = useState<AppAgentSkillSetDto[]>([]);
  const [error, setError] = useState('');
  const [fieldToInsert, setFieldToInsert] = useState('');
  useEffect(() => {
    let active = true;
    agentSkillSetSvc.GetAllSkillSets().then(r => {
      if (!r.IsSuccessful) throw new Error('Could not load AI Agents.');
      if (active) setAgents((r.Object ?? []).filter(a => a.IsActive));
    }).catch(e => { if (active) setError(String(e.message ?? e)); });
    return () => { active = false; };
  }, []);
  const cfg = { TimeoutSeconds: 900, MaxSteps: 200, MaxHandoffDepth: 8, ...(action.ActionAttribute?.AiAgent ?? {}) };
  const patch = (next: any) => {
    action.ActionAttribute = { ...(action.ActionAttribute ?? {}), AiAgent: { ...cfg, ...next } };
    onMarkChange();
  };
  const inputClass = `w-full border p-2 text-xs ${theme.inputBox}`;
  const appendToken = (token: string) => patch({ PromptTemplate: (cfg.PromptTemplate ?? '') + token });
  return <div className="flex flex-col gap-3 text-xs">
    <label>Entry AI Agent Type
      <select className={inputClass} value={cfg.EntryAgentSkillKey ?? ''}
        onChange={e => patch({ EntryAgentSkillKey: e.target.value })}>
        <option value="">Select an AI Agent</option>
        {cfg.EntryAgentSkillKey && !agents.some(a => a.AgentCode === cfg.EntryAgentSkillKey) &&
          <option value={cfg.EntryAgentSkillKey}>{cfg.EntryAgentSkillKey} (unavailable)</option>}
        {agents.map(a => <option key={a.AgentCode} value={a.AgentCode}>{a.DisplayName || a.AgentCode}</option>)}
      </select>
    </label>
    {error && <div role="alert" className="text-red-600">{error}</div>}
    <div>Runs in the background. Questions are answered automatically and agent handoffs run to completion.</div>
    <label>Prompt template
      <textarea className={`${inputClass} font-mono`} rows={9} value={cfg.PromptTemplate ?? ''}
        onChange={e => patch({ PromptTemplate: e.target.value })} />
    </label>
    <div className="flex flex-wrap items-center gap-2">
      {['[LOOPKEY]', '{{Transaction.Id}}', '{{Record.Id}}'].map(t =>
        <button key={t} type="button" className={`border px-2 py-1 ${theme.button_default}`} onClick={() => appendToken(t)}>{t}</button>)}
      <select aria-label="Prompt field" className={`border p-1 ${theme.inputBox}`} value={fieldToInsert} onChange={e => setFieldToInsert(e.target.value)}>
        <option value="">Select a field token</option>
        {fields.map(f => <option key={f.Id} value={resolveTransactionFieldToken(f)}>{f.ShortDisplay || f.Display || f.DataBaseFieldName}</option>)}
      </select>
      <button type="button" disabled={!fieldToInsert} className={`border px-2 py-1 ${theme.button_default}`} onClick={() => appendToken(fieldToInsert)}>Insert field</button>
    </div>
    <label>Automatic decision instructions
      <textarea className={inputClass} rows={4} value={cfg.DecisionInstructions ?? ''}
        onChange={e => patch({ DecisionInstructions: e.target.value })}
        placeholder="For example: reuse existing configuration; choose automatic mapping; continue through import and verification." />
    </label>
    <div className="grid grid-cols-3 gap-3">
      {[['TimeoutSeconds', 'Timeout (seconds)', 86400], ['MaxSteps', 'Total execution steps', 10000], ['MaxHandoffDepth', 'Maximum handoff depth', 32]].map(([key, label, max]) =>
        <label key={String(key)}>{label}<input className={inputClass} type="number" min={1} max={Number(max)} value={cfg[String(key)]}
          onChange={e => patch({ [key]: Number(e.target.value) })} /></label>)}
    </div>
    <label>Result JSON field (optional; use Save to persist)
      <select className={inputClass} value={cfg.ResultFieldId ?? ''} onChange={e => patch({ ResultFieldId: e.target.value ? Number(e.target.value) : null })}>
        <option value="">Return command result only</option>
        {fields.map(f => <option key={f.Id} value={f.Id}>{f.ShortDisplay || f.Display || f.DataBaseFieldName}</option>)}
      </select>
    </label>
  </div>;
}
