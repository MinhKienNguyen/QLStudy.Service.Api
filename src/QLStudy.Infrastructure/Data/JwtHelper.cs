using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Data;

public static class JwtHelper
{
    public static string GenerateToken(User user, string? configSecretKey)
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
            new(AuthConstants.CenterIdClaim, user.CenterId.ToString())
        };

        var token = new JwtSecurityToken(
            issuer: AuthConstants.JwtIssuer,
            audience: AuthConstants.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddDays(7),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static ClaimsPrincipal? ValidateToken(string? token, string? configSecretKey)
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
                ClockSkew = TimeSpan.FromMinutes(1),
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
