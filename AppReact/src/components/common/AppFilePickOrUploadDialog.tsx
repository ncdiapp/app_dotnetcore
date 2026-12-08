/**
 * Agent / Import Setting sample picker:
 * 1) Upload a new file into File Management (default folder, user can Change…)
 * 2) Select an existing file from File Management
 */
import React, { useCallback, useEffect, useState } from 'react';
import { useSelector } from 'react-redux';
import type { RootState } from '../../redux/store';
import { useTheme } from '../../redux/hooks/useTheme';
import FileUploader from './FileUploader';
import { FolderNavigation } from '../folderNavigation';
import type { DataImageUploadResult } from '../../webapi/dataImageUploadSvc';

export type AppFilePickResult = {
  fileId: number;
  fileName?: string;
  source: 'upload' | 'library';
};

export type AppFilePickOrUploadDialogProps = {
  isOpen: boolean;
  onClose: () => void;
  onPicked: (result: AppFilePickResult) => void;
  title?: string;
  hint?: string | null;
  accept?: string;
  /** Default File Management folder (e.g. PublicFileFolderId). */
  defaultFolderId?: number;
  queueLimit?: number;
  /** Prefer opening the upload dialog immediately (default true). */
  preferUpload?: boolean;
};

type Step = 'choose' | 'upload' | 'library';

const AppFilePickOrUploadDialog: React.FC<AppFilePickOrUploadDialogProps> = ({
  isOpen,
  onClose,
  onPicked,
  title = 'Choose file',
  hint,
  accept,
  defaultFolderId,
  queueLimit = 1,
  preferUpload = true,
}) => {
  const { theme } = useTheme();
  const sysFileTransactionId = useSelector(
    (s: RootState) => s.userSession?.userContext?.DictAppSetup?.SystemDefinedFileTransactionId ?? null,
  );
  const [step, setStep] = useState<Step>('choose');
  const [pendingFileId, setPendingFileId] = useState<number | null>(null);

  useEffect(() => {
    if (!isOpen) return;
    setPendingFileId(null);
    setStep(preferUpload ? 'upload' : 'choose');
  }, [isOpen, preferUpload]);

  const handleUploaded = useCallback(
    (result: DataImageUploadResult) => {
      const fileId = result.FileId;
      if (fileId == null) return;
      onPicked({
        fileId: Number(fileId),
        fileName: result.FileOrgPath || result.ResultMessage || undefined,
        source: 'upload',
      });
      onClose();
    },
    [onPicked, onClose],
  );

  const handleConfirmLibrary = useCallback(() => {
    if (pendingFileId == null) return;
    onPicked({ fileId: Number(pendingFileId), source: 'library' });
    onClose();
  }, [pendingFileId, onPicked, onClose]);

  const handleCloseAll = useCallback(() => {
    setStep('choose');
    setPendingFileId(null);
    onClose();
  }, [onClose]);

  if (!isOpen) return null;

  return (
    <>
      {(step === 'choose' || step === 'library') && (
        <div
          className="fixed inset-0 bg-black bg-opacity-50 flex items-center justify-center z-[10002]"
          onClick={(e) => e.stopPropagation()}
        >
          <div
            className={`${theme.mainContentSection} rounded-lg shadow-xl border flex flex-col overflow-hidden`}
            style={{
              width: step === 'library' ? '950px' : '420px',
              height: step === 'library' ? '600px' : 'auto',
              maxWidth: '95vw',
              maxHeight: '90vh',
            }}
            onClick={(e) => e.stopPropagation()}
          >
            <div className={`flex items-center justify-between px-3 py-2 border-b ${theme.mainContentSection}`}>
              <h3 className={`text-sm font-semibold ${theme.title}`}>{title}</h3>
              <button
                type="button"
                onClick={handleCloseAll}
                className={`p-1 ${theme.button_default} rounded-[4px] text-xs`}
                title="Close"
              >
                <i className="fa-solid fa-xmark" aria-hidden />
              </button>
            </div>

            {step === 'choose' && (
              <div className="p-3 flex flex-col gap-2">
                {!!hint && (
                  <p className={`text-xs break-all mb-1 ${theme.title}`}>
                    Please select: <span className="font-medium">{hint}</span>
                  </p>
                )}
                <button
                  type="button"
                  className={`px-3 py-2 text-sm rounded-[4px] text-left ${theme.button_default}`}
                  onClick={() => setStep('upload')}
                >
                  <i className="fa-solid fa-upload mr-2" aria-hidden />
                  Upload new file to File Management
                </button>
                <button
                  type="button"
                  className={`px-3 py-2 text-sm rounded-[4px] text-left ${theme.button_default}`}
                  onClick={() => setStep('library')}
                  disabled={!sysFileTransactionId}
                  title={
                    sysFileTransactionId
                      ? 'Browse existing App files'
                      : 'SystemDefinedFileTransactionId is missing'
                  }
                >
                  <i className="fa-solid fa-folder-open mr-2" aria-hidden />
                  Select from File Management
                </button>
              </div>
            )}

            {step === 'library' && (
              <div className="w-full h-1 flex-auto min-h-0 overflow-hidden flex flex-col">
                <div className={`flex items-center justify-between gap-2 px-3 py-2 border-b ${theme.mainContentSection}`}>
                  <button
                    type="button"
                    className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
                    onClick={() => setStep('choose')}
                  >
                    Back
                  </button>
                  <button
                    type="button"
                    className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default} disabled:opacity-50`}
                    disabled={pendingFileId == null}
                    onClick={handleConfirmLibrary}
                  >
                    Select &amp; Close
                  </button>
                </div>
                <div className="w-full h-1 flex-auto min-h-0 overflow-hidden">
                  {sysFileTransactionId ? (
                    <FolderNavigation
                      transactionId={sysFileTransactionId}
                      defaultCategoryId={3}
                      initialFolderId={defaultFolderId ?? null}
                      isFileMgt
                      isUseAsSelector
                      onFileSelected={(id) => {
                        if (id == null) setPendingFileId(null);
                        else setPendingFileId(Number(id));
                      }}
                    />
                  ) : (
                    <div className={`p-3 text-xs ${theme.label}`}>
                      File selector is not configured. `SystemDefinedFileTransactionId` is missing.
                    </div>
                  )}
                </div>
              </div>
            )}
          </div>
        </div>
      )}

      <FileUploader
        isOpen={step === 'upload'}
        onClose={() => {
          // PreferUpload opens upload first — closing upload cancels the whole pick.
          if (preferUpload) handleCloseAll();
          else setStep('choose');
        }}
        mode="appFile"
        appFileCallingFrom="File"
        targetFolderId={defaultFolderId}
        allowChangeFolder
        accept={accept}
        queueLimit={queueLimit}
        title={title}
        hint={hint}
        onUploaded={handleUploaded}
      />
    </>
  );
};

export default AppFilePickOrUploadDialog;
