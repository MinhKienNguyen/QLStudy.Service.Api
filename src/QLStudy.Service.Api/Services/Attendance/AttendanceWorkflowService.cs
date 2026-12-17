using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Attendances;

public static class AttendanceWorkflowService
{
    private const string NormalSessionStatus = "Normal";
    private const string DefaultPenaltyNote = "Ghi nhận từ điểm danh";

    private sealed record SaveBatchContext(
        QLStudyDbContext DbContext,
        int ClassId,
        DateTime ParsedDate,
        IReadOnlyDictionary<int, PenaltyRule> ActiveRules,
        IDictionary<int, StudentPenalty> ExistingPenalties);

    private sealed record BulkApplyContext(
        QLStudyDbContext DbContext,
        DateTime ParsedDate,
        string Status,
        string CleanNote,
        ClassRosterContext RosterCtx,
        IDictionary<(int ClassId, int StudentId), Attendance> ExistingLookup);

    public static async Task<DailyAttendanceOverviewResponse> BuildDailyOverviewAsync(
        QLStudyDbContext context,
        IQueryable<Class> scopedClassesQuery,
        int semesterId,
        DateTime parsedDate,
        CancellationToken cancellationToken = default)
    {
        var targetDateOnly = DateOnly.FromDateTime(parsedDate);
        var (dayCode, dayLabel) = AttendanceRosterResolver.ResolveDayCodeAndLabel(targetDateOnly.DayOfWeek);

        var classes = await scopedClassesQuery
            .AsNoTracking()
            .Include(c => c.Teacher)
            .Include(c => c.Schedules)
            .Where(c => c.SemesterId == semesterId)
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var classIds = classes.Select(c => c.Id).ToList();
        var rosterCtx = await AttendanceRosterResolver.LoadRosterContextAsync(
            context,
            classIds,
            parsedDate,
            cancellationToken);

        var nextDate = parsedDate.AddDays(1);
        var dayAttendances = classIds.Count == 0
            ? []
            : await context.Attendances
                .AsNoTracking()
                .Where(a => classIds.Contains(a.ClassId) && a.Date >= parsedDate && a.Date < nextDate)
                .ToListAsync(cancellationToken);

        var attendanceByClass = dayAttendances
            .GroupBy(a => a.ClassId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var summaries = classes
            .Select(cls => BuildClassDailySummary(cls, targetDateOnly, dayCode, rosterCtx, attendanceByClass))
            .OrderByDescending(s => s.IsScheduledOnDate)
            .ThenBy(s => AttendanceRosterResolver.GetEarliestSlotMinutes(s.TimeSlots))
            .ThenBy(s => s.ClassName)
            .ToList();

        var scheduledSessions = summaries.Where(s => s.IsScheduledOnDate).ToList();
        var completedScheduled = scheduledSessions.Count(s => s.IsCompleted);

        return new DailyAttendanceOverviewResponse
        {
            Date = parsedDate.ToString(AuthConstants.IsoDateFormat),
            DayCode = dayCode,
            DayLabel = dayLabel,
            ScheduledCount = scheduledSessions.Count,
            CompletedScheduledCount = completedScheduled,
            PendingScheduledCount = scheduledSessions.Count - completedScheduled,
            Sessions = summaries
        };
    }

    public static async Task<List<AttendanceItemResponse>> GetClassAttendanceAsync(
        QLStudyDbContext context,
        int classId,
        DateTime parsedDate,
        CancellationToken cancellationToken = default)
    {
        var nextDate = parsedDate.AddDays(1);
        var savedRecords = await context.Attendances
            .AsNoTracking()
            .Include(a => a.Student)
            .Where(a => a.ClassId == classId && a.Date >= parsedDate && a.Date < nextDate)
            .ToListAsync(cancellationToken);

        var dayPenalties = await context.StudentPenalties
            .AsNoTracking()
            .Include(p => p.PenaltyRule)
            .Where(p => p.ClassId == classId && p.Date >= parsedDate && p.Date < nextDate)
            .OrderByDescending(p => p.Id)
            .ToListAsync(cancellationToken);

        var penaltyMap = dayPenalties
            .GroupBy(p => p.StudentId)
            .ToDictionary(g => g.Key, g => g.First());

        if (savedRecords.Count > 0)
        {
            return savedRecords
                .Select(r => MapSavedAttendanceItem(r, penaltyMap))
                .OrderBy(r => r.StudentName)
                .ToList();
        }

        var rosterCtx = await AttendanceRosterResolver.LoadRosterContextAsync(
            context,
            [classId],
            parsedDate,
            cancellationToken);

        var activeStudents = AttendanceRosterResolver.ResolveActiveStudentsForClass(classId, rosterCtx);

        return activeStudents
            .Select(s => MapDefaultAttendanceItem(s, penaltyMap))
            .OrderBy(s => s.StudentName)
            .ToList();
    }

    public static async Task<SaveAttendanceResult> SaveClassAttendanceAsync(
        QLStudyDbContext context,
        int classId,
        DateTime parsedDate,
        IReadOnlyList<SaveAttendanceItemRequest> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count > 0)
        {
            var requestedIds = items.Select(d => d.StudentId).Distinct().ToList();
            var enrolledCount = await context.StudentClasses
                .Where(sc => sc.ClassId == classId && requestedIds.Contains(sc.StudentId))
                .Select(sc => sc.StudentId)
                .Distinct()
                .CountAsync(cancellationToken);

            if (enrolledCount != requestedIds.Count)
            {
                return new SaveAttendanceResult(
                    false,
                    "Danh sách điểm danh có học sinh không thuộc lớp này.",
                    0,
                    0);
            }
        }

        var batchCtx = await LoadSaveBatchContextAsync(context, classId, parsedDate, cancellationToken);
        var nextDate = parsedDate.AddDays(1);
        var existingRecords = await context.Attendances
            .Where(a => a.ClassId == classId && a.Date >= parsedDate && a.Date < nextDate)
            .ToListAsync(cancellationToken);

        var existingMap = existingRecords
            .GroupBy(r => r.StudentId)
            .ToDictionary(g => g.Key, g => g.First());

        var syncedPenalties = 0;
        foreach (var item in items)
        {
            UpsertAttendanceRecord(batchCtx, item, existingMap);
            syncedPenalties += SyncDayPenaltyForStudent(batchCtx, item);
        }

        await context.SaveChangesAsync(cancellationToken);

        return new SaveAttendanceResult(
            true,
            "Lưu điểm danh thành công!",
            items.Count,
            syncedPenalties);
    }

