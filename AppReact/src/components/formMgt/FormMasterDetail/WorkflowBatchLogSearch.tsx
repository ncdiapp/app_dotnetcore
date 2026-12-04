/**
 * Workflow run panel on the runtime form.
 * Reads AppBatchLog and AppLogTrack by batch number. Does not use a configured Search.
 *
 * Idle (never started): one progress fetch, no polling.
 * Running (status Started): poll until finished.
 * After Start Run: form StartTime / Progress Status change triggers a re-fetch.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTheme } from '../../../redux/hooks/useTheme';
import { appTransactionService } from '../../../webapi/apptransactionsvc';

function isWorkflowRunFinished(runtime: any): boolean {
  const status = String(runtime?.WorkflowProgressStatus || '');
  return status === 'Completed' || status === 'StoppedWithError' || status === 'ForceAbortedByUser';
}

function isWorkflowRunStarted(runtime: any): boolean {
  return String(runtime?.WorkflowProgressStatus || '') === 'Started' && !!runtime?.BatchNumber;
}

export type WorkflowBatchLogSearchProps = {
  controllerModel: any;
  /** Form DictOneToOneFields.StartTime — present after Start Run / heal. */
  formStartTime?: any;
  /** Form DictOneToOneFields.WorkflowProgressStatus */
  formProgressStatus?: string | null;
};

const WorkflowBatchLogSearch: React.FC<WorkflowBatchLogSearchProps> = ({
  controllerModel,
  formStartTime,
  formProgressStatus,
}) => {
  const { theme } = useTheme();
  const transactionId = controllerModel?.transactionId ?? null;
  const rootPrimaryKeyValue = controllerModel?.rootPrimaryKeyValue ?? null;
  const rid = rootPrimaryKeyValue != null ? String(rootPrimaryKeyValue).trim() : '';
  const [runtime, setRuntime] = useState<any>(null);
  const [logs, setLogs] = useState<any[]>([]);
  const [error, setError] = useState<string | null>(null);
  const loadGenRef = useRef(0);

  // One-shot (or re-query when form shows a run started). Never poll here.
  useEffect(() => {
    if (transactionId == null || !rid) {
      setRuntime(null);
      setLogs([]);
      setError(null);
      return;
    }
    const gen = ++loadGenRef.current;
    let cancelled = false;
    appTransactionService
      .getWorkflowAutomationRuntimeProgressData(transactionId, rid)
      .then(async (data) => {
        if (cancelled || gen !== loadGenRef.current) return;
        setRuntime(data);
        setError(null);
        if (data?.BatchNumber) {
          try {
            const rows = await appTransactionService.getWorkflowCommandLogs(String(data.BatchNumber), 100);
            if (!cancelled && gen === loadGenRef.current) setLogs(rows);
          } catch {
            if (!cancelled && gen === loadGenRef.current) setLogs([]);
          }
        } else {
          setLogs([]);
        }
      })
      .catch((e: any) => {
        if (!cancelled && gen === loadGenRef.current) {
          setError(e?.message || 'Failed to load workflow progress');
        }
      });
    return () => {
      cancelled = true;
    };
  }, [transactionId, rid, formStartTime, formProgressStatus]);

  // Poll only while a batch is actively running — not while waiting for the user to click Start.
  useEffect(() => {
    if (transactionId == null || !rid) return;
    if (!isWorkflowRunStarted(runtime)) return;

    const timer = window.setInterval(() => {
      appTransactionService
        .getWorkflowAutomationRuntimeProgressData(transactionId, rid)
        .then(async (data) => {
          setRuntime(data);
          setError(null);
          if (data?.BatchNumber) {
            try {
              const rows = await appTransactionService.getWorkflowCommandLogs(String(data.BatchNumber), 100);
              setLogs(rows);
            } catch {
              setLogs([]);
            }
          } else {
            setLogs([]);
          }
          if (isWorkflowRunFinished(data)) window.clearInterval(timer);
        })
        .catch(() => {});
    }, 2000);

    return () => window.clearInterval(timer);
  }, [transactionId, rid, runtime?.BatchNumber, runtime?.WorkflowProgressStatus]);

  return (
    <div className={`w-full px-2.5 pb-1.5 pt-2 text-xs ${theme.label}`}>
      <div className={`font-semibold mb-1 ${theme.title}`}>Workflow run</div>
      {!rid ? (
        <div>Save this run record. Start Run is on the toolbar after save. One record runs once.</div>
      ) : error ? (
        <div>{error}</div>
      ) : !runtime?.BatchNumber ? (
        <div>No execution yet for this record. Use Start Run on the toolbar.</div>
      ) : (
        <div className="flex flex-col gap-1">
          <div>Status: {runtime.WorkflowProgressStatus || '—'}</div>
          <div>Batch: {runtime.BatchNumber}</div>
          <div>Start: {runtime.StartTime || '—'} &nbsp; End: {runtime.EndTime || '—'}</div>
          {logs.length === 0 ? (
            <div>No command log for this batch.</div>
          ) : (
            <ul className="mt-1 max-h-40 overflow-auto">
              {logs.map((row, index) => (
                <li key={`${row.LogDate || ''}-${index}`} className="py-0.5">
                  <span>{row.LogDate || ''}</span>
                  <span className="mx-2">{row.StatusCode || ''}</span>
                  <span>{row.Description || ''}</span>
                  {row.Message ? <span className="ml-2">{row.Message}</span> : null}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  );
};

export default WorkflowBatchLogSearch;
