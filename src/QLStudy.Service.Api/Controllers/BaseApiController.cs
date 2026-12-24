using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QLStudy.Application.Common.Caching;
using QLStudy.Application.Common.Tenancy;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;
using QLStudy.Service.Api.Authentication;

namespace QLStudy.API.Controllers;

public abstract class BaseApiController : ControllerBase
{
    private const string MappedUserItemKey = "__qlstudy_mapped_user";
    protected readonly QLStudyDbContext Context;

    protected BaseApiController(QLStudyDbContext context)
    {
        Context = context;
    }

    protected ICurrentTenant CurrentTenant =>
        HttpContext.RequestServices.GetRequiredService<ICurrentTenant>();

    protected ObjectResult ForbiddenMessage(string message) =>
        StatusCode(StatusCodes.Status403Forbidden, new { message });

    protected AuthenticatedUserContext? GetCurrentUserContext()
    {
        if (HttpContext.Items.TryGetValue(
                QlStudyJwtAuthenticationHandler.CachedUserContextItemKey,
                out var raw)
            && raw is AuthenticatedUserContext userCtx)
        {
            return userCtx;
        }

        return null;
    }

    protected string? GetCurrentSessionKey()
    {
        if (HttpContext.Items.TryGetValue(
                QlStudyJwtAuthenticationHandler.CurrentSessionKeyItemKey,
                out var raw)
            && raw is string sessionKey)
        {
            return sessionKey;
        }

        return null;
    }

    protected Task<User?> GetCurrentUserAsync()
    {
        if (HttpContext.Items.TryGetValue(MappedUserItemKey, out var cached) && cached is User mappedUser)
        {
            return Task.FromResult<User?>(mappedUser);
        }

        var ctx = GetCurrentUserContext();
        if (ctx == null)
        {
            return Task.FromResult<User?>(null);
        }

        var user = new User
        {
            Id = ctx.Id,
            CenterId = ctx.CenterId,
            FullName = ctx.FullName,
            Email = ctx.Email,
            PhoneNumber = ctx.PhoneNumber,
            Role = ctx.Role,
            Status = ctx.Status,
            TokenVersion = ctx.TokenVersion,
            StudentId = ctx.StudentId,
            UserSubjects = ctx.SubjectIds
                .Select(subjectId => new UserSubject { UserId = ctx.Id, SubjectId = subjectId })
                .ToList(),
            AssociatedStudents = ctx.AssociatedStudents
                .Select(s => new Student { Id = s.Id, CenterId = ctx.CenterId, Name = s.Name })
                .ToList()
        };

        HttpContext.Items[MappedUserItemKey] = user;
        return Task.FromResult<User?>(user);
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

    protected async Task<bool> CanStaffAccessClassAsync(
        User user,
        int classId,
        CancellationToken cancellationToken = default)
    {
        if (user.Role == UserRoles.Manager)
        {
            return await Context.Classes.AsNoTracking().AnyAsync(c => c.Id == classId, cancellationToken);
        }

        if (user.Role != UserRoles.Teacher)
        {
            return false;
        }

        var targetClass = await Context.Classes
            .AsNoTracking()
            .Where(c => c.Id == classId)
            .Select(c => new { c.TeacherId, c.SubjectId })
            .FirstOrDefaultAsync(cancellationToken);

        if (targetClass == null)
        {
            return false;
        }

        if (targetClass.TeacherId.HasValue)
        {
            return targetClass.TeacherId.Value == user.Id;
        }

        var subjectIds = GetTeacherSubjectIds(user);
        return targetClass.SubjectId.HasValue && subjectIds.Contains(targetClass.SubjectId.Value);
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