    public static async Task<SaveAttendanceResult> QuickCompleteClassAsync(
        QLStudyDbContext context,
        int classId,
        DateTime parsedDate,
        CancellationToken cancellationToken = default)
    {
        var rosterCtx = await AttendanceRosterResolver.LoadRosterContextAsync(
            context,
            [classId],
            parsedDate,
            cancellationToken);

        var activeStudents = AttendanceRosterResolver.ResolveActiveStudentsForClass(classId, rosterCtx);
        var items = activeStudents
            .Select(s => new SaveAttendanceItemRequest
            {
                StudentId = s.Id,
                Status = AttendanceStatuses.Present,
                Note = string.Empty
            })
            .ToList();

        return await SaveClassAttendanceAsync(context, classId, parsedDate, items, cancellationToken);
    }

    public static async Task<BulkSessionStatusResult> ApplyBulkSessionStatusAsync(
        QLStudyDbContext context,
        BulkSessionStatusRequest request,
        DateTime parsedDate,
        CancellationToken cancellationToken = default)
    {
        var isAllowedStatus = request.Status is AttendanceStatuses.Holiday or AttendanceStatuses.ClassOff;
        if (!isAllowedStatus)
        {
            return new BulkSessionStatusResult(
                false,
                "Trạng thái hàng loạt chỉ áp dụng cho Nghỉ lễ hoặc Nghỉ học.",
                0,
                0);
        }

        var targetDateOnly = DateOnly.FromDateTime(parsedDate);
        var (dayCode, _) = AttendanceRosterResolver.ResolveDayCodeAndLabel(targetDateOnly.DayOfWeek);

        var classes = await context.Classes
            .Include(c => c.Schedules)
            .Where(c => c.SemesterId == request.SemesterId)
            .ToListAsync(cancellationToken);

        var targetClasses = request.OnlyScheduledClasses
            ? classes.Where(c => AttendanceRosterResolver.IsClassScheduledOnDate(c, targetDateOnly, dayCode)).ToList()
            : classes;

        if (targetClasses.Count == 0)
        {
            return new BulkSessionStatusResult(
                false,
                "Không có lớp học nào khớp lịch trong ngày đã chọn để cập nhật hàng loạt.",
                0,
                0);
        }

        var targetIds = targetClasses.Select(c => c.Id).ToList();
        var rosterCtx = await AttendanceRosterResolver.LoadRosterContextAsync(
            context,
            targetIds,
            parsedDate,
            cancellationToken);

        var nextDate = parsedDate.AddDays(1);
        var existingRecords = await context.Attendances
            .Where(a => targetIds.Contains(a.ClassId) && a.Date >= parsedDate && a.Date < nextDate)
            .ToListAsync(cancellationToken);

        var bulkCtx = new BulkApplyContext(
            context,
            parsedDate,
            request.Status,
            request.Note?.Trim() ?? string.Empty,
            rosterCtx,
            existingRecords
                .GroupBy(r => (r.ClassId, r.StudentId))
                .ToDictionary(g => g.Key, g => g.First()));

        var updatedClasses = 0;
        var updatedRecords = 0;

        foreach (var cls in targetClasses)
        {
            var count = ApplyStatusToSingleClass(cls.Id, bulkCtx);
            if (count > 0)
            {
                updatedClasses++;
                updatedRecords += count;
            }
        }

        await context.SaveChangesAsync(cancellationToken);

        var statusLabel = request.Status == AttendanceStatuses.Holiday ? "Nghỉ lễ" : "Nghỉ học";
        return new BulkSessionStatusResult(
            true,
            $"Đã cập nhật trạng thái {statusLabel} cho {updatedClasses} lớp ({updatedRecords} lượt học sinh).",
            updatedClasses,
            updatedRecords);
    }

