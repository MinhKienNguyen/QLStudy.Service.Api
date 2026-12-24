namespace QLStudy.Application.Common.Caching;

public sealed record StudentSummaryItem(int Id, string Name);

public sealed record AuthenticatedUserContext(
    int Id,
    int CenterId,
    string FullName,
    string Email,
    string PhoneNumber,
    string Role,
    string Status,
    bool IsSuperAdmin,
    int TokenVersion,
    bool MustChangePassword,
    bool TwoFactorEnabled,
    IReadOnlySet<string> ActiveSessionKeys,
    IReadOnlySet<int> SubjectIds,
    int? StudentId,
    IReadOnlyList<StudentSummaryItem> AssociatedStudents);

public sealed record CachedCenterMeta(
    int Id,
    string Code,
    string Name,
    string LogoIcon,
    string UiTemplate,
    string UiColorMode,
    string UiAccentTheme,
    string? UiBackgroundColor,
    string Status);

public interface IAppCacheService
{
    Task<CachedCenterMeta?> GetCenterByIdAsync(int centerId, CancellationToken cancellationToken = default);

    Task<CachedCenterMeta?> GetCenterByCodeAsync(string centerCode, CancellationToken cancellationToken = default);

    Task<AuthenticatedUserContext?> GetUserContextAsync(int userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, bool>> GetRolePermissionsAsync(
        int centerId,
        string role,
        CancellationToken cancellationToken = default);

    void InvalidateCenter(int centerId, string? centerCode = null);

    void InvalidateUser(int userId);

    void InvalidatePermissions(int centerId);
}
