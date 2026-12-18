/**
 * Workflow Execution Monitor – migrated from Angular workflowExecutionMonitorCtrl + WorkflowExecutionMonitor.cshtml.
 * Route: workflow-execution-monitor/:param (param JSON: { id: workflowTransactionId, param1: rootPrimaryKeyValue })
 * Or embedded in FormMainMenus popup via embedded prop.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import { useDispatch } from 'react-redux';
import { FlexGrid, FlexGridColumn, FlexGridCellTemplate } from '@mescius/wijmo.react.grid';
import { FlexGridFilter } from '@mescius/wijmo.react.grid.filter';
import { CollectionView, SortDescription } from '@mescius/wijmo';
import { CellRange } from '@mescius/wijmo.grid';
import '@mescius/wijmo.styles/wijmo.css';
import { useTheme } from '../../redux/hooks/useTheme';
import { useErrorMessage } from '../../redux/hooks/useErrorMessage';
import { setIsBusy, setIsNotBusy } from '../../redux/features/ui/feedback/busyLoaderSlice';
import { appTransactionService } from '../../webapi/apptransactionsvc';
import { EmbeddedLinkedPopupFrame } from '../formMgt/EmbeddedLinkedPopupFrame';
export type WorkflowExecutionMonitorEmbeddedProps = {
  workflowTransactionId: number;
  rootPrimaryKeyValue: string | number;
  /** Start Run opens the monitor before the batch row exists. Keep reading until the run finishes. */
  watchUntilComplete?: boolean;
};

function isWorkflowRunFinished(runtime: any): boolean {
  const status = String(runtime?.WorkflowProgressStatus || '');
  return status === 'Completed' || status === 'StoppedWithError' || status === 'ForceAbortedByUser';
}

export type WorkflowExecutionMonitorProps = {
  embedded?: WorkflowExecutionMonitorEmbeddedProps;
};

function parseRouteParam(raw: string | undefined): Record<string, any> | null {
  if (!raw) return null;
  try {
    return JSON.parse(decodeURIComponent(raw));
  } catch {
    try {
      return JSON.parse(raw);
    } catch {
      return null;
    }
  }
}

function formatDateTime(value: unknown): string {
  if (value == null || value === '') return '';
  if (value instanceof Date) return value.toLocaleString();
  return String(value);
}

function formatRuntimeFieldValue(value: unknown): string {
  if (value == null) return '';
  if (value instanceof Date) return value.toLocaleString();
  if (typeof value === 'object') {
    try {
      return JSON.stringify(value);
    } catch {
      return String(value);
    }
  }
  return String(value);
}

function buildParameterRows(transactionFields: any[] | undefined, runtime: any): any[] {
  const dict = runtime?.DictOneToOneFields || {};
  const fieldList = Array.isArray(transactionFields) ? transactionFields : [];
  const source =
    fieldList.length > 0
      ? fieldList
      : Object.keys(dict).map((key) => ({
          DisplayName: key,
          DataBaseFieldName: key,
        }));
  return source.map((field) => {
    const dbName = field?.DataBaseFieldName ?? field?.DisplayName ?? '';
    return {
      ...field,
      RuntimeValue: formatRuntimeFieldValue(dbName ? dict[dbName] : ''),
    };
  });
}

