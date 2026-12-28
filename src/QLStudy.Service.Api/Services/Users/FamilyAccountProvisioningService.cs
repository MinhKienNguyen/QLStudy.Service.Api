using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Infrastructure.Identity;

namespace QLStudy.Service.Api.Services.Users;

public static class FamilyAccountProvisioningService
{
    private const string DefaultFallbackPassword = "HocTap@123";

    public sealed class AutoProvisionRequest
    {
        public bool CreateParents { get; set; } = true;
        public bool CreateStudents { get; set; }
        public string PasswordMode { get; set; } = "Phone";
        public string? FixedPassword { get; set; }
        public int? SemesterId { get; set; }
    }

    public sealed record ProvisionedAccountSummary(
        string Role,
        string FullName,
        string LoginIdentifier,
        string InitialPassword,
        string LinkedStudents,
        string ActionType);

    private sealed class ProvisionWorkingSet
    {
        public required PasswordHasher<User> Hasher { get; init; }
        public required HashSet<string> UsedEmails { get; init; }
        public required HashSet<string> UsedPhones { get; init; }
        public required Dictionary<string, User> ExistingParentsByPhone { get; init; }
        public required HashSet<int> StudentsWithParent { get; init; }
        public required HashSet<int> StudentsWithOwnAccount { get; init; }
        public required List<ProvisionedAccountSummary> Results { get; init; }
        public int CreatedParents { get; set; }
        public int LinkedSiblings { get; set; }
        public int CreatedStudents { get; set; }
        public int SkippedNoPhone { get; set; }
    }

    public static async Task<object> ProvisionAsync(
        QLStudyDbContext context,
        int centerId,
        AutoProvisionRequest request,
        CancellationToken cancellationToken)
    {
        var studentsQuery = context.Students.AsQueryable();
        if (request.SemesterId is > 0)
        {
            var semId = request.SemesterId.Value;
            studentsQuery = studentsQuery.Where(
                s => s.StudentClasses.Any(sc => sc.Class != null && sc.Class.SemesterId == semId));
        }

        var students = await studentsQuery
            .OrderBy(s => s.Name)
            .ToListAsync(cancellationToken);

        var existingUsers = await context.Users
            .Include(u => u.AssociatedStudents)
            .ToListAsync(cancellationToken);

        var state = BuildWorkingSet(existingUsers);

        if (request.CreateParents)
        {
            ProvisionParentAccounts(context, centerId, students, request, state);
        }

        if (request.CreateStudents)
        {
            ProvisionStudentAccounts(context, centerId, students, request, state);
        }

        if (state.CreatedParents > 0 || state.LinkedSiblings > 0 || state.CreatedStudents > 0)
        {
            await context.SaveChangesAsync(cancellationToken);
        }

        return new
        {
            scannedStudents = students.Count,
            createdParents = state.CreatedParents,
            linkedExistingParents = state.LinkedSiblings,
            createdStudents = state.CreatedStudents,
            skippedMissingPhone = state.SkippedNoPhone,
            accounts = state.Results
        };
    }

