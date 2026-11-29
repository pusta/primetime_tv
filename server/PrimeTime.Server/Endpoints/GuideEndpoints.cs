using PrimeTime.Server.Data;

namespace PrimeTime.Server.Endpoints;

public static class GuideEndpoints
{
    private const long MaxWindowSeconds = 48 * 3600;

    public static void MapGuideEndpoints(this WebApplication app)
    {
        // Every channel with its programs in a time window (Unix seconds).
        app.MapGet("/api/guide", (long from, long to, ChannelStore channels, ScheduleStore schedule, CatalogStore catalog, MediaIndexStore index) =>
        {
            if (to <= from || to - from > MaxWindowSeconds)
            {
                return Results.BadRequest(new { error = "Ask for a window of up to 48 hours." });
            }

            var entries = schedule.Range(from, to);
            var byChannel = entries.ToLookup(e => e.ChannelId);
            var facts = catalog.Facts(
                entries.Where(e => e.ShowId is null).Select(e => e.ItemId).ToHashSet(),
                entries.Where(e => e.ShowId is not null).Select(e => e.ShowId!).ToHashSet());
            TitleFacts? FactsFor(ScheduleEntry e) => facts.GetValueOrDefault(e.ShowId ?? e.ItemId);
            var guideFacts = index.GuideFactsFor(entries.Select(e => e.ItemId));
            return Results.Ok(new
            {
                now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                channels = channels.List().Select(channel => new
                {
                    channel.Id,
                    channel.Number,
                    channel.Name,
                    channel.Color,
                    programs = byChannel[channel.Id].Select(e => new
                    {
                        type = e.ItemType,
                        itemId = e.ItemId,
                        title = e.Title,
                        subtitle = e.Subtitle,
                        season = e.Season,
                        episode = e.Episode,
                        genres = FactsFor(e)?.Genres.Take(2),
                        year = FactsFor(e)?.Year,
                        rating = FactsFor(e)?.Rating,
                        // The same details line as the apps: episode title, and the movie's or show's rating.
                        episodeTitle = guideFacts.GetValueOrDefault(e.ItemId)?.EpisodeTitle,
                        officialRating = guideFacts.GetValueOrDefault(e.ItemId)?.OfficialRating,
                        start = e.StartTs,
                        end = e.EndTs,
                    }),
                }),
            });
        }).RequireAuthorization();

        // One program's description, from the local index, fetched when it's picked in the guide.
        // Kept out of /api/guide so a two-day window doesn't carry hundreds of synopses.
        app.MapGet("/api/guide/channels/{id:long}/programs/{start:long}", (
            long id, long start, ScheduleStore schedule, MediaIndexStore index) =>
        {
            if (schedule.At(id, start) is not { } entry)
            {
                return Results.NotFound(new { error = "That program is no longer in the guide." });
            }

            var details = index.Describe(entry.ItemType, entry.ItemId);
            return Results.Ok(new
            {
                overview = details?.Overview,
                imageUrl = AppApiEndpoints.PosterUrl(entry, "/api/guide/images"),
            });
        }).RequireAuthorization();

        // The poster beside the picked program's title.
        app.MapGet("/api/guide/images/{itemId}", AppApiEndpoints.RelayPosterAsync).RequireAuthorization();
    }
}
