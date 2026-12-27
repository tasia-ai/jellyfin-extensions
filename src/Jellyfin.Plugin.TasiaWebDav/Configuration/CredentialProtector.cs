using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.TasiaWebDav.Configuration;

/// <summary>
/// Protects sensitive credential values at rest using AES-256-GCM with a
/// persistent random key in the Jellyfin data directory. Legacy values remain readable on their original host.
/// </summary>
public class CredentialProtector : IDisposable
{
    private static readonly Lazy<CredentialProtector> Instance = new(() => new CredentialProtector());
    private readonly byte[] _key;
    private readonly Lazy<byte[]>? _persistent;
    private const string Prefix = "v2:";

    public CredentialProtector(string dataPath) : this()
    {
        if (!Path.IsPathFullyQualified(dataPath)) throw new ArgumentException("Expected an absolute Jellyfin data path.");
        _persistent = new Lazy<byte[]>(() => LoadKey(dataPath));
    }

    private static byte[] LoadKey(string dataPath)
    {
        Directory.CreateDirectory(dataPath);
        var path = Path.Combine(dataPath, "tasia-webdav-credentials.key");
        if (!File.Exists(path))
        {
            var temp = path + "." + Guid.NewGuid().ToString("N");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using (var stream = new FileStream(temp, options))
                {
                    stream.Write(RandomNumberGenerator.GetBytes(32));
                    stream.Flush(true);
                }
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temp); }
        }
        var key = File.ReadAllBytes(path);
        if (key.Length != 32) throw new InvalidDataException("Invalid WebDAV credential key file.");
        return key;
    }

    internal string? Upgrade(string? value)
    {
        if (_persistent == null || string.IsNullOrEmpty(value) || value.StartsWith(Prefix, StringComparison.Ordinal)) return value;
        var plaintext = Decrypt(value);
        return plaintext == null ? value : Encrypt(plaintext);
    }

    private CredentialProtector()
    {
        _key = DeriveKey();
    }

    /// <summary>
    /// Gets the singleton instance.
    /// </summary>
    public static CredentialProtector Current => Instance.Value;

    /// <summary>
    /// Encrypts a plaintext value and returns a base64-encoded ciphertext.
    /// </summary>
    /// <param name="plaintext">The plaintext to encrypt.</param>
    /// <returns>A base64-encoded ciphertext, or null if plaintext is null.</returns>
    public string? Encrypt(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return null;
        }

        using var aes = new AesGcm(_persistent?.Value ?? _key, 16);
        var nonce = new byte[12];
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(nonce);
        }

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[16];
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        var output = new byte[nonce.Length + ciphertext.Length + tag.Length];
        Buffer.BlockCopy(nonce, 0, output, 0, nonce.Length);
        Buffer.BlockCopy(ciphertext, 0, output, nonce.Length, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, output, nonce.Length + ciphertext.Length, tag.Length);
        return (_persistent == null ? "" : Prefix) + Convert.ToBase64String(output);
    }

    /// <summary>
    /// Decrypts a base64-encoded ciphertext back to plaintext.
    /// </summary>
    /// <param name="ciphertext">The base64-encoded ciphertext.</param>
    /// <returns>The decrypted plaintext, or null if ciphertext is null or empty.</returns>
    public string? Decrypt(string? ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext))
        {
            return null;
        }

        try
        {
            var current = ciphertext.StartsWith(Prefix, StringComparison.Ordinal);
            if (current && _persistent == null) return null;
            var output = Convert.FromBase64String(current ? ciphertext[Prefix.Length..] : ciphertext);
            if (output.Length < 12 + 16)
            {
                return null;
            }

            var nonce = new byte[12];
            var ciphertextBytes = new byte[output.Length - 12 - 16];
            var tag = new byte[16];
            Buffer.BlockCopy(output, 0, nonce, 0, 12);
            Buffer.BlockCopy(output, 12, ciphertextBytes, 0, ciphertextBytes.Length);
            Buffer.BlockCopy(output, output.Length - 16, tag, 0, 16);

            using var aes = new AesGcm(current ? _persistent!.Value : _key, 16);
            var plaintext = new byte[ciphertextBytes.Length];
            aes.Decrypt(nonce, ciphertextBytes, tag, plaintext);
            return Encoding.UTF8.GetString(plaintext);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] DeriveKey()
    {
        var material = new List<byte>();
        try
        {
            // Machine-specific source so the key is bound to this host.
            var machineIdPath = "/etc/machine-id";
            if (File.Exists(machineIdPath))
            {
                material.AddRange(Encoding.UTF8.GetBytes(File.ReadAllText(machineIdPath).Trim()));
            }
        }
        catch
        {
            // Ignore and fall back to environment.
        }

        material.AddRange(Encoding.UTF8.GetBytes(Environment.MachineName));
        material.AddRange(Encoding.UTF8.GetBytes("Tasia.WebDAV.CredentialProtector.v1"));

        using var sha = SHA256.Create();
        return sha.ComputeHash(material.ToArray());
    }

    public void Dispose()
    {
        // Nothing to dispose beyond the key array, which is GC-collected.
    }
}
