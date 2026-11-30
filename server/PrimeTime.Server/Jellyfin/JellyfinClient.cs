using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace PrimeTime.Server.Jellyfin;

/// <summary>A Jellyfin call failed in a way we can explain to the admin.</summary>
public sealed class JellyfinException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Thin wrapper over the parts of the Jellyfin HTTP API PrimeTime uses so far.
/// Credentials travel only in the Authorization header, never in URLs, so they
/// don't appear in HttpClient request logs.
/// </summary>
public sealed class JellyfinClient(HttpClient http)
{
    private const string ClientName = "PrimeTime TV";
    private const string DeviceName = "PrimeTime TV Server";

    private const string IndexedItemFields = "Overview,Genres,Studios,Tags,SortName,DateCreated,ProviderIds";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    // A page of items with metadata can take much longer than a simple call on a slow server.
    private static readonly TimeSpan ItemPageTimeout = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Unauthenticated: confirms the URL points at a Jellyfin server.</summary>
    public async Task<JellyfinPublicSystemInfo> GetPublicInfoAsync(string baseUrl, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/System/Info/Public");
        var info = await SendAsync<JellyfinPublicSystemInfo>(request, ct);

        if (info is null || string.IsNullOrEmpty(info.Version) ||
            (info.ProductName is not null && !info.ProductName.Contains("Jellyfin", StringComparison.OrdinalIgnoreCase)))
        {
            throw new JellyfinException("That URL answered, but it doesn't look like a Jellyfin server.");
        }

        return info;
    }

