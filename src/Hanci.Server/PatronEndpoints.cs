using Hanci.Contracts;
using Hanci.Server.Services;

namespace Hanci.Server;

/// <summary>
/// Patron sayfası (http://&lt;ana-pc&gt;:5082/patron). Salt-okunur: buradan hiçbir kayıt değiştirilemez.
/// Bu porta yalnızca /patron yolları ve yalnızca Tailscale (ya da bu bilgisayar) üzerinden ulaşılır: bkz. <see cref="UsePatronGate"/>.
/// </summary>
public static class PatronEndpoints
{
    private const string Path = "/patron";

    /// <summary>
    /// Ana port ve patron portu birbirinden ayrılır: ana portta /patron yoktur, patron portunda /patron dışında hiçbir şey yoktur.
    /// Patron portuna gelen istek, sayfa kapalıysa ya da Tailscale/bu bilgisayar dışından geliyorsa "bulunamadı" alır.
    /// </summary>
    public static void UsePatronGate(this WebApplication app, PatronService patron)
    {
        app.Use(async (ctx, next) =>
        {
            var onPatronPort = ctx.Connection.LocalPort == patron.Port;
            var patronPath = ctx.Request.Path.StartsWithSegments(Path);
            if (onPatronPort != patronPath
                || (onPatronPort && (!patron.Enabled || !PatronAccess.Accepts(ctx.Connection.RemoteIpAddress, ctx.Connection.LocalIpAddress))))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (onPatronPort)
            {
                ctx.Request.Headers.Remove(ApiConstants.TerminalHeader);
                ctx.Request.Headers.Authorization = default;
                var h = ctx.Response.Headers;
                h.CacheControl = "no-store";
                h["X-Frame-Options"] = "DENY";
                h["X-Content-Type-Options"] = "nosniff";
                h["Referrer-Policy"] = "no-referrer";
                h.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            }
            await next(ctx);
        });
    }

    public static void MapPatron(this WebApplication app)
    {
        app.MapGet(Path, async (HttpContext ctx, PatronService s, CancellationToken ct) =>
        {
            if (!s.IsValidSession(ctx.Request.Cookies[PatronService.CookieName]))
                return Html(PatronPage.Login(await s.RestaurantNameAsync(ct), null));
            return Html(PatronPage.Build(await s.BuildModelAsync(ct)));
        });

        app.MapPost(Path + "/giris", async (HttpContext ctx, PatronService s, CancellationToken ct) =>
        {
            if (!SameOrigin(ctx)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            string? password = null;
            if (ctx.Request.HasFormContentType && ctx.Request.ContentLength is null or < 4096)
                password = (await ctx.Request.ReadFormAsync(ct))["sifre"].ToString();
            var (session, error) = await s.LoginAsync(password, ctx.Connection.RemoteIpAddress?.ToString() ?? "?", ct);
            if (session is null) return Html(PatronPage.Login(await s.RestaurantNameAsync(ct), error), StatusCodes.Status401Unauthorized);
            ctx.Response.Cookies.Append(PatronService.CookieName, session, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Strict, Path = Path, MaxAge = PatronService.SessionLifetime, IsEssential = true,
            });
            return Results.Redirect(Path, permanent: false, preserveMethod: false);
        });

        app.MapPost(Path + "/cikis", (HttpContext ctx, PatronService s) =>
        {
            if (!SameOrigin(ctx)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            s.Logout(ctx.Request.Cookies[PatronService.CookieName]);
            ctx.Response.Cookies.Delete(PatronService.CookieName, new CookieOptions { Path = Path });
            return Results.Redirect(Path);
        });
    }

    /// <summary>Başka bir siteden gönderilen form kabul edilmez (tarayıcı Origin başlığını ekler).</summary>
    private static bool SameOrigin(HttpContext ctx)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var o) && string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static IResult Html(string html, int status = StatusCodes.Status200OK) =>
        Results.Content(html, "text/html; charset=utf-8", System.Text.Encoding.UTF8, status);
}
