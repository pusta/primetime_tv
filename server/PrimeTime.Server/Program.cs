using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using PrimeTime.Server;
using PrimeTime.Server.Data;
using PrimeTime.Server.Endpoints;
using PrimeTime.Server.Guide;
using PrimeTime.Server.Jellyfin;
using PrimeTime.Server.Library;
using PrimeTime.Server.Playback;
using PrimeTime.Server.Security;
using PrimeTime.Server.Tasks;

// `PrimeTime.Server healthcheck` is used by the Docker HEALTHCHECK so the
// runtime image doesn't need curl or wget.
if (args.Length > 0 && args[0] == "healthcheck")
{
    return await HealthCheckCommand.RunAsync();
}

// `reset-password` and `reset-2fa`, run in the container, let a locked-out admin back in.
if (args.Length > 0 && RecoveryCommands.Names.Contains(args[0]))
{
    return RecoveryCommands.Run(
        args[0], PrimeTimeOptions.FromConfiguration(new ConfigurationBuilder().AddEnvironmentVariables().Build()));
}

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

var options = PrimeTimeOptions.FromConfiguration(builder.Configuration);
Directory.CreateDirectory(options.DataDir);
builder.Services.AddSingleton(options);

// Data Protection encrypts the auth cookie and the saved Jellyfin token.
// Its key ring lives in the data volume so both survive restarts.
builder.Services.AddDataProtection()
    .SetApplicationName("PrimeTime")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataDir, "keys")));

builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<AdminUserStore>();
builder.Services.AddSingleton<SetupCode>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<TwoFactor>();
builder.Services.AddSingleton<DeviceStore>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<JellyfinConnectionStore>();
// JellyfinClient applies its own per-request timeouts.
builder.Services.AddHttpClient<JellyfinClient>(client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddScoped<JellyfinService>();

builder.Services.AddSingleton<LibraryStore>();
builder.Services.AddSingleton<MediaIndexStore>();
builder.Services.AddSingleton<ScheduledTaskStore>();
builder.Services.AddScoped<LibraryService>();

builder.Services.AddSingleton<CollectionStore>();
builder.Services.AddSingleton<CatalogStore>();
builder.Services.AddSingleton<ChannelStore>();
builder.Services.AddSingleton<ChannelColors>();
builder.Services.AddSingleton<ScheduleStore>();
builder.Services.AddSingleton<ScheduleService>();
builder.Services.AddSingleton<PlaybackSessions>();
builder.Services.AddSingleton<StreamHistoryStore>();
builder.Services.AddScoped<PlaybackService>();

builder.Services.AddSingleton<IScheduledTask, LibraryScanTask>();
builder.Services.AddSingleton<IScheduledTask, GuideScheduleTask>();
builder.Services.AddSingleton<TaskRunner>();
builder.Services.AddHostedService<TaskSchedulerService>();
builder.Services.AddHostedService<PlaybackSweeper>();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(cookie =>
    {
        cookie.Cookie.Name = "primetime.auth";
        cookie.Cookie.HttpOnly = true;
        cookie.Cookie.SameSite = SameSiteMode.Strict;
        // Behind an HTTPS address, never let the cookie travel over plain HTTP.
        cookie.Cookie.SecurePolicy = options.HttpsOnly ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        cookie.ExpireTimeSpan = TimeSpan.FromDays(7);
        cookie.SlidingExpiration = true;
        // This is a JSON API: answer 401/403 instead of redirecting to a login page.
        // A cookie is only good while the server still has its session.
        cookie.Events.OnValidatePrincipal = ctx =>
        {
            var sessions = ctx.HttpContext.RequestServices.GetRequiredService<SessionStore>();
            if (ctx.Principal?.FindFirst(SessionStore.ClaimType)?.Value is { } id && sessions.IsActive(id))
            {
                return Task.CompletedTask;
            }

            ctx.RejectPrincipal();
            return ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        };
        cookie.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        cookie.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    })
    .AddScheme<AuthenticationSchemeOptions, AppTokenHandler>(AppTokenHandler.SchemeName, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AppTokenHandler.PolicyName, policy => policy
        .AddAuthenticationSchemes(AppTokenHandler.SchemeName)
        .RequireAuthenticatedUser());

// Slow down password guessing on the login and first-run setup endpoints.
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // Apps check every few seconds while waiting for approval, and several can share an address.
    limiter.AddPolicy("device-poll", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

app.Services.GetRequiredService<Database>().Migrate();
app.Services.GetRequiredService<ChannelColors>().FillMissing();
app.Services.GetRequiredService<SetupCode>().AnnounceIfNeeded();
app.Services.GetRequiredService<TaskRunner>().Initialize();

app.UseWebHardening(builder.Configuration["PRIMETIME_TRUSTED_PROXIES"]);
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapJellyfinEndpoints();
app.MapLibraryEndpoints();
app.MapTaskEndpoints();
app.MapChannelEndpoints();
app.MapGuideEndpoints();
app.MapPlaybackEndpoints();
app.MapStreamEndpoints();
app.MapDeviceEndpoints();
app.MapAppApiEndpoints();

app.Logger.LogInformation("PrimeTime TV {Version} starting, data directory {DataDir}",
    AppInfo.Version, options.DataDir);

app.Run();
return 0;

namespace PrimeTime.Server
{
    public static class AppInfo
    {
        public static string Version { get; } =
            typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion.Split('+')[0] ?? "0.0.0";
    }
}
