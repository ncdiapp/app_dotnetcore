using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace APP.Framework
{
    /// <summary>
    /// Secrets in appai.settings.json are stored as "dpapi:&lt;base64&gt;", protected with Windows DPAPI at machine scope.
    /// A copy of the file taken off the server (backup, disk image, mail) cannot be read elsewhere. It does not stop
    /// a process running on the same machine, so the config folder's ACL still matters.
    /// </summary>
    public static class ConfigProtector
    {
        public const string Prefix = "dpapi:";

        public static bool IsProtected(string value) =>
            value != null && value.StartsWith(Prefix, StringComparison.Ordinal);

        public static string Protect(string plain)
        {
            byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.LocalMachine);
            return Prefix + Convert.ToBase64String(cipher);
        }

        public static string Unprotect(string value)
        {
            if (!IsProtected(value)) return value;
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(value.Substring(Prefix.Length)), null, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plain);
        }

        /// <summary>Returns the unprotected form of every protected entry; other entries are left alone.</summary>
        public static Dictionary<string, string> UnprotectAll(IEnumerable<KeyValuePair<string, string>> entries)
        {
            var result = new Dictionary<string, string>();
            foreach (var kv in entries)
            {
                if (!IsProtected(kv.Value)) continue;
                try { result[kv.Key] = Unprotect(kv.Value); }
                catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
                {
                    throw new InvalidOperationException(
                        $"Setting '{kv.Key}' is protected for a different machine or is damaged; it cannot be read here. Restore the original server, or run 'appai.ps1 rotate-key' / 'init -Force' on this one.", ex);
                }
            }
            return result;
        }
    }
}
