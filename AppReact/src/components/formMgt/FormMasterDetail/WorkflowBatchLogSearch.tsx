/**
 * Workflow run panel on the runtime form.
 * Reads AppBatchLog and AppLogTrack by batch number. Does not use a configured Search.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTheme } from '../../../redux/hooks/useTheme';
import { appTransactionService } from '../../../webapi/apptransactionsvc';

function isWorkflowRunFinished(runtime: any): boolean {
  const status = String(runtime?.WorkflowProgressStatus || '');
  return status === 'Completed' || status === 'StoppedWithError' || status === 'ForceAbortedByUser';
}

export type WorkflowBatchLogSearchProps = {
  controllerModel: any;
};

const WorkflowBatchLogSearch: React.FC<WorkflowBatchLogSearchProps> = ({ controllerModel }) => {
  const { theme } = useTheme();
  const transactionId = controllerModel?.transactionId ?? null;
  const rootPrimaryKeyValue = controllerModel?.rootPrimaryKeyValue ?? null;
  const [runtime, setRuntime] = useState<any>(null);
  const [logs, setLogs] = useState<any[]>([]);
  const [error, setError] = useState<string | null>(null);
  const sawBatchRef = useRef(false);

  useEffect(() => {
    const rid = rootPrimaryKeyValue != null ? String(rootPrimaryKeyValue).trim() : '';
    if (transactionId == null || !rid) {
      setRuntime(null);
      setLogs([]);
      setError(null);
      return;
    }
    let cancelled = false;
    appTransactionService
      .getWorkflowAutomationRuntimeProgressData(transactionId, rid)
      .then(async (data) => {
        if (cancelled) return;
        setRuntime(data);
        setError(null);
        if (data?.BatchNumber) {
          const rows = await appTransactionService.getWorkflowCommandLogs(String(data.BatchNumber), 100);
          if (!cancelled) setLogs(rows);
        } else if (!cancelled) {
          setLogs([]);
        }
      })
      .catch((e: any) => {
        if (!cancelled) setError(e?.message || 'Failed to load workflow progress');
      });
    return () => {
      cancelled = true;
    };
  }, [transactionId, rootPrimaryKeyValue]);

  const runFinished = isWorkflowRunFinished(runtime);
  useEffect(() => {
    const rid = rootPrimaryKeyValue != null ? String(rootPrimaryKeyValue).trim() : '';
    if (transactionId == null || !rid || runFinished) return;
    let emptyReads = 0;
    const timer = window.setInterval(() => {
      appTransactionService
        .getWorkflowAutomationRuntimeProgressData(transactionId, rid)
        .then(async (data) => {
          if (data?.BatchNumber) {
            sawBatchRef.current = true;
            emptyReads = 0;
            setRuntime(data);
            setError(null);
            try {
              const rows = await appTransactionService.getWorkflowCommandLogs(String(data.BatchNumber), 100);
              setLogs(rows);
            } catch {
              setLogs([]);
            }
            if (isWorkflowRunFinished(data)) window.clearInterval(timer);
          } else if (!sawBatchRef.current) {
            emptyReads += 1;
            if (emptyReads >= 15) window.clearInterval(timer);
          }
        })
        .catch(() => {});
    }, 2000);
    return () => window.clearInterval(timer);
  }, [transactionId, rootPrimaryKeyValue, runFinished]);

  const rid = rootPrimaryKeyValue != null ? String(rootPrimaryKeyValue).trim() : '';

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
