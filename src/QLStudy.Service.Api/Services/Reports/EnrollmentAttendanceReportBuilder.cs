using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Domain.Services;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Reports;

public static class EnrollmentAttendanceReportBuilder
{
    private const string UnspecifiedReason = "Chưa ghi rõ lý do";
    private const string HighRiskLabel = "Cao";
    private const string MediumRiskLabel = "Trung bình";

    public static async Task<object> BuildAsync(QLStudyDbContext context, ScopedReportScope scope)
    {
        if (scope.ClassIds.Count == 0)
        {
            return BuildEmptyResponse();
        }

        var studentClasses = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Include(sc => sc.Class)
            .Where(sc => scope.ClassIds.Contains(sc.ClassId))
            .ToListAsync();

        var enrollments = await context.StudentClassEnrollments
            .AsNoTracking()
            .Where(e => scope.ClassIds.Contains(e.ClassId))
            .OrderBy(e => e.Id)
            .ToListAsync();

        var attendances = await context.Attendances
            .AsNoTracking()
            .Where(a => scope.ClassIds.Contains(a.ClassId) &&
                        a.Date >= scope.DateRangeStartUtc &&
                        a.Date < scope.DateRangeEndExclusiveUtc)
            .ToListAsync();

        var teacherNames = await SessionAuditReportBuilder.LoadTeacherNamesAsync(context);

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var enrollmentSection = BuildEnrollmentAnalytics(
            scope.Classes,
            scope.SelectedPeriods,
            studentClasses,
            enrollments,
            enrollmentLookup);

        var missedSessions = SessionAuditReportBuilder.BuildMissedSessions(
            new SessionAuditReportBuilder.MissedSessionAuditInput(
                scope,
                studentClasses,
                enrollmentLookup,
                attendances,
                teacherNames));

        var attendanceSection = BuildAttendanceAnalytics(
            scope.Classes,
            studentClasses,
            attendances,
            missedSessions);

        return new
        {
            enrollment = enrollmentSection,
            attendance = attendanceSection
        };
    }

    private static object BuildEnrollmentAnalytics(
        IReadOnlyList<Class> classes,
        IReadOnlyList<TuitionPeriod> periods,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyList<StudentClassEnrollment> allEnrollments,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup)
    {
        int activeTotal = 0;
        int pausedTotal = 0;
        int stoppedTotal = 0;

        var classRetention = new List<object>(classes.Count);

        foreach (var cls in classes)
        {
            var classRows = studentClasses.Where(sc => sc.ClassId == cls.Id).ToList();
            int clsActive = 0;
            int clsPaused = 0;
            int clsStopped = 0;

            foreach (var sc in classRows)
            {
                var status = ResolveLatestStatus(sc.StudentId, sc.ClassId, enrollmentLookup);
                switch (status)
                {
                    case EntityStatuses.Paused:
                        clsPaused++;
                        pausedTotal++;
                        break;
                    case EntityStatuses.Stopped:
                        clsStopped++;
                        stoppedTotal++;
                        break;
                    default:
                        clsActive++;
                        activeTotal++;
                        break;
                }
            }

            var totalInClass = classRows.Count;
            var rate = totalInClass > 0 ? Math.Round((decimal)clsActive / totalInClass * 100m, 1) : 100m;

            classRetention.Add(new
            {
                classId = cls.Id,
                className = cls.Name,
                totalRegistered = totalInClass,
                activeCount = clsActive,
                pausedCount = clsPaused,
                stoppedCount = clsStopped,
                retentionRate = rate
            });
        }

        var totalEnrollments = activeTotal + pausedTotal + stoppedTotal;
        var overallRetention = totalEnrollments > 0
            ? Math.Round((decimal)activeTotal / totalEnrollments * 100m, 1)
            : 100m;

        var monthlyMovement = BuildMonthlyMovement(periods, studentClasses, allEnrollments, enrollmentLookup);
        var leaveReasons = BuildLeaveReasons(allEnrollments);

        return new
        {
            summary = new
            {
                totalRegistrations = totalEnrollments,
                activeEnrollments = activeTotal,
                pausedEnrollments = pausedTotal,
                stoppedEnrollments = stoppedTotal,
                retentionRate = overallRetention
            },
            monthlyMovement,
            classRetention,
            leaveReasons
        };
    }