    private static ProvisionWorkingSet BuildWorkingSet(List<User> existingUsers)
    {
        var usedEmails = existingUsers
            .Where(u => !string.IsNullOrWhiteSpace(u.Email))
            .Select(u => u.Email.Trim().ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var usedPhones = existingUsers
            .Select(u => PhoneAndClientHelper.NormalizePhone(u.PhoneNumber))
            .Where(p => !string.IsNullOrEmpty(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var parentsByPhone = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
        var studentsWithParent = new HashSet<int>();
        var studentsWithOwnAccount = new HashSet<int>();

        foreach (var u in existingUsers)
        {
            if (u.Role == UserRoles.Parent)
            {
                var norm = PhoneAndClientHelper.NormalizePhone(u.PhoneNumber);
                if (!string.IsNullOrEmpty(norm) && !parentsByPhone.ContainsKey(norm))
                {
                    parentsByPhone[norm] = u;
                }

                foreach (var child in u.AssociatedStudents)
                {
                    studentsWithParent.Add(child.Id);
                }
            }
            else if (u.Role == UserRoles.Student)
            {
                if (u.StudentId.HasValue)
                {
                    studentsWithOwnAccount.Add(u.StudentId.Value);
                }

                foreach (var s in u.AssociatedStudents)
                {
                    studentsWithOwnAccount.Add(s.Id);
                }
            }
        }

        return new ProvisionWorkingSet
        {
            Hasher = new PasswordHasher<User>(),
            UsedEmails = usedEmails,
            UsedPhones = usedPhones,
            ExistingParentsByPhone = parentsByPhone,
            StudentsWithParent = studentsWithParent,
            StudentsWithOwnAccount = studentsWithOwnAccount,
            Results = []
        };
    }

    private static void ProvisionParentAccounts(
        QLStudyDbContext context,
        int centerId,
        IReadOnlyList<Student> students,
        AutoProvisionRequest request,
        ProvisionWorkingSet state)
    {
        var byPhone = new Dictionary<string, List<Student>>(StringComparer.OrdinalIgnoreCase);
        foreach (var stu in students)
        {
            var norm = PhoneAndClientHelper.NormalizePhone(stu.PhoneNumber);
            if (string.IsNullOrEmpty(norm) || norm.Length < 8)
            {
                state.SkippedNoPhone++;
                continue;
            }

            if (!byPhone.TryGetValue(norm, out var group))
            {
                group = [];
                byPhone[norm] = group;
            }

            group.Add(stu);
        }

        foreach (var (phone, children) in byPhone)
        {
            if (state.ExistingParentsByPhone.TryGetValue(phone, out var existingParent))
            {
                LinkMissingSiblingsToExistingParent(existingParent, children, state);
                continue;
            }

            if (state.UsedPhones.Contains(phone))
            {
                continue;
            }

            CreateSingleParentAccount(context, centerId, phone, children, request, state);
        }
    }

    private static void LinkMissingSiblingsToExistingParent(
        User parent,
        IReadOnlyList<Student> children,
        ProvisionWorkingSet state)
    {
        var existingIds = parent.AssociatedStudents.Select(s => s.Id).ToHashSet();
        var newlyAdded = new List<string>();
        foreach (var child in children)
        {
            if (existingIds.Add(child.Id))
            {
                parent.AssociatedStudents.Add(child);
                state.StudentsWithParent.Add(child.Id);
                newlyAdded.Add(child.Name);
            }
        }

        if (newlyAdded.Count > 0)
        {
            parent.StudentId ??= children[0].Id;
            state.LinkedSiblings += newlyAdded.Count;
            state.Results.Add(new ProvisionedAccountSummary(
                UserRoles.Parent,
                parent.FullName,
                !string.IsNullOrEmpty(parent.PhoneNumber) ? parent.PhoneNumber : parent.Email,
                "(Giữ mật khẩu cũ)",
                string.Join(", ", newlyAdded),
                "Gắn thêm con vào TK Phụ huynh có sẵn"));
        }
    }

    private static void CreateSingleParentAccount(
        QLStudyDbContext context,
        int centerId,
        string phone,
        IReadOnlyList<Student> children,
        AutoProvisionRequest request,
        ProvisionWorkingSet state)
    {
        var email = ReserveUniqueEmail($"ph.{phone}@c{centerId}.qlstudy.local", state.UsedEmails);
        state.UsedPhones.Add(phone);

        var namesLabel = string.Join(", ", children.Select(c => c.Name));
        var parentName = children.Count == 1
            ? $"Phụ huynh HS {children[0].Name}"
            : $"Phụ huynh ({namesLabel})";

        var rawPass = ResolveInitialPassword(request, phone);
        var user = new User
        {
            CenterId = centerId,
            FullName = parentName,
            Email = email,
            PhoneNumber = phone,
            Role = UserRoles.Parent,
            Status = EntityStatuses.Active,
            MustChangePassword = true,
            TokenVersion = 1,
            StudentId = children[0].Id
        };

        foreach (var child in children)
        {
            user.AssociatedStudents.Add(child);
            state.StudentsWithParent.Add(child.Id);
        }

        user.PasswordHash = state.Hasher.HashPassword(user, rawPass);
        context.Users.Add(user);
        state.ExistingParentsByPhone[phone] = user;
        state.CreatedParents++;

        state.Results.Add(new ProvisionedAccountSummary(
            UserRoles.Parent,
            parentName,
            phone,
            rawPass,
            namesLabel,
            "Tạo mới TK Phụ huynh (Đăng nhập bằng SĐT)"));
    }

    private static void ProvisionStudentAccounts(
        QLStudyDbContext context,
        int centerId,
        IReadOnlyList<Student> students,
        AutoProvisionRequest request,
        ProvisionWorkingSet state)
    {
        foreach (var stu in students)
        {
            if (state.StudentsWithOwnAccount.Contains(stu.Id))
            {
                continue;
            }

            var normPhone = PhoneAndClientHelper.NormalizePhone(stu.PhoneNumber);
            var canAssignPhone = !string.IsNullOrEmpty(normPhone)
                && normPhone.Length >= 8
                && !state.UsedPhones.Contains(normPhone);

            var candidateEmail = !string.IsNullOrWhiteSpace(stu.Email) && stu.Email.Contains('@')
                ? stu.Email.Trim().ToLowerInvariant()
                : $"hs{stu.Id}@c{centerId}.qlstudy.local";

            var email = ReserveUniqueEmail(candidateEmail, state.UsedEmails);
            var assignedPhone = canAssignPhone ? normPhone : string.Empty;
            if (canAssignPhone)
            {
                state.UsedPhones.Add(normPhone);
            }

            var rawPass = ResolveInitialPassword(request, normPhone);
            var user = new User
            {
                CenterId = centerId,
                FullName = stu.Name,
                Email = email,
                PhoneNumber = assignedPhone,
                Role = UserRoles.Student,
                Status = EntityStatuses.Active,
                MustChangePassword = true,
                TokenVersion = 1,
                StudentId = stu.Id
            };
            user.AssociatedStudents.Add(stu);
            user.PasswordHash = state.Hasher.HashPassword(user, rawPass);

            context.Users.Add(user);
            state.StudentsWithOwnAccount.Add(stu.Id);
            state.CreatedStudents++;

            var loginId = !string.IsNullOrEmpty(assignedPhone) ? assignedPhone : email;
            state.Results.Add(new ProvisionedAccountSummary(
                UserRoles.Student,
                stu.Name,
                loginId,
                rawPass,
                stu.Name,
                "Tạo mới TK Học sinh"));
        }
    }

    private static string ResolveInitialPassword(AutoProvisionRequest request, string normalizedPhone)
    {
        if (string.Equals(request.PasswordMode, "Fixed", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(request.FixedPassword)
            && request.FixedPassword.Trim().Length >= AuthConstants.MinPasswordLength)
        {
            return request.FixedPassword.Trim();
        }

        if (!string.IsNullOrEmpty(normalizedPhone) && normalizedPhone.Length >= AuthConstants.MinPasswordLength)
        {
            return normalizedPhone;
        }

        return DefaultFallbackPassword;
    }

    private static string ReserveUniqueEmail(string preferred, HashSet<string> usedEmails)
    {
        var clean = preferred.Trim().ToLowerInvariant();
        if (usedEmails.Add(clean))
        {
            return clean;
        }

        var atIdx = clean.IndexOf('@');
        var prefix = atIdx > 0 ? clean[..atIdx] : clean;
        var domain = atIdx > 0 ? clean[atIdx..] : "@qlstudy.local";

        var suffix = 2;
        while (true)
        {
            var candidate = $"{prefix}.{suffix}{domain}";
            if (usedEmails.Add(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }
}
