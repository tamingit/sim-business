using System.Security.Cryptography;
using System.Text;
using Tx.Server;

namespace Tx.Desktop;

/// <summary>
/// Encrypts saved passwords with Windows DPAPI for the current Windows account. A settings file
/// copied to another account or computer can't be decrypted; the app then asks for the password again.
/// </summary>
internal sealed class DpapiProtector : ISecretProtector
{
    private const string Prefix = "dpapi:";
    // Keeps the app's former name on purpose: changing it would make passwords saved before the rename unreadable.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TransactionalExample.Passwords.v1");
    private readonly PlainTextProtector _legacy = new();

    public string Protect(string plain)
    {
        if (plain.Length == 0) return "";
        var sealedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(sealedBytes);
    }

    public string Unprotect(string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return _legacy.Unprotect(stored);
        try
        {
            var plain = ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            // Saved by another Windows account: treat as no saved password.
            return "";
        }
    }
}
