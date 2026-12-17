using System.Security.Claims;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Identity;

namespace QLStudy.Infrastructure.Data;

public static class JwtHelper
{
    public static string GenerateToken(User user, string? configSecretKey) =>
        JwtTokenService.GenerateAccessToken(user, configSecretKey);

    public static ClaimsPrincipal? ValidateToken(string? token, string? configSecretKey) =>
        JwtTokenService.ValidateAccessToken(token, configSecretKey);
}