    private static List<object> BuildMonthlyMovement(
        IReadOnlyList<TuitionPeriod> periods,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyList<StudentClassEnrollment> allEnrollments,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup)
    {
        var classById = studentClasses
            .Where(sc => sc.Class != null)
            .Select(sc => sc.Class!)
            .GroupBy(c => c.Id)
            .ToDictionary(g => g.Key, g => g.First());

        var rows = new List<object>(periods.Count);

        foreach (var period in periods)
        {
            if (!AcademicMonthHelper.TryParsePeriodStart(period.MonthName, out var periodStart))
            {
                continue;
            }

            var newCount = CountNewStudentsInMonth(periodStart, studentClasses, enrollmentLookup);
            var (pausedCount, stoppedCount) = CountChurnedInMonth(periodStart, allEnrollments, classById);

            rows.Add(new
            {
                periodId = period.Id,
                monthName = period.MonthName,
                newCount,
                pausedCount,
                stoppedCount,
                netChange = newCount - pausedCount - stoppedCount
            });
        }

        return rows;
    }

    private static int CountNewStudentsInMonth(
        DateOnly periodStart,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup)
    {
        var count = 0;

        foreach (var sc in studentClasses)
        {
            if (sc.Class == null || sc.Student == null)
            {
                continue;
            }

            var startRaw = enrollmentLookup.TryGetValue((sc.StudentId, sc.ClassId), out var list) && list.Count > 0
                ? list[0].StartMonth
                : (string.IsNullOrWhiteSpace(sc.StartMonth) ? sc.Student.StartMonth : sc.StartMonth);

            var resolved = AcademicMonthHelper.ResolveMonthForClassRange(
                startRaw,
                sc.Class.StartDate,
                sc.Class.EndDate);

            if (resolved == periodStart)
            {
                count++;
            }
        }

        return count;
    }

    private static (int Paused, int Stopped) CountChurnedInMonth(
        DateOnly periodStart,
        IReadOnlyList<StudentClassEnrollment> allEnrollments,
        IReadOnlyDictionary<int, Class> classById)
    {
        int paused = 0;
        int stopped = 0;

        foreach (var e in allEnrollments)
        {
            if (e.Status == EntityStatuses.Active || string.IsNullOrWhiteSpace(e.EndMonth))
            {
                continue;
            }

            classById.TryGetValue(e.ClassId, out var cls);
            var endResolved = AcademicMonthHelper.ResolveMonthForClassRange(
                e.EndMonth,
                cls?.StartDate,
                cls?.EndDate);

            if (endResolved != periodStart)
            {
                continue;
            }

            if (e.Status == EntityStatuses.Paused)
            {
                paused++;
            }
            else if (e.Status == EntityStatuses.Stopped)
            {
                stopped++;
            }
        }

        return (paused, stopped);
    }

