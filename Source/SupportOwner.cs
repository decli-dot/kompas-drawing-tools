using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KompasDrawingTools;

// The program contains only the recipient's public CNG key. The portable key
// backup and the envelope in a report have distinct formats and keys.
internal static class SupportOwner
{
    internal static string LocalKey => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KompasDrawingTools", "SupportOwner.v1.dpapi");
    private static readonly byte[] Map = Encoding.ASCII.GetBytes("KDTMAP01");
    private static readonly byte[] Backup = Encoding.ASCII.GetBytes("KDTKEY01");
    private const int Wrapped = 384;
    private static byte[] RandomBytes(int size)
    {
        byte[] bytes = new byte[size];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(bytes);
        return bytes;
    }

    private static byte[] PublicKey()
    {
        using var stream = typeof(SupportOwner).Assembly.GetManifestResourceStream("SupportOwner.public")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    // Encrypt-then-MAC. The version, key envelope/salt, IV and ciphertext
    // are authenticated together. Never decrypt a failed MAC.
    private static byte[] Seal(byte[] type, byte[] header, byte[] secret, byte[] plain)
    {
        using var aes = Aes.Create();
        aes.Key = secret.Take(32).ToArray();
        aes.GenerateIV();
        using var encrypt = aes.CreateEncryptor();
        byte[] cipher = encrypt.TransformFinalBlock(plain, 0, plain.Length);
        using var all = new MemoryStream();
        foreach (var field in new[] { type, header, aes.IV, cipher }) all.Write(field, 0, field.Length);
        using var hmac = new HMACSHA256(secret.Skip(32).ToArray());
        var tag = hmac.ComputeHash(all.GetBuffer(), 0, (int)all.Length);
        all.Write(tag, 0, tag.Length);
        return all.ToArray();
    }

    private static byte[] Open(byte[] data, int offset, byte[] secret)
    {
        if (secret.Length != 64) throw new CryptographicException();
        using var hmac = new HMACSHA256(secret.Skip(32).ToArray());
        var tag = hmac.ComputeHash(data, 0, data.Length - 32);
        int diff = 0;
        for (int i = 0; i < 32; i++) diff |= tag[i] ^ data[data.Length - 32 + i];
        if (diff != 0) throw new CryptographicException();
        using var aes = Aes.Create();
        aes.Key = secret.Take(32).ToArray();
        aes.IV = data.Skip(offset).Take(16).ToArray();
        using var decrypt = aes.CreateDecryptor();
        return decrypt.TransformFinalBlock(data, offset + 16, data.Length - offset - 48);
    }

    internal static byte[] Encrypt(byte[] plain)
    {
        using var key = CngKey.Import(PublicKey(), CngKeyBlobFormat.GenericPublicBlob);
        using var rsa = new RSACng(key);
        byte[] secret = RandomBytes(64);
        try { return Seal(Map, rsa.Encrypt(secret, RSAEncryptionPadding.OaepSHA256), secret, plain); }
        finally { Array.Clear(secret, 0, secret.Length); }
    }

    private static byte[] Derive(string password, byte[] salt)
    {
        using var kdf = new Rfc2898DeriveBytes(password, salt, 600000, HashAlgorithmName.SHA512);
        return kdf.GetBytes(64);
    }

    private static byte[] LoadLocal() => ProtectedData.Unprotect(File.ReadAllBytes(LocalKey), null, DataProtectionScope.CurrentUser);

    private static CngKey Validate(byte[] blob)
    {
        var key = CngKey.Import(blob, CngKeyBlobFormat.GenericPrivateBlob);
        if (key.Export(CngKeyBlobFormat.GenericPublicBlob).SequenceEqual(PublicKey())) return key;
        key.Dispose();
        throw new CryptographicException();
    }

    internal static void Export(string path, string password)
    {
        if (password.Trim().Length < 14) throw new UserInputException("Для ключа нужен пароль длиной от 14 символов.");
        byte[] salt = RandomBytes(32);
        var secret = Derive(password, salt);
        var privateKey = LoadLocal();
        try
        {
            using var key = Validate(privateKey);
            var encrypted = Seal(Backup, salt, secret, privateKey);
            using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(encrypted, 0, encrypted.Length);
        }
        finally
        {
            Array.Clear(privateKey, 0, privateKey.Length);
            Array.Clear(secret, 0, secret.Length);
        }
    }

    private static byte[] LoadPortable(string file, string password)
    {
        if (new FileInfo(file).Length > 16384) throw new CryptographicException();
        var data = File.ReadAllBytes(file);
        if (data.Length < 104 || !data.Take(8).SequenceEqual(Backup)) throw new CryptographicException();
        var secret = Derive(password, data.Skip(8).Take(32).ToArray());
        try { return Open(data, 40, secret); }
        finally { Array.Clear(secret, 0, secret.Length); }
    }

    internal static byte[] Decrypt(byte[] data, string keyFile, string password)
    {
        if (data.Length < 8 + Wrapped + 64 || !data.Take(8).SequenceEqual(Map)) throw new CryptographicException();
        var blob = keyFile.Length == 0 ? LoadLocal() : LoadPortable(keyFile, password);
        try
        {
            using var key = Validate(blob);
            using var rsa = new RSACng(key);
            var secret = rsa.Decrypt(data.Skip(8).Take(Wrapped).ToArray(), RSAEncryptionPadding.OaepSHA256);
            try { return Open(data, 8 + Wrapped, secret); }
            finally { Array.Clear(secret, 0, secret.Length); }
        }
        finally { Array.Clear(blob, 0, blob.Length); }
    }
}
