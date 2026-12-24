using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Reports;

public static class TeacherAcademicReportBuilder
{
    private const string UnassignedTeacherName = "Chưa phân công GV";
    private const string UnassignedSubjectName = "Chưa gán môn";

    private sealed record AcademicSnapshot(
        IReadOnlyDictionary<int, string> TeacherNames,
        IReadOnlyDictionary<int, string> SubjectNames,
        IReadOnlyDictionary<int, string> PenaltyRuleNames,
        IReadOnlyList<StudentClass> StudentClasses,
        IReadOnlyDictionary<(int StudentId, int ClassId), List<StudentClassEnrollment>> Enrollments,
        IReadOnlyList<Attendance> Attendances,
        IReadOnlyDictionary<int, decimal> RevenueByClass,
        IReadOnlyList<StudentScore> Scores,
        IReadOnlyDictionary<int, int> RewardCountByStudent,
        IReadOnlyList<StudentPenalty> Penalties);

    public static async Task<object> BuildAsync(QLStudyDbContext context, ScopedReportScope scope)
    {
        if (scope.ClassIds.Count == 0)
        {
            return BuildEmptyResponse();
        }

        var snapshot = await LoadSnapshotAsync(context, scope);
        var teacherPerformance = BuildTeacherPerformance(scope.Classes, snapshot, scope.CanViewFinancials);
        var subjectSummary = BuildSubjectSummary(scope.Classes, snapshot, scope.CanViewFinancials);
        var academics = BuildAcademicQuality(scope.Classes, snapshot);

        return new
        {
            teacherPerformance,
            subjectSummary,
            academics
        };
    }

    private static async Task<AcademicSnapshot> LoadSnapshotAsync(
        QLStudyDbContext context,
        ScopedReportScope scope)
    {
        var periodIds = scope.SelectedPeriods.Select(p => p.Id).ToList();

        var teachers = await context.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRoles.Teacher || u.Role == UserRoles.Manager)
            .Select(u => new { u.Id, u.FullName })
            .ToDictionaryAsync(u => u.Id, u => u.FullName);

