using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace PrimeTime.Server.Security;

/// <summary>
/// Commands for an admin who's locked out, run in the container with
/// <c>docker compose exec primetime dotnet PrimeTime.Server.dll &lt;command&gt;</c>:
/// <list type="bullet">
/// <item><c>reset-password</c> gives the admin a new random password, printed once.</item>
/// <item><c>reset-2fa</c> turns two-factor sign-in off.</item>
/// </list>
/// Both sign out every browser. Only someone who can run commands on the server can use them, the same
/// people who can read the setup code from the log. They change the database directly, so they work while
/// PrimeTime is running; the output goes to the terminal only, never to PrimeTime's log.
/// </summary>
public static class RecoveryCommands
{
    public const string ResetPassword = "reset-password";
    public const string ResetTwoFactor = "reset-2fa";

    public static readonly IReadOnlySet<string> Names = new HashSet<string> { ResetPassword, ResetTwoFactor };

    // No characters that look alike, in groups of four so it's easy to read off the screen.
    private const string PasswordAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int PasswordGroups = 4;

    public static int Run(string name, PrimeTimeOptions options)
    {
        if (!File.Exists(options.DatabasePath))
        {
            Console.Error.WriteLine($"No PrimeTime TV database at {options.DatabasePath}.");
            return 1;
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = options.DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
        }.ToString());
        connection.Open();

        try
        {
            return name == ResetPassword ? RunResetPassword(connection) : RunResetTwoFactor(connection);
        }
        catch (SqliteException ex)
        {
            Console.Error.WriteLine($"Couldn't change the account: {ex.Message}");
            Console.Error.WriteLine("Start this version of PrimeTime TV once first, so it can update its database.");
            return 1;
        }
    }

    /// <summary>
    /// A new random password, as if it had been changed in Settings: every browser is signed out, every app
    /// unlinked, and links still waiting are cancelled. Two-factor sign-in, if it's on, stays on.
    /// </summary>
    private static int RunResetPassword(SqliteConnection connection)
    {
        using var tx = connection.BeginTransaction();
        string? username;
        using (var read = Command(connection, tx, "SELECT username FROM admin_users ORDER BY id LIMIT 1;"))
        {
            username = read.ExecuteScalar() as string;
        }

        if (username is null)
        {
            Console.Error.WriteLine("There's no admin account yet. Open PrimeTime TV in a browser and create one with");
            Console.Error.WriteLine("the setup code from its log: docker compose logs primetime");
            return 1;
        }

        var password = string.Join('-', Enumerable.Range(0, PasswordGroups)
            .Select(_ => RandomNumberGenerator.GetString(PasswordAlphabet, 4)));
        using (var update = Command(connection, tx, "UPDATE admin_users SET password_hash = $hash WHERE username = $username;"))
        {
            update.Parameters.AddWithValue("$hash", PasswordHashing.Hash(password));
            update.Parameters.AddWithValue("$username", username);
            update.ExecuteNonQuery();
        }

        Execute(connection, tx, "DELETE FROM sessions;");
        Execute(connection, tx, "DELETE FROM device_tokens;");
        Execute(connection, tx, "DELETE FROM device_links;");
        bool twoFactorOn;
        using (var read = Command(connection, tx, "SELECT EXISTS (SELECT 1 FROM admin_users WHERE totp_secret IS NOT NULL);"))
        {
            twoFactorOn = Convert.ToInt64(read.ExecuteScalar()) == 1;
        }

        tx.Commit();

        Console.WriteLine("The admin password has been reset. Every browser has been signed out and every app unlinked.");
        Console.WriteLine();
        Console.WriteLine($"  Username: {username}");
        Console.WriteLine($"  Password: {password}");
        Console.WriteLine();
        Console.WriteLine("Sign in with these, then choose a new password under Settings → Account.");
        if (twoFactorOn)
        {
            Console.WriteLine($"Two-factor sign-in is still on. If you can't get a code, run {ResetTwoFactor} as well.");
        }

        return 0;
    }

    /// <summary>Turns two-factor sign-in off, deletes the recovery codes, and signs out every browser.</summary>
    private static int RunResetTwoFactor(SqliteConnection connection)
    {
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, "UPDATE admin_users SET totp_secret = NULL, totp_last_step = 0;");
        Execute(connection, tx, "DELETE FROM recovery_codes;");
        Execute(connection, tx, "DELETE FROM sessions;");
        tx.Commit();

        Console.WriteLine("Two-factor sign-in is off, and every browser has been signed out.");
        Console.WriteLine("Sign in with your username and password, then turn it on again under Settings → Account.");
        return 0;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction tx, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction tx, string sql)
    {
        using var command = Command(connection, tx, sql);
        command.ExecuteNonQuery();
    }
}
