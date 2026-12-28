using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;

namespace QLStudy.Service.Api.Services.Centers;

public sealed class ProvisionCenterRequest
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Domain { get; set; }
    public string? UiTemplate { get; set; }
    public string? UiColorMode { get; set; }
    public string? UiAccentTheme { get; set; }
    public string? UiBackgroundColor { get; set; }
    public string? LogoIcon { get; set; }
    public string? LogoUrl { get; set; }

    public string InitialSemesterName { get; set; } = string.Empty;
    public int StartMonth { get; set; } = 9;
    public int StartYear { get; set; } = DateTime.UtcNow.Year;
    public int MonthCount { get; set; } = 10;

    public bool CreateManagerAccount { get; set; } = true;
    public string? ManagerFullName { get; set; }
    public string? ManagerEmail { get; set; }
    public string? ManagerPhone { get; set; }
    public string? ManagerPassword { get; set; }
    public bool MustChangePassword { get; set; } = true;
}

public sealed class CreateSemesterRequest
{
    public string Name { get; set; } = string.Empty;
    public int StartMonth { get; set; } = 9;
    public int StartYear { get; set; } = DateTime.UtcNow.Year;
    public int MonthCount { get; set; } = 10;
    public bool SetAsActive { get; set; } = true;
}

public sealed record ProvisionCenterResult(
    Center Center,
    Semester Semester,
    User? ManagerUser);

public static class CenterProvisioningService
{
    private static readonly string[] DefaultSubjectNames = ["Toán", "Văn", "Anh", "Lý", "Hóa", "KHTN"];

    private static readonly (string Name, decimal Amount)[] DefaultPenaltyRules =
    [
        ("Sử dụng điện thoại trong giờ học", 5m),
        ("Nói chuyện riêng khi giảng bài", 5m),
        ("Đi học trễ quá 10 phút", 5m),
        ("Nghỉ học không xin phép", 20m),
        ("Nghỉ có xin phép nhưng không học bù", 10m),
        ("Không làm bài tập về nhà", 10m),
        ("Bài kiểm tra dưới 7 điểm", 5m),
        ("Bài kiểm tra dưới 6 điểm", 10m),
        ("Không thuộc nội quy lớp học", 5m)
    ];

    public static string NormalizeCenterCode(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return string.Empty;
        }

