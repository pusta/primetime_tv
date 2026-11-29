using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using PrimeTime.Server.Data;

namespace PrimeTime.Server.Security;

public enum TwoFactorCheck
{
    /// <summary>A code from the authenticator app.</summary>
    Code,

    /// <summary>A recovery code, which is now used up.</summary>
    RecoveryCode,
    Wrong,

    /// <summary>Too many wrong codes lately; nothing was checked.</summary>
    Locked,
}

/// <summary>A secret waiting for its first code before two-factor sign-in is turned on.</summary>
public sealed record TwoFactorSetup(byte[] Secret, string SetupUri, string TypedKey);

/// <summary>
/// Two-factor sign-in with an authenticator app (TOTP), plus single-use recovery codes for when the phone
/// is lost. The secret is encrypted with Data Protection, like the Jellyfin token, and recovery codes are
/// stored as hashes. If both are lost, `reset-2fa` on the server turns it off (see <see cref="ResetCommand"/>).
/// </summary>
public sealed class TwoFactor(Database database, IDataProtectionProvider protectionProvider, ILogger<TwoFactor> logger)
{
    public const int RecoveryCodeCount = 10;
    private const string Issuer = "PrimeTime";

    // Wrong codes for one account, from anywhere: after this many, codes aren't checked for a while. The
    // password has to be right before a code is checked at all, so this only slows down someone who has it.
    private const int WrongCodesAllowed = 5;
    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SetupLifetime = TimeSpan.FromMinutes(15);

    // No vowels, so codes don't spell words, and nothing that looks alike.
    private const string RecoveryAlphabet = "BCDFGHJKLMNPQRSTVWXZ23456789";

    private readonly IDataProtector _protector = protectionProvider.CreateProtector("PrimeTime.TwoFactor.Secret.v1");
    private readonly ConcurrentDictionary<long, (TwoFactorSetup Setup, DateTimeOffset Expires)> _setups = new();
    private readonly ConcurrentDictionary<long, (int Wrong, DateTimeOffset Since)> _wrongCodes = new();

