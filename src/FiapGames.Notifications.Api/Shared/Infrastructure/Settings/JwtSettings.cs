namespace FiapGames.Shared.Infrastructure.Settings;

public sealed class JwtSettings
{
    public const string SectionName = "Jwt";

    /// <summary>
    /// The RSA <b>public</b> key (PEM) every service validates tokens with. Public on purpose: knowing it lets nobody sign
    /// a token, so a compromised service can no longer forge one (notes.md 111).
    /// </summary>
    public string PublicKeyPem { get; set; } = string.Empty;

    /// <summary>The RSA <b>private</b> key (PEM). Only users-api, the one issuer, is given it; the others leave it empty.</summary>
    public string PrivateKeyPem { get; set; } = string.Empty;

    public string Issuer { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public int ExpiryMinutes { get; set; } = 60;

    /// <summary>Name of the HttpOnly cookie that carries the token for the browser (a client script never sees it).</summary>
    public string CookieName { get; set; } = "fiap_session";

    /// <summary>"auto" (Secure when the request came in over HTTPS, at the gateway or here), "true" or "false".</summary>
    public string CookieSecure { get; set; } = "auto";
}
