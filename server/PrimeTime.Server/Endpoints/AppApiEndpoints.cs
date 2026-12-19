using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using PrimeTime.Server.Data;
using PrimeTime.Server.Guide;
using PrimeTime.Server.Jellyfin;
using PrimeTime.Server.Playback;
using PrimeTime.Server.Security;

namespace PrimeTime.Server.Endpoints;

public sealed record DeviceStartRequest(string? DeviceName, string? Platform);

public sealed record DeviceTokenRequest(string? DeviceCode);

public sealed record AppPlayRequest(string? Player, int? AudioStreamIndex, long? ProgramStart = null);

/// <summary>
/// The stable API for the native apps; see docs/app-api.md. App tokens can watch but never
/// administer, so everything an app can do is here and the admin routes keep requiring a web sign-in.
/// </summary>
public static class AppApiEndpoints
{
    public const string Prefix = "/api/app/v1";

    private const int MaxGuideWindowSeconds = 48 * 3600;
    // Tall enough for a sharp poster on a 4K TV's guide header.
    private const int PosterHeight = 720;
    private const int MaxDeviceNameLength = 64;

    /// <summary>
    /// Whether stopping a stream needs the app's token. Off for now, so an app that sends only the stream's ID
    /// keeps working for one more release; turn it on in the release after.
    /// </summary>
    private const bool RequireTokenToStop = false;
    private const int MaxPlatformLength = 32;

