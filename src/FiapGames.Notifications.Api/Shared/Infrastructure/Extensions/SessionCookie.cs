using FiapGames.Shared.Infrastructure.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FiapGames.Shared.Infrastructure.Extensions;

/// <summary>
/// The browser's session lives in an HttpOnly, SameSite=Strict cookie holding the JWT (notes.md 111). These helpers read the
/// caller's token wherever it came from, write and clear that cookie, and refuse cross-site writes that rely on it.
/// </summary>
public static class SessionCookie
{
    /// <summary>The caller's JWT: the Bearer header if there is one, otherwise the session cookie. Null when neither.</summary>
    public static string? GetAccessToken(this HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return header["Bearer ".Length..].Trim();

        if (!string.IsNullOrEmpty(header))
            return null; // some other scheme: not ours

        var name = http.RequestServices.GetRequiredService<IOptions<JwtSettings>>().Value.CookieName;
        return http.Request.Cookies.TryGetValue(name, out var cookie) && !string.IsNullOrEmpty(cookie) ? cookie : null;
    }

    public static void Append(HttpContext http, string token, DateTime expiresAtUtc, JwtSettings settings) =>
        http.Response.Cookies.Append(settings.CookieName, token, Options(http, settings, expiresAtUtc));

    public static void Clear(HttpContext http, JwtSettings settings) =>
        http.Response.Cookies.Append(settings.CookieName, string.Empty, Options(http, settings, DateTime.UnixEpoch));

    private static CookieOptions Options(HttpContext http, JwtSettings settings, DateTime expiresAtUtc) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)),
        Secure = IsSecure(http, settings)
    };

    private static bool IsSecure(HttpContext http, JwtSettings settings) => settings.CookieSecure.ToLowerInvariant() switch
    {
        "true" => true,
        "false" => false,
        // auto: secure when this request, or the gateway in front of it, spoke HTTPS
        _ => http.Request.IsHttps || string.Equals(http.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase)
    };

    /// <summary>
    /// CSRF protection for the cookie. SameSite=Strict already stops a cross-site page from sending the cookie; on top of that a
    /// write (POST, PUT, PATCH, DELETE) authenticated <b>only by the cookie</b> must carry an "X-Requested-With" header, which no
    /// cross-site form or image can add and a cross-site script cannot add without a CORS preflight this system never allows,
    /// and must not be flagged by the browser as cross-site. Requests with an Authorization header are not cookie-authenticated
    /// and are left alone.
    /// </summary>
    public static IApplicationBuilder UseCookieCsrfProtection(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var method = context.Request.Method;
        var isWrite = !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method));

        if (isWrite && !context.Request.Headers.ContainsKey("Authorization"))
        {
            var name = context.RequestServices.GetRequiredService<IOptions<JwtSettings>>().Value.CookieName;
            if (context.Request.Cookies.ContainsKey(name))
            {
                var crossSite = string.Equals(context.Request.Headers["Sec-Fetch-Site"], "cross-site", StringComparison.OrdinalIgnoreCase);
                if (crossSite || !context.Request.Headers.ContainsKey("X-Requested-With"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { title = "Forbidden", status = 403, detail = "A cookie-authenticated write must come from the app (missing X-Requested-With, or sent cross-site)." });
                    return;
                }
            }
        }

        await next();
    });
}
