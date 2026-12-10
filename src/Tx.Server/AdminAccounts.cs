using System.Globalization;
using System.Security.Cryptography;
using Tx.Core.Data;

namespace Tx.Server;

/// <summary>The web app's own accounts. Only admins exist; staff users can't sign in to the web app.</summary>
public sealed class AdminAccounts
{
    private const int Iterations = 100_000;
    private readonly IDb _db;

    public AdminAccounts(IDb db) => _db = db;

    public async Task<bool> AnyAsync() => await _db.LongAsync("select count(*)::text from app.admin_users") > 0;

    public async Task<string?> CreateFirstAsync(string email, string password)
    {
        email = email.Trim();
        if (!IsEmail(email)) return "Enter a valid email.";
        if (password.Length < 8) return "Use a password of at least 8 characters.";
        if (await AnyAsync()) return "Setup is already complete. Sign in instead.";
        await _db.ExecuteAsync(
            "insert into app.admin_users (email, password_hash) values (@email, @hash)",
            new Args { ["email"] = email, ["hash"] = Hash(password) });
        return null;
    }

    /// <summary>Returns the admin's email if the password matches.</summary>
    public async Task<string?> VerifyAsync(string email, string password)
    {
        var rows = await _db.QueryAsync(
            "select a.email, a.password_hash from app.admin_users a where lower(a.email) = lower(@email)",
            new Args { ["email"] = email.Trim() });
        if (rows.Count == 0 || !Check(password, rows[0][1]!)) return null;
        await _db.ExecuteAsync("update app.admin_users set last_sign_in = now() where lower(email) = lower(@email)", new Args { ["email"] = email.Trim() });
        return rows[0][0];
    }

    public async Task<string?> ChangePasswordAsync(string email, string current, string next)
    {
        if (await VerifyAsync(email, current) == null) return "The current password is wrong.";
        if (next.Length < 8) return "Use a password of at least 8 characters.";
        await _db.ExecuteAsync("update app.admin_users set password_hash = @hash where lower(email) = lower(@email)",
            new Args { ["email"] = email, ["hash"] = Hash(next) });
        return null;
    }

    public static bool IsEmail(string s)
    {
        var at = s.IndexOf('@');
        return at > 0 && at < s.Length - 1 && !s.Contains(' ') && s.IndexOf('@', at + 1) < 0;
    }

    private static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool Check(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256") return false;
        int iterations = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