    public static void MapAppApiEndpoints(this WebApplication app)
    {
        var open = app.MapGroup(Prefix);
        var signedIn = app.MapGroup(Prefix).RequireAuthorization(AppTokenHandler.PolicyName);

        open.MapGet("/server", (AdminUserStore users, SettingsStore settings, PrimeTimeOptions options) => Results.Ok(new
        {
            name = "PrimeTime TV",
            apiVersion = 1,
            ready = users.AnyExist() && settings.IsSetupComplete(),
            publicUrl = options.PublicUrl,
        }));

        open.MapPost("/device/start", (
            DeviceStartRequest body, HttpRequest request, DeviceStore devices, AdminUserStore users,
            SettingsStore settings, PrimeTimeOptions options) =>
        {
            // The approval page only opens once setup is finished.
            if (!users.AnyExist() || !settings.IsSetupComplete())
            {
                return Results.Conflict(new { error = "server_not_set_up" });
            }

            var name = body.DeviceName?.Trim() ?? "";
            if (name.Length is < 1 or > MaxDeviceNameLength)
            {
                return Results.BadRequest(new { error = "invalid_device_name" });
            }

            var platform = body.Platform?.Trim();
            if (platform is { Length: > MaxPlatformLength })
            {
                return Results.BadRequest(new { error = "invalid_platform" });
            }

            if (devices.StartLink(name, string.IsNullOrEmpty(platform) ? null : platform) is not { } link)
            {
                return Results.Json(new { error = "too_many_requests" }, statusCode: StatusCodes.Status429TooManyRequests);
            }

            var site = options.PublicUrl ?? $"{request.Scheme}://{request.Host}{request.PathBase}";
            var linkPage = $"{site}/#/link";
            return Results.Ok(new
            {
                deviceCode = link.DeviceCode,
                userCode = link.UserCode,
                verificationUri = linkPage,
                // Only half the code, so approving means reading the rest off the device.
                verificationUriComplete = $"{linkPage}?code={link.CodeStart}",
                expiresIn = link.ExpiresAt - DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                interval = DeviceStore.PollIntervalSeconds,
            });
        }).RequireRateLimiting("auth");

        open.MapPost("/device/token", (DeviceTokenRequest body, DeviceStore devices) =>
        {
            var poll = devices.Poll(body.DeviceCode ?? "");
            return poll.Status switch
            {
                DevicePollStatus.Approved => Results.Ok(new { accessToken = poll.AccessToken, tokenType = "Bearer" }),
                DevicePollStatus.Pending => TokenError("authorization_pending"),
                DevicePollStatus.SlowDown => TokenError("slow_down"),
                DevicePollStatus.Denied => TokenError("access_denied"),
                DevicePollStatus.Expired => TokenError("expired_token"),
                _ => TokenError("invalid_grant"),
            };
        }).RequireRateLimiting("device-poll");

        signedIn.MapGet("/me", (HttpContext http) => Results.Ok(new
        {
            deviceId = long.Parse(http.User.FindFirstValue(AppTokenHandler.DeviceClaim)!),
            deviceName = http.User.Identity!.Name,
        }));

        signedIn.MapPost("/signout", async (
            HttpContext http, DeviceStore devices, PlaybackService playback, CancellationToken ct) =>
        {
            var deviceId = long.Parse(http.User.FindFirstValue(AppTokenHandler.DeviceClaim)!);
            devices.Revoke(deviceId);
            await playback.StopOwnedAsync(owner => owner.DeviceId == deviceId, ct);
            return Results.NoContent();
        });

        signedIn.MapGet("/channels", (ChannelStore channels) =>
            Results.Ok(channels.List().Select(DescribeChannel)));

        signedIn.MapGet("/guide", (long from, long to, ChannelStore channels, ScheduleStore schedule, MediaIndexStore index) =>
        {
            if (to <= from || to - from > MaxGuideWindowSeconds)
            {
                return Results.BadRequest(new { error = "invalid_window" });
            }

            var entries = schedule.Range(from, to);
            var byChannel = entries.ToLookup(e => e.ChannelId);
            var facts = index.GuideFactsFor(entries.Select(e => e.ItemId));
            return Results.Ok(new
            {
                now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                channels = channels.List().Select(channel => new
                {
                    channel = DescribeChannel(channel),
                    programs = byChannel[channel.Id].Select(e => new
                    {
                        type = e.ItemType,
                        title = e.Title,
                        subtitle = e.Subtitle,
                        start = e.StartTs,
                        end = e.EndTs,
                        season = e.Season,
                        episode = e.Episode,
                        episodeTitle = facts.GetValueOrDefault(e.ItemId)?.EpisodeTitle,
                        officialRating = facts.GetValueOrDefault(e.ItemId)?.OfficialRating,
                    }),
                }),
            });
        });

        // What the guide shows about one program, from the local index, so it's quick enough to ask
        // for whichever program has focus.
        signedIn.MapGet("/channels/{id:long}/programs/{start:long}", (
            long id, long start, ScheduleStore schedule, MediaIndexStore index) =>
        {
            if (schedule.At(id, start) is not { } entry)
            {
                return Results.NotFound(new { error = "not_found" });
            }

            var details = index.Describe(entry.ItemType, entry.ItemId);
            return Results.Ok(new
            {
                type = entry.ItemType,
                title = entry.Title,
                subtitle = entry.Subtitle,
                start = entry.StartTs,
                end = entry.EndTs,
                season = entry.Season,
                episode = entry.Episode,
                episodeTitle = details?.EpisodeTitle,
                year = details?.Year,
                officialRating = details?.OfficialRating,
                communityRating = details?.CommunityRating,
                overview = details?.Overview,
                genres = details?.Genres ?? [],
                imageUrl = ImageUrl(entry),
            });
        });

        // A movie's or show's poster, from Jellyfin. Only items in the index can be asked for, so an
        // app token can't fetch arbitrary images from the Jellyfin server.
        signedIn.MapGet("/images/{itemId}", RelayPosterAsync);

        signedIn.MapPost("/channels/{id:long}/play", async (
            long id, AppPlayRequest? body, HttpContext http, PlaybackService playback, CancellationToken ct) =>
        {
            AppPlayer? player = body?.Player switch
            {
                null or "native" => AppPlayer.Native,
                "mpv" => AppPlayer.Mpv,
                "auto" => AppPlayer.Auto,
                _ => null,
            };
            if (player is null || body?.AudioStreamIndex < 0)
            {
                return Results.BadRequest(new { error = player is null ? "invalid_player" : "invalid_audio" });
            }

            if (body?.ProgramStart <= 0)
            {
                return Results.BadRequest(new { error = "invalid_program" });
            }

            try
            {
                var platform = http.User.FindFirstValue(AppTokenHandler.PlatformClaim);
                var viewer = new StreamViewer(
                    http.User.Identity?.Name ?? "",
                    platform is null ? "PrimeTime TV app" : $"PrimeTime TV app on {platform}",
                    http.Connection.RemoteIpAddress?.ToString());
                var (channel, start, refusal) = await playback.StartAsync(
                    id, player.Value, body?.AudioStreamIndex, body?.ProgramStart, viewer,
                    StreamOwner.From(http.User)!, ct);
                if (channel is null)
                {
                    return Results.NotFound(new { error = "not_found" });
                }

                if (start is null)
                {
                    return refusal switch
                    {
                        PlayRefusal.ProgramNotFound => Results.NotFound(new { error = "program_not_found" }),
                        PlayRefusal.InvalidProgram => Results.BadRequest(new { error = "invalid_program" }),
                        _ => Results.Conflict(new { error = "nothing_on_air" }),
                    };
                }

                var stream = $"{Prefix}/play/{start.Session.Id}";
                return Results.Ok(new
                {
                    playId = start.Session.Id,
                    hlsUrl = $"{stream}/master.m3u8",
                    directUrl = start.Player == AppPlayer.Mpv ? $"{stream}/direct" : null,
                    player = start.Player == AppPlayer.Native ? "native" : "mpv",
                    video = start.Source.Video is { } video
                        ? new
                        {
                            codec = video.Codec,
                            range = video.VideoRangeType ?? video.VideoRange,
                            width = video.Width,
                            height = video.Height,
                        }
                        : null,
                    audioStreamIndex = start.AudioStreamIndex,
                    audioTracks = start.Source.AudioStreams.Select(a => new
                    {
                        index = a.Index,
                        language = a.Language,
                        title = a.Title,
                        displayTitle = a.DisplayTitle,
                        codec = a.Codec,
                        channels = a.Channels,
                        isDefault = a.IsDefault,
                    }),
                    now = start.Now,
                    offsetSeconds = start.Now - start.Program.StartTs,
                    channel = DescribeChannel(channel),
                    program = new
                    {
                        type = start.Program.ItemType,
                        title = start.Program.Title,
                        subtitle = start.Program.Subtitle,
                        start = start.Program.StartTs,
                        end = start.Program.EndTs,
                    },
                });
            }
            catch (JellyfinException ex)
            {
                return Results.Json(new { error = "jellyfin_error", message = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        signedIn.MapGet("/play/{playId}/info", async (
            string playId, HttpContext http, PlaybackService playback, CancellationToken ct) =>
        {
            try
            {
                return await playback.GetInfoAsync(playId, StreamOwner.From(http.User), ct) is { } info
                    ? Results.Ok(info)
                    : Results.NotFound(new { error = "not_found" });
            }
            catch (JellyfinException ex)
            {
                return Results.Json(new { error = "jellyfin_error", message = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // Video players can't always attach a header to every request, so these are protected by the long
        // random ID in the URL. It only works for an app's stream, and only until the stream ends: when it's
        // stopped, unused for a while, well past its program, or its app is unlinked.
        open.MapGet("/play/{playId}/direct", PlaybackEndpoints.RelayDirectAsync);
        open.MapGet("/play/{playId}/{**path}", (
                string playId, string path, HttpContext http, PlaybackSessions sessions,
                JellyfinConnectionStore connections, SettingsStore settings, JellyfinClient client) =>
            PlaybackEndpoints.RelayStreamAsync(playId, path, null, http, sessions, connections, settings, client));

        // Only the app that started a stream can stop it. For now a stop with no token still works; see
        // RequireTokenToStop.
        open.MapDelete("/play/{playId}", async (
            string playId, HttpContext http, PlaybackService playback, ILogger<PlaybackService> logger,
            CancellationToken ct) =>
        {
            var auth = await http.AuthenticateAsync(AppTokenHandler.SchemeName);
            if (auth.Failure is not null || (auth.None && RequireTokenToStop))
            {
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return Results.Unauthorized();
            }

            if (auth.None)
            {
                logger.LogDebug("An app stopped a stream without sending its token.");
            }

            await playback.StopAsync(playId, auth.Succeeded ? StreamOwner.From(auth.Principal) : null, ct);
            return Results.NoContent();
        });
    }

    /// <summary>The poster to show for a program: the movie's own, or for an episode, its show's.</summary>
    private static string? ImageUrl(ScheduleEntry entry) => PosterUrl(entry, $"{Prefix}/images");

    /// <summary>A program's poster under <paramref name="route"/>, which serves <see cref="RelayPosterAsync"/>.</summary>
    internal static string? PosterUrl(ScheduleEntry entry, string route)
    {
        var itemId = entry.ItemType == ScheduleItemType.Episode ? entry.ShowId : entry.ItemId;
        return itemId is null ? null : $"{route}/{Uri.EscapeDataString(itemId)}";
    }

    /// <summary>
    /// A movie's or show's poster, from Jellyfin. Only items in the index can be asked for, so a
    /// caller can't fetch arbitrary images from the Jellyfin server. Shared by the apps and the web guide.
    /// </summary>
    internal static async Task<IResult> RelayPosterAsync(
        string itemId, HttpContext http, MediaIndexStore index, JellyfinConnectionStore connections,
        SettingsStore settings, JellyfinClient client)
    {
        if (!index.HasMovieOrShow(itemId) || connections.Get() is not { } connection)
        {
            return Results.NotFound(new { error = "not_found" });
        }

        var ct = http.RequestAborted;
        try
        {
            using var upstream = await client.OpenPrimaryImageAsync(
                connection.BaseUrl, settings.GetOrCreateDeviceId(), connection.Token, itemId, PosterHeight, ct);
            if (upstream.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return Results.NotFound(new { error = "no_image" });
            }

            if (!upstream.IsSuccessStatusCode)
            {
                return Results.StatusCode(StatusCodes.Status502BadGateway);
            }

            var bytes = await upstream.Content.ReadAsByteArrayAsync(ct);
            // Posters rarely change, and a new one only shows up a day late at worst.
            http.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.File(bytes, upstream.Content.Headers.ContentType?.ToString() ?? "image/jpeg");
        }
        catch (JellyfinException)
        {
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    private static object DescribeChannel(Channel channel) => new
    {
        channel.Id,
        channel.Number,
        channel.Name,
        channel.Color,
    };

    private static IResult TokenError(string code) => Results.BadRequest(new { error = code });
}