    public static string ResolveDayStatus(IEnumerable<string> statuses)
    {
        var list = statuses.ToList();
        if (list.Count == 0)
        {
            return EntityStatuses.Pending;
        }

        if (list.All(s => s == AttendanceStatuses.Holiday))
        {
            return AttendanceStatuses.Holiday;
        }

        if (list.All(s => s == AttendanceStatuses.ClassOff))
        {
            return AttendanceStatuses.ClassOff;
        }

        return NormalSessionStatus;
    }

    private static async Task<SaveBatchContext> LoadSaveBatchContextAsync(
        QLStudyDbContext context,
        int classId,
        DateTime parsedDate,
        CancellationToken cancellationToken)
    {
        var nextDate = parsedDate.AddDays(1);
        var activeRules = await context.PenaltyRules
            .Where(r => r.IsActive)
            .ToDictionaryAsync(r => r.Id, cancellationToken);

        var existingPenalties = await context.StudentPenalties
            .Where(p => p.ClassId == classId && p.Date >= parsedDate && p.Date < nextDate)
            .OrderByDescending(p => p.Id)
            .ToListAsync(cancellationToken);

        var penaltyMap = existingPenalties
            .GroupBy(p => p.StudentId)
            .ToDictionary(g => g.Key, g => g.First());

        return new SaveBatchContext(context, classId, parsedDate, activeRules, penaltyMap);
    }

    private static int ApplyStatusToSingleClass(int classId, BulkApplyContext ctx)
    {
        var students = AttendanceRosterResolver.ResolveActiveStudentsForClass(classId, ctx.RosterCtx);
        var studentIds = students.Select(s => s.Id).ToHashSet();

        foreach (var key in ctx.ExistingLookup.Keys.Where(k => k.ClassId == classId))
        {
            studentIds.Add(key.StudentId);
        }

        foreach (var studentId in studentIds)
        {
            if (ctx.ExistingLookup.TryGetValue((classId, studentId), out var existing))
            {
                existing.Status = ctx.Status;
                existing.Note = ctx.CleanNote;
            }
            else
            {
                ctx.DbContext.Attendances.Add(new Attendance
                {
                    ClassId = classId,
                    StudentId = studentId,
                    Date = ctx.ParsedDate,
                    Status = ctx.Status,
                    Note = ctx.CleanNote
                });
            }
        }

        return studentIds.Count;
    }

    private static void UpsertAttendanceRecord(
        SaveBatchContext batchCtx,
        SaveAttendanceItemRequest item,
        IDictionary<int, Attendance> existingMap)
    {
        var cleanNote = item.Note?.Trim() ?? string.Empty;
        if (existingMap.TryGetValue(item.StudentId, out var record))
        {
            record.Status = item.Status;
            record.Note = cleanNote;
            return;
        }

        batchCtx.DbContext.Attendances.Add(new Attendance
        {
            ClassId = batchCtx.ClassId,
            StudentId = item.StudentId,
            Date = batchCtx.ParsedDate,
            Status = item.Status,
            Note = cleanNote
        });
    }

