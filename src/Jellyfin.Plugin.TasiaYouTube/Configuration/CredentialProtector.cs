using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.TasiaYouTube.Configuration;

/// <summary>
/// Protects sensitive YouTube API credentials at rest using AES-256-GCM.
/// </summary>
public class CredentialProtector : IDisposable
{
    private static readonly Lazy<CredentialProtector> Instance = new(() => new CredentialProtector());
    private readonly byte[] _key;
    private static CredentialProtector? _installed;
    internal static void Initialize(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder,"youtube.key");
        if (!File.Exists(path))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(path,options);
            stream.Write(RandomNumberGenerator.GetBytes(32));
        }
        var key=File.ReadAllBytes(path);
        if (key.Length!=32) throw new InvalidDataException("Invalid YouTube credential key file.");
        _installed=new CredentialProtector(key);
    }

    private CredentialProtector(byte[] key) => _key=key;


    private CredentialProtector()
    {
        _key = DeriveKey();
    }

    public static CredentialProtector Current => _installed ?? Instance.Value;

    public string? Encrypt(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return null;
        }

        using var aes = new AesGcm(_key,16);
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
        return (ReferenceEquals(this,_installed) ? "v2:" : "") + Convert.ToBase64String(output);
    }

    public string? Decrypt(string? ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext))
        {
            return null;
        }

        try
        {
            if (ciphertext.StartsWith("v2:",StringComparison.Ordinal)) ciphertext=ciphertext[3..];
            else if (ReferenceEquals(this,_installed)) return Instance.Value.Decrypt(ciphertext);
            var output = Convert.FromBase64String(ciphertext);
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

            using var aes = new AesGcm(_key,16);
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
            var machineIdPath = "/etc/machine-id";
            if (File.Exists(machineIdPath))
            {
                material.AddRange(Encoding.UTF8.GetBytes(File.ReadAllText(machineIdPath).Trim()));
            }
        }
        catch { }

        material.AddRange(Encoding.UTF8.GetBytes(Environment.MachineName));
        material.AddRange(Encoding.UTF8.GetBytes("Tasia.YouTube.CredentialProtector.v1"));

        using var sha = SHA256.Create();
        return sha.ComputeHash(material.ToArray());
    }

    public void Dispose() { }
}
