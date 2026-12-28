using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;

namespace QLStudy.Infrastructure.Data;

public static class DbInitializer
{
    private const decimal DefaultTuitionFeeThousands = 1200m;

    public static void Initialize(QLStudyDbContext context)
    {
        SeedSubjects(context);
        SeedDefaultManager(context);
        SeedDefaultSystemAdmin(context);
        SeedScreenPermissions(context);
        SeedPenaltyRules(context);
        BackfillClassSubjectsAndTuition(context);
        MathStudyCardSeedPack.SeedForAllCentersIfMissing(context);
    }

    private static void SeedSubjects(QLStudyDbContext context)
    {
        string[] defaultSubjectNames = ["Toán", "Văn", "Anh", "Lý", "Hóa", "KHTN"];
        var existingNames = context.Subjects
            .Select(s => s.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = false;
        foreach (var name in defaultSubjectNames)
        {
            if (!existingNames.Contains(name))
            {
                context.Subjects.Add(new Subject { Name = name });
                added = true;
            }
        }

        if (added)
        {
            context.SaveChanges();
        }
    }

    private static void SeedDefaultManager(QLStudyDbContext context)
    {
        const string adminEmail = "admin@qlstudy.com";
        if (context.Users.Any(u => u.Email == adminEmail))
        {
            return;
        }

        var adminUser = new User
        {
            FullName = "Quản lý Trung tâm",
            Email = adminEmail,
            PhoneNumber = "0123456789",
            Role = UserRoles.Manager,
            Status = EntityStatuses.Active,
            IsSuperAdmin = false
        };

        var passwordHasher = new PasswordHasher<User>();
        adminUser.PasswordHash = passwordHasher.HashPassword(adminUser, "admin");

        context.Users.Add(adminUser);
        context.SaveChanges();
    }

    private static void SeedDefaultSystemAdmin(QLStudyDbContext context)
    {
        const string itAdminEmail = "itadmin@qlstudy.com";
        if (context.Users.Any(u => u.Email == itAdminEmail || u.Role == UserRoles.SystemAdmin))
        {
            return;
        }

        var itAdminUser = new User
        {
            CenterId = 1,
            FullName = "Quản trị Hệ thống (IT Admin)",
            Email = itAdminEmail,
            PhoneNumber = "0900000001",
            Role = UserRoles.SystemAdmin,
            Status = EntityStatuses.Active,
            IsSuperAdmin = true,
            MustChangePassword = false,
            TokenVersion = 1
        };

        var passwordHasher = new PasswordHasher<User>();
        itAdminUser.PasswordHash = passwordHasher.HashPassword(itAdminUser, "ItAdmin@123");

        context.Users.Add(itAdminUser);
        context.SaveChanges();
    }

    private static void SeedScreenPermissions(QLStudyDbContext context)
    {
        var centerIds = context.Centers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(c => c.Id)
            .ToList();

        if (centerIds.Count == 0)
        {
            centerIds.Add(1);
        }

        var existingKeys = context.ScreenPermissions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(p => new { p.CenterId, p.Role, p.ScreenKey })
            .ToList()
            .Select(p => $"{p.CenterId}:{p.Role}:{p.ScreenKey}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var teacherDefaults = ScreenKeys.DefaultTeacherAllowed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = false;

        foreach (var centerId in centerIds)
        {
            foreach (var screenKey in ScreenKeys.All)
            {
                if (!existingKeys.Contains($"{centerId}:{UserRoles.Manager}:{screenKey}"))
                {
                    context.ScreenPermissions.Add(new ScreenPermission
                    {
                        CenterId = centerId,
                        Role = UserRoles.Manager,
                        ScreenKey = screenKey,
                        IsAllowed = true
                    });
                    added = true;
                }

                if (!existingKeys.Contains($"{centerId}:{UserRoles.Teacher}:{screenKey}"))
                {
                    context.ScreenPermissions.Add(new ScreenPermission
                    {
                        CenterId = centerId,
                        Role = UserRoles.Teacher,
                        ScreenKey = screenKey,
                        IsAllowed = teacherDefaults.Contains(screenKey)
                    });
                    added = true;
                }
            }
        }

        if (added)
        {
            context.SaveChanges();
        }
    }

    private static void SeedPenaltyRules(QLStudyDbContext context)
    {
        (string Name, decimal Amount)[] defaultRules =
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

        var existingNames = context.PenaltyRules
            .Select(r => r.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = false;
        foreach (var (name, amount) in defaultRules)
        {
            if (!existingNames.Contains(name))
            {
                context.PenaltyRules.Add(new PenaltyRule
                {
                    Name = name,
                    DefaultAmount = amount,
                    IsActive = true
                });
                added = true;
            }
        }

        if (added)
        {
            context.SaveChanges();
        }
    }

    private static void BackfillClassSubjectsAndTuition(QLStudyDbContext context)
    {
        var classesToUpdate = context.Classes
            .Where(c => c.SubjectId == null || c.TuitionFee == 0)
            .ToList();

        if (classesToUpdate.Count == 0)
        {
            return;
        }

        var subjectByName = context.Subjects
            .ToList()
            .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

        var classIdsMissingFee = classesToUpdate
            .Where(c => c.TuitionFee == 0)
            .Select(c => c.Id)
            .ToList();

        var paymentsByClass = classIdsMissingFee.Count == 0
            ? new Dictionary<int, List<decimal>>()
            : context.TuitionPayments
                .Where(p => classIdsMissingFee.Contains(p.ClassId) && p.AmountPaid > 0)
                .Select(p => new { p.ClassId, p.AmountPaid })
                .ToList()
                .GroupBy(p => p.ClassId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.AmountPaid).ToList());

        var anyChanged = false;
        foreach (var cls in classesToUpdate)
        {
            if (cls.SubjectId == null)
            {
                var matchedName = InferSubjectName(cls.Name);
                if (matchedName != null && subjectByName.TryGetValue(matchedName, out var subjectId))
                {
                    cls.SubjectId = subjectId;
                    anyChanged = true;
                }
            }

            if (cls.TuitionFee == 0)
            {
                cls.TuitionFee = ResolveDefaultClassFee(cls.Id, paymentsByClass);
                anyChanged = true;
            }
        }

        if (anyChanged)
        {
            context.SaveChanges();
        }
    }

    private static string? InferSubjectName(string className)
    {
        var lower = className.ToLowerInvariant();
        return lower switch
        {
            _ when lower.Contains("toán") => "Toán",
            _ when lower.Contains("văn") => "Văn",
            _ when lower.Contains("anh") || lower.Contains("english") => "Anh",
            _ when lower.Contains("lý") => "Lý",
            _ when lower.Contains("hóa") => "Hóa",
            _ when lower.Contains("khtn") => "KHTN",
            _ => null
        };
    }

    private static decimal ResolveDefaultClassFee(
        int classId,
        IReadOnlyDictionary<int, List<decimal>> paymentsByClass)
    {
        if (!paymentsByClass.TryGetValue(classId, out var amounts) || amounts.Count == 0)
        {
            return DefaultTuitionFeeThousands;
        }

        return amounts
            .GroupBy(x => x)
            .OrderByDescending(g => g.Count())
            .First()
            .Key;
    }
}
