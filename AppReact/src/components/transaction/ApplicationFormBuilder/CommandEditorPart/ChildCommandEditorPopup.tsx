import React, { useEffect, useRef, useState } from 'react';
import { useTheme } from '../../../../redux/hooks/useTheme';
import { EmbeddedLinkedPopupFrame } from '../../../formMgt/EmbeddedLinkedPopupFrame';
import { CommandEditor } from '../CommandEditor';
import { cloneCommand, copyCommandInPlace } from '../commandEditCache';

type OperationTypeOption = { Id: any; Display: string };

function runCommandAutoSave(cmd: any): Promise<boolean> {
  return new Promise((resolve) => {
    if (!cmd || typeof cmd.autoSaveFunc !== 'function') {
      resolve(true);
      return;
    }
    let settled = false;
    const finish = (ok: boolean) => {
      if (settled) return;
      settled = true;
      resolve(ok);
    };
    try {
      const ret = cmd.autoSaveFunc(() => finish(true));
      if (ret != null && typeof ret.then === 'function') {
        void Promise.resolve(ret).then(
          (ok) => finish(ok !== false),
          () => finish(false),
        );
      }
    } catch {
      finish(false);
    }
  });
}

export function ChildCommandEditorPopup(props: {
  commandId: number;
  hierarchy: any;
  applicationId: string | null;
  transactionId: number | null;
  operationTypeOptions: OperationTypeOption[];
  rootLevelTransFieldLookUpList: any[];
  rootLevelConditionTransFieldLookUpList: any[];
  rootLevelSwitchConditionTransFieldLookUpList: any[];
  transactionFieldLookUpList: any[];
  rootLevelAllFieldLookUpList: any[];
  onClose: () => void;
  onApplied: (updatedCommand: any) => void;
  /** Keep left-list edit cache in sync so selecting this command later does not restore a stale draft. */
  onStashAppliedCommand?: (command: any) => void;
  /** True when the parent composition is an Iteration Main Loop task. */
  parentIsIterationMainLoop?: boolean;
}) {
  const { theme } = useTheme();
  const {
    commandId,
    hierarchy,
    applicationId,
    transactionId,
    operationTypeOptions,
    rootLevelTransFieldLookUpList,
    rootLevelConditionTransFieldLookUpList,
    rootLevelSwitchConditionTransFieldLookUpList,
    transactionFieldLookUpList,
    rootLevelAllFieldLookUpList,
    onClose,
    onApplied,
    onStashAppliedCommand,
    parentIsIterationMainLoop = false,
  } = props;

  const originalRef = useRef<any>(null);
  const [draft, setDraft] = useState<any>(null);
  const [, setEditTick] = useState(0);
  const [applying, setApplying] = useState(false);

  useEffect(() => {
    const list = hierarchy?.CommandActionList || [];
    const original = list.find((c: any) => Number(c?.Id) === Number(commandId));
    originalRef.current = original ?? null;
    setDraft(original ? cloneCommand(original) : null);
  }, [commandId, hierarchy]);

  const handleApply = async () => {
    const original = originalRef.current;
    if (!original || !draft || applying) return;
    setApplying(true);
    try {
      // Call API (and similar) keep mapping edits in the embedded editor until autoSaveFunc runs.
      // Without this, Apply + Save Commands persist DataTransferSettingId but lose field mappings.
      const ok = await runCommandAutoSave(draft);
      if (!ok) return;
      copyCommandInPlace(original, draft);
      onStashAppliedCommand?.(original);
      onApplied(original);
      onClose();
    } finally {
      setApplying(false);
    }
  };

  if (!draft) return null;

  return (
    <EmbeddedLinkedPopupFrame
      zIndex={10070}
      title="Edit Operation"
      frameInstanceKey={commandId}
      defaultWidth="1200px"
      defaultHeight="90vh"
      fullscreenPosition="afterTrailing"
      toolbarTrailing={
        <button
          type="button"
          className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
          onClick={() => void handleApply()}
          disabled={applying}
        >
          {applying ? 'Applying…' : 'Apply'}
        </button>
      }
      toolbarTrailingEnd={
        <button
          type="button"
          className={`w-8 h-8 flex items-center justify-center rounded-[4px] ${theme.button_default}`}
          onClick={onClose}
          aria-label="Close"
          title="Close"
        >
          <i className="fa-solid fa-xmark" aria-hidden />
        </button>
      }
    >
      <div className="h-full w-full min-h-0 overflow-hidden">
        <CommandEditor
          embeddedPopup
          transactionId={transactionId}
          applicationId={applicationId}
          hierarchy={hierarchy}
          currentEditAction={draft}
          operationTypeOptions={operationTypeOptions}
          rootLevelTransFieldLookUpList={rootLevelTransFieldLookUpList}
          rootLevelConditionTransFieldLookUpList={rootLevelConditionTransFieldLookUpList}
          rootLevelSwitchConditionTransFieldLookUpList={rootLevelSwitchConditionTransFieldLookUpList}
          transactionFieldLookUpList={transactionFieldLookUpList}
          rootLevelAllFieldLookUpList={rootLevelAllFieldLookUpList}
          parentIsIterationMainLoop={parentIsIterationMainLoop}
          onMarkChange={() => setEditTick((t) => t + 1)}
          onRefreshGridCell={() => void 0}
          onFlowOrderChanged={() => void 0}
        />
      </div>
    </EmbeddedLinkedPopupFrame>
  );
}
