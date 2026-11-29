using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using PrimeTime.Server.Data;
using PrimeTime.Server.Playback;
using PrimeTime.Server.Security;

namespace PrimeTime.Server.Endpoints;

public sealed record CredentialsRequest(string? Username, string? Password);

public sealed record SetupRequest(string? Username, string? Password, string? SetupCode);

public sealed record PasswordChangeRequest(string? CurrentPassword, string? NewPassword);

public static class AuthEndpoints
{
    private const int MinPasswordLength = 8;

    public static void MapAuthEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // Tells the UI which screen to show: create admin, login, first-run setup, or the app.
        // The server version is only shared with signed-in users.
        api.MapGet("/session", (HttpContext http, AdminUserStore users, SettingsStore settings) =>
        {
            var authenticated = http.User.Identity?.IsAuthenticated == true;
            return Results.Ok(new
            {
                needsSetup = !users.AnyExist(),
                setupComplete = settings.IsSetupComplete(),
                authenticated,
                username = http.User.Identity?.Name,
                version = authenticated ? AppInfo.Version : null,
            });
        });

        // Creates the first admin account. Only works while no admin exists, and with the setup code from the log.
        api.MapPost("/setup", async (
            SetupRequest body, HttpContext http, AdminUserStore users, SessionStore sessions, SetupCode setupCode,
            PrimeTimeOptions options) =>
        {
            if (users.AnyExist())
            {
                return SetupDone();
            }

            if (NeedsHttps(http, options) is { } https)
            {
                return https;
            }

            if (!setupCode.Matches(body.SetupCode))
            {
                return Results.Json(
                    new { error = "That setup code isn't right. Find the current one in PrimeTime's log." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var username = body.Username?.Trim() ?? "";
            var password = body.Password ?? "";
            if (username.Length is < 1 or > 64)
            {
                return Error("Choose a username (up to 64 characters).");
            }

            if (password.Length < MinPasswordLength)
            {
                return Error($"Use a password of at least {MinPasswordLength} characters.");
            }

            var admin = users.CreateFirstAdmin(username, password);
            if (admin is null)
            {
                return SetupDone();
            }

            setupCode.Retire();
            await SignInAsync(http, admin, sessions);
            return Results.Ok(new { username = admin.Username });
        }).RequireRateLimiting("auth");

        api.MapPost("/login", async (
            CredentialsRequest body, HttpContext http, AdminUserStore users, SessionStore sessions, PrimeTimeOptions options) =>
        {
            if (NeedsHttps(http, options) is { } https)
            {
                return https;
            }

            var admin = users.VerifyCredentials(body.Username?.Trim() ?? "", body.Password ?? "");
            if (admin is null)
            {
                return Results.Json(new { error = "Wrong username or password." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            await SignInAsync(http, admin, sessions);
            return Results.Ok(new { username = admin.Username });
        }).RequireRateLimiting("auth");

        api.MapPost("/logout", async (
            HttpContext http, SessionStore sessions, PlaybackService playback, CancellationToken ct) =>
        {
            if (http.User.FindFirstValue(SessionStore.ClaimType) is { } session)
            {
                sessions.Delete(session);
                await playback.StopOwnedAsync(owner => owner.WebSessionId == session, ct);
            }

            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });

        // Changing the password signs out every other device, and stops what they're playing.
        api.MapPost("/account/password", async (
            PasswordChangeRequest body, HttpContext http, AdminUserStore users, SessionStore sessions, DeviceStore devices,
            PlaybackService playback, CancellationToken ct) =>
        {
            var newPassword = body.NewPassword ?? "";
            if (newPassword.Length < MinPasswordLength)
            {
                return Error($"Use a password of at least {MinPasswordLength} characters.");
            }

            var adminId = long.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            if (!users.ChangePassword(adminId, body.CurrentPassword ?? "", newPassword))
            {
                return Error("Your current password isn't right.");
            }

            var current = http.User.FindFirstValue(SessionStore.ClaimType)!;
            sessions.DeleteOthers(adminId, current);
            devices.RevokeAll(adminId);
            await playback.StopOwnedAsync(owner => owner.AdminId == adminId && owner.WebSessionId != current, ct);
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting("auth");
    }

    private static Task SignInAsync(HttpContext http, AdminUser admin, SessionStore sessions)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new Claim(ClaimTypes.Name, admin.Username),
                new Claim(ClaimTypes.Role, "admin"),
                new Claim(SessionStore.ClaimType, sessions.Create(admin.Id)),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }

    private static IResult SetupDone() =>
        Results.Json(new { error = "Setup is already complete. Sign in instead." },
            statusCode: StatusCodes.Status409Conflict);

    /// <summary>
    /// With an HTTPS public address the cookie is Secure-only, and a browser on plain HTTP would drop it, so
    /// say where to sign in instead. The machine itself is allowed: browsers accept Secure cookies on localhost.
    /// </summary>
    private static IResult? NeedsHttps(HttpContext http, PrimeTimeOptions options)
    {
        if (!options.HttpsOnly || http.Request.IsHttps)
        {
            return null;
        }

        var address = http.Connection.RemoteIpAddress;
        return address is not null && System.Net.IPAddress.IsLoopback(address)
            ? null
            : Error($"Sign in at {options.PublicUrl} instead.");
    }

    private static IResult Error(string message) => Results.BadRequest(new { error = message });
}
