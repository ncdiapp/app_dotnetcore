import React, { useMemo } from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';

function resolveRootPrimaryKeyFieldId(hierarchy: any): number | null {
  const rootUnit = hierarchy?.AppTransactionUnitList?.[0];
  if (!rootUnit) return null;
  const pkNames: string[] = Array.isArray(rootUnit.PrimaryKeyDbfieldList)
    ? rootUnit.PrimaryKeyDbfieldList.map((x: any) => String(x || '')).filter(Boolean)
    : [];
  const fields: any[] = Array.isArray(rootUnit.AppTransactionFieldList) ? rootUnit.AppTransactionFieldList : [];
  if (pkNames.length > 0) {
    const match = fields.find((f) =>
      pkNames.some((pk) => String(f?.DataBaseFieldName || '').toLowerCase() === pk.toLowerCase()),
    );
    if (match?.Id != null) return Number(match.Id);
  }
  const flagged = fields.find((f) => f?.IsPrimaryKey === true || f?.IsPartOfPrimaryKey === true);
  return flagged?.Id != null ? Number(flagged.Id) : null;
}

/** Shown when the parent task is an Iteration Main Loop — maps loop KEY onto a Level-1 field. */
export function IterationChildMappingSection(props: {
  hierarchy: any;
  action: any;
  rootLevelTransFieldLookUpList: any[];
  onMarkChange: () => void;
}) {
  const { theme } = useTheme();
  const { hierarchy, action, rootLevelTransFieldLookUpList, onMarkChange } = props;

  const rootPkFieldId = useMemo(() => resolveRootPrimaryKeyFieldId(hierarchy), [hierarchy]);

  const fieldOptions = useMemo(() => {
    const list = Array.isArray(rootLevelTransFieldLookUpList) ? rootLevelTransFieldLookUpList : [];
    return list.map((f: any) => ({
      Id: Number(f.Id),
      Display: String(f.ShortDisplay || f.Display || f.Id),
    }));
  }, [rootLevelTransFieldLookUpList]);

  if (!action) return null;

  const selectedId =
    action.ActionAttribute?.BatchLoopKeyMapToTransFieldId != null
      ? Number(action.ActionAttribute.BatchLoopKeyMapToTransFieldId)
      : rootPkFieldId;

  return (
    <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-start gap-2 py-1">
      <label className={`text-xs ${theme.label} pt-1.5`}>Loop Key Map To Data Model Field</label>
      <div className="flex flex-col gap-1 min-w-0">
        <select
          className={`w-full max-w-xl min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
          value={selectedId != null ? String(selectedId) : ''}
          onChange={(e) => {
            action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
            const v = e.target.value;
            action.ActionAttribute.BatchLoopKeyMapToTransFieldId = v ? Number(v) : null;
            onMarkChange();
          }}
          title="Map Iteration loop KEY to a Level-1 field on this task's data model"
        >
          {fieldOptions.length === 0 ? <option value="">(No Level-1 fields)</option> : null}
          {fieldOptions.map((f) => (
            <option key={String(f.Id)} value={String(f.Id)}>
              {f.Display}
              {rootPkFieldId != null && f.Id === rootPkFieldId ? ' (Root Primary Key)' : ''}
            </option>
          ))}
        </select>
        <div className={`flex items-start gap-1.5 pl-2 text-[11px] ${theme.label}`}>
          <i className="fa-solid fa-circle-question mt-0.5 flex-shrink-0 opacity-40" aria-hidden />
          <span className="whitespace-pre-line">
            {`Map to Root Primary Key (RID): Load existing form data by RID = LoopKey .
Map to Other Field: Open as new form and assign LoopKey to that field.`}
          </span>
        </div>
      </div>
    </div>
  );
}
