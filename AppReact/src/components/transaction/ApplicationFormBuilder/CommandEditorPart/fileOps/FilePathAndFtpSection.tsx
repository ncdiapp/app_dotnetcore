import React, { useMemo, useState } from 'react';
import { useTheme } from '../../../../../redux/hooks/useTheme';

function isLikelyFtpPath(path: string) {
  const p = (path || '').trim().toLowerCase();
  return p.startsWith('ftp://') || p.startsWith('ftps://');
}

export function FilePathAndFtpSection(props: {
  label: string;
  action: any;
  filePathProp: 'FilePath';
  onMarkChange: () => void;
  helpLines?: string[];
  /** Longer how-to text; shown via ? next to the label (toggle). */
  labelHelp?: string;
}) {
  const { theme } = useTheme();
  const { label, action, filePathProp, onMarkChange, helpLines, labelHelp } = props;
  const [helpOpen, setHelpOpen] = useState(false);

  const filePathValue = String(action?.ActionAttribute?.[filePathProp] ?? '');
  const showFtpLogin = useMemo(() => isLikelyFtpPath(filePathValue), [filePathValue]);

  return (
    <>
      <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-start gap-2 py-1">
        <div className="flex items-start gap-1.5 pt-1.5">
          <label className={`text-xs ${theme.label}`}>{label}</label>
          {labelHelp ? (
            <button
              type="button"
              onClick={() => setHelpOpen((v) => !v)}
              className={`w-5 h-5 inline-flex items-center justify-center rounded-full text-[10px] flex-shrink-0 ${theme.button_default}`}
              title="How this folder is used"
              aria-label="How this folder is used"
              aria-expanded={helpOpen}
            >
              <i className="fa-solid fa-circle-question" aria-hidden />
            </button>
          ) : null}
        </div>
        <div className="flex flex-col gap-1">
          <input
            type="text"
            className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
            value={filePathValue}
            onChange={(e) => {
              action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
              action.ActionAttribute[filePathProp] = e.target.value;
              onMarkChange();
            }}
          />
          {helpLines?.length ? (
            <div className={`text-[11px] ${theme.label} opacity-80 leading-4`}>
              {helpLines.map((l) => (
                <div key={l}>{l}</div>
              ))}
            </div>
          ) : null}
          {labelHelp && helpOpen ? (
            <div
              className={`text-[11px] ${theme.label} leading-4 whitespace-pre-line border border-dashed rounded-[4px] px-2 py-1.5 max-w-xl`}
            >
              {labelHelp}
            </div>
          ) : null}
        </div>
      </div>

      {showFtpLogin ? (
        <>
          <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
            <label className={`text-xs ${theme.label}`}>Ftp User Name</label>
            <input
              type="text"
              className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
              value={action?.ActionAttribute?.FtpUserName ?? ''}
              onChange={(e) => {
                action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                action.ActionAttribute.FtpUserName = e.target.value;
                onMarkChange();
              }}
            />
          </div>
          <div className="grid grid-cols-[minmax(7rem,14rem)_minmax(0,1fr)] items-center gap-2 py-1">
            <label className={`text-xs ${theme.label}`}>Ftp Password</label>
            <input
              type="text"
              className={`w-full max-w-72 min-w-0 h-7 px-2 text-xs border ${theme.inputBox} focus:outline-none`}
              value={action?.ActionAttribute?.FtpPassword ?? ''}
              onChange={(e) => {
                action.ActionAttribute = action.ActionAttribute || { ChildActionList: [] };
                action.ActionAttribute.FtpPassword = e.target.value;
                onMarkChange();
              }}
            />
          </div>
        </>
      ) : null}
    </>
  );
}

