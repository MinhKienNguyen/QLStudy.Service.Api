using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Classes;

public static class ScheduleConflictService
{
    private sealed record ParsedSlot(
        int ClassId,
        string ClassName,
        int? TeacherId,
        DateOnly? StartDate,
        DateOnly? EndDate,
        string DayOfWeek,
        string TimeSlot,
        TimeOnly Start,
        TimeOnly End,
        string? Room);

    public static async Task<string?> ValidateClassScheduleSaveAsync(
        QLStudyDbContext context,
        Class targetClass,
        IReadOnlyList<ClassSchedule> newSchedules,
        CancellationToken cancellationToken = default)
    {
        if (targetClass.TeacherId == null)
        {
            return "Lớp chưa được gán giáo viên phụ trách.";
        }

        var candidateSlots = new List<(string Day, TimeOnly Start, TimeOnly End, string? Room, string RawSlot)>();
        foreach (var item in newSchedules)
        {
            if (!TryParseTimeSlot(item.TimeSlot, out var start, out var end))
            {
                return "Giờ học phải có định dạng HH:mm-HH:mm.";
            }

            if (start >= end)
            {
                return "Giờ kết thúc phải lớn hơn giờ bắt đầu.";
            }

            var day = item.DayOfWeek.Trim();
            if (candidateSlots.Any(x => x.Day == day && RangesOverlap(x.Start, x.End, start, end)))
            {
                return $"Các ca học của cùng lớp bị trùng giờ vào {day}.";
            }

            var cleanRoom = NormalizeRoom(item.Room);
            candidateSlots.Add((day, start, end, cleanRoom, item.TimeSlot.Trim()));
        }

        var siblingClasses = await context.Classes
            .AsNoTracking()
            .Include(c => c.Schedules)
            .Where(c => c.SemesterId == targetClass.SemesterId && c.Id != targetClass.Id)
            .ToListAsync(cancellationToken);

        foreach (var other in siblingClasses)
        {
            if (!DateRangesOverlap(targetClass.StartDate, targetClass.EndDate, other.StartDate, other.EndDate))
            {
                continue;
            }

            var crossErr = FindCrossClassConflict(targetClass, candidateSlots, other);
            if (crossErr != null)
            {
                return crossErr;
            }
        }

        return null;
    }

