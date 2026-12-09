using System;
using System.IO;
using APP.LBL.EntityClasses;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Resolves Workflow Import FilePath values that reference App File Management
    /// (<c>appfile:{fileId}</c> / <c>appfilefolder:{folderId}</c>) to server disk paths
    /// the existing JSON/Excel import runners understand.
    /// </summary>
    public static class AppFileImportPathResolver
    {
        public const string FilePrefix = "appfile:";
        public const string FolderPrefix = "appfilefolder:";

        public static bool LooksLikeAppFileRef(string path)
        {
            var p = (path ?? "").Trim();
            if (p.Length == 0) return false;
            return p.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns a filesystem path (file or directory) suitable for Import JSON/Excel runners.
        /// For folders, materializes AppFile rows into a temp directory.
        /// </summary>
        public static bool TryResolve(string pathOrRef, out string resolvedPath, out string error)
        {
            resolvedPath = null;
            error = null;
            var raw = (pathOrRef ?? "").Trim().Trim('"');
            if (raw.Length == 0)
            {
                error = "FilePath is empty.";
                return false;
            }

            if (raw.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var idText = raw.Substring(FilePrefix.Length).Trim();
                if (!int.TryParse(idText, out var fileId) || fileId <= 0)
                {
                    error = "Invalid App File MGT file reference. Use appfile:{fileId} (e.g. appfile:4991).";
                    return false;
                }
                if (!TryResolveFilePhysicalPath(fileId, out var full, out error))
                    return false;
                resolvedPath = full;
                return true;
            }

            if (raw.StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var idText = raw.Substring(FolderPrefix.Length).Trim();
                if (!int.TryParse(idText, out var folderId) || folderId <= 0)
                {
                    error = "Invalid App File MGT folder reference. Use appfilefolder:{folderId} (e.g. appfilefolder:12).";
                    return false;
                }
                return TryMaterializeFolder(folderId, out resolvedPath, out error);
            }

            // Plain disk / http / ftp — leave unchanged for existing runners.
            resolvedPath = raw;
            return true;
        }

        public static bool TryResolveFilePhysicalPath(int fileId, out string fullPath, out string error)
        {
            fullPath = null;
            error = null;
            try
            {
                var dto = AppFileBL.RetrieveOneLatestAppFileExDto(fileId);
                if (dto == null || string.IsNullOrWhiteSpace(dto.OriginalFilePath))
                {
                    NLog.LogManager.GetCurrentClassLogger().Error(
                        "App File MGT file {0} not found in DB or OriginalFilePath empty.", fileId);
                    error = "Cannot read App File Management file Id " + fileId + ".";
                    return false;
                }
                // Same root as Import Setting / AppFileBL: FileRepository\Company_{id}\Image\ + OriginalFilePath
                // (NOT BaseDirectory\FileRepository alone — that skips Company_*/Image and looks "missing".)
                var combined = Path.GetFullPath(
                    AppCompanyBL.GetMyCompanyImagePath()
                    + dto.OriginalFilePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(combined))
                {
                    // Debug/server log: full path. User-facing error: Id only (no server layout).
                    NLog.LogManager.GetCurrentClassLogger().Error(
                        "App File MGT file {0} missing on disk: {1}", fileId, combined);
                    error = "Cannot read App File Management file Id " + fileId + ".";
                    return false;
                }
                fullPath = combined;
                return true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex,
                    "App File MGT file {0} resolve failed.", fileId);
                error = "Cannot read App File Management file Id " + fileId + ".";
                return false;
            }
        }

        static bool TryMaterializeFolder(int folderId, out string folderPath, out string error)
        {
            folderPath = null;
            error = null;
            try
            {
                var files = AppFileBL.RetrieveAllAppFileEntityForFolders(new[] { folderId });
                if (files == null || files.Count == 0)
                {
                    error = "Cannot read App File Management folder Id " + folderId + ".";
                    return false;
                }

                var tempRoot = Path.Combine(Path.GetTempPath(), "AppAIImport_AppFileFolder_" + folderId + "_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);
                var copied = 0;
                foreach (AppFileEntity entity in files)
                {
                    if (entity == null || string.IsNullOrWhiteSpace(entity.OriginalFilePath)) continue;
                    var src = Path.GetFullPath(
                        AppCompanyBL.GetMyCompanyImagePath()
                        + entity.OriginalFilePath.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(src))
                    {
                        NLog.LogManager.GetCurrentClassLogger().Error(
                            "App File MGT folder {0}: file {1} missing on disk: {2}",
                            folderId, entity.FileId, src);
                        continue;
                    }
                    var name = string.IsNullOrWhiteSpace(entity.FileCode)
                        ? Path.GetFileName(src)
                        : entity.FileCode.Trim();
                    if (string.IsNullOrWhiteSpace(name)) name = "file_" + entity.FileId;
                    var dest = Path.Combine(tempRoot, name);
                    File.Copy(src, dest, overwrite: true);
                    copied++;
                }
                if (copied == 0)
                {
                    try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
                    NLog.LogManager.GetCurrentClassLogger().Error(
                        "App File MGT folder {0}: no readable files under company Image root (user error omits path).",
                        folderId);
                    error = "Cannot read App File Management folder Id " + folderId + ".";
                    return false;
                }
                folderPath = tempRoot;
                return true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex,
                    "App File MGT folder {0} resolve failed.", folderId);
                error = "Cannot read App File Management folder Id " + folderId + ".";
                return false;
            }
        }
    }
}
