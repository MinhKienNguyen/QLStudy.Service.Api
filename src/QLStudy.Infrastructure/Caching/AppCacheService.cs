using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using QLStudy.Application.Common.Caching;
using QLStudy.Domain.Constants;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Infrastructure.Caching;

public sealed class AppCacheService : IAppCacheService
{
    private static readonly TimeSpan CenterCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan UserCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PermissionCacheTtl = TimeSpan.FromMinutes(15);

    private readonly IMemoryCache _cache;
    private readonly IServiceScopeFactory _scopeFactory;

    public AppCacheService(IMemoryCache cache, IServiceScopeFactory scopeFactory)
    {
        _cache = cache;
        _scopeFactory = scopeFactory;
    }

    public async Task<CachedCenterMeta?> GetCenterByIdAsync(
        int centerId,
        CancellationToken cancellationToken = default)
    {
        if (centerId <= 0)
        {
            return null;
        }

        var key = BuildCenterIdKey(centerId);
        if (_cache.TryGetValue(key, out CachedCenterMeta? cached))
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QLStudyDbContext>();

        // Project ONLY lightweight scalar columns; never pull LogoUrl / PaymentQrCode Base64 blobs into LOH
        var meta = await db.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == centerId)
            .Select(c => new CachedCenterMeta(
                c.Id,
                c.Code,
                c.Name,
                string.IsNullOrWhiteSpace(c.LogoIcon) ? UiTemplateDefaults.LogoIcon : c.LogoIcon,
                string.IsNullOrWhiteSpace(c.UiTemplate) ? UiTemplateDefaults.Template : c.UiTemplate,
                string.IsNullOrWhiteSpace(c.UiColorMode) ? UiTemplateDefaults.ColorMode : c.UiColorMode,
                string.IsNullOrWhiteSpace(c.UiAccentTheme) ? UiTemplateDefaults.AccentTheme : c.UiAccentTheme,
                c.UiBackgroundColor,
                c.Status))
            .FirstOrDefaultAsync(cancellationToken);

        if (meta != null)
        {
            _cache.Set(key, meta, CenterCacheTtl);
            _cache.Set(BuildCenterCodeKey(meta.Code), meta, CenterCacheTtl);
        }