    public static async Task<object> ScanSemesterConflictsAsync(
        QLStudyDbContext context,
        int semesterId,
        CancellationToken cancellationToken = default)
    {
        var classes = await context.Classes
            .AsNoTracking()
            .Include(c => c.Schedules)
            .Where(c => c.SemesterId == semesterId)
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var teacherIds = classes
            .Where(c => c.TeacherId.HasValue)
            .Select(c => c.TeacherId!.Value)
            .Distinct()
            .ToList();

        var teacherNames = teacherIds.Count == 0
            ? new Dictionary<int, string>()
            : await context.Users
                .AsNoTracking()
                .Where(u => teacherIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName })
                .ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);

        var allSlots = ExtractParsedSlots(classes);
        var roomConflicts = FindAllRoomConflicts(allSlots);
        var teacherConflicts = FindAllTeacherConflicts(allSlots, teacherNames);
        var studentConflicts = await FindAllStudentConflictsAsync(context, classes, allSlots, cancellationToken);

        return new
        {
            totalConflicts = roomConflicts.Count + teacherConflicts.Count + studentConflicts.Count,
            roomConflicts,
            teacherConflicts,
            studentConflicts
        };
    }

    private static string? FindCrossClassConflict(
        Class targetClass,
        IReadOnlyList<(string Day, TimeOnly Start, TimeOnly End, string? Room, string RawSlot)> candidates,
        Class other)
    {
        foreach (var otherSched in other.Schedules)
        {
            if (!TryParseTimeSlot(otherSched.TimeSlot, out var oStart, out var oEnd))
            {
                continue;
            }

            var otherRoom = NormalizeRoom(otherSched.Room);
            foreach (var cand in candidates)
            {
                if (!string.Equals(cand.Day, otherSched.DayOfWeek, StringComparison.OrdinalIgnoreCase)
                    || !RangesOverlap(cand.Start, cand.End, oStart, oEnd))
                {
                    continue;
                }

                if (targetClass.TeacherId == other.TeacherId)
                {
                    return $"Trùng lịch Giáo viên với lớp '{other.Name}' ({cand.Day}: {otherSched.TimeSlot}).";
                }

                if (IsPhysicalRoom(cand.Room)
                    && string.Equals(cand.Room, otherRoom, StringComparison.OrdinalIgnoreCase))
                {
                    return $"Phòng '{cand.Room}' đã có lớp '{other.Name}' học vào {cand.Day} ({otherSched.TimeSlot}).";
                }
            }
        }

        return null;
    }

    private static List<ParsedSlot> ExtractParsedSlots(IReadOnlyList<Class> classes)
    {
        var list = new List<ParsedSlot>();
        foreach (var cls in classes)
        {
            foreach (var s in cls.Schedules)
            {
                if (TryParseTimeSlot(s.TimeSlot, out var start, out var end))
                {
                    list.Add(new ParsedSlot(
                        cls.Id,
                        cls.Name,
                        cls.TeacherId,
                        cls.StartDate,
                        cls.EndDate,
                        s.DayOfWeek.Trim(),
                        s.TimeSlot.Trim(),
                        start,
                        end,
                        NormalizeRoom(s.Room)));
                }
            }
        }

        return list;
    }

    private static List<object> FindAllRoomConflicts(IReadOnlyList<ParsedSlot> slots)
    {
        var conflicts = new List<object>();
        for (var i = 0; i < slots.Count; i++)
        {
            var a = slots[i];
            if (!IsPhysicalRoom(a.Room))
            {
                continue;
            }

            for (var j = i + 1; j < slots.Count; j++)
            {
                var b = slots[j];
                if (a.ClassId == b.ClassId
                    || !string.Equals(a.Room, b.Room, StringComparison.OrdinalIgnoreCase)
                    || !SlotsOverlap(a, b))
                {
                    continue;
                }

                conflicts.Add(new
                {
                    room = a.Room,
                    dayOfWeek = a.DayOfWeek,
                    classA = a.ClassName,
                    slotA = a.TimeSlot,
                    classB = b.ClassName,
                    slotB = b.TimeSlot
                });
            }
        }

        return conflicts;
    }

    private static List<object> FindAllTeacherConflicts(
        IReadOnlyList<ParsedSlot> slots,
        IReadOnlyDictionary<int, string> teacherNames)
    {
        var conflicts = new List<object>();
        for (var i = 0; i < slots.Count; i++)
        {
            var a = slots[i];
            if (!a.TeacherId.HasValue)
            {
                continue;
            }

            for (var j = i + 1; j < slots.Count; j++)
            {
                var b = slots[j];
                if (a.ClassId == b.ClassId || a.TeacherId != b.TeacherId || !SlotsOverlap(a, b))
                {
                    continue;
                }

                var tName = teacherNames.TryGetValue(a.TeacherId.Value, out var found)
                    ? found
                    : $"GV #{a.TeacherId}";

                conflicts.Add(new
                {
                    teacherName = tName,
                    dayOfWeek = a.DayOfWeek,
                    classA = a.ClassName,
                    slotA = a.TimeSlot,
                    classB = b.ClassName,
                    slotB = b.TimeSlot
                });
            }
        }

        return conflicts;
    }

    private static async Task<List<object>> FindAllStudentConflictsAsync(
        QLStudyDbContext context,
        IReadOnlyList<Class> classes,
        IReadOnlyList<ParsedSlot> allSlots,
        CancellationToken cancellationToken)
    {
        var classIds = classes.Select(c => c.Id).ToList();
        if (classIds.Count == 0)
        {
            return [];
        }

        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Where(sc => classIds.Contains(sc.ClassId) && sc.Student != null)
            .ToListAsync(cancellationToken);

        var enrollments = await context.StudentClassEnrollments
            .AsNoTracking()
            .Where(e => classIds.Contains(e.ClassId))
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var latestStatusMap = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.Last().Status);

        var slotsByClass = allSlots
            .GroupBy(s => s.ClassId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var conflicts = new List<object>();
        foreach (var stuGroup in studentClasses.GroupBy(sc => sc.StudentId))
        {
            var activeClassIds = stuGroup
                .Where(sc => !latestStatusMap.TryGetValue((sc.StudentId, sc.ClassId), out var st)
                             || st == EntityStatuses.Active)
                .Select(sc => sc.ClassId)
                .Distinct()
                .ToList();

            if (activeClassIds.Count < 2)
            {
                continue;
            }

            var studentName = stuGroup.First().Student!.Name;
            CollectStudentOverlaps(studentName, activeClassIds, slotsByClass, conflicts);
        }

        return conflicts;
    }

    private static void CollectStudentOverlaps(
        string studentName,
        IReadOnlyList<int> activeClassIds,
        IReadOnlyDictionary<int, List<ParsedSlot>> slotsByClass,
        ICollection<object> conflicts)
    {
        for (var i = 0; i < activeClassIds.Count; i++)
        {
            if (!slotsByClass.TryGetValue(activeClassIds[i], out var slotsA))
            {
                continue;
            }

            for (var j = i + 1; j < activeClassIds.Count; j++)
            {
                if (!slotsByClass.TryGetValue(activeClassIds[j], out var slotsB))
                {
                    continue;
                }

                foreach (var a in slotsA)
                {
                    foreach (var b in slotsB.Where(b => SlotsOverlap(a, b)))
                    {
                        conflicts.Add(new
                        {
                            studentName,
                            dayOfWeek = a.DayOfWeek,
                            classA = a.ClassName,
                            slotA = a.TimeSlot,
                            classB = b.ClassName,
                            slotB = b.TimeSlot
                        });
                    }
                }
            }
        }
    }

    private static bool SlotsOverlap(ParsedSlot a, ParsedSlot b) =>
        string.Equals(a.DayOfWeek, b.DayOfWeek, StringComparison.OrdinalIgnoreCase)
        && RangesOverlap(a.Start, a.End, b.Start, b.End)
        && DateRangesOverlap(a.StartDate, a.EndDate, b.StartDate, b.EndDate);

    private static bool RangesOverlap(TimeOnly startA, TimeOnly endA, TimeOnly startB, TimeOnly endB) =>
        startA < endB && startB < endA;

    private static bool DateRangesOverlap(DateOnly? startA, DateOnly? endA, DateOnly? startB, DateOnly? endB)
    {
        var minA = startA ?? DateOnly.MinValue;
        var maxA = endA ?? DateOnly.MaxValue;
        var minB = startB ?? DateOnly.MinValue;
        var maxB = endB ?? DateOnly.MaxValue;
        return minA <= maxB && minB <= maxA;
    }

    private static string? NormalizeRoom(string? room) =>
        string.IsNullOrWhiteSpace(room) ? null : room.Trim();

    private static bool IsPhysicalRoom(string? room) =>
        !string.IsNullOrWhiteSpace(room)
        && !string.Equals(room, "Online", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(room, "Zoom", StringComparison.OrdinalIgnoreCase);

    public static bool TryParseTimeSlot(string? timeSlot, out TimeOnly start, out TimeOnly end)
    {
        start = default;
        end = default;
        if (string.IsNullOrWhiteSpace(timeSlot))
        {
            return false;
        }

        var parts = timeSlot.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && TimeOnly.TryParse(parts[0], out start)
            && TimeOnly.TryParse(parts[1], out end);
    }
}
