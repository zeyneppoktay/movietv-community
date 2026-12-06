using System.Net;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.HttpOverrides;

namespace MovieTV.Web.Security;

/// <summary>
/// Response security headers, the Host-header allowlist rules and the rule that keeps Development (and the automated Testing
/// environment, which also has demo mode) reachable from this computer only.
/// </summary>
public static class HttpHardening
{
    public const string ReferrerPolicy = "strict-origin-when-cross-origin";

    /// <summary>Development and Testing have password-less demo accounts and developer diagnostics, so they are never served to a network.</summary>
    public static bool IsLocalOnly(IHostEnvironment env) => env.IsDevelopment() || env.IsEnvironment("Testing");

    /// <summary>
    /// Everything comes from this application, except poster and backdrop images from the configured TMDB image host. There are no
    /// inline scripts or style blocks. Inline style ATTRIBUTES are allowed (style-src-attr only): the views and the browser scripts set
    /// per-item values such as poster gradients, match meters and backdrop images, which cannot carry a nonce or a fixed hash.
    /// </summary>
    public static string ContentSecurityPolicy(string? imageBaseUrl)
    {
        var images = Uri.TryCreate(imageBaseUrl, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
            ? " " + u.GetLeftPart(UriPartial.Authority)
            : string.Empty;
        return "default-src 'self'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self'" + images +
               "; font-src 'self'; connect-src 'self'; object-src 'none'; frame-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    }

    /// <summary>Host filtering never accepts a request without a Host header, and the local-only environments ignore forwarded headers.</summary>
    public static IServiceCollection AddHttpHardening(this IServiceCollection services, IHostEnvironment env)
    {
        services.PostConfigure<HostFilteringOptions>(o => o.AllowEmptyHosts = false);
        // Otherwise ASPNETCORE_FORWARDEDHEADERS_ENABLED would let any caller claim to be this computer with X-Forwarded-For.
        if (IsLocalOnly(env)) services.PostConfigure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.None);
        return services;
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, string? imageBaseUrl)
    {
        var csp = ContentSecurityPolicy(imageBaseUrl);
        return app.Use((context, next) =>
        {
            // Set when the response starts, so error handlers that clear the response cannot drop them.
            context.Response.OnStarting(() =>
            {
                var h = context.Response.Headers;
                h.ContentSecurityPolicy = csp;
                h.XContentTypeOptions = "nosniff";
                h["Referrer-Policy"] = ReferrerPolicy;
                return Task.CompletedTask;
            });
            return next(context);
        });
    }

    private static readonly string[] ProxyHeaders =
        { "Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Original-Forwarded-For", "X-Real-IP", "Via", "CF-Connecting-IP", "True-Client-IP" };

    /// <summary>
    /// A second line of defence behind the loopback binding: a caller from another machine is refused, and so is a request that a
    /// proxy or HTTP tunnel on this computer passed on (it looks local but carries forwarding headers). A tunnel that forwards raw
    /// TCP or strips those headers cannot be told apart from a local browser.
    /// </summary>
    public static IApplicationBuilder UseLocalCallersOnly(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var remote = context.Connection.RemoteIpAddress;   // null only for in-process and local pipe transports
        if (remote is not null && !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("This development instance answers only requests from this computer.");
            return;
        }
        if (ProxyHeaders.Any(context.Request.Headers.ContainsKey))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("This development instance does not accept requests passed on by a proxy or tunnel.");
            return;
        }
        await next(context);
    });

    /// <summary>Fails start-up when <c>AllowedHosts</c> is empty or would accept an arbitrary host name.</summary>
    public static void EnsureExplicitAllowedHosts(IConfiguration configuration, bool localOnly = false)
    {
        var hosts = (configuration["AllowedHosts"] ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hosts.Length == 0 || hosts.Any(h => h.Contains('*') || h is "0.0.0.0" or "[::]" or "::"))
            throw new InvalidOperationException(
                "AllowedHosts must list explicit host names separated by ';' (for example \"movies.example.org\"). Empty values and wildcards are not accepted.");
        var foreign = localOnly ? hosts.FirstOrDefault(h => h is not ("127.0.0.1" or "[::1]") && !h.Equals("localhost", StringComparison.OrdinalIgnoreCase)) : null;
        if (foreign is not null)
            throw new InvalidOperationException(
                $"In Development and Testing, AllowedHosts may name this computer only (localhost, 127.0.0.1, [::1]). Refused: {foreign}.");
    }

    /// <summary>Fails start-up when a local-only environment is configured to listen on anything but the loopback interface.</summary>
    public static void EnsureLoopbackBinding(IConfiguration configuration)
    {
        var urls = (configuration["urls"] ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var endpoints = configuration.GetSection("Kestrel:Endpoints").GetChildren().Select(e => e["Url"]).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!).ToList();
        var portsOnly = urls.Count == 0 && endpoints.Count == 0 &&
                        (!string.IsNullOrWhiteSpace(configuration["http_ports"]) || !string.IsNullOrWhiteSpace(configuration["https_ports"]));
        var open = urls.Concat(endpoints).FirstOrDefault(u => !IsLoopbackUrl(u));
        if (open is not null || portsOnly)
            throw new InvalidOperationException(
                $"The Development and Testing environments may listen on this computer only (localhost, 127.0.0.1 or [::1]). Refused: {open ?? "HTTP_PORTS / HTTPS_PORTS (these listen on all interfaces)"}.");
    }

    private static bool IsLoopbackUrl(string url)
    {
        BindingAddress address;
        try { address = BindingAddress.Parse(url); }
        catch (FormatException) { return false; }
        if (address.IsUnixPipe || address.IsNamedPipe) return true;
        // Any other host name makes Kestrel listen on every interface, so only these forms pass.
        return string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase)
               || (IPAddress.TryParse(address.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
    }
}
