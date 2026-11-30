using System.Security.Cryptography;
using System.Text;
using PrimeTime.Server.Data;

namespace PrimeTime.Server.Security;

/// <summary>
/// A one-time code that creating the first admin requires, so someone who reaches a fresh server
/// before its owner can't claim it. It's written to the log, which only the server's owner can read.
/// A new code is made at each start until the admin exists, and it's never stored.
/// </summary>
public sealed class SetupCode(AdminUserStore users, ILogger<SetupCode> logger)
{
    // No vowels, so a code never spells a word; no 0/O or 1/I to mix up.
    private const string Alphabet = "BCDFGHJKLMNPQRSTVWXZ23456789";
    private const int Length = 12;

    private readonly Lock _gate = new();
    private string? _code;

    /// <summary>Makes a code and logs it if the server has no admin yet.</summary>
    public void AnnounceIfNeeded()
    {
        if (users.AnyExist())
        {
            return;
        }

        string code;
        lock (_gate)
        {
            _code ??= RandomNumberGenerator.GetString(Alphabet, Length);
            code = _code;
        }

        logger.LogWarning(
            "No admin account yet. To create one, open PrimeTime TV in a browser and enter this setup code: {SetupCode}",
            Format(code));
    }

    /// <summary>Whether <paramref name="entered"/> is the current code, ignoring case, spaces and dashes.</summary>
    public bool Matches(string? entered)
    {
        string? code;
        lock (_gate)
        {
            code = _code;
        }

        if (code is null || entered is null)
        {
            return false;
        }

        var normalized = new string(entered.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(normalized), Encoding.ASCII.GetBytes(code));
    }

    /// <summary>Called once the admin exists; the code can't be used again.</summary>
    public void Retire()
    {
        lock (_gate)
        {
            _code = null;
        }
    }

    private static string Format(string code) => $"{code[..4]}-{code[4..8]}-{code[8..]}";
}
