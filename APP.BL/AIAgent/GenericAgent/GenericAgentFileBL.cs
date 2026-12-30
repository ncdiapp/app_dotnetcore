using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using APP.Components.EntityDto;
using APP.Framework;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Agent Management chat files under FileRepository/Company_{id}/AgentOutput/{sessionKey}/.
    /// Default Source Files (agent editor): FileRepository/Company_{id}/AgentStarter/{skillKey}/.
    /// Packaged product seeds: {BaseDirectory}/AgentStarterSeeds/{skillKey}/ — synced into company AgentStarter
    /// on Ensure (PreserveNewest). New/opened chats copy AgentStarter → chat source/ (missing files only unless overwrite).
    /// Independent of CursorCloudAgentWorkspaceBL (Cursor DI path).
    /// </summary>
    public static class GenericAgentFileBL
    {
        public const string FolderName = "AgentOutput";
        public const string StarterFolderName = "AgentStarter";
        /// <summary>Shipped with the web app (csproj CopyToOutput). Not tenant FileRepository.</summary>
        public const string PackagedStarterSeedsFolderName = "AgentStarterSeeds";
        /// <summary>
        /// Legacy constant kept for callers that still reference it. Tool-written AgentOutput
        /// (render HTML, exports, cache spill) is not size-capped — only LLM-facing previews are.
        /// </summary>
        public const long MaxFileBytes = long.MaxValue;
        public const string WorkingConfigFileName = "dwTabImportConfig.json";

        public static string EnsureRoot(string sessionKey, int companyId, string skillKey = null)
        {
            var root = Resolve(sessionKey, null, companyId);
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "source"));
            Directory.CreateDirectory(Path.Combine(root, "output"));
            // Always: refresh company AgentStarter from packaged seeds, then fill any missing chat source files.
            // overwrite:false preserves per-chat edits; new seed files appear after deploy.
            if (!string.IsNullOrWhiteSpace(skillKey))
                CopyDefaultSourceToChat(skillKey, sessionKey, companyId, overwrite: false);
            return root;
        }

        public static string EnsureStarterRoot(string skillKey, int companyId)
        {
            SyncPackagedStarterSeeds(skillKey, companyId);
            var root = ResolveStarter(skillKey, null, companyId);
            Directory.CreateDirectory(root);
            return root;
        }

        /// <summary>
        /// Copy packaged AgentStarterSeeds/{skillKey} → FileRepository/.../AgentStarter/{skillKey}.
        /// Missing files always; existing files only when the packaged copy is newer (PreserveNewest).
        /// Skips README.md and *.ps1 (ops docs/scripts).
        /// </summary>
        public static int SyncPackagedStarterSeeds(string skillKey, int companyId)
        {
            if (string.IsNullOrWhiteSpace(skillKey) || companyId <= 0)
                return 0;

            var packRoot = ResolvePackagedStarterSeedRoot(skillKey);
            if (string.IsNullOrWhiteSpace(packRoot) || !Directory.Exists(packRoot))
                return 0;

            var destRoot = ResolveStarter(skillKey, null, companyId);
            Directory.CreateDirectory(destRoot);
            return CopyTreePreserveNewestFromPack(packRoot, destRoot);
        }

        /// <summary>BaseDirectory/AgentStarterSeeds/{skillKey}, or null if not present.</summary>
        public static string ResolvePackagedStarterSeedRoot(string skillKey)
        {
            if (string.IsNullOrWhiteSpace(skillKey))
                return null;
            var root = Path.GetFullPath(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                PackagedStarterSeedsFolderName,
                SanitizeFolder(skillKey)));
            return root;
        }

        /// <summary>
        /// Copy AgentStarter/{skillKey}/* into AgentOutput/{session}/source/.
        /// Skips working dwTabImportConfig.json and a top-level output folder.
        /// </summary>
        public static int CopyDefaultSourceToChat(string skillKey, string sessionKey, int companyId, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(skillKey) || string.IsNullOrWhiteSpace(sessionKey))
                return 0;

            var starterRoot = EnsureStarterRoot(skillKey, companyId);
            if (!Directory.Exists(starterRoot))
                return 0;

            var chatRoot = Resolve(sessionKey, null, companyId);
            var destSource = Path.Combine(chatRoot, "source");
            Directory.CreateDirectory(destSource);
            return CopyTree(starterRoot, destSource, overwrite);
        }

        public static List<GenericAgentFileDto> ListDefaultSource(string skillKey, string relativePath, int companyId)
        {
            var root = EnsureStarterRoot(skillKey, companyId);
            var dir = string.IsNullOrWhiteSpace(relativePath)
                ? root
                : ResolveStarter(skillKey, relativePath, companyId);
            var list = FilterHiddenFiles(ListDir(root, dir));
            GenericAgentFileCatalogBL.AttachDescriptions(list, GenericAgentFileCatalogBL.LoadStarterCatalog(skillKey, companyId));
            return list;
        }

        public static GenericAgentFileContentDto ReadDefaultSourceText(string skillKey, string relativePath, int companyId)
        {
            var bytes = ReadDefaultSourceBytes(skillKey, relativePath, companyId);
            return new GenericAgentFileContentDto
            {
                RelativePath = relativePath,
                Content = DecodeText(bytes, bytes.Length),
                Truncated = false
            };
        }

        public static byte[] ReadDefaultSourceBytes(string skillKey, string relativePath, int companyId)
        {
            // A shared starter can be read before its owning agent has ever opened a chat.
            EnsureStarterRoot(skillKey, companyId);
            var full = ResolveStarter(skillKey, relativePath, companyId);
            if (!File.Exists(full))
                throw new FileNotFoundException("Default Source File not found.", relativePath);
            return File.ReadAllBytes(full);
        }

        public static string WriteDefaultSourceBytes(string skillKey, string relativePath, byte[] bytes, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("relativePath is required.");
            EnsureStarterRoot(skillKey, companyId);
            var full = ResolveStarter(skillKey, relativePath, companyId);
            Directory.CreateDirectory(Path.GetDirectoryName(full) ?? full);
            File.WriteAllBytes(full, bytes ?? Array.Empty<byte>());
            return ToRelative(ResolveStarter(skillKey, null, companyId), full).Replace('\\', '/');
        }

        public static string WriteDefaultSourceText(string skillKey, string relativePath, string content, int companyId)
        {
            return WriteDefaultSourceBytes(skillKey, relativePath, Encoding.UTF8.GetBytes(content ?? ""), companyId);
        }

        public static void MkdirDefaultSource(string skillKey, string relativePath, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("relativePath is required.");
            EnsureStarterRoot(skillKey, companyId);
            Directory.CreateDirectory(ResolveStarter(skillKey, relativePath, companyId));
        }

        public static void RenameDefaultSource(string skillKey, string relativePath, string newPath, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(newPath))
                throw new ArgumentException("relativePath and newPath are required.");
            if (GenericAgentFileCatalogBL.IsCatalogFileName(relativePath)
                || GenericAgentFileCatalogBL.IsCatalogFileName(newPath))
                throw new InvalidOperationException("Catalog file cannot be renamed.");
            var src = ResolveStarter(skillKey, relativePath, companyId);
            var dst = ResolveStarter(skillKey, newPath, companyId);
            Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? dst);
            if (File.Exists(src)) File.Move(src, dst);
            else if (Directory.Exists(src)) Directory.Move(src, dst);
            else throw new FileNotFoundException("Path not found.", relativePath);
            GenericAgentFileCatalogBL.OnRenamed(skillKey, relativePath, newPath, companyId);
        }

        public static void DeleteDefaultSource(string skillKey, string relativePath, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("relativePath is required.");
            if (GenericAgentFileCatalogBL.IsCatalogFileName(relativePath))
                throw new InvalidOperationException("Catalog file cannot be deleted from the UI.");
            var full = ResolveStarter(skillKey, relativePath, companyId);
            var deleted = false;
            if (File.Exists(full)) { File.Delete(full); deleted = true; }
            else if (Directory.Exists(full)) { Directory.Delete(full, true); deleted = true; }
            if (deleted)
                GenericAgentFileCatalogBL.OnDeleted(skillKey, relativePath, companyId);
        }

        public static List<GenericAgentFileDto> List(string sessionKey, string relativePath, int companyId, string skillKey = null)
        {
            var root = EnsureRoot(sessionKey, companyId, skillKey);
            var dir = string.IsNullOrWhiteSpace(relativePath)
                ? root
                : Resolve(sessionKey, relativePath, companyId);
            var list = FilterHiddenFiles(ListDir(root, dir));
            GenericAgentFileCatalogBL.AttachDescriptions(
                list,
                GenericAgentFileCatalogBL.LoadChatSourceCatalog(sessionKey, companyId),
                "source");
            return list;
        }

        public static GenericAgentFileContentDto ReadText(string sessionKey, string relativePath, int companyId, string skillKey = null)
        {
            var bytes = ReadBytes(sessionKey, relativePath, companyId, skillKey);
            return new GenericAgentFileContentDto
            {
                RelativePath = relativePath,
                Content = DecodeText(bytes, bytes.Length),
                Truncated = false
            };
        }

        public static byte[] ReadBytes(string sessionKey, string relativePath, int companyId, string skillKey = null)
        {
            EnsureRoot(sessionKey, companyId, skillKey);
            var full = Resolve(sessionKey, relativePath, companyId);
            if (!File.Exists(full))
                throw new FileNotFoundException("Agent file not found.", relativePath);
            return File.ReadAllBytes(full);
        }

        public static string WriteText(string sessionKey, string relativePath, string content, int companyId)
        {
            return WriteBytes(sessionKey, relativePath, Encoding.UTF8.GetBytes(content ?? ""), companyId);
        }

        public static string WriteBytes(string sessionKey, string relativePath, byte[] bytes, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("relativePath is required.");
            EnsureRoot(sessionKey, companyId);
            var full = Resolve(sessionKey, relativePath, companyId);
            Directory.CreateDirectory(Path.GetDirectoryName(full) ?? full);
            // No size cap — tools may write large render HTML / exports. LLM context is capped elsewhere.
            File.WriteAllBytes(full, bytes ?? Array.Empty<byte>());
            return ToRelative(Resolve(sessionKey, null, companyId), full).Replace('\\', '/');
        }

        public static void Mkdir(string sessionKey, string relativePath, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("relativePath is required.");
            EnsureRoot(sessionKey, companyId);
            Directory.CreateDirectory(Resolve(sessionKey, relativePath, companyId));
        }

        public static void Rename(string sessionKey, string relativePath, string newPath, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(newPath))
                throw new ArgumentException("relativePath and newPath are required.");
            var src = Resolve(sessionKey, relativePath, companyId);
            var dst = Resolve(sessionKey, newPath, companyId);
            Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? dst);
            if (File.Exists(src)) File.Move(src, dst);
            else if (Directory.Exists(src)) Directory.Move(src, dst);
            else throw new FileNotFoundException("Path not found.", relativePath);
        }

        public static void Delete(string sessionKey, string relativePath, int companyId)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("relativePath is required.");
            var full = Resolve(sessionKey, relativePath, companyId);
            if (File.Exists(full)) File.Delete(full);
            else if (Directory.Exists(full)) Directory.Delete(full, true);
        }

        public static string Resolve(string sessionKey, string fileRelativePath, int companyId)
        {
            return ResolveUnder(CompanyStoreRoot(companyId, FolderName), sessionKey, fileRelativePath, "AgentOutput");
        }

        public static string ResolveStarter(string skillKey, string fileRelativePath, int companyId)
        {
            return ResolveUnder(CompanyStoreRoot(companyId, StarterFolderName), skillKey, fileRelativePath, "AgentStarter");
        }

        private static string ResolveUnder(string storeRoot, string key, string fileRelativePath, string label)
        {
            var allowed = Path.GetFullPath(storeRoot);
            var itemRoot = Path.GetFullPath(Path.Combine(allowed, SanitizeFolder(key)));
            if (!itemRoot.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Path is outside " + label + ".");

            if (string.IsNullOrWhiteSpace(fileRelativePath))
                return itemRoot;

            var combined = Path.GetFullPath(Path.Combine(itemRoot, fileRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!combined.StartsWith(itemRoot, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("File path is outside the " + label + " folder.");
            return combined;
        }

        private static string CompanyStoreRoot(int companyId, string storeFolder)
        {
            if (companyId <= 0)
            {
                if (ServerContext.Instance.CurrentCompanyId != null)
                    companyId = Convert.ToInt32(ServerContext.Instance.CurrentCompanyId);
            }
            if (companyId <= 0)
                throw new InvalidOperationException("Company id is required for agent files.");

            var root = Path.Combine(AppPaths.FileRepository, "Company_" + companyId, storeFolder);
            Directory.CreateDirectory(root);
            return root;
        }

        private static List<GenericAgentFileDto> ListDir(string root, string dir)
        {
            if (!Directory.Exists(dir))
                return new List<GenericAgentFileDto>();

            var list = new List<GenericAgentFileDto>();
            foreach (var path in Directory.GetFileSystemEntries(dir))
            {
                var isDir = Directory.Exists(path);
                var info = new FileInfo(path);
                var utcUpdated = isDir ? Directory.GetLastWriteTimeUtc(path) : info.LastWriteTimeUtc;
                list.Add(new GenericAgentFileDto
                {
                    RelativePath = ToRelative(root, path).Replace('\\', '/'),
                    SizeBytes = isDir ? 0 : info.Exists ? info.Length : 0,
                    // File system times are UTC; convert for client UI (Chat Mgt / files panel).
                    UpdatedAt = ClientTimeZoneHelper.IsClientUsingTimeZone
                        ? ClientTimeZoneHelper.ConvertUTCToClientDateTime(utcUpdated)
                        : utcUpdated,
                    IsDirectory = isDir
                });
            }
            return list.OrderByDescending(f => f.IsDirectory).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<GenericAgentFileDto> FilterHiddenFiles(List<GenericAgentFileDto> list)
        {
            if (list == null || list.Count == 0)
                return list ?? new List<GenericAgentFileDto>();
            return list
                .Where(f => f != null && !GenericAgentFileCatalogBL.IsCatalogFileName(f.RelativePath))
                .ToList();
        }

        private static int CopyTree(string sourceDir, string destDir, bool overwrite)
        {
            var copied = 0;
            foreach (var path in Directory.GetFileSystemEntries(sourceDir))
            {
                var name = Path.GetFileName(path);
                if (string.Equals(name, "output", StringComparison.OrdinalIgnoreCase) && Directory.Exists(path)
                    && string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(Path.GetDirectoryName(path) ?? sourceDir), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ShouldSkipStarterFile(name))
                    continue;

                var dest = Path.Combine(destDir, name);
                if (Directory.Exists(path))
                {
                    Directory.CreateDirectory(dest);
                    copied += CopyTree(path, dest, overwrite);
                }
                else if (File.Exists(path))
                {
                    if (!overwrite && File.Exists(dest))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest) ?? destDir);
                    File.Copy(path, dest, overwrite);
                    copied++;
                }
            }
            return copied;
        }

        private static bool ShouldSkipStarterFile(string fileName)
        {
            return string.Equals(fileName, WorkingConfigFileName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ShouldSkipPackagedSeedFile(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return true;
            if (ShouldSkipStarterFile(fileName))
                return true;
            if (string.Equals(fileName, "README.md", StringComparison.OrdinalIgnoreCase))
                return true;
            if (fileName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        /// <summary>
        /// Pack → company AgentStarter: create missing; overwrite when packaged LastWriteTimeUtc is newer.
        /// </summary>
        private static int CopyTreePreserveNewestFromPack(string sourceDir, string destDir)
        {
            var copied = 0;
            if (!Directory.Exists(sourceDir))
                return 0;

            foreach (var path in Directory.GetFileSystemEntries(sourceDir))
            {
                var name = Path.GetFileName(path);
                if (ShouldSkipPackagedSeedFile(name))
                    continue;

                var dest = Path.Combine(destDir, name);
                if (Directory.Exists(path))
                {
                    Directory.CreateDirectory(dest);
                    copied += CopyTreePreserveNewestFromPack(path, dest);
                }
                else if (File.Exists(path))
                {
                    var srcInfo = new FileInfo(path);
                    if (File.Exists(dest))
                    {
                        var destInfo = new FileInfo(dest);
                        if (destInfo.LastWriteTimeUtc >= srcInfo.LastWriteTimeUtc)
                            continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest) ?? destDir);
                    File.Copy(path, dest, overwrite: true);
                    try { File.SetLastWriteTimeUtc(dest, srcInfo.LastWriteTimeUtc); } catch { /* ignore */ }
                    copied++;
                }
            }
            return copied;
        }

        public static string SanitizeFolder(string sessionKey)
        {
            if (string.IsNullOrWhiteSpace(sessionKey))
                throw new ArgumentException("sessionKey is required.");
            var s = sessionKey.Trim();
            foreach (var c in Path.GetInvalidFileNameChars())
                s = s.Replace(c, '_');
            s = s.Replace('/', '_').Replace('\\', '_').Trim('.', ' ');
            if (string.IsNullOrWhiteSpace(s))
                throw new ArgumentException("sessionKey is invalid.");
            return s;
        }

        /// <summary>
        /// Agent SQL/JSON is often written by PowerShell (UTF-8 BOM or UTF-16 LE).
        /// Blind UTF-8 decode turns those prefixes into '?' / U+FFFD and breaks SQL/JSON parse.
        /// </summary>
        internal static string DecodeText(byte[] bytes, int count)
        {
            if (bytes == null || count <= 0)
                return string.Empty;

            int offset = 0;
            Encoding encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

            if (count >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                offset = 3;
            }
            else if (count >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                offset = 2;
            }
            else if (count >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = Encoding.BigEndianUnicode;
                offset = 2;
            }
            else if (LooksLikeUtf16LeWithoutBom(bytes, count))
            {
                encoding = Encoding.Unicode;
            }

            var text = encoding.GetString(bytes, offset, count - offset);
            return text.TrimStart('\uFEFF', '\uFFFE');
        }

        private static bool LooksLikeUtf16LeWithoutBom(byte[] bytes, int count)
        {
            if (count < 4)
                return false;
            int pairs = Math.Min(32, count / 2);
            int zeros = 0;
            for (int i = 0; i < pairs; i++)
            {
                if (bytes[i * 2 + 1] == 0)
                    zeros++;
            }
            return zeros >= (pairs * 3) / 4;
        }

        private static string ToRelative(string root, string full)
        {
            var r = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(r, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(r.Length)
                : Path.GetFileName(full);
        }
    }
}
