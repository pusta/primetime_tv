using System.Security.Claims;
using PrimeTime.Server.Data;
using PrimeTime.Server.Playback;

namespace PrimeTime.Server.Endpoints;

public sealed record DeviceCodeRequest(string? Code);

/// <summary>The website's side of device linking: approving a code and managing linked devices.</summary>
public static class DeviceEndpoints
{
    public static void MapDeviceEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/devices").RequireAuthorization();

        api.MapGet("/", (DeviceStore devices) => Results.Ok(devices.List().Select(d => new
        {
            d.Id, d.Name, d.Platform, d.CreatedAt, d.LastSeenAt,
            // Roughly: last-seen is only updated about once an hour.
            ExpiresAt = d.LastSeenAt + DeviceStore.UnusedLifetimeSeconds,
        })));

        // Unlinking an app also stops what it's playing.
        api.MapDelete("/{id:long}", async (long id, DeviceStore devices, PlaybackService playback, CancellationToken ct) =>
        {
            if (!devices.Revoke(id))
            {
                return Results.NotFound(new { error = "That device isn't linked." });
            }

            await playback.StopOwnedAsync(owner => owner.DeviceId == id, ct);
            return Results.NoContent();
        });

        // Shows what's asking to link, so the admin can check before approving.
        api.MapGet("/link", (string? code, DeviceStore devices) =>
            devices.FindPending(code ?? "") is { } pending
                ? Results.Ok(new { pending.Name, pending.Platform, pending.ExpiresAt, pending.Complete })
                : LinkNotFound()).RequireRateLimiting("auth");

        api.MapPost("/link/approve", (DeviceCodeRequest body, HttpContext http, DeviceStore devices) =>
        {
            var adminId = long.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return devices.Approve(body.Code ?? "", adminId)
                ? Results.NoContent()
                : Results.NotFound(new { error = "That doesn't match the code on your device. Check it and try again." });
        }).RequireRateLimiting("auth");

        api.MapPost("/link/deny", (DeviceCodeRequest body, DeviceStore devices) =>
            devices.Deny(body.Code ?? "") ? Results.NoContent() : LinkNotFound()).RequireRateLimiting("auth");
    }

    private static IResult LinkNotFound() =>
        Results.NotFound(new { error = "That code isn't valid or has expired. Start again on your device." });
}
