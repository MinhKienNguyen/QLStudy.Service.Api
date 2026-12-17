using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.API.Controllers;

public abstract class BaseApiController : ControllerBase
{
    private const string CachedUserItemKey = "__qlstudy_current_user";
    protected readonly QLStudyDbContext Context;

    protected BaseApiController(QLStudyDbContext context)
    {
        Context = context;
    }

    protected ICurrentTenant CurrentTenant =>
        HttpContext.RequestServices.GetRequiredService<ICurrentTenant>();

    protected ObjectResult ForbiddenMessage(string message) =>
        StatusCode(StatusCodes.Status403Forbidden, new { message });

    protected async Task<User?> GetCurrentUserAsync()
    {
        if (HttpContext.Items.TryGetValue(CachedUserItemKey, out var cached) && cached is User cachedUser)
        {
            return cachedUser;
        }

        if (HttpContext.User.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var idClaim = HttpContext.User.FindFirst(ClaimTypes.NameIdentifier)
            ?? HttpContext.User.FindFirst("sub");

        if (idClaim == null || !int.TryParse(idClaim.Value, out var userId))
        {
            return null;
        }

        var user = await Context.Users
            .Include(u => u.UserSubjects)
            .Include(u => u.Student)
            .Include(u => u.AssociatedStudents)
            .FirstOrDefaultAsync(u => u.Id == userId && u.Status == EntityStatuses.Active);

        if (user != null)
        {
            HttpContext.Items[CachedUserItemKey] = user;
        }

        return user;
    }

    protected static HashSet<int> GetTeacherSubjectIds(User user) =>
        user.UserSubjects.Select(us => us.SubjectId).ToHashSet();

    protected static bool IsStaffUser(User user) =>
        user.Role is UserRoles.Manager or UserRoles.Teacher;

    protected static bool CanTeacherAccessClass(User teacher, Class targetClass, IReadOnlySet<int> subjectIds)
    {
        if (targetClass.TeacherId.HasValue)
        {
            return targetClass.TeacherId.Value == teacher.Id;
        }

        return targetClass.SubjectId.HasValue && subjectIds.Contains(targetClass.SubjectId.Value);
    }

    protected async Task<bool> CanStaffAccessClassAsync(User user, int classId)
    {
        if (user.Role == UserRoles.Manager)
        {
            return await Context.Classes.AnyAsync(c => c.Id == classId);
        }

        if (user.Role != UserRoles.Teacher)
        {
            return false;
        }

        var targetClass = await Context.Classes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == classId);

        if (targetClass == null)
        {
            return false;
        }

        var subjectIds = GetTeacherSubjectIds(user);
        return CanTeacherAccessClass(user, targetClass, subjectIds);
    }

    protected static bool CanStudentOrParentAccessStudent(User user, int studentId)
    {
        if (user.Role == UserRoles.Student)
        {
            return user.StudentId == studentId || user.AssociatedStudents.Any(s => s.Id == studentId);
        }

        if (user.Role == UserRoles.Parent)
        {
            return user.AssociatedStudents.Any(s => s.Id == studentId);
        }

        return false;
    }

    protected IQueryable<Class> ScopeClassesForTeacher(IQueryable<Class> query, User teacher)
    {
        var subjectIds = GetTeacherSubjectIds(teacher).ToList();
        return query.Where(c =>
            c.TeacherId == teacher.Id
            || (c.TeacherId == null && c.SubjectId != null && subjectIds.Contains(c.SubjectId.Value)));
    }
}
