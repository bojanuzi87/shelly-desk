using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace ShellyDesk;

[SupportedOSPlatform("linux")]
internal static class LinuxSecrets
{
    private const string Prefix = "linux-v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static string Protect(byte[] plaintext)
    {
        var key = LoadKey(create: true);
        try
        {
            var frame = new byte[NonceSize + TagSize + plaintext.Length];
            RandomNumberGenerator.Fill(frame.AsSpan(0, NonceSize));
            using var cipher = new AesGcm(key, TagSize);
            cipher.Encrypt(frame.AsSpan(0, NonceSize), plaintext, frame.AsSpan(NonceSize + TagSize), frame.AsSpan(NonceSize, TagSize));
            return Prefix + Convert.ToBase64String(frame);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static byte[] Unprotect(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) throw new CryptographicException();
        var frame = Convert.FromBase64String(value[Prefix.Length..]);
        if (frame.Length < NonceSize + TagSize) throw new CryptographicException();
        var key = LoadKey(create: false);
        var plaintext = new byte[frame.Length - NonceSize - TagSize];
        try
        {
            using var cipher = new AesGcm(key, TagSize);
            cipher.Decrypt(frame.AsSpan(0, NonceSize), frame.AsSpan(NonceSize + TagSize), frame.AsSpan(NonceSize, TagSize), plaintext);
            return plaintext;
        }
        catch { CryptographicOperations.ZeroMemory(plaintext); throw; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] LoadKey(bool create)
    {
        var folder = AvaloniaApp.Profile;
        var path = Path.Combine(folder, ".secrets-key");
        if (create && !File.Exists(path))
        {
            Directory.CreateDirectory(folder, PrivateFile | UnixFileMode.UserExecute);
            var temporary = Path.Combine(folder, $".key-{Guid.NewGuid():N}");
            var secret = RandomNumberGenerator.GetBytes(32);
            try
            {
                using (var stream = new FileStream(temporary, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = PrivateFile
                })) stream.Write(secret);
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
                File.Delete(temporary);
            }
        }
        if ((File.GetUnixFileMode(path) & ~PrivateFile) != 0) throw new CryptographicException();
        var key = File.ReadAllBytes(path);
        if (key.Length == 32) return key;
        CryptographicOperations.ZeroMemory(key);
        throw new CryptographicException();
    }
}