        var lower = rawCode.Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);
        var prevDash = false;

        foreach (var ch in lower)
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if ((ch is '-' or '_' or ' ') && !prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    public static string? NormalizeHexColor(string? rawHex)
    {
        if (string.IsNullOrWhiteSpace(rawHex))
        {
            return null;
        }

        var trimmed = rawHex.Trim().ToLowerInvariant();
        if (!trimmed.StartsWith('#'))
        {
            trimmed = "#" + trimmed;
        }

        if (trimmed.Length == 4)
        {
            trimmed = $"#{trimmed[1]}{trimmed[1]}{trimmed[2]}{trimmed[2]}{trimmed[3]}{trimmed[3]}";
        }

        if (trimmed.Length != 7)
        {
            return null;
        }

        for (var i = 1; i < 7; i++)
        {
            var ch = trimmed[i];
            var isHex = ch is (>= '0' and <= '9') or (>= 'a' and <= 'f');
            if (!isHex)
            {
                return null;
            }
        }

        return trimmed;
    }

    public static string? ValidateProvisionRequest(ProvisionCenterRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
        {
            return "Vui lòng nhập tên Trung tâm / Cơ sở.";
        }

        var normalizedCode = NormalizeCenterCode(req.Code);
        if (normalizedCode.Length < 2 || normalizedCode.Length > 40)
        {
            return "Mã định danh Trung tâm phải từ 2 đến 40 ký tự (chữ không dấu, số, dấu gạch ngang).";
        }

        if (req.CreateManagerAccount)
        {
            if (string.IsNullOrWhiteSpace(req.ManagerFullName))
            {
                return "Vui lòng nhập họ tên Quản lý của Trung tâm mới.";
            }

            if (string.IsNullOrWhiteSpace(req.ManagerEmail) || !req.ManagerEmail.Contains('@'))
            {
                return "Vui lòng nhập Email hợp lệ cho tài khoản Quản lý.";
            }

            if (!string.IsNullOrWhiteSpace(req.ManagerPassword) && req.ManagerPassword.Trim().Length < 6)
            {
                return "Mật khẩu khởi tạo của Quản lý phải có ít nhất 6 ký tự.";
            }
        }

        return null;
    }

    public static async Task<(ProvisionCenterResult? Result, string? Error)> ProvisionNewCenterAsync(
        QLStudyDbContext context,
        ProvisionCenterRequest req,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateProvisionRequest(req);
        if (validationError != null)
        {
            return (null, validationError);
        }

        var code = NormalizeCenterCode(req.Code);
        var codeExists = await context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(c => c.Code == code, cancellationToken);

        if (codeExists)
        {
            return (null, $"Mã trung tâm '{code}' đã tồn tại. Vui lòng chọn mã khác.");
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var center = new Center
        {
            Code = code,
            Name = req.Name.Trim(),
            Domain = string.IsNullOrWhiteSpace(req.Domain) ? null : req.Domain.Trim().ToLowerInvariant(),
            LogoIcon = string.IsNullOrWhiteSpace(req.LogoIcon) ? UiTemplateDefaults.LogoIcon : req.LogoIcon.Trim(),
            LogoUrl = string.IsNullOrWhiteSpace(req.LogoUrl) ? null : req.LogoUrl.Trim(),
            UiTemplate = string.IsNullOrWhiteSpace(req.UiTemplate) ? UiTemplateDefaults.Template : req.UiTemplate.Trim(),
            UiColorMode = string.IsNullOrWhiteSpace(req.UiColorMode) ? UiTemplateDefaults.ColorMode : req.UiColorMode.Trim(),
            UiAccentTheme = string.IsNullOrWhiteSpace(req.UiAccentTheme)
                ? UiTemplateDefaults.AccentTheme
                : req.UiAccentTheme.Trim(),
            UiBackgroundColor = NormalizeHexColor(req.UiBackgroundColor),
            Status = EntityStatuses.Active,
            CreatedAt = DateTime.UtcNow
        };

        context.Centers.Add(center);
        await context.SaveChangesAsync(cancellationToken);

        var semName = string.IsNullOrWhiteSpace(req.InitialSemesterName)
            ? $"Năm học {req.StartYear} - {req.StartYear + 1}"
            : req.InitialSemesterName.Trim();

        var semester = new Semester
        {
            CenterId = center.Id,
            Name = semName,
            IsActive = true
        };
        context.Semesters.Add(semester);
        await context.SaveChangesAsync(cancellationToken);

        var periods = BuildTuitionPeriods(
            center.Id,
            semester.Id,
            req.StartMonth,
            req.StartYear,
            req.MonthCount);
        context.TuitionPeriods.AddRange(periods);

        SeedDefaultCatalogsForCenter(context, center.Id);
        MathStudyCardSeedPack.QueueTemplatesForNewCenter(context, center.Id, center.Code);

        User? managerUser = null;
        if (req.CreateManagerAccount)
        {
            var hasher = new PasswordHasher<User>();
            managerUser = new User
            {
                CenterId = center.Id,
                FullName = req.ManagerFullName!.Trim(),
                Email = req.ManagerEmail!.Trim().ToLowerInvariant(),
                PhoneNumber = PhoneAndClientHelper.NormalizePhone(req.ManagerPhone),
                Role = UserRoles.Manager,
                Status = EntityStatuses.Active,
                IsSuperAdmin = false,
                MustChangePassword = req.MustChangePassword,
                TokenVersion = 1
            };

            var rawPwd = string.IsNullOrWhiteSpace(req.ManagerPassword)
                ? "QlStudy@123"
                : req.ManagerPassword.Trim();
            managerUser.PasswordHash = hasher.HashPassword(managerUser, rawPwd);
            context.Users.Add(managerUser);
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (new ProvisionCenterResult(center, semester, managerUser), null);
    }

    public static async Task<(Semester? Semester, string? Error)> CreateSemesterWithPeriodsAsync(
        QLStudyDbContext context,
        int centerId,
        CreateSemesterRequest req,
        CancellationToken cancellationToken)
    {
        var cleanName = req.Name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            return (null, "Vui lòng nhập tên Học kỳ.");
        }

        var duplicate = await context.Semesters
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(s => s.CenterId == centerId && s.Name == cleanName, cancellationToken);

        if (duplicate)
        {
            return (null, $"Học kỳ '{cleanName}' đã tồn tại trong trung tâm này.");
        }

        var existingSemesters = await context.Semesters
            .IgnoreQueryFilters()
            .Where(s => s.CenterId == centerId)
            .ToListAsync(cancellationToken);

        var shouldActivate = req.SetAsActive || existingSemesters.Count == 0;
        if (shouldActivate)
        {
            foreach (var old in existingSemesters)
            {
                old.IsActive = false;
            }
        }

        var semester = new Semester
        {
            CenterId = centerId,
            Name = cleanName,
            IsActive = shouldActivate
        };

        context.Semesters.Add(semester);
        await context.SaveChangesAsync(cancellationToken);

        var periods = BuildTuitionPeriods(
            centerId,
            semester.Id,
            req.StartMonth,
            req.StartYear,
            req.MonthCount);

        context.TuitionPeriods.AddRange(periods);
        await context.SaveChangesAsync(cancellationToken);

        return (semester, null);
    }

    public static List<TuitionPeriod> BuildTuitionPeriods(
        int centerId,
        int semesterId,
        int startMonth,
        int startYear,
        int monthCount)
    {
        var safeMonth = Math.Clamp(startMonth, 1, 12);
        var safeYear = Math.Clamp(startYear, 2020, 2100);
        var safeCount = Math.Clamp(monthCount, 1, 24);

        var list = new List<TuitionPeriod>(safeCount);
        var curMonth = safeMonth;
        var curYear = safeYear;

        for (var i = 0; i < safeCount; i++)
        {
            list.Add(new TuitionPeriod
            {
                CenterId = centerId,
                SemesterId = semesterId,
                MonthName = $"T{curMonth}/{curYear}",
                DisplayOrder = i + 1
            });

            curMonth++;
            if (curMonth > 12)
            {
                curMonth = 1;
                curYear++;
            }
        }

        return list;
    }

    private static void SeedDefaultCatalogsForCenter(QLStudyDbContext context, int centerId)
    {
        foreach (var subjectName in DefaultSubjectNames)
        {
            context.Subjects.Add(new Subject
            {
                CenterId = centerId,
                Name = subjectName
            });
        }

        var teacherDefaults = ScreenKeys.DefaultTeacherAllowed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var screenKey in ScreenKeys.All)
        {
            context.ScreenPermissions.Add(new ScreenPermission
            {
                CenterId = centerId,
                Role = UserRoles.Manager,
                ScreenKey = screenKey,
                IsAllowed = true
            });

            context.ScreenPermissions.Add(new ScreenPermission
            {
                CenterId = centerId,
                Role = UserRoles.Teacher,
                ScreenKey = screenKey,
                IsAllowed = teacherDefaults.Contains(screenKey)
            });
        }

        foreach (var (ruleName, amount) in DefaultPenaltyRules)
        {
            context.PenaltyRules.Add(new PenaltyRule
            {
                CenterId = centerId,
                Name = ruleName,
                DefaultAmount = amount,
                IsActive = true
            });
        }
    }
}
