import React from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';

/**
 * EmAppCommandLoggingPreference was removed from AppActionAttributeDto;
 * only IsLogCommandStartEnd / IsLogErrorDetails persist. Derive the dropdown from those flags.
 */
function resolveLoggingPreference(attr: any, commandLoggingPrefEnum: any): number {
  const logDetails = Number(commandLoggingPrefEnum?.LogResultDetails ?? 1);
  const statusOnly = Number(commandLoggingPrefEnum?.LogResultStatusOnly ?? 2);
  const doNotLog = Number(commandLoggingPrefEnum?.DoNotLog ?? 3);
  if (!attr) return doNotLog;
  if (attr.IsLogErrorDetails) return logDetails;
  if (attr.IsLogCommandStartEnd) return statusOnly;
  return doNotLog;
}

export function CommandStatusLog(props: {
  action: any;
  commandLoggingPrefEnum: any;
  onMarkChange: () => void;
}) {
  const { theme } = useTheme();
  const { action, commandLoggingPrefEnum, onMarkChange } = props;

  const logDetails = Number(commandLoggingPrefEnum?.LogResultDetails ?? 1);
  const statusOnly = Number(commandLoggingPrefEnum?.LogResultStatusOnly ?? 2);
  const doNotLog = Number(commandLoggingPrefEnum?.DoNotLog ?? 3);
  const currentPref = resolveLoggingPreference(action?.ActionAttribute, commandLoggingPrefEnum);
  const isDoNotLog = currentPref === doNotLog;

  return (
    <>
      <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
        <label className={`text-xs ${theme.label}`}>Log Status</label>
        <select
          className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
          value={String(currentPref)}
          onChange={(e) => {
            action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
            const v = Number(e.target.value);
            if (v === doNotLog) {
              action.ActionAttribute.IsLogCommandStartEnd = false;
              action.ActionAttribute.IsLogErrorDetails = false;
            } else if (v === statusOnly) {
              action.ActionAttribute.IsLogCommandStartEnd = true;
              action.ActionAttribute.IsLogErrorDetails = false;
            } else {
              // Log Result Details
              action.ActionAttribute.IsLogCommandStartEnd = true;
              action.ActionAttribute.IsLogErrorDetails = true;
            }
            onMarkChange();
          }}
          title="Console log status preference"
        >
          <option value={String(logDetails)}>Log Result Details</option>
          <option value={String(statusOnly)}>Log Result Status Only</option>
          <option value={String(doNotLog)}>Do Not Log</option>
        </select>
      </div>

      <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
        <label className={`text-xs ${theme.label}`}>Log Operation Start &amp; End</label>
        <label className="flex items-center gap-2 text-xs">
          <input
            type="checkbox"
            disabled={isDoNotLog}
            checked={!!action.ActionAttribute?.IsLogCommandStartEnd}
            onChange={(e) => {
              action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
              action.ActionAttribute.IsLogCommandStartEnd = e.target.checked;
              if (!e.target.checked) {
                action.ActionAttribute.IsLogErrorDetails = false;
              }
              onMarkChange();
            }}
          />
          <span className={theme.label}>Enable</span>
        </label>
      </div>

      <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
        <label className={`text-xs ${theme.label}`}>Log Operation Info &amp; Error Details</label>
        <label className="flex items-center gap-2 text-xs">
          <input
            type="checkbox"
            disabled={isDoNotLog}
            checked={!!action.ActionAttribute?.IsLogErrorDetails}
            onChange={(e) => {
              action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
              action.ActionAttribute.IsLogErrorDetails = e.target.checked;
              if (e.target.checked) {
                action.ActionAttribute.IsLogCommandStartEnd = true;
              }
              onMarkChange();
            }}
          />
          <span className={theme.label}>Enable</span>
        </label>
      </div>
    </>
  );
}
