using FiapGames.Shared.Infrastructure.Auth;
using FiapGames.Shared.Infrastructure.Settings;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace FiapGames.Shared.Infrastructure.Extensions;

public static class AuthenticationExtensions
{
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var jwtSettings = configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()
            ?? throw new InvalidOperationException($"Missing '{JwtSettings.SectionName}' configuration section.");

        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.SectionName));
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
        services.AddSingleton<ITokenRevocationStore, InMemoryTokenRevocationStore>();

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidIssuer = jwtSettings.Issuer,
                ValidAudience = jwtSettings.Audience,
                IssuerSigningKey = JwtKeys.LoadPublic(jwtSettings.PublicKeyPem),
                // Only RS256: a token cannot choose a weaker or different algorithm ("alg" confusion, e.g. HS256 keyed
                // with the public key, or "none") — notes.md 111.
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ClockSkew = TimeSpan.FromSeconds(30)
            };

            // Layered on top of the stateless signature/expiry check above —
            // a token that's otherwise valid can still be rejected if its
            // jti was revoked via /logout. See notes.md for why this is an
            // in-memory, per-pod store rather than a persisted one.
            options.Events = new JwtBearerEvents
            {
                // The browser sends the token in an HttpOnly cookie, not in a header it could read or leak. A client that
                // sends "Authorization: Bearer ..." (scripts, service to service) keeps working and takes precedence.
                OnMessageReceived = context =>
                {
                    if (string.IsNullOrEmpty(context.Token) && !context.Request.Headers.ContainsKey("Authorization"))
                        context.Token = context.Request.Cookies[jwtSettings.CookieName];

                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    var jti = context.Principal?.FindFirst("jti")?.Value;
                    if (jti is not null)
                    {
                        var store = context.HttpContext.RequestServices.GetRequiredService<ITokenRevocationStore>();
                        if (store.IsRevoked(jti))
                            context.Fail("Token has been revoked.");
                    }

                    return Task.CompletedTask;
                }
            };
        });

        services.AddAuthorization();

        return services;
    }
}
