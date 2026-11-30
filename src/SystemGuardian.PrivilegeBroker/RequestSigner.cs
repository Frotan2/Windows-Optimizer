using System.Security.Cryptography;
using System.Text;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// Signs and verifies broker request envelopes. The shared secret is protected
/// with DPAPI so it never sits in plaintext on disk. A release build would
/// replace this with an Authenticode-validated caller identity; the allow-list
/// and parameter validation remain the real security boundary.
/// </summary>
public sealed class RequestSigner
{
    private static readonly byte[] Scope = Encoding.UTF8.GetBytes("SystemGuardian-Broker-v1");
    private readonly byte[] _key;

    /// <param name="ephemeral">
    /// When true, uses a random in-memory key instead of the persisted
    /// machine-scoped DPAPI key. Tests use this to simulate a *different*
    /// holder of signing material (two default instances would load the same
    /// persisted key and verify each other's signatures).
    /// </param>
    public RequestSigner(bool ephemeral = false)
    {
        _key = ephemeral ? RandomNumberGenerator.GetBytes(32) : LoadOrCreateKey();
    }

    public string Sign(string payload)
    {
        var msg = Encoding.UTF8.GetBytes(payload);
        using var hmac = new HMACSHA256(_key);
        return Convert.ToBase64String(hmac.ComputeHash(msg));
    }

    public bool Verify(string payload, string signature)
    {
        var expected = Sign(payload);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
    }

    private static byte[] LoadOrCreateKey()
    {
        // Machine-scoped DPAPI protected secret. Admin-only readable effectively.
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SystemGuardian", "broker.key");
        try
        {
            if (File.Exists(path))
            {
                var blob = File.ReadAllBytes(path);
                return ProtectedData.Unprotect(blob, Scope, DataProtectionScope.LocalMachine);
            }
            var key = RandomNumberGenerator.GetBytes(32);
            var protectedKey = ProtectedData.Protect(key, Scope, DataProtectionScope.LocalMachine);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, protectedKey);
            return key;
        }
        catch
        {
            // Fallback: ephemeral key (survives only this process; safe by construction).
            return RandomNumberGenerator.GetBytes(32);
        }
    }
}
