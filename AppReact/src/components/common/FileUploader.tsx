/**
 * FileUploader component – uploads via backend DataImage.aspx (same as Angular).
 *
 * Two modes:
 * 1. appFile: upload to AppFile (file management), returns FileId.
 * 2. folder: upload to a designated web folder (e.g. Company Logo / Login Background), returns ResultMessage (fileName) so the app can display image by URL.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useSelector } from 'react-redux';
import type { RootState } from '../../redux/store';
import { useTheme } from '../../redux/hooks/useTheme';
import {
  uploadFileToDataImage,
  type DataImageCallingFrom,
  type DataImageUploadParams,
  type DataImageUploadResult,
} from '../../webapi/dataImageUploadSvc';
import { FolderNavigation } from '../folderNavigation';
import { appFolderNavigationService } from '../../webapi/appfoldernavigationsvc';

export type FileUploaderMode = 'appFile' | 'folder';

export type FolderCallingFrom = 'UploadCompanyLogoImage' | 'UploadCompanyBackgrundImage';

export interface FileUploaderProps {
  isOpen: boolean;
  onClose: () => void;
  /** 'appFile' = save to file management (FileId); 'folder' = save to web path (ResultMessage/fileName). */
  mode: FileUploaderMode;
  /** For mode='folder': which backend handler (Company Logo vs Login Page Background). */
  folderCallingFrom?: FolderCallingFrom;
  /** For mode='appFile': which backend handler (File vs Image vs UploadFileByTransactionCommand). */
  appFileCallingFrom?: DataImageCallingFrom;
  /** For mode='appFile': target folder id in file management. Omit for default. */
  targetFolderId?: number;
  /**
   * When true (appFile mode), show the File Management upload folder and allow the user to change it.
   * Uses targetFolderId as the initial folder (e.g. PublicFileFolderId).
   */
  allowChangeFolder?: boolean;
  /** Called after a successful upload with backend result (FileId or ResultMessage). */
  onUploaded: (result: DataImageUploadResult) => void;
  /** HTML accept attribute (e.g. "image/*" for images only). */
  accept?: string;
  /** Max files to select (default 1 for folder, 10 for appFile). */
  queueLimit?: number;
  title?: string;
  /** Hint under the drop zone (e.g. file name the agent wants the user to pick). */
  hint?: string | null;
}

const DEFAULT_ACCEPT_IMAGE = 'image/jpeg,image/png,image/gif,image/bmp';

