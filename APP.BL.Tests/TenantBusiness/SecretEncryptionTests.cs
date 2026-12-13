using System;
using System.Security.Cryptography;
using App.BL;
using APP.Framework;
using Xunit;

namespace APP.BL.Tests.TenantBusiness
{
    public class SecretEncryptionTests
    {
        const string KeyA = "key-A-0123456789abcdef0123456789abcdef";
        const string KeyB = "key-B-0123456789abcdef0123456789abcdef";

        [Theory]
        [InlineData(1, "AES:")]
        [InlineData(2, "AES2:")]
        public void RoundTrip_UsesRequestedFormat(int version, string prefix)
        {
            string enc = AppConnectionStringEncryptionBL.Encrypt("Server=x;Password=p@ss", KeyA, version);
            Assert.StartsWith(prefix, enc);
            Assert.Equal("Server=x;Password=p@ss", AppConnectionStringEncryptionBL.Decrypt(enc, KeyA));
        }

        [Fact]
        public void V2_SamePlaintext_GivesDifferentCiphertext()
        {
            Assert.NotEqual(AppConnectionStringEncryptionBL.Encrypt("s", KeyA, 2), AppConnectionStringEncryptionBL.Encrypt("s", KeyA, 2));
        }

        [Fact]
        public void V2_WrongKey_Throws()
        {
            string enc = AppConnectionStringEncryptionBL.Encrypt("secret", KeyA, 2);
            Assert.ThrowsAny<CryptographicException>(() => AppConnectionStringEncryptionBL.Decrypt(enc, KeyB));
        }

        [Fact]
        public void V2_TamperedValue_Throws()
        {
            string enc = AppConnectionStringEncryptionBL.Encrypt("secret", KeyA, 2);
            byte[] raw = Convert.FromBase64String(enc.Substring("AES2:".Length));
            raw[raw.Length - 1] ^= 1;
            Assert.ThrowsAny<CryptographicException>(() =>
                AppConnectionStringEncryptionBL.Decrypt("AES2:" + Convert.ToBase64String(raw), KeyA));
        }

        [Fact]
        public void PlainText_PassesThroughAndIsNotRewrapped()
        {
            Assert.Equal("plain", AppConnectionStringEncryptionBL.Decrypt("plain", KeyA));
            string enc = AppConnectionStringEncryptionBL.Encrypt("x", KeyA, 2);
            Assert.Equal(enc, AppConnectionStringEncryptionBL.Encrypt(enc, KeyA, 1));
            Assert.Equal("", AppConnectionStringEncryptionBL.Encrypt("", KeyA, 2));
        }

        // Pins the v1 format: a value written by the previous release must still open.
        [Fact]
        public void V1_ValueFromEarlierRelease_StillDecrypts()
        {
            using var aes = Aes.Create();
            using var sha = SHA256.Create();
            aes.Key = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(KeyA));
            aes.GenerateIV();
            byte[] plain = System.Text.Encoding.UTF8.GetBytes("legacy");
            byte[] cipher = aes.CreateEncryptor().TransformFinalBlock(plain, 0, plain.Length);
            byte[] payload = new byte[16 + cipher.Length];
            Buffer.BlockCopy(aes.IV, 0, payload, 0, 16);
            Buffer.BlockCopy(cipher, 0, payload, 16, cipher.Length);
            Assert.Equal("legacy", AppConnectionStringEncryptionBL.Decrypt("AES:" + Convert.ToBase64String(payload), KeyA));
        }

        [Fact]
        public void IsEncrypted_RecognisesBothFormats()
        {
            Assert.True(AppConnectionStringEncryptionBL.IsEncrypted("AES:abc"));
            Assert.True(AppConnectionStringEncryptionBL.IsEncrypted("AES2:abc"));
            Assert.False(AppConnectionStringEncryptionBL.IsEncrypted("aes:abc"));
            Assert.False(AppConnectionStringEncryptionBL.IsEncrypted(null));
        }

        [Fact]
        public void ConfigProtector_RoundTrip_AndLeavesPlainValuesAlone()
        {
            if (!OperatingSystem.IsWindows()) return;
            string p = ConfigProtector.Protect("my-secret");
            Assert.StartsWith("dpapi:", p);
            Assert.DoesNotContain("my-secret", p);
            Assert.Equal("my-secret", ConfigProtector.Unprotect(p));
            Assert.Equal("plain", ConfigProtector.Unprotect("plain"));
        }

        [Fact]
        public void ConfigProtector_DamagedValue_GivesClearError()
        {
            if (!OperatingSystem.IsWindows()) return;
            var entries = new[] { new System.Collections.Generic.KeyValuePair<string, string>("A:B", "dpapi:AAAA") };
            var ex = Assert.Throws<InvalidOperationException>(() => ConfigProtector.UnprotectAll(entries));
            Assert.Contains("A:B", ex.Message);
        }
    }
}
