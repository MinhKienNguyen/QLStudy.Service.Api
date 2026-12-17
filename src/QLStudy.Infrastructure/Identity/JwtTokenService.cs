using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Identity;

public static class JwtTokenService
{
    public static string GenerateAccessToken(User user, string? configSecretKey)
    {
        if (string.IsNullOrWhiteSpace(configSecretKey) || Encoding.UTF8.GetByteCount(configSecretKey) < 32)
        {
            throw new InvalidOperationException("JWT SecretKey must be configured and at least 32 bytes long.");
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configSecretKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(ClaimTypes.Role, user.Role),
            new("name", user.FullName),
            new(AuthConstants.CenterIdClaim, user.CenterId.ToString()),
            new(AuthConstants.TokenVersionClaim, Math.Max(1, user.TokenVersion).ToString())
        };

        var token = new JwtSecurityToken(
            issuer: AuthConstants.JwtIssuer,
            audience: AuthConstants.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(AuthConstants.AccessTokenMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string GenerateRefreshToken()
    {
        Span<byte> randomBytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(randomBytes);
        return WebEncoders.Base64UrlEncode(randomBytes);
    }

    public static string HashRefreshToken(string rawRefreshToken)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawRefreshToken.Trim()));
        return Convert.ToHexString(hashBytes);
    }

    public static ClaimsPrincipal? ValidateAccessToken(string? token, string? configSecretKey)
    {
        if (string.IsNullOrWhiteSpace(token)
            || string.IsNullOrWhiteSpace(configSecretKey)
            || Encoding.UTF8.GetByteCount(configSecretKey) < 32)
        {
            return null;
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configSecretKey));
        var tokenHandler = new JwtSecurityTokenHandler();

        try
        {
            var validationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = AuthConstants.JwtIssuer,
                ValidateAudience = true,
                ValidAudience = AuthConstants.JwtAudience,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key
            };

            return tokenHandler.ValidateToken(token, validationParameters, out _);
        }
        catch (SecurityTokenException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
