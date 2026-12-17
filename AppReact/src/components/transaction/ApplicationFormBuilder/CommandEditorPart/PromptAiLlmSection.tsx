import React, { useEffect, useRef, useState } from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';
import { endpoints } from '../../../../webapi/endpoints';
import { getHeaders } from '../../../../helper/apiServiceHelper';
import { resolveTransactionFieldToken } from './sqlQueryBuilderTokens';
import { aiSkillSvc, AppAISkillDto } from '../../../../webapi/aiSkillSvc';
import { adminSvc } from '../../../../webapi/adminsvc';

export function PromptAiLlmSection(props: { action: any; fields: any[]; transactionId?: number; onMarkChange: () => void }) {
  const { action, fields, onMarkChange } = props;
  const { theme } = useTheme();
  const [llm, setLlm] = useState<{ Provider: string; Model: string; IsConfigured: boolean } | null>(null);
  const [error, setError] = useState('');
  const [fieldToken, setFieldToken] = useState('');
  const [skillSources, setSkillSources] = useState<any[]>([]);
  const [skillSourceId, setSkillSourceId] = useState<number | null>(null);
  const [skills, setSkills] = useState<AppAISkillDto[]>([]);
  const [skillId, setSkillId] = useState('');
  const [skillError, setSkillError] = useState('');
  const [skillsLoading, setSkillsLoading] = useState(true);
  const [skillSearch, setSkillSearch] = useState('');
  const [previewOpen, setPreviewOpen] = useState(false);
  const [preview, setPreview] = useState<{ Prompt: string; Skills: any[] } | null>(null);
  const [previewError, setPreviewError] = useState('');
  const [previewBusy, setPreviewBusy] = useState(false);
  const previewRequest = useRef(0);
  const [sampleFields, setSampleFields] = useState<Record<string, string>>({});
  const [sampleLoopKey, setSampleLoopKey] = useState('');
  const [sampleRecordId, setSampleRecordId] = useState('');
  const [sampleTransactionId, setSampleTransactionId] = useState(String(props.transactionId ?? action.CommandTransactionId ?? '0'));
  useEffect(() => {
    previewRequest.current++; setPreview(null); setPreviewError(''); setPreviewBusy(false);
    setSampleFields({}); setSampleLoopKey(''); setSampleRecordId('');
    setSampleTransactionId(String(props.transactionId ?? action.CommandTransactionId ?? '0'));
    return () => { previewRequest.current++; };
  }, [action.Id, props.transactionId, action.CommandTransactionId]);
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
  useEffect(() => {
    let active = true;
    Promise.all([adminSvc.getDataSourceRegisterList(false), aiSkillSvc.GetDefaultDataSourceId().catch(() => ({ Object: null }))])
      .then(([result, defaultResult]) => {
        if (!active) return;
        const sources = result?.ObjectList ?? (Array.isArray(result) ? result : []);
        setSkillSources(sources);
        const defaultId = defaultResult?.Object;
        setSkillSourceId(sources.some((s: any) => Number(s.Id ?? s.DataSourceRegisterId) === defaultId)
          ? defaultId : sources.length ? Number(sources[0].Id ?? sources[0].DataSourceRegisterId) : null);
        setSkillsLoading(false);
      }).catch(e => { if (active) { setSkillError(String(e.message ?? e)); setSkillsLoading(false); } });
    return () => { active = false; };
  }, []);
  useEffect(() => {
    let active = true;
    setSkillId(''); setSkills([]);
    if (skillSourceId == null) { setSkillsLoading(false); return; }
    setSkillsLoading(true); setSkillError('');
    aiSkillSvc.GetAll(skillSourceId).then(result => {
      if (!result.IsSuccessful) throw new Error('Could not load skills.');
      if (active) setSkills((result.Object ?? []).filter(s => s.IsActive));
    }).catch(e => { if (active) setSkillError(String(e.message ?? e)); })
      .finally(() => { if (active) setSkillsLoading(false); });
    return () => { active = false; };
  }, [skillSourceId]);
  const cfg = { TimeoutSeconds: 120, ...(action.ActionAttribute?.LlmPrompt ?? {}) };
  const patch = (next: any) => {
    action.ActionAttribute = { ...(action.ActionAttribute ?? {}), LlmPrompt: { ...cfg, ...next } };
    previewRequest.current++; setPreviewBusy(false); setPreview(null); setPreviewError('');
    onMarkChange();
  };
  const selectedSkills: Array<{ DataSourceId: number; SkillId: number; Name?: string }> = cfg.Skills ?? [];
  const selectedSkill = skills.find(s => s.SkillId === Number(skillId));
  const alreadySelected = selectedSkills.some(s => s.DataSourceId === skillSourceId && s.SkillId === Number(skillId));
  const addSkill = () => {
    if (!selectedSkill || skillSourceId == null || alreadySelected) return;
    patch({ Skills: [...selectedSkills, { DataSourceId: skillSourceId, SkillId: selectedSkill.SkillId, Name: selectedSkill.Name }] });
  };
  const filteredSkills = skills.filter(s => `${s.Name} ${s.Description ?? ''}`.toLowerCase().includes(skillSearch.toLowerCase()));
  const promptFieldIds = new Set<number>();
  const fieldPattern = /\{\{\s*Field\.(\d+)\s*\}\}|\[TF_(\d+)(?:_[^\]]*)?\]/gi;
  let fieldMatch: RegExpExecArray | null;
  while ((fieldMatch = fieldPattern.exec(cfg.PromptTemplate ?? '')) != null) promptFieldIds.add(Number(fieldMatch[1] ?? fieldMatch[2]));
  const previewFields = fields.filter(f => promptFieldIds.has(Number(f.Id)));
  const resolvePreview = async () => {
    const requestId = ++previewRequest.current;
    setPreviewOpen(true); setPreviewBusy(true); setPreviewError(''); setPreview(null);
    try {
      const response = await fetch(`${endpoints.BASE_URL}/webapi/CommandAi/PreviewPrompt`, {
        method: 'POST', headers: getHeaders(), body: JSON.stringify({ Setting: cfg,
          FieldValues: Object.fromEntries(previewFields.map(f => [f.Id, sampleFields[f.Id] ?? ''])),
          LoopKey: sampleLoopKey, TransactionId: Number(sampleTransactionId), RecordId: sampleRecordId }),
      });
      if (!response.ok) throw new Error('Could not preview the resolved prompt.');
      const result = await response.json();
      if (!result.IsSuccessful || !result.Object) throw new Error(result.ValidationResult?.Items?.map((i: any) => i.Message || i.LocalizedMessage).filter(Boolean).join('\n') || 'Could not preview the resolved prompt.');
      if (previewRequest.current === requestId) setPreview(result.Object);
    } catch (e) { if (previewRequest.current === requestId) setPreviewError(e instanceof Error ? e.message : String(e)); }
    finally { if (previewRequest.current === requestId) setPreviewBusy(false); }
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
    <div className="flex flex-col gap-2">
      <div>Skills (optional)</div>
      <div className="flex flex-wrap gap-2">
        {selectedSkills.map(s => <span key={`${s.DataSourceId}.${s.SkillId}`} className="inline-flex items-center gap-2 rounded-full border px-3 py-1">
          {(s.DataSourceId === skillSourceId ? skills.find(item => item.SkillId === s.SkillId)?.Name || s.Name : s.Name) || `Skill ${s.SkillId}`}
          <button type="button" aria-label={`Remove skill ${s.Name || s.SkillId}`} onClick={() => patch({ Skills: selectedSkills.filter(item => item !== s) })}>×</button>
        </span>)}
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <select aria-label="Skill data source" className={`border p-1 ${theme.inputBox}`} value={skillSourceId ?? ''}
          onChange={e => { setSkillId(''); setSkills([]); setSkillsLoading(!!e.target.value); setSkillSourceId(e.target.value ? Number(e.target.value) : null); setSkillSearch(''); }}>
          <option value="">Select skill data source</option>
          {skillSources.map(s => <option key={s.Id ?? s.DataSourceRegisterId} value={s.Id ?? s.DataSourceRegisterId}>{s.DataSourceName || s.Display || s.Name}</option>)}
        </select>
        <input aria-label="Search skills" className={`border p-1 ${theme.inputBox}`} placeholder="Search skills" value={skillSearch} onChange={e => { setSkillSearch(e.target.value); setSkillId(''); }} />
        <select aria-label="Prompt skill" className={`border p-1 ${theme.inputBox}`} value={skillId}
          disabled={skillsLoading || !skills.length} onChange={e => setSkillId(e.target.value)}>
          <option value="">{skillsLoading ? 'Loading skills…' : 'Select an existing skill'}</option>
          {filteredSkills.map(s => <option key={s.SkillId} value={s.SkillId}>{s.Name}</option>)}
        </select>
        <button type="button" disabled={!selectedSkill || skillsLoading || alreadySelected} className={`border px-2 py-1 ${theme.button_default}`} onClick={addSkill}>Add skill</button>
        <button type="button" disabled={!selectedSkill || skillsLoading} className={`border px-2 py-1 ${theme.button_default}`}
          onClick={() => appendToken(`{{Skill.${skillSourceId}.${skillId}}}`)}>Insert skill token</button>
      </div>
      {skillError && <div role="alert" className="text-red-600">{skillError}</div>}
      <div>Latest saved skills are captured at workflow start and kept for the whole run. Selected skills precede the prompt; tokens choose a specific position.</div>
    </div>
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
    <button type="button" className={`border px-2 py-1 self-start ${theme.button_default}`} onClick={() => setPreviewOpen(open => !open)}>
      {previewOpen ? 'Close prompt preview' : 'Preview resolved prompt'}
    </button>
    {previewOpen && <div className="flex flex-col gap-2 rounded border p-3">
      <div>Enter sample values, then resolve the prompt. Preview does not call the LLM or update a field.</div>
      <label>Sample LoopKey<input className={inputClass} value={sampleLoopKey} onChange={e => { setSampleLoopKey(e.target.value); previewRequest.current++; setPreviewBusy(false); setPreview(null); }} /></label>
      <label>Sample Transaction Id<input className={inputClass} type="number" value={sampleTransactionId} onChange={e => { setSampleTransactionId(e.target.value); previewRequest.current++; setPreviewBusy(false); setPreview(null); }} /></label>
      <label>Sample Record Id<input className={inputClass} value={sampleRecordId} onChange={e => { setSampleRecordId(e.target.value); previewRequest.current++; setPreviewBusy(false); setPreview(null); }} /></label>
      {previewFields.map(f => <label key={f.Id}>Sample {f.ShortDisplay || f.Display || f.Id}
        <textarea className={inputClass} rows={2} value={sampleFields[f.Id] ?? ''} onChange={e => { setSampleFields(values => ({ ...values, [f.Id]: e.target.value })); previewRequest.current++; setPreviewBusy(false); setPreview(null); }} />
      </label>)}
      <button type="button" className={`border px-2 py-1 self-start ${theme.button_default}`} disabled={previewBusy} onClick={resolvePreview}>{previewBusy ? 'Resolving…' : 'Resolve preview'}</button>
      {previewError && <div role="alert" className="text-red-600">{previewError}</div>}
      {preview && <>
        <label>Resolved prompt<textarea readOnly className={`${inputClass} font-mono`} rows={14} value={preview.Prompt} /></label>
        {preview.Skills.map(s => <div key={`${s.DataSourceId}.${s.SkillId}`} className="break-all">{s.Name} — SHA256: {s.ContentHash}</div>)}
        <div>Preview uses current saved skills. The workflow captures its versions when it starts.</div>
      </>}
    </div>}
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
