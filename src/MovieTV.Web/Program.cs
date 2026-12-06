using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Options;
using MovieTV.Web.Security;
using MovieTV.Web.Services.Accounts;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Lists;
using MovieTV.Web.Services.Community;
using MovieTV.Web.Services.Social;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// ---- Configuration -------------------------------------------------------------------------------------------
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.SectionName));
// Demo mode (seeded demo accounts + the passwordless "Continue as Demo" buttons) exists only in Development, plus the automated
// "Testing" environment. In any other environment it is forced off, even if Demo__Enabled=true is set by mistake.
builder.Services.PostConfigure<DemoOptions>(o =>
{
    if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing")) o.Enabled = false;
});

// ---- MVC (antiforgery validated on every unsafe request) -------------------------------------------------------
builder.Services.AddControllersWithViews(o => o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");

// ---- Database (SQLite + EF Core) -----------------------------------------------------------------------------
var connection = builder.Configuration.GetConnectionString("Default") ?? "Data Source=App_Data/movietv.db";
var dataSource = new SqliteConnectionStringBuilder(connection).DataSource;
if (!string.IsNullOrEmpty(dataSource) && dataSource != ":memory:")
{
    var dataDir = Path.GetDirectoryName(Path.GetFullPath(dataSource));
    if (!string.IsNullOrEmpty(dataDir)) Directory.CreateDirectory(dataDir);
}
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));

// ---- Identity -------------------------------------------------------------------------------------------------
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_";
        o.Password.RequiredLength = 8;          // matches the registration page hint:
        o.Password.RequireDigit = true;         // at least 8 characters, a letter and a number
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        // Failed log-ins are slowed by AuthThrottle (temporary, per address and username) instead of locking the account,
        // which anyone who knows a username could use against its owner.
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/Account/Login";
    o.AccessDeniedPath = "/Account/AccessDenied";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromDays(7);
    o.SlidingExpiration = true;
    // API calls get a status code instead of an HTML redirect.
    o.Events.OnRedirectToLogin = ctx => RedirectOrStatus(ctx, StatusCodes.Status401Unauthorized);
    o.Events.OnRedirectToAccessDenied = ctx => RedirectOrStatus(ctx, StatusCodes.Status403Forbidden);
    // A demo-account session cookie issued in Development is worthless anywhere else.
    var validate = o.Events.OnValidatePrincipal;
    o.Events.OnValidatePrincipal = async ctx =>
    {
        if (DemoAccountPolicy.IsBlocked(builder.Environment, ctx.Principal?.Identity?.Name))
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }
        await validate(ctx);
    };
});
builder.Services.Configure<AuthLimitOptions>(builder.Configuration.GetSection(AuthLimitOptions.SectionName));
builder.Services.AddSingleton(_ => new AuthThrottle(TimeProvider.System));

// ---- Application services -------------------------------------------------------------------------------------
builder.Services.AddScoped<IUserProvisioningService, UserProvisioningService>();
builder.Services.AddScoped<SampleCommunitySeeder>();
builder.Services.AddScoped<SampleMatchDemoSeeder>();
builder.Services.AddScoped<DatabaseSeeder>();

// ---- Catalog: TMDB (when a token is configured) or labelled sample data (when it is not) ----------------------------
var tmdbOptions = builder.Configuration.GetSection(TmdbOptions.SectionName).Get<TmdbOptions>() ?? new TmdbOptions();
builder.Services.Configure<TmdbOptions>(builder.Configuration.GetSection(TmdbOptions.SectionName));
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ITmdbCache, TmdbCache>();
builder.Services.AddHttpClient<ITmdbClient, TmdbClient>(http =>
    {
        http.BaseAddress = new Uri(tmdbOptions.BaseUrl.TrimEnd('/') + "/");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        // The token is attached server-side only. It is never placed in a URL or sent to the browser.
        if (tmdbOptions.IsConfigured)
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tmdbOptions.ReadAccessToken);
    })
    .AddStandardResilienceHandler(o =>
    {
        o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(8);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(25);
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
        o.Retry.MaxRetryAttempts = Math.Clamp(tmdbOptions.MaxRetries, 1, 5);   // retries timeouts, 408, 429 and 5xx (the resilience handler requires at least 1)
        o.Retry.Delay = TimeSpan.FromMilliseconds(Math.Max(0, tmdbOptions.RetryDelayMs));
    });
