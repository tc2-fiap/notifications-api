using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FiapGames.Shared.Infrastructure.Settings;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FiapGames.Shared.Infrastructure.Auth;

/// <summary>Signs tokens with RS256 and the private key. Only users-api has that key; elsewhere this is never called.</summary>
public sealed class JwtTokenService : ITokenService
{
    private readonly JwtSettings _settings;
    private readonly Lazy<SigningCredentials> _credentials;

    public JwtTokenService(IOptions<JwtSettings> settings)
    {
        _settings = settings.Value;
        // Lazy: the services that only validate tokens are not given the private key and must still start.
        _credentials = new Lazy<SigningCredentials>(() =>
            new SigningCredentials(JwtKeys.LoadPrivate(_settings.PrivateKeyPem), SecurityAlgorithms.RsaSha256));
    }

    public string GenerateToken(Guid userId, string email, string role)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, email),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, role)
        };

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_settings.ExpiryMinutes),
            signingCredentials: _credentials.Value);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
