using System;
using System.Security.Cryptography;
using System.Text;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>
    /// Specialist for JSON / API / Excel table Import Setting configuration.
    /// Host dock chats use prefix import-config:{userId}:{scope}.
    /// </summary>
    public static class ImportConfigConstants
    {
        public const string SkillKey = "app-import-configurator";
        public const string DisplayName = "Import Setting Configurator Agent";
        public const string ConfigLibraryKey = "platform-data-integration-config";
        public const string ChatKeyPrefix = "import-config:";
        public const string HostSurface = "import-setting";

        public static bool IsImportConfigKey(string skillKey) =>
            string.Equals(skillKey?.Trim(), SkillKey, StringComparison.OrdinalIgnoreCase);

        /// <summary>import-config:{userId}:{scope} — scope e.g. import:json:58, import:api:123, import:list:json, import:new:json.</summary>
        public static string MakeChatKey(int userId, string scope)
        {
            var safeScope = string.IsNullOrWhiteSpace(scope) ? "default" : scope.Trim();
            var key = ChatKeyPrefix + userId + ":" + safeScope;
            if (key.Length <= 200) return key;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(safeScope))).Substring(0, 16).ToLowerInvariant();
            var trimmed = ChatKeyPrefix + userId + ":" + hash;
            return trimmed.Length <= 200 ? trimmed : trimmed.Substring(0, 200);
        }

        public static bool IsImportConfigChatKeyForUser(string sessionKey, int userId)
        {
            if (userId <= 0 || string.IsNullOrWhiteSpace(sessionKey)) return false;
            return sessionKey.StartsWith(ChatKeyPrefix + userId + ":", StringComparison.Ordinal);
        }
    }
}