const FileUploader: React.FC<FileUploaderProps> = ({
  isOpen,
  onClose,
  mode,
  folderCallingFrom = 'UploadCompanyLogoImage',
  appFileCallingFrom = 'File',
  targetFolderId,
  allowChangeFolder = false,
  onUploaded,
  accept,
  queueLimit,
  title = 'Upload File',
  hint,
}) => {
  const { theme } = useTheme();
  const sysFileTransactionId = useSelector(
    (s: RootState) => s.userSession?.userContext?.DictAppSetup?.SystemDefinedFileTransactionId ?? null,
  );
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const [selectedFiles, setSelectedFiles] = useState<File[]>([]);
  const [uploading, setUploading] = useState(false);
  const [progress, setProgress] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [resolvedFolderId, setResolvedFolderId] = useState<number | undefined>(targetFolderId);
  const [folderPath, setFolderPath] = useState('');
  const [folderPickerOpen, setFolderPickerOpen] = useState(false);
  const [pendingFolderId, setPendingFolderId] = useState<number | null>(null);
  const [pendingFolderPath, setPendingFolderPath] = useState<string | null>(null);

  const effectiveAccept = accept ?? (mode === 'folder' ? DEFAULT_ACCEPT_IMAGE : undefined);
  const effectiveQueueLimit = queueLimit ?? (mode === 'folder' ? 1 : 10);
  const showFolderPicker = allowChangeFolder && mode === 'appFile';

  const formatFolderPath = (dto: any, fallbackId?: number | null) => {
    const path = String(
      dto?.FolderPath || dto?.folderPath || dto?.RelativePathDisplay || dto?.Name || dto?.FolderName || '',
    ).trim();
    if (path) return path;
    return fallbackId != null ? `Folder ${fallbackId}` : '';
  };

  useEffect(() => {
    if (!isOpen) return;
    setResolvedFolderId(targetFolderId);
    setFolderPickerOpen(false);
    setPendingFolderId(null);
    setPendingFolderPath(null);
  }, [isOpen, targetFolderId]);

  useEffect(() => {
    if (!isOpen || !showFolderPicker || resolvedFolderId == null) {
      if (resolvedFolderId == null) setFolderPath('');
      return;
    }
    let cancelled = false;
    (async () => {
      try {
        const dto = await appFolderNavigationService.retrieveOneAppSeFolderExDto(String(resolvedFolderId));
        if (!cancelled) setFolderPath(formatFolderPath(dto, resolvedFolderId));
      } catch {
        if (!cancelled) setFolderPath(`Folder ${resolvedFolderId}`);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [isOpen, showFolderPicker, resolvedFolderId]);

  const getUploadParams = useCallback((): DataImageUploadParams => {
    if (mode === 'folder') {
      return { callingFrom: folderCallingFrom as DataImageCallingFrom };
    }
    return {
      callingFrom: appFileCallingFrom,
      targetFolderId: resolvedFolderId ?? targetFolderId,
    };
  }, [mode, folderCallingFrom, appFileCallingFrom, resolvedFolderId, targetFolderId]);

  const handleSelectFiles = useCallback(
    (files: FileList | null) => {
      if (!files?.length) return;
      const list = Array.from(files).slice(0, effectiveQueueLimit);
      setSelectedFiles((prev) => {
        const combined = [...prev, ...list];
        return combined.slice(0, effectiveQueueLimit);
      });
      setError(null);
    },
    [effectiveQueueLimit]
  );

  const handleInputChange = useCallback(
    (e: React.ChangeEvent<HTMLInputElement>) => {
      handleSelectFiles(e.target.files);
      e.target.value = '';
    },
    [handleSelectFiles]
  );

  const removeFile = useCallback((index: number) => {
    setSelectedFiles((prev) => prev.filter((_, i) => i !== index));
  }, []);

  const handleDrop = useCallback(
    (e: React.DragEvent) => {
      e.preventDefault();
      e.stopPropagation();
      handleSelectFiles(e.dataTransfer.files);
    },
    [handleSelectFiles]
  );

  const handleDragOver = useCallback((e: React.DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
  }, []);

  const handleUpload = useCallback(async () => {
    if (selectedFiles.length === 0) {
      setError('Select at least one file.');
      return;
    }
    setError(null);
    setUploading(true);
    setProgress(0);
    const params = getUploadParams();
    try {
      for (let i = 0; i < selectedFiles.length; i++) {
        setProgress(0);
        const result = await uploadFileToDataImage(selectedFiles[i], params, (p) => setProgress(p));
        onUploaded(result);
        if (i < selectedFiles.length - 1) {
          setProgress(100);
        }
      }
      setSelectedFiles([]);
      onClose();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setUploading(false);
      setProgress(0);
    }
  }, [selectedFiles, getUploadParams, onUploaded, onClose]);

  const handleClose = useCallback(() => {
    if (!uploading) {
      setSelectedFiles([]);
      setError(null);
      onClose();
    }
  }, [uploading, onClose]);

  if (!isOpen) return null;

  return (
    <div
      className="fixed inset-0 bg-black bg-opacity-50 flex items-center justify-center z-[10002]"
      onClick={(e) => e.stopPropagation()}
    >
      <div
        className={`${theme.mainContentSection} rounded-lg shadow-xl border flex flex-col overflow-hidden`}
        style={{ width: showFolderPicker ? '460px' : '403px', maxWidth: '95vw' }}
        onClick={(e) => e.stopPropagation()}
      >
        <div className={`flex items-center justify-between px-3 py-2 border-b ${theme.mainContentSection} rounded-t-lg`}>
          <h3 className={`text-sm font-semibold ${theme.title}`}>{title}</h3>
          <button
            type="button"
            onClick={handleClose}
            disabled={uploading}
            className={`p-1 ${theme.button_default} rounded-[4px] text-xs`}
          >
            <i className="fa fa-times" aria-hidden="true" />
          </button>
        </div>

        <div className="p-3 flex flex-col gap-3">
          {showFolderPicker && (
            <div className="flex flex-col gap-1">
              <div className="flex items-center gap-1 min-w-0">
                <label className={`w-28 text-xs ${theme.label} mr-2 shrink-0`}>Upload folder</label>
                <i className={`fa-solid fa-folder text-xs shrink-0 ${theme.label}`} aria-hidden />
                <div
                  className={`text-xs flex-auto min-w-0 truncate ${theme.title}`}
                  title={folderPath || undefined}
                >
                  {folderPath || (resolvedFolderId != null ? `Folder ${resolvedFolderId}` : 'Default')}
                </div>
                <button
                  type="button"
                  className={`w-7 h-7 p-0 inline-flex items-center justify-center rounded-[4px] ${theme.button_default} shrink-0`}
                  disabled={uploading || !sysFileTransactionId}
                  onClick={() => {
                    setPendingFolderId(resolvedFolderId ?? null);
                    setPendingFolderPath(folderPath || null);
                    setFolderPickerOpen(true);
                  }}
                  title={
                    sysFileTransactionId
                      ? 'Change upload folder'
                      : 'SystemDefinedFileTransactionId is missing'
                  }
                >
                  <i className="fa-solid fa-pen-to-square text-xs" aria-hidden />
                </button>
              </div>
              <p className={`text-xs ${theme.label}`}>File is saved in File Management under this folder.</p>
            </div>
          )}
          <input
            ref={fileInputRef}
            type="file"
            className="hidden"
            accept={effectiveAccept}
            multiple={effectiveQueueLimit > 1}
            onChange={handleInputChange}
          />
          <div
            role="button"
            tabIndex={0}
            onDrop={handleDrop}
            onDragOver={handleDragOver}
            onClick={() => fileInputRef.current?.click()}
            className={`border-2 border-dashed rounded-lg p-4 text-center cursor-pointer ${theme.mainContentSection} border-gray-300 dark:border-gray-600 hover:border-blue-400 focus:outline-none`}
          >
            <i className="fa fa-upload text-2xl mb-2 opacity-70" aria-hidden="true" />
            <p className={`text-xs ${theme.label}`}>
              Drop files here or click to select (max {effectiveQueueLimit})
            </p>
            {!!hint && (
              <p className={`text-xs mt-2 break-all ${theme.title}`}>
                Please select: <span className="font-medium">{hint}</span>
              </p>
            )}
          </div>

          {selectedFiles.length > 0 && (
            <div className={`flex flex-col gap-1 max-h-32 overflow-auto ${theme.mainContentSection}`}>
              <div className={`text-xs font-medium ${theme.title}`}>Selected</div>
              {selectedFiles.map((f, i) => (
                <div key={`${f.name}-${i}`} className="flex items-center justify-between text-xs">
                  <span className={`truncate flex-auto min-w-0 ${theme.label}`}>{f.name}</span>
                  <button
                    type="button"
                    onClick={() => removeFile(i)}
                    disabled={uploading}
                    className="ml-2 text-red-500 hover:underline shrink-0"
                  >
                    Remove
                  </button>
                </div>
              ))}
            </div>
          )}

          {uploading && (
            <div className="w-full bg-gray-200 dark:bg-gray-700 rounded-full h-2">
              <div
                className="h-2 rounded-full bg-blue-500 transition-all duration-300"
                style={{ width: `${progress}%` }}
              />
            </div>
          )}

          {error && (
            <div className="text-red-600 dark:text-red-400 text-xs">{error}</div>
          )}
        </div>

        <div className={`px-3 py-2 border-t ${theme.mainContentSection} flex justify-end gap-2`}>
          <button
            type="button"
            onClick={handleUpload}
            disabled={uploading || selectedFiles.length === 0}
            className="px-3 py-1.5 text-sm rounded-[4px] bg-blue-500 hover:bg-blue-600 disabled:opacity-50 disabled:cursor-not-allowed text-white"
          >
            {uploading ? 'Uploading…' : 'Upload'}
          </button>
          <button
            type="button"
            onClick={handleClose}
            disabled={uploading}
            className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default}`}
          >
            Close
          </button>
        </div>
      </div>

      {folderPickerOpen && (
        <div
          className="fixed inset-0 bg-black bg-opacity-50 flex items-center justify-center z-[10003]"
          onClick={(e) => e.stopPropagation()}
        >
          <div
            className={`${theme.mainContentSection} rounded-lg shadow-xl border flex flex-col overflow-hidden`}
            style={{ width: '420px', height: '520px', maxWidth: '95vw', maxHeight: '90vh' }}
            onClick={(e) => e.stopPropagation()}
          >
            <div className={`flex items-center justify-between px-3 py-2 border-b ${theme.mainContentSection}`}>
              <div className={`text-sm font-semibold ${theme.title}`}>
                <i className="fa-solid fa-folder-tree mr-2" aria-hidden />
                Choose upload folder
              </div>
              <div className="flex items-center gap-2">
                <button
                  type="button"
                  className={`px-3 py-1.5 text-sm rounded-[4px] ${theme.button_default} disabled:opacity-50`}
                  disabled={pendingFolderId == null}
                  onClick={() => {
                    if (pendingFolderId == null) return;
                    setResolvedFolderId(pendingFolderId);
                    setFolderPath(pendingFolderPath || `Folder ${pendingFolderId}`);
                    setFolderPickerOpen(false);
                  }}
                >
                  Use this folder
                </button>
                <button
                  type="button"
                  className={`p-1 ${theme.button_default} rounded-[4px] text-xs`}
                  onClick={() => setFolderPickerOpen(false)}
                  title="Close"
                >
                  <i className="fa-solid fa-xmark" aria-hidden />
                </button>
              </div>
            </div>
            {pendingFolderPath && (
              <div className={`px-3 py-1.5 text-xs border-b truncate ${theme.label}`} title={pendingFolderPath}>
                <i className="fa-solid fa-folder mr-1" aria-hidden />
                {pendingFolderPath}
              </div>
            )}
            <div className="w-full h-1 flex-auto min-h-0 overflow-hidden">
              {sysFileTransactionId ? (
                <FolderNavigation
                  transactionId={sysFileTransactionId}
                  defaultCategoryId={3}
                  initialFolderId={resolvedFolderId ?? targetFolderId ?? null}
                  isFileMgt
                  treeOnly
                  onCurrentFolderChange={(id, _name, path) => {
                    setPendingFolderId(id);
                    setPendingFolderPath(path || _name || (id != null ? `Folder ${id}` : null));
                  }}
                />
              ) : (
                <div className={`p-3 text-xs ${theme.label}`}>File Management is not configured.</div>
              )}
            </div>
          </div>
        </div>
      )}
    </div>
  );
};

export default FileUploader;
