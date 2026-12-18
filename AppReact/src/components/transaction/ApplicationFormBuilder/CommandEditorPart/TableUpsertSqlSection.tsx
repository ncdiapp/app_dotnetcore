import React from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';

export function TableUpsertSqlSection({ action, fields, onMarkChange }: { action: any; fields: any[]; onMarkChange: () => void }) {
  const { theme } = useTheme();
  const cfg = action.ActionAttribute?.TableUpsertSql ?? {};
  const patch = (value: any) => {
    action.ActionAttribute = { ...(action.ActionAttribute ?? {}), TableUpsertSql: { ...cfg, ...value } };
    onMarkChange();
  };
  const textFields = fields.filter(f => [2, 4].includes(Number(f.ControlType)) && !f.IsPrimaryKey && !f.IsLinkToParentPrimaryKey
    && !f.IsReadonly && [0, 1].includes(Number(f.DataRetrieveType ?? 0))
    && (f.DataType == null || [1, 16].includes(Number(f.DataType))));
  const inputClass = `w-full border p-2 text-xs ${theme.inputBox}`;
  const renderInput = (name: 'TableNameInput' | 'JsonArrayInput', label: string, fallback: string) => {
    const binding = cfg[name] ?? { Source: fallback };
    const set = (value: any) => patch({ [name]: { ...binding, ...value } });
    return <div className="flex flex-col gap-2">
      <label>{label} source
        <select aria-label={`${label} source`} className={inputClass} value={binding.Source}
          onChange={e => set({ Source: e.target.value, Value: undefined, FieldId: undefined })}>
          <option value="constant">Constant</option><option value="field">Form field</option><option value="iterationKey">Current iteration KEY</option>
        </select>
      </label>
      {binding.Source === 'constant' && <label>{label}
        {name === 'JsonArrayInput' ? <textarea aria-label={label} className={inputClass} rows={5} value={binding.Value ?? ''} onChange={e => set({ Value: e.target.value })} />
          : <input aria-label={label} className={inputClass} placeholder="dbo.TableName" value={binding.Value ?? ''} onChange={e => set({ Value: e.target.value })} />}
      </label>}
      {binding.Source === 'field' && <label>{label} field
        <select aria-label={`${label} field`} className={inputClass} value={binding.FieldId ?? ''} onChange={e => set({ FieldId: e.target.value ? Number(e.target.value) : null })}>
          <option value="">Select field</option>{fields.map(f => <option key={f.Id} value={f.Id}>{f.ShortDisplay || f.DisplayName || f.DataBaseFieldName || f.Display} ({f.Id})</option>)}
        </select>
      </label>}
    </div>;
  };
  return <div className="flex flex-col gap-4 text-xs">
    <p>Generate an insert/update SQL script using the target table's primary key and column types. Save the output field to keep the script; use Execute SQL to run it.</p>
    {renderInput('TableNameInput', 'Table name', 'constant')}
    {renderInput('JsonArrayInput', 'JSON array', 'field')}
    <label>SQL output field
      <select aria-label="SQL output field" className={inputClass} value={cfg.ResultFieldId ?? ''} onChange={e => patch({ ResultFieldId: e.target.value ? Number(e.target.value) : null })}>
        <option value="">Select long text field</option>{textFields.map(f => <option key={f.Id} value={f.Id}>{f.ShortDisplay || f.DisplayName || f.DataBaseFieldName || f.Display} ({f.Id})</option>)}
      </select>
    </label>
  </div>;
}