builder.Services.AddScoped<TmdbCatalog>();
builder.Services.AddSingleton<SampleCatalog>();
builder.Services.AddSingleton<TmdbImageUrls>();
builder.Services.AddScoped<ICatalogService, CatalogService>();
builder.Services.AddScoped<IWatchlistService, WatchlistService>();
builder.Services.AddScoped<ICommunityService, CommunityService>();
builder.Services.AddScoped<IModerationService, ModerationService>();
builder.Services.AddScoped<IProfileService, ProfileService>();
// Phase 1 social services: follow graph and public profiles / privacy settings.
builder.Services.AddScoped<IFollowService, FollowService>();
builder.Services.AddScoped<IPublicProfileService, PublicProfileService>();
builder.Services.AddScoped<IMemberDirectory, MemberDirectoryService>(); // p3full:follow
builder.Services.AddScoped<MovieTV.Web.Services.Matching.IMoodMemberRecommender, MovieTV.Web.Services.Matching.MoodMemberRecommender>(); // p4: mood member recommendations
builder.Services.AddScoped<MovieTV.Web.Services.Feed.IFeedService, MovieTV.Web.Services.Feed.FeedService>(); // p3full:feed
builder.Services.AddScoped<MovieTV.Web.Services.Matching.IMatchingService, MovieTV.Web.Services.Matching.MatchingService>(); // p3full:matching
builder.Services.AddScoped<MovieTV.Web.Services.Messaging.IMessagingService, MovieTV.Web.Services.Messaging.MessagingService>(); // p3full:messaging
builder.Services.AddScoped<MovieTV.Web.Services.Messaging.IConversationDetailService, MovieTV.Web.Services.Messaging.ConversationDetailService>(); // p3full:messaging
builder.Services.AddScoped<MovieTV.Web.Services.Messaging.IMemberBlockService, MovieTV.Web.Services.Messaging.MemberBlockService>(); // p3full:messaging
builder.Services.AddScoped<MovieTV.Web.Services.Messaging.IMessageReportService, MovieTV.Web.Services.Messaging.MessageReportService>(); // p3full:messaging
builder.Services.AddScoped<MovieTV.Web.Services.Messaging.IContactsService, MovieTV.Web.Services.Messaging.ContactsService>(); // p3full:messaging

// ---- AI layer: provider chosen by "AI:Provider" (default Mock, the deterministic demo provider; no API key, no network) -------
builder.Services.AddAiServices(builder.Configuration);

// ---- Request limits for the public JSON API ----------------------------------------------------------------------
var aiRateLimit = Math.Clamp(builder.Configuration.GetSection(AiOptions.SectionName).Get<AiOptions>()?.RateLimitPerMinute ?? 20, 1, 1000);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("api", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    // AI endpoints are far more expensive than catalog reads (several TMDB calls now, a paid provider later), so they get a tighter,
    // separate limit. The limiter runs before authentication, so the partition is the client address.
    o.AddPolicy("ai", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = aiRateLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddHttpHardening(builder.Environment);

var app = builder.Build();

// Refuse unsafe hosting settings before anything else happens (no database is touched).
HttpHardening.EnsureExplicitAllowedHosts(app.Configuration, HttpHardening.IsLocalOnly(app.Environment));
if (HttpHardening.IsLocalOnly(app.Environment)) HttpHardening.EnsureLoopbackBinding(app.Configuration);

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();
    // Fictional members and ratings so the Matches page has something to show. Development with demo mode on only; additive and idempotent.
    if (app.Environment.IsDevelopment() && scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MovieTV.Web.Options.DemoOptions>>().Value.Enabled)
        await scope.ServiceProvider.GetRequiredService<SampleMatchDemoSeeder>().SeedAsync();
}

app.UseSecurityHeaders(tmdbOptions.ImageBaseUrl);
if (HttpHardening.IsLocalOnly(app.Environment)) app.UseLocalCallersOnly();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

// The site is English-only: pin the culture so numbers and dates render the same on every machine (for example "1,234 votes").
app.UseRequestLocalization(new RequestLocalizationOptions().SetDefaultCulture("en-US").AddSupportedCultures("en-US").AddSupportedUICultures("en-US"));
app.UseStatusCodePagesWithReExecute("/Home/Status", "?code={0}");
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

static Task RedirectOrStatus(RedirectContext<CookieAuthenticationOptions> ctx, int status)
{
    if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.StatusCode = status;
    else ctx.Response.Redirect(ctx.RedirectUri);
    return Task.CompletedTask;
}

public partial class Program { }
