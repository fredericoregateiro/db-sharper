using System.Security.Cryptography;
using System.Text;

namespace DbSharper.Core.Storage;

public sealed class PlatformSecretProtector : ISecretProtector
{
    private const string DpapiPrefix = "dpapi:";
    private const string AesPrefix = "aes:";
    private readonly string _keyFilePath;
    private readonly object _keyLock = new();

    public PlatformSecretProtector(string? storageRoot = null)
    {
        var root = storageRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "db-sharper");
        _keyFilePath = Path.Combine(root, ".secret.key");
    }

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(plaintext);

        if (OperatingSystem.IsWindows())
        {
            var cipher = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return DpapiPrefix + Convert.ToBase64String(cipher);
        }

        return ProtectWithAesGcm(bytes);
    }

    public string Unprotect(string protectedText)
    {
        if (string.IsNullOrEmpty(protectedText))
            return string.Empty;

        if (protectedText.StartsWith(DpapiPrefix, StringComparison.Ordinal))
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("DPAPI-protected credentials can only be decrypted on Windows.");

            var cipher = Convert.FromBase64String(protectedText[DpapiPrefix.Length..]);
            var plain = ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }

        if (protectedText.StartsWith(AesPrefix, StringComparison.Ordinal))
            return UnprotectWithAesGcm(protectedText[AesPrefix.Length..]);

        return protectedText;
    }

    private string ProtectWithAesGcm(byte[] plaintext)
    {
        var key = GetOrCreateAesKey();
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];

        using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        var combined = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, combined, nonce.Length + tag.Length, ciphertext.Length);

        return AesPrefix + Convert.ToBase64String(combined);
    }

    private string UnprotectWithAesGcm(string base64Payload)
    {
        var key = GetOrCreateAesKey();
        var combined = Convert.FromBase64String(base64Payload);
        int nonceLen = AesGcm.NonceByteSizes.MaxSize;
        int tagLen = AesGcm.TagByteSizes.MaxSize;

        var nonce = combined.AsSpan(0, nonceLen);
        var tag = combined.AsSpan(nonceLen, tagLen);
        var ciphertext = combined.AsSpan(nonceLen + tagLen);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, tagLen);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    private byte[] GetOrCreateAesKey()
    {
        lock (_keyLock)
        {
            var dir = Path.GetDirectoryName(_keyFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(_keyFilePath))
            {
                var existing = Convert.FromBase64String(File.ReadAllText(_keyFilePath).Trim());
                if (existing.Length == 32)
                    return existing;
            }

            var newKey = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(_keyFilePath, Convert.ToBase64String(newKey));
            return newKey;
        }
    }
}