    private static int SyncDayPenaltyForStudent(SaveBatchContext batchCtx, SaveAttendanceItemRequest item)
    {
        if (item.RemoveDayPenalty && !item.PenaltyRuleId.HasValue)
        {
            if (batchCtx.ExistingPenalties.TryGetValue(item.StudentId, out var toDelete))
            {
                batchCtx.DbContext.StudentPenalties.Remove(toDelete);
                batchCtx.ExistingPenalties.Remove(item.StudentId);
                return 1;
            }

            return 0;
        }

        if (!item.PenaltyRuleId.HasValue ||
            !batchCtx.ActiveRules.TryGetValue(item.PenaltyRuleId.Value, out var rule))
        {
            return 0;
        }

        var amount = item.PenaltyAmount.HasValue && item.PenaltyAmount.Value >= 0m
            ? item.PenaltyAmount.Value
            : rule.DefaultAmount;

        var cleanNote = string.IsNullOrWhiteSpace(item.Note) ? DefaultPenaltyNote : item.Note.Trim();

        if (batchCtx.ExistingPenalties.TryGetValue(item.StudentId, out var existing))
        {
            existing.PenaltyRuleId = rule.Id;
            existing.Amount = amount;
            existing.Note = cleanNote;
            return 1;
        }

        var created = new StudentPenalty
        {
            ClassId = batchCtx.ClassId,
            StudentId = item.StudentId,
            PenaltyRuleId = rule.Id,
            Date = batchCtx.ParsedDate,
            Amount = amount,
            Note = cleanNote,
            CreatedAt = DateTime.UtcNow
        };

        batchCtx.DbContext.StudentPenalties.Add(created);
        batchCtx.ExistingPenalties[item.StudentId] = created;
        return 1;
    }

    private static DailyClassSessionSummary BuildClassDailySummary(
        Class cls,
        DateOnly targetDate,
        string dayCode,
        ClassRosterContext rosterCtx,
        IReadOnlyDictionary<int, List<Attendance>> attendanceByClass)
    {
        var isScheduled = AttendanceRosterResolver.IsClassScheduledOnDate(cls, targetDate, dayCode);
        var slots = isScheduled
            ? cls.Schedules
                .Where(s => s.DayOfWeek == dayCode)
                .Select(s => s.TimeSlot)
                .Distinct()
                .OrderBy(AttendanceRosterResolver.ParseSlotStartMinutes)
                .ToList()
            : [];

        var activeStudents = AttendanceRosterResolver.ResolveActiveStudentsForClass(cls.Id, rosterCtx);
        var records = attendanceByClass.TryGetValue(cls.Id, out var saved) ? saved : [];
        var isCompleted = records.Count > 0;
        var sessionStatus = isCompleted
            ? ResolveDayStatus(records.Select(r => r.Status))
            : EntityStatuses.Pending;

        return new DailyClassSessionSummary
        {
            ClassId = cls.Id,
            ClassName = cls.Name,
            TeacherName = cls.Teacher?.FullName,
            IsScheduledOnDate = isScheduled,
            TimeSlots = slots,
            ActiveStudentCount = isCompleted
                ? Math.Max(activeStudents.Count, records.Count)
                : activeStudents.Count,
            IsCompleted = isCompleted,
            SessionStatus = sessionStatus,
            PresentCount = records.Count(r => r.Status == AttendanceStatuses.Present),
            AbsentCount = records.Count(r => r.Status == AttendanceStatuses.Absent),
            LateCount = records.Count(r => r.Status == AttendanceStatuses.Late)
        };
    }

    private static AttendanceItemResponse MapSavedAttendanceItem(
        Attendance record,
        IReadOnlyDictionary<int, StudentPenalty> penaltyMap)
    {
        penaltyMap.TryGetValue(record.StudentId, out var penalty);
        return new AttendanceItemResponse
        {
            StudentId = record.StudentId,
            StudentName = record.Student?.Name ?? "N/A",
            Status = record.Status,
            Note = record.Note,
            PenaltyId = penalty?.Id,
            PenaltyRuleId = penalty?.PenaltyRuleId,
            PenaltyRuleName = penalty?.PenaltyRule?.Name,
            PenaltyAmount = penalty?.Amount
        };
    }

    private static AttendanceItemResponse MapDefaultAttendanceItem(
        Student student,
        IReadOnlyDictionary<int, StudentPenalty> penaltyMap)
    {
        penaltyMap.TryGetValue(student.Id, out var penalty);
        return new AttendanceItemResponse
        {
            StudentId = student.Id,
            StudentName = student.Name,
            Status = AttendanceStatuses.Present,
            Note = string.Empty,
            PenaltyId = penalty?.Id,
            PenaltyRuleId = penalty?.PenaltyRuleId,
            PenaltyRuleName = penalty?.PenaltyRule?.Name,
            PenaltyAmount = penalty?.Amount
        };
    }
}