        return meta;
    }

    public async Task<CachedCenterMeta?> GetCenterByCodeAsync(
        string centerCode,
        CancellationToken cancellationToken = default)
    {
        var cleanCode = centerCode?.Trim() ?? string.Empty;
        if (cleanCode.Length == 0)
        {
            return null;
        }

        var key = BuildCenterCodeKey(cleanCode);
        if (_cache.TryGetValue(key, out CachedCenterMeta? cached))
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QLStudyDbContext>();

        var meta = await db.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Code == cleanCode)
            .Select(c => new CachedCenterMeta(
                c.Id,
                c.Code,
                c.Name,
                string.IsNullOrWhiteSpace(c.LogoIcon) ? UiTemplateDefaults.LogoIcon : c.LogoIcon,
                string.IsNullOrWhiteSpace(c.UiTemplate) ? UiTemplateDefaults.Template : c.UiTemplate,
                string.IsNullOrWhiteSpace(c.UiColorMode) ? UiTemplateDefaults.ColorMode : c.UiColorMode,
                string.IsNullOrWhiteSpace(c.UiAccentTheme) ? UiTemplateDefaults.AccentTheme : c.UiAccentTheme,
                c.UiBackgroundColor,
                c.Status))
            .FirstOrDefaultAsync(cancellationToken);

        if (meta != null)
        {
            _cache.Set(key, meta, CenterCacheTtl);
            _cache.Set(BuildCenterIdKey(meta.Id), meta, CenterCacheTtl);
        }

        return meta;
    }

    public async Task<AuthenticatedUserContext?> GetUserContextAsync(
        int userId,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
        {
            return null;
        }

        var key = BuildUserKey(userId);
        if (_cache.TryGetValue(key, out AuthenticatedUserContext? cached))
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QLStudyDbContext>();

        var now = DateTime.UtcNow;
        var userRow = await db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id,
                u.CenterId,
                u.FullName,
                u.Email,
                u.PhoneNumber,
                u.Role,
                u.Status,
                u.IsSuperAdmin,
                u.TokenVersion,
                u.MustChangePassword,
                u.TwoFactorEnabled,
                u.StudentId,
                ActiveSessionKeys = u.Sessions
                    .Where(s => !s.IsRevoked && s.ExpiresAt > now)
                    .Select(s => s.SessionKey)
                    .ToList(),
                SubjectIds = u.UserSubjects.Select(us => us.SubjectId).ToList(),
                AssociatedStudents = u.AssociatedStudents
                    .Select(s => new StudentSummaryItem(s.Id, s.Name))
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (userRow == null || userRow.Status != EntityStatuses.Active)
        {
            return null;
        }

        var context = new AuthenticatedUserContext(
            userRow.Id,
            userRow.CenterId,
            userRow.FullName,
            userRow.Email,
            userRow.PhoneNumber,
            userRow.Role,
            userRow.Status,
            userRow.IsSuperAdmin,
            Math.Max(1, userRow.TokenVersion),
            userRow.MustChangePassword,
            userRow.TwoFactorEnabled,
            userRow.ActiveSessionKeys.ToHashSet(StringComparer.Ordinal),
            userRow.SubjectIds.ToHashSet(),
            userRow.StudentId,
            userRow.AssociatedStudents);

        _cache.Set(key, context, UserCacheTtl);
        return context;
    }

    public async Task<IReadOnlyDictionary<string, bool>> GetRolePermissionsAsync(
        int centerId,
        string role,
        CancellationToken cancellationToken = default)
    {
        if (role == UserRoles.SystemAdmin)
        {
            return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }

        if (role == UserRoles.Manager)
        {
            return ScreenKeys.All.ToDictionary(k => k, _ => true, StringComparer.OrdinalIgnoreCase);
        }

        if (role is UserRoles.Student or UserRoles.Parent)
        {
            return new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [ScreenKeys.Dashboard] = true
            };
        }

        var key = BuildPermissionsKey(centerId, role);
        if (_cache.TryGetValue(key, out IReadOnlyDictionary<string, bool>? cached) && cached != null)
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QLStudyDbContext>();

        var rows = await db.ScreenPermissions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.CenterId == centerId && p.Role == role)
            .Select(p => new { p.ScreenKey, p.IsAllowed })
            .ToListAsync(cancellationToken);

        var dict = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (rows.Count == 0 && role == UserRoles.Teacher)
        {
            foreach (var defaultKey in ScreenKeys.DefaultTeacherAllowed)
            {
                dict[defaultKey] = true;
            }
        }
        else
        {
            foreach (var row in rows)
            {
                dict[row.ScreenKey] = row.IsAllowed;
            }
        }

        _cache.Set(key, (IReadOnlyDictionary<string, bool>)dict, PermissionCacheTtl);
        return dict;
    }

    public void InvalidateCenter(int centerId, string? centerCode = null)
    {
        _cache.Remove(BuildCenterIdKey(centerId));
        if (!string.IsNullOrWhiteSpace(centerCode))
        {
            _cache.Remove(BuildCenterCodeKey(centerCode.Trim()));
        }
    }

    public void InvalidateUser(int userId) =>
        _cache.Remove(BuildUserKey(userId));

    public void InvalidatePermissions(int centerId)
    {
        _cache.Remove(BuildPermissionsKey(centerId, UserRoles.Teacher));
        _cache.Remove(BuildPermissionsKey(centerId, UserRoles.Student));
        _cache.Remove(BuildPermissionsKey(centerId, UserRoles.Parent));
    }

    private static string BuildCenterIdKey(int centerId) => $"qlstudy:center:id:{centerId}";
    private static string BuildCenterCodeKey(string code) => $"qlstudy:center:code:{code.ToLowerInvariant()}";
    private static string BuildUserKey(int userId) => $"qlstudy:user:ctx:{userId}";
    private static string BuildPermissionsKey(int centerId, string role) =>
        $"qlstudy:perm:{centerId}:{role.ToLowerInvariant()}";
}