        var subjects = await context.Subjects
            .AsNoTracking()
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name);

        var penaltyRuleNames = await context.PenaltyRules
            .AsNoTracking()
            .Select(r => new { r.Id, r.Name })
            .ToDictionaryAsync(r => r.Id, r => r.Name);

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

        var revenueByClass = periodIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await context.TuitionPayments
                .AsNoTracking()
                .Where(p => scope.ClassIds.Contains(p.ClassId) && periodIds.Contains(p.TuitionPeriodId))
                .GroupBy(p => p.ClassId)
                .Select(g => new { ClassId = g.Key, Total = g.Sum(x => x.AmountPaid) })
                .ToDictionaryAsync(x => x.ClassId, x => x.Total);

        var scoresInWindow = await context.StudentScores
            .AsNoTracking()
            .Where(s => scope.ClassIds.Contains(s.ClassId) &&
                        s.Date >= scope.DateRangeStartUtc &&
                        s.Date < scope.DateRangeEndExclusiveUtc)
            .OrderBy(s => s.Date)
            .ThenBy(s => s.Id)
            .ToListAsync();

        var studentIds = studentClasses.Select(sc => sc.StudentId).Distinct().ToList();
        var rewardCounts = studentIds.Count == 0
            ? new Dictionary<int, int>()
            : await context.StudentRewards
                .AsNoTracking()
                .Where(sr => studentIds.Contains(sr.StudentId))
                .GroupBy(sr => sr.StudentId)
                .Select(g => new { StudentId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.StudentId, x => x.Count);

        var penalties = await context.StudentPenalties
            .AsNoTracking()
            .Where(p => scope.ClassIds.Contains(p.ClassId) &&
                        p.Date >= scope.DateRangeStartUtc &&
                        p.Date < scope.DateRangeEndExclusiveUtc)
            .ToListAsync();

        var enrollmentLookup = enrollments
            .GroupBy(e => (e.StudentId, e.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        return new AcademicSnapshot(
            teachers,
            subjects,
            penaltyRuleNames,
            studentClasses,
            enrollmentLookup,
            attendances,
            revenueByClass,
            scoresInWindow,
            rewardCounts,
            penalties);
    }

    private static List<object> BuildTeacherPerformance(
        IReadOnlyList<Class> classes,
        AcademicSnapshot snapshot,
        bool canViewFinancials)
    {
        var attByClass = snapshot.Attendances
            .GroupBy(a => a.ClassId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rows = new List<(decimal SortMetric, int ActiveStudents, object Payload)>();

        foreach (var group in classes.GroupBy(c => c.TeacherId ?? 0))
        {
            var teacherId = group.Key;
            var teacherName = teacherId > 0 && snapshot.TeacherNames.TryGetValue(teacherId, out var name)
                ? name
                : UnassignedTeacherName;

            var teacherClasses = group.ToList();
            var classIdSet = teacherClasses.Select(c => c.Id).ToHashSet();
            var subjectList = teacherClasses
                .Where(c => c.SubjectId.HasValue && snapshot.SubjectNames.ContainsKey(c.SubjectId.Value))
                .Select(c => snapshot.SubjectNames[c.SubjectId!.Value])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var (totalReg, activeReg) = CountActiveRegistrations(classIdSet, snapshot);
            var retentionRate = totalReg > 0 ? Math.Round((decimal)activeReg / totalReg * 100m, 1) : 100m;

            var (taughtDays, offDays, attRate) = SummarizeTeacherAttendance(teacherClasses, attByClass);
            var rawRevenue = teacherClasses.Sum(
                c => snapshot.RevenueByClass.TryGetValue(c.Id, out var rev) ? rev : 0m);
            var visibleRevenue = canViewFinancials ? rawRevenue : 0m;
            var sortMetric = canViewFinancials ? rawRevenue : taughtDays;

            rows.Add((sortMetric, activeReg, new
            {
                teacherId,
                teacherName,
                subjects = subjectList.Count > 0 ? string.Join(", ", subjectList) : UnassignedSubjectName,
                classCount = teacherClasses.Count,
                activeStudents = activeReg,
                taughtSessions = taughtDays,
                offSessions = offDays,
                attendanceRate = attRate,
                retentionRate,
                revenueCollected = visibleRevenue
            }));
        }

        return rows
            .OrderByDescending(r => r.SortMetric)
            .ThenByDescending(r => r.ActiveStudents)
            .Select(r => r.Payload)
            .ToList();
    }

    private static (int Total, int Active) CountActiveRegistrations(
        IReadOnlySet<int> classIds,
        AcademicSnapshot snapshot)
    {
        int total = 0;
        int active = 0;

        foreach (var sc in snapshot.StudentClasses)
        {
            if (!classIds.Contains(sc.ClassId))
            {
                continue;
            }

            total++;
            var status = EnrollmentAttendanceReportBuilder.ResolveLatestStatus(
                sc.StudentId,
                sc.ClassId,
                snapshot.Enrollments);

            if (status == EntityStatuses.Active)
            {
                active++;
            }
        }

        return (total, active);
    }

    private static (int Taught, int Off, decimal Rate) SummarizeTeacherAttendance(
        IReadOnlyList<Class> teacherClasses,
        IReadOnlyDictionary<int, List<Attendance>> attByClass)
    {
        int taught = 0;
        int off = 0;
        int presentAndLate = 0;
        int totalNormal = 0;

        foreach (var cls in teacherClasses)
        {
            if (!attByClass.TryGetValue(cls.Id, out var records))
            {
                continue;
            }

            var (clsTaught, clsOff) = EnrollmentAttendanceReportBuilder.CountSessionDays(records);
            taught += clsTaught;
            off += clsOff;

            var p = records.Count(r => r.Status == AttendanceStatuses.Present);
            var l = records.Count(r => r.Status == AttendanceStatuses.Late);
            var a = records.Count(r => r.Status == AttendanceStatuses.Absent);
            presentAndLate += p + l;
            totalNormal += p + l + a;
        }

        var rate = totalNormal > 0 ? Math.Round((decimal)presentAndLate / totalNormal * 100m, 1) : 100m;
        return (taught, off, rate);
    }

    private static List<object> BuildSubjectSummary(
        IReadOnlyList<Class> classes,
        AcademicSnapshot snapshot,
        bool canViewFinancials)
    {
        return classes
            .GroupBy(c => c.SubjectId ?? 0)
            .Select(group =>
            {
                var subjectName = group.Key > 0 && snapshot.SubjectNames.TryGetValue(group.Key, out var found)
                    ? found
                    : UnassignedSubjectName;

                var classIds = group.Select(c => c.Id).ToHashSet();
                var (_, activeStudents) = CountActiveRegistrations(classIds, snapshot);
                var rawRevenue = group.Sum(
                    c => snapshot.RevenueByClass.TryGetValue(c.Id, out var rev) ? rev : 0m);

                return new
                {
                    subjectId = group.Key,
                    subjectName,
                    classCount = group.Count(),
                    activeStudents,
                    revenueCollected = canViewFinancials ? rawRevenue : 0m
                };
            })
            .OrderByDescending(x => x.revenueCollected)
            .ThenByDescending(x => x.activeStudents)
            .Cast<object>()
            .ToList();
    }

    private static object BuildAcademicQuality(
        IReadOnlyList<Class> classes,
        AcademicSnapshot snapshot)
    {
        var normalizedScores = snapshot.Scores
            .Select(s => (Row: s, Normalized: NormalizeScore10(s.Score, s.MaxScore)))
            .ToList();

        var totalTests = normalizedScores.Count;
        var avgScore = totalTests > 0
            ? Math.Round(normalizedScores.Average(x => x.Normalized), 2)
            : 0m;

        int excellentCount = normalizedScores.Count(x => x.Normalized >= 8.0m);
        int goodCount = normalizedScores.Count(x => x.Normalized >= 6.5m && x.Normalized < 8.0m);
        int averageCount = normalizedScores.Count(x => x.Normalized >= 5.0m && x.Normalized < 6.5m);
        int weakCount = normalizedScores.Count(x => x.Normalized < 5.0m);

        var distribution = new[]
        {
            BuildBucket("Giỏi & Xuất sắc (8.0 - 10)", excellentCount, totalTests, "excellent"),
            BuildBucket("Khá (6.5 - 7.9)", goodCount, totalTests, "good"),
            BuildBucket("Trung bình (5.0 - 6.4)", averageCount, totalTests, "average"),
            BuildBucket("Cần kèm thêm (< 5.0)", weakCount, totalTests, "weak")
        };

        var classAcademics = BuildClassAcademics(classes, normalizedScores, snapshot);
        var penaltyBreakdown = BuildPenaltyBreakdown(snapshot);
        var (topPerformers, needSupport) = BuildStudentAcademicRankings(normalizedScores, snapshot);

        return new
        {
            summary = new
            {
                totalTests,
                averageScore10 = avgScore,
                excellentRate = totalTests > 0 ? Math.Round((decimal)excellentCount / totalTests * 100m, 1) : 0m,
                totalRewards = snapshot.RewardCountByStudent.Values.Sum(),
                totalPenalties = snapshot.Penalties.Count,
                totalPenaltyAmount = snapshot.Penalties.Sum(p => p.Amount)
            },
            scoreDistribution = distribution,
            classAcademics,
            penaltyBreakdown,
            topPerformers,
            studentsNeedingSupport = needSupport
        };
    }

    private static List<object> BuildPenaltyBreakdown(AcademicSnapshot snapshot)
    {
        var total = snapshot.Penalties.Count;
        if (total == 0)
        {
            return [];
        }

        return snapshot.Penalties
            .GroupBy(p => p.PenaltyRuleId)
            .Select(g =>
            {
                var ruleName = snapshot.PenaltyRuleNames.TryGetValue(g.Key, out var found)
                    ? found
                    : "Vi phạm nội quy khác";
                var count = g.Count();
                return new
                {
                    ruleId = g.Key,
                    ruleName,
                    count,
                    percentage = Math.Round((decimal)count / total * 100m, 1),
                    totalAmount = g.Sum(x => x.Amount)
                };
            })
            .OrderByDescending(x => x.count)
            .ThenByDescending(x => x.totalAmount)
            .Cast<object>()
            .ToList();
    }

    private static List<object> BuildClassAcademics(
        IReadOnlyList<Class> classes,
        IReadOnlyList<(StudentScore Row, decimal Normalized)> scores,
        AcademicSnapshot snapshot)
    {
        var scoresByClass = scores
            .GroupBy(x => x.Row.ClassId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var penaltiesByClass = snapshot.Penalties
            .GroupBy(p => p.ClassId)
            .ToDictionary(g => g.Key, g => g.Count());

        return classes
            .Select(cls =>
            {
                var clsScores = scoresByClass.TryGetValue(cls.Id, out var list) ? list : [];
                var avg = clsScores.Count > 0 ? Math.Round(clsScores.Average(x => x.Normalized), 2) : 0m;
                var excRate = clsScores.Count > 0
                    ? Math.Round((decimal)clsScores.Count(x => x.Normalized >= 8.0m) / clsScores.Count * 100m, 1)
                    : 0m;
                var penaltyCount = penaltiesByClass.TryGetValue(cls.Id, out var pCount) ? pCount : 0;

                return new
                {
                    classId = cls.Id,
                    className = cls.Name,
                    testCount = clsScores.Count,
                    averageScore10 = avg,
                    excellentRate = excRate,
                    penaltyCount
                };
            })
            .OrderByDescending(x => x.testCount)
            .ThenByDescending(x => x.averageScore10)
            .Cast<object>()
            .ToList();
    }

    private static (List<object> TopPerformers, List<object> NeedSupport) BuildStudentAcademicRankings(
        IReadOnlyList<(StudentScore Row, decimal Normalized)> scores,
        AcademicSnapshot snapshot)
    {
        var scLookup = snapshot.StudentClasses
            .Where(sc => sc.Student != null && sc.Class != null)
            .GroupBy(sc => (sc.StudentId, sc.ClassId))
            .ToDictionary(g => g.Key, g => g.First());

        var penaltyLookup = snapshot.Penalties
            .GroupBy(p => (p.StudentId, p.ClassId))
            .ToDictionary(g => g.Key, g => g.Count());

        var topList = new List<(decimal Avg, int Tests, object Payload)>();
        var supportList = new List<(decimal PriorityScore, object Payload)>();

        var allKeys = scores
            .Select(s => (s.Row.StudentId, s.Row.ClassId))
            .Concat(penaltyLookup.Keys)
            .Distinct()
            .ToList();

        var scoresByStudentClass = scores
            .GroupBy(s => (s.Row.StudentId, s.Row.ClassId))
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var key in allKeys)
        {
            scLookup.TryGetValue(key, out var sc);
            var studentIdentity = new StudentRankingIdentity(
                key.StudentId,
                key.ClassId,
                sc?.Student?.Name ?? $"HS #{key.StudentId}",
                sc?.Student?.PhoneNumber ?? string.Empty,
                sc?.Class?.Name ?? $"Lớp #{key.ClassId}");
            var studentScores = scoresByStudentClass.TryGetValue(key, out var foundScores) ? foundScores : [];
            var penaltyCount = penaltyLookup.TryGetValue(key, out var pCount) ? pCount : 0;
            var rewardCount = snapshot.RewardCountByStudent.TryGetValue(key.StudentId, out var rCount) ? rCount : 0;

            EvaluateStudentRanking(
                studentIdentity,
                studentScores,
                penaltyCount,
                rewardCount,
                topList,
                supportList);
        }

        var topResult = topList
            .OrderByDescending(x => x.Avg)
            .ThenByDescending(x => x.Tests)
            .Take(10)
            .Select(x => x.Payload)
            .ToList();

        var supportResult = supportList
            .OrderByDescending(x => x.PriorityScore)
            .Take(15)
            .Select(x => x.Payload)
            .ToList();

        return (topResult, supportResult);
    }

    private sealed record StudentRankingIdentity(
        int StudentId,
        int ClassId,
        string StudentName,
        string PhoneNumber,
        string ClassName);

    private static void EvaluateStudentRanking(
        StudentRankingIdentity identity,
        IReadOnlyList<(StudentScore Row, decimal Normalized)> studentScores,
        int penaltyCount,
        int rewardCount,
        ICollection<(decimal Avg, int Tests, object Payload)> topList,
        ICollection<(decimal PriorityScore, object Payload)> supportList)
    {
        var testCount = studentScores.Count;
        var avg = testCount > 0 ? Math.Round(studentScores.Average(x => x.Normalized), 2) : 0m;

        if (testCount > 0 && avg >= 8.0m && penaltyCount == 0)
        {
            topList.Add((avg, testCount, new
            {
                studentId = identity.StudentId,
                classId = identity.ClassId,
                studentName = identity.StudentName,
                phoneNumber = identity.PhoneNumber,
                className = identity.ClassName,
                testCount,
                averageScore10 = avg,
                rewardCount
            }));
        }

        var dropDelta = CalculateLatestScoreDrop(studentScores);
        var reasons = new List<string>();

        if (testCount > 0 && avg < 6.5m)
        {
            reasons.Add($"Điểm TB thấp ({avg:0.00}/10)");
        }

        if (dropDelta >= 1.0m)
        {
            reasons.Add($"Tụt {dropDelta:0.0}đ ở bài gần nhất");
        }

        if (penaltyCount >= 2)
        {
            reasons.Add($"Vi phạm nội quy ({penaltyCount} lần)");
        }

        if (reasons.Count == 0)
        {
            return;
        }

        var priority = (testCount > 0 ? Math.Max(0m, 7m - avg) : 0m) + dropDelta + penaltyCount;
        supportList.Add((priority, new
        {
            studentId = identity.StudentId,
            classId = identity.ClassId,
            studentName = identity.StudentName,
            phoneNumber = identity.PhoneNumber,
            className = identity.ClassName,
            testCount,
            averageScore10 = testCount > 0 ? avg : (decimal?)null,
            penaltyCount,
            reason = string.Join(" • ", reasons)
        }));
    }

    private static decimal CalculateLatestScoreDrop(
        IReadOnlyList<(StudentScore Row, decimal Normalized)> studentScores)
    {
        if (studentScores.Count < 2)
        {
            return 0m;
        }

        var latest = studentScores[^1].Normalized;
        var previousAvg = studentScores.Take(studentScores.Count - 1).Average(x => x.Normalized);
        return previousAvg - latest >= 1.0m ? Math.Round(previousAvg - latest, 2) : 0m;
    }

    private static decimal NormalizeScore10(decimal score, decimal maxScore) =>
        maxScore > 0m ? Math.Round(score / maxScore * 10m, 2) : 0m;

    private static object BuildBucket(string label, int count, int total, string tone) =>
        new
        {
            label,
            count,
            percentage = total > 0 ? Math.Round((decimal)count / total * 100m, 1) : 0m,
            tone
        };

    private static object BuildEmptyResponse() =>
        new
        {
            teacherPerformance = Array.Empty<object>(),
            subjectSummary = Array.Empty<object>(),
            academics = new
            {
                summary = new
                {
                    totalTests = 0,
                    averageScore10 = 0m,
                    excellentRate = 0m,
                    totalRewards = 0,
                    totalPenalties = 0,
                    totalPenaltyAmount = 0m
                },
                scoreDistribution = Array.Empty<object>(),
                classAcademics = Array.Empty<object>(),
                penaltyBreakdown = Array.Empty<object>(),
                topPerformers = Array.Empty<object>(),
                studentsNeedingSupport = Array.Empty<object>()
            }
        };
}
