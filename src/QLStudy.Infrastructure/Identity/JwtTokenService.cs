using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Identity;

public readonly record struct TwoFactorChallengeClaims(int UserId, int CenterId, int TokenVersion);

public readonly record struct TwoFactorSetupClaims(int UserId, int CenterId, string EncryptedSecret);

public static class JwtTokenService
{
    public static string GenerateAccessToken(
        User user,
        string? configSecretKey,
        string? sessionKey = null,
        int? targetCenterId = null)
    {
        var credentials = BuildSigningCredentials(configSecretKey);
        var effectiveCenterId = targetCenterId is > 0 ? targetCenterId.Value : user.CenterId;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(ClaimTypes.Role, user.Role),
            new("name", user.FullName),
            new(AuthConstants.CenterIdClaim, effectiveCenterId.ToString()),
            new(AuthConstants.TokenVersionClaim, Math.Max(1, user.TokenVersion).ToString()),
            new(AuthConstants.TokenPurposeClaim, AuthConstants.AccessTokenPurpose)
        };

        if (!string.IsNullOrWhiteSpace(sessionKey))
        {
            claims.Add(new Claim(AuthConstants.SessionKeyClaim, sessionKey));
        }

        var token = new JwtSecurityToken(
            issuer: AuthConstants.JwtIssuer,
            audience: AuthConstants.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(AuthConstants.AccessTokenMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string GenerateTwoFactorChallengeToken(User user, string? configSecretKey)
    {
        var credentials = BuildSigningCredentials(configSecretKey);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(AuthConstants.CenterIdClaim, user.CenterId.ToString()),
            new(AuthConstants.TokenVersionClaim, Math.Max(1, user.TokenVersion).ToString()),
            new(AuthConstants.TokenPurposeClaim, AuthConstants.TwoFactorChallengePurpose)
        };

        var token = new JwtSecurityToken(
            issuer: AuthConstants.JwtIssuer,
            audience: AuthConstants.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(AuthConstants.TwoFactorChallengeMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string GenerateTwoFactorSetupToken(
        int userId,
        int centerId,
        string encryptedSecret,
        string? configSecretKey)
    {
        var credentials = BuildSigningCredentials(configSecretKey);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(AuthConstants.CenterIdClaim, centerId.ToString()),
            new("secret_enc", encryptedSecret),
            new(AuthConstants.TokenPurposeClaim, AuthConstants.TwoFactorSetupPurpose)
        };

        var token = new JwtSecurityToken(
            issuer: AuthConstants.JwtIssuer,
            audience: AuthConstants.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string GenerateRefreshToken()
    {
        Span<byte> randomBytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(randomBytes);
        return WebEncoders.Base64UrlEncode(randomBytes);
    }

    public static string GenerateOpaqueIdentifier()
    {
        Span<byte> randomBytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(randomBytes);
        return Convert.ToHexString(randomBytes).ToLowerInvariant();
    }

    public static string HashRefreshToken(string rawRefreshToken)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawRefreshToken.Trim()));
        return Convert.ToHexString(hashBytes);
    }

    public static ClaimsPrincipal? ValidateAccessToken(string? token, string? configSecretKey)
    {
        var principal = ValidateRawJwt(token, configSecretKey);
        if (principal == null)
        {
            return null;
        }

        var purpose = principal.FindFirst(AuthConstants.TokenPurposeClaim)?.Value;
        if (!string.IsNullOrEmpty(purpose) && purpose != AuthConstants.AccessTokenPurpose)
        {
            return null;
        }

        return principal;
    }

    public static TwoFactorChallengeClaims? ValidateTwoFactorChallengeToken(
        string? token,
        string? configSecretKey)
    {
        var principal = ValidateRawJwt(token, configSecretKey);
        if (principal == null)
        {
            return null;
        }

        var purpose = principal.FindFirst(AuthConstants.TokenPurposeClaim)?.Value;
        if (purpose != AuthConstants.TwoFactorChallengePurpose)
        {
            return null;
        }

        var idClaim = principal.FindFirst(ClaimTypes.NameIdentifier) ?? principal.FindFirst("sub");
        var centerClaim = principal.FindFirst(AuthConstants.CenterIdClaim);
        var verClaim = principal.FindFirst(AuthConstants.TokenVersionClaim);

        if (idClaim == null
            || centerClaim == null
            || !int.TryParse(idClaim.Value, out var userId)
            || !int.TryParse(centerClaim.Value, out var centerId))
        {
            return null;
        }

        var tokenVersion = int.TryParse(verClaim?.Value, out var ver) ? ver : 1;
        return new TwoFactorChallengeClaims(userId, centerId, tokenVersion);
    }

    public static TwoFactorSetupClaims? ValidateTwoFactorSetupToken(
        string? token,
        string? configSecretKey)
    {
        var principal = ValidateRawJwt(token, configSecretKey);
        if (principal == null)
        {
            return null;
        }

        var purpose = principal.FindFirst(AuthConstants.TokenPurposeClaim)?.Value;
        if (purpose != AuthConstants.TwoFactorSetupPurpose)
        {
            return null;
        }

        var idClaim = principal.FindFirst(ClaimTypes.NameIdentifier) ?? principal.FindFirst("sub");
        var centerClaim = principal.FindFirst(AuthConstants.CenterIdClaim);
        var encryptedSecret = principal.FindFirst("secret_enc")?.Value;

        if (idClaim == null
            || centerClaim == null
            || string.IsNullOrWhiteSpace(encryptedSecret)
            || !int.TryParse(idClaim.Value, out var userId)
            || !int.TryParse(centerClaim.Value, out var centerId))
        {
            return null;
        }

        return new TwoFactorSetupClaims(userId, centerId, encryptedSecret);
    }

    private static SigningCredentials BuildSigningCredentials(string? configSecretKey)
    {
        if (string.IsNullOrWhiteSpace(configSecretKey) || Encoding.UTF8.GetByteCount(configSecretKey) < 32)
        {
            throw new InvalidOperationException("JWT SecretKey must be configured and at least 32 bytes long.");
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configSecretKey));
        return new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    }

    private static ClaimsPrincipal? ValidateRawJwt(string? token, string? configSecretKey)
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
