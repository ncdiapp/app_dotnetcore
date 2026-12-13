using System;
using System.Configuration;
using APP.Framework;
using System.Security.Cryptography;
using System.Text;

namespace App.BL
{
    /// <summary>
    /// Encryption for secrets stored in the database (data-source connection strings, MCP headers,
    /// tenant credentials). Key is appSettings["AppConnectionStringEncryptionKey"].
    ///
    /// Formats:
    ///   "AES:"  – v1: AES-256-CBC, key = SHA-256(key text). Not authenticated. Always readable.
    ///   "AES2:" – v2: AES-256-GCM (authenticated), key = HKDF-SHA256(key text). Payload = nonce(12) | tag(16) | cipher.
    /// Decrypt accepts both and plaintext (legacy rows). Encrypt writes v1 unless
    /// appSettings["Security:EncryptionVersion"] = 2, so hosted installs keep producing values
    /// that older binaries can read; packaged self-host installs are configured for v2.
    /// </summary>
    public static class AppConnectionStringEncryptionBL
    {
        private const string PrefixV1 = "AES:";
        private const string PrefixV2 = "AES2:";
        private const string HkdfInfo = "AppAI.SecretEncryption.v2";
        private const int NonceSize = 12, TagSize = 16;

        private static string ConfiguredKey()
        {
            string raw = AppConfig.Get("AppConnectionStringEncryptionKey") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException(
                    "AppConnectionStringEncryptionKey is not configured in appSettings.");
            return raw;
        }

        private static int ConfiguredVersion() =>
            string.Equals(AppConfig.Get("Security.EncryptionVersion"), "2", StringComparison.Ordinal) ? 2 : 1;

        public static string Encrypt(string plainText) => Encrypt(plainText, ConfiguredKey(), ConfiguredVersion());

        public static string Decrypt(string cipherText) =>
            IsEncrypted(cipherText) ? Decrypt(cipherText, ConfiguredKey()) : cipherText;

        public static string Encrypt(string plainText, string keyText, int version)
        {
            if (string.IsNullOrEmpty(plainText) || IsEncrypted(plainText))
                return plainText; // empty, or already encrypted
            return version == 2 ? EncryptV2(plainText, keyText) : EncryptV1(plainText, keyText);
        }

        public static string Decrypt(string cipherText, string keyText)
        {
            if (string.IsNullOrEmpty(cipherText)) return cipherText;
            if (cipherText.StartsWith(PrefixV2, StringComparison.Ordinal))
                return DecryptV2(cipherText.Substring(PrefixV2.Length), keyText);
            if (cipherText.StartsWith(PrefixV1, StringComparison.Ordinal))
                return DecryptV1(cipherText.Substring(PrefixV1.Length), keyText);
            return cipherText; // legacy plaintext — pass through
        }

        public static bool IsEncrypted(string value) =>
            !string.IsNullOrEmpty(value)
            && (value.StartsWith(PrefixV1, StringComparison.Ordinal) || value.StartsWith(PrefixV2, StringComparison.Ordinal));

        private static byte[] KeyV1(string keyText)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(Encoding.UTF8.GetBytes(keyText));
        }

        private static byte[] KeyV2(string keyText) =>
            HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(keyText), 32,
                salt: null, info: Encoding.UTF8.GetBytes(HkdfInfo));

        private static string EncryptV1(string plainText, string keyText)
        {
            using (var aes = Aes.Create())
            {
                aes.Key = KeyV1(keyText);
                aes.GenerateIV();
                using (var enc = aes.CreateEncryptor())
                {
                    byte[] plain = Encoding.UTF8.GetBytes(plainText);
                    byte[] cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
                    byte[] payload = new byte[aes.IV.Length + cipher.Length];
                    Buffer.BlockCopy(aes.IV, 0, payload, 0, aes.IV.Length);
                    Buffer.BlockCopy(cipher, 0, payload, aes.IV.Length, cipher.Length);
                    return PrefixV1 + Convert.ToBase64String(payload);
                }
            }
        }

        private static string DecryptV1(string base64, string keyText)
        {
            byte[] payload = Convert.FromBase64String(base64);
            using (var aes = Aes.Create())
            {
                aes.Key = KeyV1(keyText);
                byte[] iv = new byte[aes.BlockSize / 8];
                byte[] cipher = new byte[payload.Length - iv.Length];
                Buffer.BlockCopy(payload, 0, iv, 0, iv.Length);
                Buffer.BlockCopy(payload, iv.Length, cipher, 0, cipher.Length);
                aes.IV = iv;
                using (var dec = aes.CreateDecryptor())
                    return Encoding.UTF8.GetString(dec.TransformFinalBlock(cipher, 0, cipher.Length));
            }
        }

        private static string EncryptV2(string plainText, string keyText)
        {
            byte[] plain = Encoding.UTF8.GetBytes(plainText);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] tag = new byte[TagSize];
            byte[] cipher = new byte[plain.Length];
            using (var gcm = new AesGcm(KeyV2(keyText), TagSize))
                gcm.Encrypt(nonce, plain, cipher, tag);
            byte[] payload = new byte[NonceSize + TagSize + cipher.Length];
            Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
            Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
            Buffer.BlockCopy(cipher, 0, payload, NonceSize + TagSize, cipher.Length);
            return PrefixV2 + Convert.ToBase64String(payload);
        }

        private static string DecryptV2(string base64, string keyText)
        {
            byte[] payload = Convert.FromBase64String(base64);
            if (payload.Length < NonceSize + TagSize)
                throw new CryptographicException("Encrypted value is too short.");
            byte[] nonce = new byte[NonceSize], tag = new byte[TagSize];
            byte[] cipher = new byte[payload.Length - NonceSize - TagSize];
            Buffer.BlockCopy(payload, 0, nonce, 0, NonceSize);
            Buffer.BlockCopy(payload, NonceSize, tag, 0, TagSize);
            Buffer.BlockCopy(payload, NonceSize + TagSize, cipher, 0, cipher.Length);
            byte[] plain = new byte[cipher.Length];
            using (var gcm = new AesGcm(KeyV2(keyText), TagSize))
                gcm.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
    }
}