    /// <summary>Exchanges a username and password for an access token.</summary>
    public async Task<JellyfinAuthResult> AuthenticateByNameAsync(
        string baseUrl, string deviceId, string username, string password, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/Users/AuthenticateByName");
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token: null));
        // Buffered (Content-Length set) rather than streamed, so it also works through
        // reverse proxies that mishandle chunked request bodies.
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { Username = username, Pw = password }),
            System.Text.Encoding.UTF8,
            "application/json");

        var result = await SendAsync<JellyfinAuthResult>(request, ct, unauthorizedMessage:
            "Jellyfin rejected that username or password.");

        if (string.IsNullOrEmpty(result?.AccessToken))
        {
            throw new JellyfinException("Jellyfin accepted the login but returned no access token.");
        }

        return result;
    }

    /// <summary>
    /// Lists libraries. Uses the admin view (with folder paths) when the token allows it,
    /// and falls back to the user's own views for non-admin accounts.
    /// </summary>
    public async Task<IReadOnlyList<LibrarySummary>> GetLibrariesAsync(
        string baseUrl, string deviceId, string token, string? userId, CancellationToken ct)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/Library/VirtualFolders"))
        {
            request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
            try
            {
                var folders = await SendAsync<List<JellyfinVirtualFolder>>(request, ct);
                return (folders ?? [])
                    .Select(f => new LibrarySummary(
                        f.ItemId,
                        f.Name ?? "(unnamed)",
                        f.CollectionType ?? "mixed",
                        f.Locations ?? []))
                    .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (JellyfinForbiddenException) when (userId is not null)
            {
                // Not an administrator: fall through to the per-user view.
            }
            catch (JellyfinForbiddenException)
            {
                throw new JellyfinException("That API key isn't allowed to list libraries.");
            }
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get,
                   $"{baseUrl}/UserViews?userId={Uri.EscapeDataString(userId!)}"))
        {
            request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
            var views = await SendAsync<JellyfinItemsResult>(request, ct);
            return (views?.Items ?? [])
                .Select(v => new LibrarySummary(v.Id, v.Name ?? "(unnamed)", v.CollectionType ?? "mixed", []))
                .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// Fetches one page of a library's items of a single type (Movie, Series or Episode).
    /// Virtual items, such as known-but-missing episodes, are excluded because they can't be played.
    /// Collapsing is off so that movies in a collection stay individual movies, not one collection item.
    /// </summary>
    public async Task<JellyfinMediaPage> GetItemsPageAsync(
        string baseUrl, string deviceId, string token, string? userId,
        string libraryId, string itemType, int startIndex, int limit, CancellationToken ct)
    {
        var query = $"parentId={Uri.EscapeDataString(libraryId)}&recursive=true" +
                    $"&includeItemTypes={itemType}&excludeLocationTypes=Virtual&collapseBoxSetItems=false" +
                    $"&fields={IndexedItemFields}{(itemType is "Movie" or "Series" ? ",People" : "")}" +
                    "&sortBy=SortName&sortOrder=Ascending";
        return await GetPageAsync(baseUrl, deviceId, token, userId, query, startIndex, limit, ct);
    }

    /// <summary>Fetches one page of the server's collections.</summary>
    public Task<JellyfinMediaPage> GetCollectionsPageAsync(
        string baseUrl, string deviceId, string token, string? userId,
        int startIndex, int limit, CancellationToken ct) =>
        GetPageAsync(baseUrl, deviceId, token, userId,
            "recursive=true&includeItemTypes=BoxSet&fields=SortName&sortBy=SortName&sortOrder=Ascending",
            startIndex, limit, ct);

    /// <summary>
    /// Fetches one page of the movies and shows in a collection. Without "recursive", Jellyfin
    /// returns nothing for a collection when the request is made with an API key and no user.
    /// </summary>
    public Task<JellyfinMediaPage> GetCollectionItemsPageAsync(
        string baseUrl, string deviceId, string token, string? userId,
        string collectionId, int startIndex, int limit, CancellationToken ct) =>
        GetPageAsync(baseUrl, deviceId, token, userId,
            $"parentId={Uri.EscapeDataString(collectionId)}&recursive=true&includeItemTypes=Movie,Series",
            startIndex, limit, ct);

    private async Task<JellyfinMediaPage> GetPageAsync(
        string baseUrl, string deviceId, string token, string? userId,
        string query, int startIndex, int limit, CancellationToken ct)
    {
        var url = $"{baseUrl}/Items?{query}&startIndex={startIndex}&limit={limit}" +
                  "&enableTotalRecordCount=true&enableImages=false&enableUserData=false";
        if (userId is not null)
        {
            url += $"&userId={Uri.EscapeDataString(userId)}";
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
        try
        {
            return await SendAsync<JellyfinMediaPage>(request, ct, timeout: ItemPageTimeout)
                   ?? new JellyfinMediaPage([], 0);
        }
        catch (JellyfinForbiddenException)
        {
            throw new JellyfinException("Jellyfin refused access to this content.");
        }
    }

    /// <summary>The descriptive details of one movie, show or episode, or null if Jellyfin doesn't have it.</summary>
    public async Task<JellyfinItemDetails?> GetItemDetailsAsync(
        string baseUrl, string deviceId, string token, string? userId, string itemId, CancellationToken ct)
    {
        var url = $"{baseUrl}/Items?ids={Uri.EscapeDataString(itemId)}" +
                  "&fields=Overview,Genres,Studios,People,Taglines&enableImages=false&enableUserData=false";
        if (userId is not null)
        {
            url += $"&userId={Uri.EscapeDataString(userId)}";
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
        var page = await SendAsync<JellyfinItemDetailsPage>(request, ct);
        return page?.Items?.FirstOrDefault();
    }

    /// <summary>An API key isn't tied to a user, but Jellyfin needs one to work out playback.</summary>
    public async Task<string?> GetAdminUserIdAsync(string baseUrl, string deviceId, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/Users");
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
        var users = await SendAsync<List<JellyfinUser>>(request, ct);
        return users?.FirstOrDefault(u => u.Policy is { IsAdministrator: true, IsDisabled: false })?.Id;
    }

    /// <summary>
    /// Asks Jellyfin how to stream an item. The profile says what the player can handle,
    /// and Jellyfin decides what to convert and what it can pass along untouched.
    /// </summary>
    public async Task<JellyfinPlaybackInfo> GetPlaybackInfoAsync(
        string baseUrl, string deviceId, string token, string itemId, string userId,
        StreamProfile profile, CancellationToken ct, int? audioStreamIndex = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"{baseUrl}/Items/{Uri.EscapeDataString(itemId)}/PlaybackInfo");
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
        request.Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                UserId = userId,
                MediaSourceId = itemId,
                AudioStreamIndex = audioStreamIndex,
                // -1 picks no subtitle, so Jellyfin never burns one into the picture, which would mean
                // transcoding the video. Players that show subtitles themselves choose one later.
                SubtitleStreamIndex = profile.SubtitlesInManifest ? -1 : (int?)null,
                DeviceProfile = new
                {
                    MaxStreamingBitrate = profile.MaxBitrate,
                    TranscodingProfiles = new[]
                    {
                        new
                        {
                            Container = profile.Container,
                            Type = "Video",
                            VideoCodec = profile.VideoCodecs,
                            AudioCodec = profile.AudioCodecs,
                            Context = "Streaming",
                            Protocol = "hls",
                            MaxAudioChannels = profile.MaxAudioChannels,
                            MinSegments = 1,
                            BreakOnNonKeyFrames = true,
                        },
                    },
                    CodecProfiles = CodecProfiles(profile),
                },
            }),
            System.Text.Encoding.UTF8,
            "application/json");
        return await SendAsync<JellyfinPlaybackInfo>(request, ct, timeout: ItemPageTimeout)
               ?? throw new JellyfinException("Jellyfin returned no playback details.");
    }

    /// <summary>
    /// Tells Jellyfin which HDR formats the player shows, so it copies them rather than converting the
    /// picture. 10-bit H.264 is rare, and Apple's decoder can't play it, so that is converted instead.
    /// </summary>
    private static object[] CodecProfiles(StreamProfile profile) => profile.HevcRangeTypes is not { } rangeTypes
        ? []
        :
        [
            new
            {
                Type = "Video",
                Codec = "hevc",
                Conditions = new[]
                {
                    new { Condition = "EqualsAny", Property = "VideoRangeType", Value = rangeTypes, IsRequired = false },
                },
            },
            new
            {
                Type = "Video",
                Codec = "h264",
                Conditions = new[]
                {
                    new { Condition = "EqualsAny", Property = "VideoRangeType", Value = "SDR", IsRequired = false },
                    new { Condition = "LessThanEqual", Property = "VideoBitDepth", Value = "8", IsRequired = false },
                },
            },
        ];

    /// <summary>
    /// Opens an item's primary image (a movie's or show's poster), scaled down to at most
    /// <paramref name="maxHeight"/> pixels. The caller reads the body and disposes the response.
    /// </summary>
    public async Task<HttpResponseMessage> OpenPrimaryImageAsync(
        string baseUrl, string deviceId, string token, string itemId, int maxHeight, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{baseUrl}/Items/{Uri.EscapeDataString(itemId)}/Images/Primary?maxHeight={maxHeight}&quality=90");
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new JellyfinException("Timed out waiting for the Jellyfin server.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new JellyfinException("Couldn't reach the Jellyfin server.", ex);
        }
    }

    /// <summary>Opens a stream file. The caller reads the body and disposes the response.</summary>
    public async Task<HttpResponseMessage> OpenStreamAsync(
        string baseUrl, string deviceId, string token, string pathAndQuery, CancellationToken ct, string? range = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + pathAndQuery);
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
        if (range is not null)
        {
            request.Headers.TryAddWithoutValidation("Range", range);
        }

        // Jellyfin holds a segment back until it has been encoded, so give it time.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ItemPageTimeout);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new JellyfinException("Timed out waiting for the Jellyfin server.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new JellyfinException("Couldn't reach the Jellyfin server.", ex);
        }
    }

    /// <summary>Tells Jellyfin nobody is watching this stream, so it can stop encoding.</summary>
    public async Task StopEncodingAsync(
        string baseUrl, string deviceId, string token, string playSessionId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete,
            $"{baseUrl}/Videos/ActiveEncodings?deviceId={Uri.EscapeDataString(deviceId)}" +
            $"&playSessionId={Uri.EscapeDataString(playSessionId)}");
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);
        try
        {
            using var _ = await http.SendAsync(request, timeoutCts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException ||
                                   (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new JellyfinException("Couldn't reach the Jellyfin server.", ex);
        }
    }

    /// <summary>Ends a session created by AuthenticateByName (used after a test-only login).</summary>
    public async Task LogoutAsync(string baseUrl, string deviceId, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/Sessions/Logout");
        request.Headers.TryAddWithoutValidation("Authorization", AuthHeader(deviceId, token));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);
        try
        {
            using var _ = await http.SendAsync(request, timeoutCts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException ||
                                   (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // Best effort; the session expires on its own.
        }
    }

    private static string AuthHeader(string deviceId, string? token)
    {
        // The token goes inside a quoted header value, so anything else could break out of it.
        if (token is not null && !token.All(c => c is >= '!' and <= '~' and not '"' and not '\\'))
        {
            throw new JellyfinException("That API key contains characters Jellyfin keys don't use.");
        }

        var header = $"MediaBrowser Client=\"{ClientName}\", Device=\"{DeviceName}\", " +
                     $"DeviceId=\"{deviceId}\", Version=\"{AppInfo.Version}\"";
        return token is null ? header : header + $", Token=\"{token}\"";
    }

    private async Task<T?> SendAsync<T>(HttpRequestMessage request, CancellationToken ct,
        string unauthorizedMessage = "Jellyfin rejected the credentials.", TimeSpan? timeout = null)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout ?? DefaultTimeout);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new JellyfinException("Timed out waiting for the Jellyfin server.", ex);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException)
        {
            throw new JellyfinException($"Couldn't reach the Jellyfin server ({ex.InnerException.Message}).", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new JellyfinException($"Couldn't reach the Jellyfin server ({ex.Message}).", ex);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new JellyfinException(unauthorizedMessage);
                case HttpStatusCode.Forbidden:
                    throw new JellyfinForbiddenException();
                case HttpStatusCode.NotFound:
                    throw new JellyfinException(
                        "The server answered 404. Check the URL, including any base path such as /jellyfin.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new JellyfinException($"Jellyfin returned HTTP {(int)response.StatusCode}.");
            }

            try
            {
                return await response.Content.ReadFromJsonAsync<T>(Json, ct);
            }
            catch (JsonException ex)
            {
                throw new JellyfinException("That URL answered, but not with Jellyfin's API.", ex);
            }
        }
    }

    private sealed class JellyfinForbiddenException() : Exception("Forbidden");
}