export default function WorkflowExecutionMonitor({ embedded }: WorkflowExecutionMonitorProps) {
  const { theme } = useTheme();
  const dispatch = useDispatch();
  const { showError, showValidationMessages } = useErrorMessage();
  const { param } = useParams<{ param?: string }>();
  const parsed = parseRouteParam(param);

  const workflowTransactionId = embedded?.workflowTransactionId ?? Number(parsed?.id ?? 0);
  const rootPrimaryKeyValue = embedded?.rootPrimaryKeyValue ?? parsed?.param1 ?? null;

  const [workflowRuntimeData, setWorkflowRuntimeData] = useState<any>(null);
  const [transactionName, setTransactionName] = useState('');
  const [parameterCV, setParameterCV] = useState<CollectionView>(() => new CollectionView<any>([]));
  const [commandNodeTreeCV, setCommandNodeTreeCV] = useState<CollectionView>(() => new CollectionView<any>([]));
  const [transactionNameById, setTransactionNameById] = useState<Record<number, string>>({});
  const [commandLogs, setCommandLogs] = useState<any[]>([]);
  const [isCommandLogGridOpen, setIsCommandLogGridOpen] = useState(false);
  const [commandLogRecordLimit, setCommandLogRecordLimit] = useState(100);
  const [transactionFields, setTransactionFields] = useState<any[]>([]);

  const commandGridRef = useRef<any>(null);
  const parameterGridRef = useRef<any>(null);
  const executingNodeLogicIdRef = useRef<string | null>(null);
  const runtimeFieldsRef = useRef<Record<string, unknown>>({});
  const commandLogRecordLimitRef = useRef(100);
  const skipCommandLogLimitEffectRef = useRef(true);
  commandLogRecordLimitRef.current = commandLogRecordLimit;

  /** Left (Workflow Tasks) width; null = proportional ~60% until the user drags. */
  const TASKS_PANEL_DEFAULT_PERCENT = 60;
  const TASKS_PANEL_MIN = 280;
  const PARAMS_PANEL_MIN = 260;
  const [tasksPanelWidthPx, setTasksPanelWidthPx] = useState<number | null>(null);
  const tasksSplitRef = useRef<HTMLDivElement | null>(null);
  const tasksResizeDragRef = useRef(false);

  /** Command log height; drag the horizontal border above the log. */
  const LOG_PANEL_DEFAULT = 144;
  const LOG_PANEL_MIN = 80;
  const LOG_PANEL_MAX = 480;
  const [logPanelHeightPx, setLogPanelHeightPx] = useState(LOG_PANEL_DEFAULT);
  const mainBodyRef = useRef<HTMLDivElement | null>(null);
  const logResizeDragRef = useRef(false);

  const commandLogGridCV = useMemo(() => {
    const cv = new CollectionView<any>(Array.isArray(commandLogs) ? commandLogs : []);
    // Stable order for same-second rows (API Request → Payload → Response).
    cv.sortDescriptions.clear();
    cv.sortDescriptions.push(new SortDescription('LogDate', true));
    cv.sortDescriptions.push(new SortDescription('TrackId', true));
    return cv;
  }, [commandLogs]);

  const getCommandDataModelDisplay = useCallback(
    (externalTransactionId: number | null | undefined) => {
      if (externalTransactionId != null) {
        return transactionNameById[Number(externalTransactionId)] ?? String(externalTransactionId);
      }
      return transactionName;
    },
    [transactionName, transactionNameById],
  );

  const applyParameterGrid = useCallback((fields: any[], runtime: any) => {
    const rows = buildParameterRows(fields, runtime);
    runtimeFieldsRef.current = (runtime?.DictOneToOneFields || {}) as Record<string, unknown>;
    setParameterCV(new CollectionView(rows));
    setTimeout(() => {
      const grid = parameterGridRef.current?.control ?? parameterGridRef.current;
      grid?.invalidate?.();
      grid?.refresh?.();
    }, 0);
  }, []);

  const selectExecutingTreeNode = useCallback((executingNodeLogicId: string | null) => {
    executingNodeLogicIdRef.current = executingNodeLogicId;
    if (!executingNodeLogicId) return;
    const grid = commandGridRef.current?.control ?? commandGridRef.current;
    if (!grid?.rows?.length) return;
    for (let i = 0; i < grid.rows.length; i++) {
      const rowItem = grid.rows[i]?.dataItem;
      if (rowItem?.TreeNodeLogicId === executingNodeLogicId) {
        grid.select(new CellRange(i, 0, i, 0), false);
        grid.invalidate();
        break;
      }
    }
  }, []);

  const fetchCommandLogs = useCallback(async (batchNumber: string | number | null | undefined) => {
    if (!batchNumber) {
      setCommandLogs([]);
      return;
    }
    try {
      const logs = await appTransactionService.getWorkflowCommandLogs(
        String(batchNumber),
        commandLogRecordLimitRef.current,
      );
      setCommandLogs(Array.isArray(logs) ? logs : []);
    } catch {
      setCommandLogs([]);
    }
  }, []);

  const reloadCommandLogs = useCallback(async () => {
    const batchNumber = workflowRuntimeData?.BatchNumber;
    if (!batchNumber) return;
    dispatch(setIsBusy());
    try {
      await fetchCommandLogs(batchNumber);
    } finally {
      dispatch(setIsNotBusy());
    }
  }, [dispatch, fetchCommandLogs, workflowRuntimeData?.BatchNumber]);

  const loadHierarchyAndRuntime = useCallback(async () => {
    if (!workflowTransactionId || rootPrimaryKeyValue == null || String(rootPrimaryKeyValue).trim() === '') {
      return;
    }
    dispatch(setIsBusy());
    try {
      const hierarchy = await appTransactionService.getOneHierarchyTransaction(
        String(workflowTransactionId), false, '', '', '', false, '',
      );
      let runtime: any = null;
      try {
        runtime = await appTransactionService.getWorkflowAutomationRuntimeProgressData(
          workflowTransactionId,
          rootPrimaryKeyValue,
        );
      } catch (progressError: any) {
        showError(progressError?.message || 'Failed to load workflow execution progress');
      }

      const unit = hierarchy?.AppTransactionUnitList?.[0];
      const fields = [...(unit?.AppTransactionFieldList || [])].sort(
        (a, b) => (a?.SortOrder ?? 0) - (b?.SortOrder ?? 0),
      );

      if (hierarchy) {
        setTransactionName(hierarchy.TransactionName || '');
        setTransactionFields(fields);
      }

      if (runtime) {
        setWorkflowRuntimeData(runtime);
        const tree = runtime.WorkflowCommandNodeTree || [];
        setCommandNodeTreeCV(new CollectionView(tree));
        applyParameterGrid(fields, runtime);
        setTimeout(() => selectExecutingTreeNode(runtime.ExecutingNodeLogicId ?? null), 0);
        if (runtime.BatchNumber) {
          await fetchCommandLogs(runtime.BatchNumber);
        } else {
          setCommandLogs([]);
        }
      } else if (fields.length > 0) {
        applyParameterGrid(fields, null);
      }
    } catch (e: any) {
      showError(e?.message || 'Failed to load workflow execution monitor');
    } finally {
      dispatch(setIsNotBusy());
    }
  }, [
    dispatch,
    rootPrimaryKeyValue,
    applyParameterGrid,
    fetchCommandLogs,
    selectExecutingTreeNode,
    showError,
    workflowTransactionId,
  ]);

  useEffect(() => {
    void loadHierarchyAndRuntime();
  }, [loadHierarchyAndRuntime]);

  useEffect(() => {
    void appTransactionService.retrieveAllAppTransactions(null, null, true).then((list) => {
      const map: Record<number, string> = {};
      (list || []).forEach((t: any) => {
        if (t?.Id != null) map[Number(t.Id)] = t.TransactionName || String(t.Id);
      });
      setTransactionNameById(map);
    });
  }, []);

  const refresh = useCallback(async (quiet = false) => {
    if (!workflowTransactionId || rootPrimaryKeyValue == null) return;
    if (!quiet) dispatch(setIsBusy());
    try {
      const runtime = await appTransactionService.getWorkflowAutomationRuntimeProgressData(
        workflowTransactionId,
        rootPrimaryKeyValue,
      );
      if (runtime) {
        setWorkflowRuntimeData(runtime);
        const tree = runtime.WorkflowCommandNodeTree || [];
        setCommandNodeTreeCV(new CollectionView(tree));
        applyParameterGrid(transactionFields, runtime);
        setTimeout(() => selectExecutingTreeNode(runtime.ExecutingNodeLogicId ?? null), 0);
        if (runtime.BatchNumber) {
          await fetchCommandLogs(runtime.BatchNumber);
        } else {
          setCommandLogs([]);
        }
      }
      return runtime;
    } catch (e: any) {
      if (!quiet) showError(e?.message || 'Failed to refresh workflow execution');
    } finally {
      if (!quiet) dispatch(setIsNotBusy());
    }
  }, [
    applyParameterGrid,
    dispatch,
    fetchCommandLogs,
    rootPrimaryKeyValue,
    selectExecutingTreeNode,
    showError,
    transactionFields,
    workflowTransactionId,
  ]);

  // Reload logs when the user changes Records Limit (same pattern as TableDataPreview).
  useEffect(() => {
    if (skipCommandLogLimitEffectRef.current) {
      skipCommandLogLimitEffectRef.current = false;
      return;
    }
    if (!workflowRuntimeData?.BatchNumber) return;
    void fetchCommandLogs(workflowRuntimeData.BatchNumber);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- only reload when limit changes
  }, [commandLogRecordLimit]);

  const runFinished = isWorkflowRunFinished(workflowRuntimeData);
  const watchUntilComplete = embedded?.watchUntilComplete === true;
  const autoUpdate = !runFinished && (watchUntilComplete || !!workflowRuntimeData?.BatchNumber);

  useEffect(() => {
    if (!autoUpdate) return;
    const timer = window.setInterval(() => { void refresh(true); }, 2000);
    return () => window.clearInterval(timer);
  }, [autoUpdate, refresh]);

  const forceStopWorkflow = useCallback(async () => {
    const batchNumber = workflowRuntimeData?.BatchNumber;
    if (!batchNumber || workflowRuntimeData?.EndTime) return;
    const confirmed = window.confirm(
      'Do you want to force abort the workflow execution?\nClick OK to confirm abort.',
    );
    if (!confirmed) return;
    dispatch(setIsBusy());
    try {
      const data = await appTransactionService.forceStopWorkflowByBatchNumber(
        String(batchNumber),
        rootPrimaryKeyValue ?? '',
      );
      if (data?.ValidationResult) showValidationMessages(data.ValidationResult);
      if (data?.IsSuccessful) {
        setTimeout(() => void refresh(), 3000);
      }
    } catch (e: any) {
      showError(e?.message || 'Failed to force stop workflow');
    } finally {
      dispatch(setIsNotBusy());
    }
  }, [
    dispatch,
    refresh,
    rootPrimaryKeyValue,
    showError,
    showValidationMessages,
    workflowRuntimeData?.BatchNumber,
    workflowRuntimeData?.EndTime,
  ]);

  useEffect(() => {
    const onMove = (e: MouseEvent) => {
      if (!tasksResizeDragRef.current || !tasksSplitRef.current) return;
      const rect = tasksSplitRef.current.getBoundingClientRect();
      const next = e.clientX - rect.left;
      const maxWidth = Math.max(TASKS_PANEL_MIN, rect.width - 8 - PARAMS_PANEL_MIN);
      setTasksPanelWidthPx(Math.min(Math.max(next, TASKS_PANEL_MIN), maxWidth));
    };
    const onUp = () => {
      if (!tasksResizeDragRef.current) return;
      tasksResizeDragRef.current = false;
      document.body.style.cursor = '';
      document.body.style.userSelect = '';
      // Wijmo grids need a refresh after container size changes.
      setTimeout(() => {
        const cmd = commandGridRef.current?.control ?? commandGridRef.current;
        const param = parameterGridRef.current?.control ?? parameterGridRef.current;
        cmd?.invalidate?.();
        cmd?.refresh?.();
        param?.invalidate?.();
        param?.refresh?.();
      }, 0);
    };
    document.addEventListener('mousemove', onMove);
    document.addEventListener('mouseup', onUp);
    return () => {
      document.removeEventListener('mousemove', onMove);
      document.removeEventListener('mouseup', onUp);
    };
  }, []);

  useEffect(() => {
    const onMove = (e: MouseEvent) => {
      if (!logResizeDragRef.current || !mainBodyRef.current) return;
      const rect = mainBodyRef.current.getBoundingClientRect();
      const next = rect.bottom - e.clientY;
      const maxH = Math.max(LOG_PANEL_MIN, Math.min(LOG_PANEL_MAX, rect.height - 160));
      setLogPanelHeightPx(Math.min(Math.max(next, LOG_PANEL_MIN), maxH));
    };
    const onUp = () => {
      if (!logResizeDragRef.current) return;
      logResizeDragRef.current = false;
      document.body.style.cursor = '';
      document.body.style.userSelect = '';
      setTimeout(() => {
        const cmd = commandGridRef.current?.control ?? commandGridRef.current;
        const param = parameterGridRef.current?.control ?? parameterGridRef.current;
        cmd?.invalidate?.();
        cmd?.refresh?.();
        param?.invalidate?.();
        param?.refresh?.();
      }, 0);
    };
    document.addEventListener('mousemove', onMove);
    document.addEventListener('mouseup', onUp);
    return () => {
      document.removeEventListener('mousemove', onMove);
      document.removeEventListener('mouseup', onUp);
    };
  }, []);

  runtimeFieldsRef.current = (workflowRuntimeData?.DictOneToOneFields || {}) as Record<string, unknown>;
  const executingNodeLogicId = workflowRuntimeData?.ExecutingNodeLogicId ?? null;
  const showForceAbort =
    !!workflowRuntimeData?.BatchNumber &&
    !workflowRuntimeData?.EndTime &&
    workflowRuntimeData?.WorkflowProgressStatus === 'Started';

  if (!workflowTransactionId || rootPrimaryKeyValue == null) {
    return (
      <div className={`w-full h-full flex items-center justify-center p-4 ${theme.mainContentSection}`}>
        <p className={`text-sm ${theme.label}`}>Missing workflow transaction or record id.</p>
      </div>
    );
  }

  return (
    <div className={`w-full h-full flex flex-col overflow-hidden ${theme.mainContentSection}`}>
      <div className={`flex items-center justify-between flex-wrap gap-2 px-3 py-2 border-b ${theme.mainContentSection}`}>
        <div className={`flex flex-wrap items-center gap-3 text-sm ${theme.title}`}>
          <span className="font-semibold">Workflow Execution Monitor</span>
          <span className={`flex items-center gap-1 text-xs ${theme.label}`}>
            <span>Status</span>
            <input
              className={`w-28 h-7 px-2 text-xs border ${theme.inputBox}`}
              value={workflowRuntimeData?.WorkflowProgressStatus ?? ''}
              readOnly
              disabled
            />
          </span>
          <span className={`flex items-center gap-1 text-xs ${theme.label}`}>
            <span>Start Time</span>
            <input
              className={`w-40 h-7 px-2 text-xs border ${theme.inputBox}`}
              value={formatDateTime(workflowRuntimeData?.StartTime)}
              readOnly
              disabled
            />
          </span>
          <span className={`flex items-center gap-1 text-xs ${theme.label}`}>
            <span>End Time</span>
            <input
              className={`w-40 h-7 px-2 text-xs border ${theme.inputBox}`}
              value={formatDateTime(workflowRuntimeData?.EndTime)}
              readOnly
              disabled
            />
          </span>
        </div>
        <div className="flex items-center gap-2">
          {showForceAbort ? (
            <button
              type="button"
              className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
              onClick={() => void forceStopWorkflow()}
            >
              <i className="fa-solid fa-circle-stop mr-1" aria-hidden />
              Force Abort
            </button>
          ) : null}
          {autoUpdate ? (
            <span className={`text-xs ${theme.label}`}>Updating…</span>
          ) : null}
          <button
            type="button"
            className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
            onClick={() => void refresh()}
          >
            <i className="fa-solid fa-rotate mr-1" aria-hidden />
            Refresh
          </button>
        </div>
      </div>

      <div ref={mainBodyRef} className="w-full h-1 flex-auto flex flex-col overflow-hidden min-h-0 min-w-0">
        <div
          ref={tasksSplitRef}
          className="w-full h-1 flex-auto flex gap-0 px-2 pt-2 overflow-hidden min-h-0 min-w-0"
        >
          <div
            className={`min-h-0 h-full flex flex-col border rounded overflow-hidden ${theme.mainContentSection}`}
            style={
              tasksPanelWidthPx != null
                ? { width: tasksPanelWidthPx, minWidth: TASKS_PANEL_MIN, flex: '0 0 auto' }
                : { width: `${TASKS_PANEL_DEFAULT_PERCENT}%`, minWidth: TASKS_PANEL_MIN, flex: '0 0 auto' }
            }
          >
            <div className={`px-2 py-1.5 text-sm font-semibold border-b shrink-0 ${theme.title}`}>Workflow Tasks</div>
            <div className="h-1 w-full flex-auto min-h-0 pl-5 overflow-hidden">
              <FlexGrid
                ref={commandGridRef}
                itemsSource={commandNodeTreeCV}
                childItemsPath="WorkflowChildTreeNodes"
                headersVisibility="Column"
                selectionMode="Row"
                allowSorting={false}
                className="h-full w-full"
                style={{ height: '100%', width: '100%' }}
              >
                <FlexGridFilter />
                <FlexGridCellTemplate
                  cellType="RowHeader"
                  template={(cell: any) => {
                    const item = cell.item;
                    if (item?.TreeNodeLogicId !== executingNodeLogicId) return null;
                    return (
                      <div className="w-full h-full flex items-center justify-center px-1">
                        <i className="fa-solid fa-arrow-right text-[#555]" aria-hidden />
                      </div>
                    );
                  }}
                />
                <FlexGridColumn binding="DisplayName" header="Name" width={300} isReadOnly={true} />
                <FlexGridColumn header="Data Model" width={150} isReadOnly={true}>
                  <FlexGridCellTemplate
                    cellType="Cell"
                    template={(cell: any) => (
                      <span>{getCommandDataModelDisplay(cell.item?.ExternalTransactionId)}</span>
                    )}
                  />
                </FlexGridColumn>
                <FlexGridColumn binding="ProgressStatus" header="Progress Status" width={150} isReadOnly={true} />
                <FlexGridColumn binding="ErrorMessage" header="Status Details" width="*" isReadOnly={true} />
                <FlexGridColumn header="" binding="" width={25} isReadOnly={true} />
              </FlexGrid>
            </div>
          </div>

          <div
            className={`w-[6px] shrink-0 cursor-col-resize self-stretch min-h-0 mx-0.5 rounded hover:bg-gray-300 ${theme.inputBox}`}
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize Workflow Tasks"
            title="Drag to resize"
            onMouseDown={(e) => {
              e.preventDefault();
              tasksResizeDragRef.current = true;
              document.body.style.cursor = 'col-resize';
              document.body.style.userSelect = 'none';
            }}
            onDoubleClick={() => setTasksPanelWidthPx(null)}
          />

          <div
            className={`w-1 min-w-0 h-full min-h-0 flex-auto flex flex-col border rounded overflow-hidden ${theme.mainContentSection}`}
            style={{ minWidth: PARAMS_PANEL_MIN }}
          >
            <div className={`px-2 py-1.5 text-sm font-semibold border-b shrink-0 ${theme.title}`}>
              Parameter Runtime Values
            </div>
            <div className="h-1 w-full flex-auto min-h-0 overflow-hidden">
              <FlexGrid
                ref={parameterGridRef}
                itemsSource={parameterCV}
                headersVisibility="Column"
                allowSorting={false}
                className="h-full w-full"
                style={{ height: '100%', width: '100%' }}
              >
                <FlexGridFilter />
                <FlexGridColumn binding="DisplayName" header="Name" width={200} isReadOnly={true} />
                <FlexGridColumn header="Current Value" binding="RuntimeValue" width="*" isReadOnly={true}>
                  <FlexGridCellTemplate
                    cellType="Cell"
                    template={(cell: any) => {
                      const field = cell.item;
                      const dbName = field?.DataBaseFieldName ?? field?.DisplayName ?? '';
                      const val = dbName ? runtimeFieldsRef.current[dbName] : field?.RuntimeValue;
                      return <span className="px-1">{formatRuntimeFieldValue(val)}</span>;
                    }}
                  />
                </FlexGridColumn>
                <FlexGridColumn header="" binding="" width={25} isReadOnly={true} />
              </FlexGrid>
            </div>
          </div>
        </div>

        <div
          className={`h-[6px] shrink-0 cursor-row-resize mx-2 rounded hover:bg-gray-300 ${theme.inputBox}`}
          role="separator"
          aria-orientation="horizontal"
          aria-label="Resize Command log"
          title="Drag to resize"
          onMouseDown={(e) => {
            e.preventDefault();
            logResizeDragRef.current = true;
            document.body.style.cursor = 'row-resize';
            document.body.style.userSelect = 'none';
          }}
          onDoubleClick={() => setLogPanelHeightPx(LOG_PANEL_DEFAULT)}
        />

        <div
          className={`shrink-0 mx-2 mb-2 border rounded overflow-auto min-h-0 ${theme.mainContentSection}`}
          style={{ height: logPanelHeightPx, minHeight: LOG_PANEL_MIN }}
        >
          <div
            className={`px-2 py-1.5 text-sm font-semibold border-b sticky top-0 flex items-center justify-between gap-2 ${theme.title} ${theme.mainContentSection}`}
          >
            <span>Command log</span>
            <button
              type="button"
              className={`px-2 py-1 text-xs rounded-[4px] ${theme.button_default}`}
              title="Open command log in a sortable / filterable grid"
              disabled={commandLogs.length === 0}
              onClick={() => setIsCommandLogGridOpen(true)}
            >
              <i className="fa-solid fa-table mr-1" aria-hidden />
              Open Grid
            </button>
          </div>
          {commandLogs.length === 0 ? (
            <div className={`px-2 py-2 text-xs ${theme.label}`}>No command log for this batch.</div>
          ) : (
            <ul className="px-2 py-1">
              {commandLogs.map((row, index) => (
                <li key={`${row.LogDate || ''}-${index}`} className={`text-xs py-0.5 ${theme.label}`}>
                  <span>{row.LogDate || ''}</span>
                  <span className="mx-2">{row.StatusCode || ''}</span>
                  <span>{row.Description || ''}</span>
                  {row.Message ? <span className="ml-2">{row.Message}</span> : null}
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>

      {isCommandLogGridOpen ? (
        <EmbeddedLinkedPopupFrame
          zIndex={10100}
          title={`Command Log Grid (${commandLogs.length})`}
          frameInstanceKey={`cmd-log-${workflowRuntimeData?.BatchNumber ?? 'none'}`}
          defaultWidth="95vw"
          defaultHeight="90vh"
          fullscreenPosition="afterTrailing"
          toolbarTrailing={
            <>
              <div className="flex items-center gap-2">
                <span className={`text-xs ${theme.label}`}>Records Limit:</span>
                <input
                  type="number"
                  min={1}
                  value={commandLogRecordLimit}
                  onChange={(e) => {
                    const next = parseInt(e.target.value, 10) || 100;
                    commandLogRecordLimitRef.current = next;
                    setCommandLogRecordLimit(next);
                  }}
                  className={`w-20 h-7 px-2 text-xs border rounded ${theme.inputBox}`}
                  title="Max command log rows to load"
                />
              </div>
              <button
                type="button"
                className={`w-8 h-6 flex items-center justify-center rounded-[4px] ${theme.button_default}`}
                onClick={() => void reloadCommandLogs()}
                title="Reload"
                aria-label="Reload"
              >
                <i className="fa-solid fa-rotate" aria-hidden />
              </button>
            </>
          }
          toolbarTrailingEnd={
            <button
              type="button"
              className={`w-8 h-8 flex items-center justify-center rounded-[4px] ${theme.button_default}`}
              onClick={() => setIsCommandLogGridOpen(false)}
              aria-label="Close"
              title="Close"
            >
              <i className="fa-solid fa-xmark" aria-hidden />
            </button>
          }
        >
          <div className="h-full w-full min-h-0 overflow-hidden p-2">
            <FlexGrid
              itemsSource={commandLogGridCV}
              isReadOnly={true}
              headersVisibility="Column"
              alternatingRowStep={1}
              style={{ height: '100%', width: '100%' }}
            >
              <FlexGridFilter />
              <FlexGridColumn binding="LogDate" header="Log Date" width={170} isReadOnly={true} />
              <FlexGridColumn binding="StatusCode" header="Status" width={140} isReadOnly={true} />
              <FlexGridColumn binding="Description" header="Description" width={280} isReadOnly={true} />
              <FlexGridColumn binding="CommandId" header="Command Id" width={100} isReadOnly={true} />
              <FlexGridColumn binding="Message" header="Message" width="*" isReadOnly={true} />
              <FlexGridColumn header="" binding="" width={24} isReadOnly={true} />
            </FlexGrid>
          </div>
        </EmbeddedLinkedPopupFrame>
      ) : null}
    </div>
  );
}