    public bool IsEnabled(long adminId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT totp_secret IS NOT NULL FROM admin_users WHERE id = $id;";
        command.Parameters.AddWithValue("$id", adminId);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L) == 1;
    }

    public int RecoveryCodesLeft(long adminId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM recovery_codes WHERE admin_id = $id;";
        command.Parameters.AddWithValue("$id", adminId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>A new secret to show as a QR code. It's only kept once a code from it is entered.</summary>
    public TwoFactorSetup StartSetup(long adminId, string username)
    {
        var secret = Totp.NewSecret();
        var setup = new TwoFactorSetup(secret, Totp.SetupUri(secret, Issuer, username), Totp.FormatForTyping(secret));
        _setups[adminId] = (setup, DateTimeOffset.UtcNow + SetupLifetime);
        return setup;
    }

    /// <summary>
    /// Turns two-factor sign-in on if <paramref name="code"/> comes from the secret being set up, which shows
    /// the app has it. Returns the new recovery codes, to be shown once, or null if the code is wrong.
    /// </summary>
    public IReadOnlyList<string>? FinishSetup(long adminId, string code)
    {
        var now = DateTimeOffset.UtcNow;
        if (!_setups.TryGetValue(adminId, out var pending) || pending.Expires <= now ||
            Totp.MatchingStep(pending.Setup.Secret, Normalize(code), now) is not { } step)
        {
            return null;
        }

        _setups.TryRemove(adminId, out _);
        _wrongCodes.TryRemove(adminId, out _); // A fresh start: wrong codes for an old secret don't count.
        var codes = NewRecoveryCodes();
        using var connection = database.Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, "UPDATE admin_users SET totp_secret = $secret, totp_last_step = $step WHERE id = $id;",
            ("$secret", _protector.Protect(Convert.ToBase64String(pending.Setup.Secret))), ("$step", step), ("$id", adminId));
        ReplaceRecoveryCodes(connection, tx, adminId, codes);
        tx.Commit();
        logger.LogInformation("Two-factor sign-in was turned on");
        return codes;
    }

    /// <summary>Checks a code from the authenticator app, or a recovery code, which is then used up.</summary>
    public TwoFactorCheck Check(long adminId, string? entered)
    {
        var now = DateTimeOffset.UtcNow;
        if (_wrongCodes.TryGetValue(adminId, out var wrong) && wrong.Wrong >= WrongCodesAllowed && now - wrong.Since < LockFor)
        {
            return TwoFactorCheck.Locked;
        }

        var code = Normalize(entered);
        var result = code.Length == Totp.Digits ? CheckAppCode(adminId, code, now) : CheckRecoveryCode(adminId, code);
        if (result == TwoFactorCheck.Wrong)
        {
            _wrongCodes.AddOrUpdate(adminId, (1, now),
                (_, old) => now - old.Since >= LockFor ? (1, now) : (old.Wrong + 1, old.Since));
        }
        else
        {
            _wrongCodes.TryRemove(adminId, out _);
        }

        return result;
    }

    public IReadOnlyList<string> RenewRecoveryCodes(long adminId)
    {
        var codes = NewRecoveryCodes();
        using var connection = database.Open();
        using var tx = connection.BeginTransaction();
        ReplaceRecoveryCodes(connection, tx, adminId, codes);
        tx.Commit();
        logger.LogInformation("New two-factor recovery codes were made");
        return codes;
    }

    public void Disable(long adminId)
    {
        using var connection = database.Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, "UPDATE admin_users SET totp_secret = NULL, totp_last_step = 0 WHERE id = $id;", ("$id", adminId));
        Execute(connection, tx, "DELETE FROM recovery_codes WHERE admin_id = $id;", ("$id", adminId));
        tx.Commit();
        _wrongCodes.TryRemove(adminId, out _);
        logger.LogInformation("Two-factor sign-in was turned off");
    }

    private TwoFactorCheck CheckAppCode(long adminId, string code, DateTimeOffset now)
    {
        string? stored;
        using var connection = database.Open();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT totp_secret FROM admin_users WHERE id = $id;";
            read.Parameters.AddWithValue("$id", adminId);
            stored = read.ExecuteScalar() as string;
        }

        if (stored is null)
        {
            return TwoFactorCheck.Wrong;
        }

        var secret = Convert.FromBase64String(_protector.Unprotect(stored));
        if (Totp.MatchingStep(secret, code, now) is not { } step)
        {
            return TwoFactorCheck.Wrong;
        }

        // Only a step later than the last one accepted, so a code seen over someone's shoulder can't be reused.
        return Execute(connection, null,
                   "UPDATE admin_users SET totp_last_step = $step WHERE id = $id AND totp_last_step < $step;",
                   ("$step", step), ("$id", adminId)) == 1
            ? TwoFactorCheck.Code
            : TwoFactorCheck.Wrong;
    }

    private TwoFactorCheck CheckRecoveryCode(long adminId, string code)
    {
        if (code.Length != 10)
        {
            return TwoFactorCheck.Wrong;
        }

        using var connection = database.Open();
        return Execute(connection, null, "DELETE FROM recovery_codes WHERE admin_id = $id AND code_hash = $hash;",
                   ("$id", adminId), ("$hash", Hash(code))) == 1
            ? TwoFactorCheck.RecoveryCode
            : TwoFactorCheck.Wrong;
    }

    private static List<string> NewRecoveryCodes() =>
        Enumerable.Range(0, RecoveryCodeCount)
            .Select(_ => RandomNumberGenerator.GetString(RecoveryAlphabet, 10))
            .Select(code => $"{code[..5]}-{code[5..]}")
            .ToList();

    private static void ReplaceRecoveryCodes(SqliteConnection connection, SqliteTransaction tx, long adminId, IEnumerable<string> codes)
    {
        Execute(connection, tx, "DELETE FROM recovery_codes WHERE admin_id = $id;", ("$id", adminId));
        foreach (var code in codes)
        {
            Execute(connection, tx, "INSERT INTO recovery_codes (admin_id, code_hash) VALUES ($id, $hash);",
                ("$id", adminId), ("$hash", Hash(Normalize(code))));
        }
    }

    /// <summary>Letters and digits only, upper case, so spaces, dashes and case don't matter.</summary>
    private static string Normalize(string? code) =>
        new((code ?? "").Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    // Recovery codes are long and random, so a plain hash is enough; no slow password hash needed.
    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private static int Execute(
        SqliteConnection connection, SqliteTransaction? tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// `PrimeTime.Server reset-2fa`: turns two-factor sign-in off and signs out every browser, for an admin who
    /// lost both their phone and their recovery codes. Only someone who can run commands in the container can
    /// use it, the same people who can read the setup code from the log.
    /// </summary>
    public static class ResetCommand
    {
        public static int Run(PrimeTimeOptions options)
        {
            if (!File.Exists(options.DatabasePath))
            {
                Console.Error.WriteLine($"No PrimeTime database at {options.DatabasePath}.");
                return 1;
            }

            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = options.DatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                ForeignKeys = true,
            }.ToString();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var tx = connection.BeginTransaction();
            try
            {
                Execute(connection, tx, "UPDATE admin_users SET totp_secret = NULL, totp_last_step = 0;");
                Execute(connection, tx, "DELETE FROM recovery_codes;");
                Execute(connection, tx, "DELETE FROM sessions;");
            }
            catch (SqliteException ex)
            {
                Console.Error.WriteLine($"Couldn't turn off two-factor sign-in: {ex.Message}");
                Console.Error.WriteLine("Start this version of PrimeTime once first, so it can update its database.");
                return 1;
            }

            tx.Commit();
            Console.WriteLine("Two-factor sign-in is off, and every browser has been signed out.");
            Console.WriteLine("Sign in with your username and password, then turn it on again under Settings → Account.");
            return 0;
        }
    }
}