    private static List<object> BuildLeaveReasons(IReadOnlyList<StudentClassEnrollment> allEnrollments)
    {
        return allEnrollments
            .Where(e => e.Status is EntityStatuses.Paused or EntityStatuses.Stopped)
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Reason) ? UnspecifiedReason : e.Reason.Trim())
            .Select(g => new
            {
                reason = g.Key,
                count = g.Count(),
                pausedCount = g.Count(x => x.Status == EntityStatuses.Paused),
                stoppedCount = g.Count(x => x.Status == EntityStatuses.Stopped)
            })
            .OrderByDescending(x => x.count)
            .Take(8)
            .Cast<object>()
            .ToList();
    }

    private static object BuildAttendanceAnalytics(
        IReadOnlyList<Class> classes,
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyList<Attendance> attendances,
        object missedSessions)
    {
        int totalPresent = attendances.Count(a => a.Status == AttendanceStatuses.Present);
        int totalLate = attendances.Count(a => a.Status == AttendanceStatuses.Late);
        int totalAbsent = attendances.Count(a => a.Status == AttendanceStatuses.Absent);
        int totalNormalRecords = totalPresent + totalLate + totalAbsent;

        var overallRate = totalNormalRecords > 0
            ? Math.Round((decimal)(totalPresent + totalLate) / totalNormalRecords * 100m, 1)
            : 100m;

        var classAttendance = BuildClassAttendanceRows(
            classes,
            attendances,
            out var totalTaughtSessions,
            out var totalOffSessions);
        var atRiskStudents = BuildAtRiskStudents(studentClasses, attendances);

        return new
        {
            summary = new
            {
                taughtSessions = totalTaughtSessions,
                offSessions = totalOffSessions,
                presentCount = totalPresent,
                lateCount = totalLate,
                absentCount = totalAbsent,
                overallAttendanceRate = overallRate,
                atRiskCount = atRiskStudents.Count
            },
            classAttendance,
            atRiskStudents,
            missedSessions
        };
    }

    private static List<object> BuildClassAttendanceRows(
        IReadOnlyList<Class> classes,
        IReadOnlyList<Attendance> attendances,
        out int taughtTotal,
        out int offTotal)
    {
        taughtTotal = 0;
        offTotal = 0;

        var byClass = attendances
            .GroupBy(a => a.ClassId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rows = new List<object>(classes.Count);

        foreach (var cls in classes)
        {
            var records = byClass.TryGetValue(cls.Id, out var list) ? list : [];
            var (taughtDays, offDays) = CountSessionDays(records);
            taughtTotal += taughtDays;
            offTotal += offDays;

            var present = records.Count(r => r.Status == AttendanceStatuses.Present);
            var late = records.Count(r => r.Status == AttendanceStatuses.Late);
            var absent = records.Count(r => r.Status == AttendanceStatuses.Absent);
            var normalTotal = present + late + absent;
            var rate = normalTotal > 0
                ? Math.Round((decimal)(present + late) / normalTotal * 100m, 1)
                : 100m;

            rows.Add(new
            {
                classId = cls.Id,
                className = cls.Name,
                taughtSessions = taughtDays,
                offSessions = offDays,
                presentCount = present,
                lateCount = late,
                absentCount = absent,
                attendanceRate = rate
            });
        }

        return rows;
    }

    public static (int TaughtDays, int OffDays) CountSessionDays(IReadOnlyList<Attendance> records)
    {
        if (records.Count == 0)
        {
            return (0, 0);
        }

        int taught = 0;
        int off = 0;

        foreach (var dayGroup in records.GroupBy(r => r.Date.Date))
        {
            var isOffDay = dayGroup.All(r =>
                r.Status is AttendanceStatuses.Holiday or AttendanceStatuses.ClassOff);

            if (isOffDay)
            {
                off++;
            }
            else
            {
                taught++;
            }
        }

        return (taught, off);
    }

    private static List<object> BuildAtRiskStudents(
        IReadOnlyList<StudentClass> studentClasses,
        IReadOnlyList<Attendance> attendances)
    {
        var studentClassLookup = studentClasses
            .Where(sc => sc.Student != null && sc.Class != null)
            .GroupBy(sc => (sc.StudentId, sc.ClassId))
            .ToDictionary(g => g.Key, g => g.First());

        var results = new List<(int Absent, int Late, decimal Rate, object Payload)>();

        foreach (var group in attendances.GroupBy(a => (a.StudentId, a.ClassId)))
        {
            var present = group.Count(r => r.Status == AttendanceStatuses.Present);
            var late = group.Count(r => r.Status == AttendanceStatuses.Late);
            var absent = group.Count(r => r.Status == AttendanceStatuses.Absent);
            var total = present + late + absent;

            if (total == 0)
            {
                continue;
            }

            var rate = Math.Round((decimal)(present + late) / total * 100m, 1);
            var isAtRisk = absent >= 2 || late >= 3 || (total >= 2 && rate < 80m);
            if (!isAtRisk)
            {
                continue;
            }

            studentClassLookup.TryGetValue(group.Key, out var sc);
            var riskLevel = absent >= 3 || rate < 70m ? HighRiskLabel : MediumRiskLabel;

            results.Add((absent, late, rate, new
            {
                studentId = group.Key.StudentId,
                studentName = sc?.Student?.Name ?? $"HS #{group.Key.StudentId}",
                phoneNumber = sc?.Student?.PhoneNumber ?? string.Empty,
                classId = group.Key.ClassId,
                className = sc?.Class?.Name ?? $"Lớp #{group.Key.ClassId}",
                presentCount = present,
                lateCount = late,
                absentCount = absent,
                totalSessions = total,
                attendanceRate = rate,
                riskLevel
            }));
        }

        return results
            .OrderByDescending(x => x.Absent)
            .ThenBy(x => x.Rate)
            .ThenByDescending(x => x.Late)
            .Select(x => x.Payload)
            .ToList();
    }

    public static string ResolveLatestStatus(
        int studentId,
        int classId,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> enrollmentLookup)
    {
        if (!enrollmentLookup.TryGetValue((studentId, classId), out var list) || list.Count == 0)
        {
            return EntityStatuses.Active;
        }

        return list[^1].Status;
    }

    private static object BuildEmptyResponse() =>
        new
        {
            enrollment = new
            {
                summary = new
                {
                    totalRegistrations = 0,
                    activeEnrollments = 0,
                    pausedEnrollments = 0,
                    stoppedEnrollments = 0,
                    retentionRate = 100m
                },
                monthlyMovement = Array.Empty<object>(),
                classRetention = Array.Empty<object>(),
                leaveReasons = Array.Empty<object>()
            },
            attendance = new
            {
                summary = new
                {
                    taughtSessions = 0,
                    offSessions = 0,
                    presentCount = 0,
                    lateCount = 0,
                    absentCount = 0,
                    overallAttendanceRate = 100m,
                    atRiskCount = 0
                },
                classAttendance = Array.Empty<object>(),
                atRiskStudents = Array.Empty<object>(),
                missedSessions = SessionAuditReportBuilder.BuildEmptyMissedSessions()
            }
        };
}
