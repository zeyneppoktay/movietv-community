using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MovieTV.Tests.Infrastructure;

/// <summary>
/// Boots the real app against a throw-away SQLite file AND a throw-away Data Protection key ring (never the developer's real one).
/// Demo mode is switchable per subclass.
/// By default NO TMDB token is configured (sample mode), even if the developer has one in their environment.
/// </summary>
public class AppFactory : WebApplicationFactory<Program>
{
    static AppFactory()
    {
        // Tests must never talk to the real TMDB or pick up a developer's token.
        Environment.SetEnvironmentVariable("Tmdb__ReadAccessToken", null);
    }

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"movietv-test-{Guid.NewGuid():N}.db");
    private readonly string _keyDir = Path.Combine(Path.GetTempPath(), $"movietv-xunit-keys-{Guid.NewGuid():N}");
    private readonly bool _demo;

    public AppFactory() : this(true) { }
    protected AppFactory(bool demo) => _demo = demo;

    public string ConnectionString => $"Data Source={_dbPath}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", ConnectionString);
        builder.UseSetting("Demo:Enabled", _demo ? "true" : "false");
        builder.UseSetting("Demo:UserPassword", "test-user-1234");
        builder.UseSetting("Demo:AdminPassword", "test-admin-1234");
        builder.UseSetting("Tmdb:ReadAccessToken", "");
        builder.UseSetting("AI:RateLimitPerMinute", AiRateLimitPerMinute.ToString());   // high by default so busy test classes never hit 429
        foreach (var limit in new[] { "LoginAttemptsPerAddress", "RegisterAttemptsPerAddress", "AccountsPerAddress", "UsernameChecksPerAddress" })
            builder.UseSetting("AuthLimits:" + limit, "10000");   // every test client shares one address; the throttle tests set their own limits
        builder.ConfigureServices(s => s.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(_keyDir)));   // never the user's real key ring
        ConfigureExtra(builder);
    }

    /// <summary>Requests per minute allowed on the AI endpoints in this test host. The rate-limit test overrides it with the real default.</summary>
    protected virtual int AiRateLimitPerMinute => 1000;

    /// <summary>Hook for subclasses (for example to configure a TMDB token and a stubbed TMDB server).</summary>
    protected virtual void ConfigureExtra(IWebHostBuilder builder) { }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _dbPath, _dbPath + "-shm", _dbPath + "-wal" })
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        try { if (Directory.Exists(_keyDir)) Directory.Delete(_keyDir, true); } catch { /* best effort */ }
    }
    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
}

/// <summary>Same app with demo mode switched off (production-like).</summary>
public class DemoOffAppFactory : AppFactory
{
    public DemoOffAppFactory() : base(false) { }
}
