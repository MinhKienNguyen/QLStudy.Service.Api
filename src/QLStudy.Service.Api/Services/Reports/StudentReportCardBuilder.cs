using Microsoft.EntityFrameworkCore;
using QLStudy.Domain.Constants;
using QLStudy.Domain.Entities;
using QLStudy.Infrastructure.Data;

namespace QLStudy.Service.Api.Services.Reports;

public static class StudentReportCardBuilder
{
    private const string UnassignedTeacherName = "Chưa phân công GV";
    private const string UnassignedSubjectName = "Chưa gán môn";

    private sealed record StudentReportSnapshot(
        Student Student,
        IReadOnlyList<Class> StudentClasses,
        IReadOnlyDictionary<int, string> TeacherNames,
        IReadOnlyDictionary<int, string> SubjectNames,
        IReadOnlyDictionary<int, string> PenaltyRuleNames,
        IReadOnlyList<Attendance> Attendances,
        IReadOnlyList<StudentScore> Scores,
        IReadOnlyList<StudentPenalty> Penalties,
        IReadOnlyList<string> Rewards);

    public static async Task<object?> BuildAsync(
        QLStudyDbContext context,
        ScopedReportScope scope,
        int studentId)
    {
        if (scope.ClassIds.Count == 0 || studentId <= 0)
        {
            return null;
        }

        var snapshot = await LoadSnapshotAsync(context, scope, studentId);
        if (snapshot == null)
        {
            return null;
        }

        var attSummary = BuildAttendanceSummary(snapshot.Attendances);
        var classSummaries = BuildClassSummaries(snapshot);
        var scoreRows = BuildScoreRows(snapshot);
        var penaltyRows = BuildPenaltyRows(snapshot);
        var overallAvg = scoreRows.Count > 0
            ? Math.Round(scoreRows.Average(s => s.Score10), 2)
            : (decimal?)null;

        var autoComment = ComposeParentComment(
            snapshot.Student.Name,
            classSummaries.Select(c => c.ClassName).ToList(),
            attSummary,
            overallAvg,
            scoreRows.Count,
            penaltyRows.Count);

        return new
        {
            student = new
            {
                id = snapshot.Student.Id,
                name = snapshot.Student.Name,
                phoneNumber = snapshot.Student.PhoneNumber ?? string.Empty,
                email = snapshot.Student.Email ?? string.Empty
            },
            attendanceSummary = attSummary,
            academicSummary = new
            {
                testCount = scoreRows.Count,
                averageScore10 = overallAvg,
                penaltyCount = penaltyRows.Count,
                totalPenaltyAmount = penaltyRows.Sum(p => p.Amount),
                rewardCount = snapshot.Rewards.Count
            },
            classSummaries,
            scores = scoreRows,
            penalties = penaltyRows,
            rewards = snapshot.Rewards,
            autoComment
        };
    }

    private static async Task<StudentReportSnapshot?> LoadSnapshotAsync(
        QLStudyDbContext context,
        ScopedReportScope scope,
        int studentId)
    {
        var enrolledLinks = await context.StudentClasses
            .AsNoTracking()
            .Include(sc => sc.Student)
            .Where(sc => sc.StudentId == studentId && scope.ClassIds.Contains(sc.ClassId))
            .ToListAsync();

        var student = enrolledLinks.FirstOrDefault()?.Student;
        if (student == null)
        {
            return null;
        }

        var enrolledClassIds = enrolledLinks.Select(sc => sc.ClassId).Distinct().ToHashSet();
        var studentClasses = scope.Classes.Where(c => enrolledClassIds.Contains(c.Id)).ToList();
        var classIds = studentClasses.Select(c => c.Id).ToList();

        var teacherNames = await SessionAuditReportBuilder.LoadTeacherNamesAsync(context);
        var subjectNames = await context.Subjects
            .AsNoTracking()
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name);

        var ruleNames = await context.PenaltyRules
            .AsNoTracking()
            .Select(r => new { r.Id, r.Name })
            .ToDictionaryAsync(r => r.Id, r => r.Name);

        var attendances = await context.Attendances
            .AsNoTracking()
            .Where(a => a.StudentId == studentId &&
                        classIds.Contains(a.ClassId) &&
                        a.Date >= scope.DateRangeStartUtc &&
                        a.Date < scope.DateRangeEndExclusiveUtc)
            .OrderByDescending(a => a.Date)
            .ToListAsync();

        var scores = await context.StudentScores
            .AsNoTracking()
            .Where(s => s.StudentId == studentId &&
                        classIds.Contains(s.ClassId) &&
                        s.Date >= scope.DateRangeStartUtc &&
                        s.Date < scope.DateRangeEndExclusiveUtc)
            .OrderByDescending(s => s.Date)
            .ThenByDescending(s => s.Id)
            .ToListAsync();

        var penalties = await context.StudentPenalties
            .AsNoTracking()
            .Where(p => p.StudentId == studentId &&
                        classIds.Contains(p.ClassId) &&
                        p.Date >= scope.DateRangeStartUtc &&
                        p.Date < scope.DateRangeEndExclusiveUtc)
            .OrderByDescending(p => p.Date)
            .ToListAsync();

        var rewards = await context.StudentRewards
            .AsNoTracking()
            .Include(sr => sr.RewardOption)
            .Where(sr => sr.StudentId == studentId && sr.RewardOption != null)
            .Select(sr => sr.RewardOption!.Name)
            .ToListAsync();

        return new StudentReportSnapshot(
            student,
            studentClasses,
            teacherNames,
            subjectNames,
            ruleNames,
            attendances,
            scores,
            penalties,
            rewards);
    }

    private sealed record AttendanceStatDto(
        int PresentCount,
        int LateCount,
        int AbsentCount,
        int TotalSessions,
        decimal AttendanceRate);

    private sealed record ClassStudentSummaryDto(
        int ClassId,
        string ClassName,
        string SubjectName,
        string TeacherName,
        int PresentCount,
        int LateCount,
        int AbsentCount,
        decimal AttendanceRate,
        int TestCount,
        decimal? AverageScore10,
        int PenaltyCount);

    private sealed record ScoreRowDto(
        string Date,
        string ClassName,
        string TestName,
        decimal Score,
        decimal MaxScore,
        decimal Score10,
        string Note);

    private sealed record PenaltyRowDto(
        string Date,
        string ClassName,
        string RuleName,
        decimal Amount,
        string Note);

    private static AttendanceStatDto BuildAttendanceSummary(IReadOnlyList<Attendance> attendances)
    {
        var present = attendances.Count(a => a.Status == AttendanceStatuses.Present);
        var late = attendances.Count(a => a.Status == AttendanceStatuses.Late);
        var absent = attendances.Count(a => a.Status == AttendanceStatuses.Absent);
        var total = present + late + absent;
        var rate = total > 0 ? Math.Round((decimal)(present + late) / total * 100m, 1) : 100m;
        return new AttendanceStatDto(present, late, absent, total, rate);
    }

    private static List<ClassStudentSummaryDto> BuildClassSummaries(StudentReportSnapshot snapshot)
    {
        return snapshot.StudentClasses
            .Select(cls =>
            {
                var clsAtt = BuildAttendanceSummary(
                    snapshot.Attendances.Where(a => a.ClassId == cls.Id).ToList());
                var clsScores = snapshot.Scores
                    .Where(s => s.ClassId == cls.Id)
                    .Select(s => NormalizeScore10(s.Score, s.MaxScore))
                    .ToList();
                var avg = clsScores.Count > 0 ? Math.Round(clsScores.Average(), 2) : (decimal?)null;
                var penalties = snapshot.Penalties.Count(p => p.ClassId == cls.Id);

                var subjectName = cls.SubjectId.HasValue &&
                                  snapshot.SubjectNames.TryGetValue(cls.SubjectId.Value, out var sub)
                    ? sub
                    : UnassignedSubjectName;
                var teacherName = cls.TeacherId.HasValue &&
                                  snapshot.TeacherNames.TryGetValue(cls.TeacherId.Value, out var tName)
                    ? tName
                    : UnassignedTeacherName;

                return new ClassStudentSummaryDto(
                    cls.Id,
                    cls.Name,
                    subjectName,
                    teacherName,
                    clsAtt.PresentCount,
                    clsAtt.LateCount,
                    clsAtt.AbsentCount,
                    clsAtt.AttendanceRate,
                    clsScores.Count,
                    avg,
                    penalties);
            })
            .ToList();
    }

    private static List<ScoreRowDto> BuildScoreRows(StudentReportSnapshot snapshot)
    {
        var classById = snapshot.StudentClasses.ToDictionary(c => c.Id, c => c.Name);
        return snapshot.Scores
            .Select(s => new ScoreRowDto(
                s.Date.ToString(AuthConstants.IsoDateFormat),
                classById.TryGetValue(s.ClassId, out var cName) ? cName : $"Lớp #{s.ClassId}",
                s.TestName,
                s.Score,
                s.MaxScore,
                NormalizeScore10(s.Score, s.MaxScore),
                s.Note))
            .ToList();
    }

    private static List<PenaltyRowDto> BuildPenaltyRows(StudentReportSnapshot snapshot)
    {
        var classById = snapshot.StudentClasses.ToDictionary(c => c.Id, c => c.Name);
        return snapshot.Penalties
            .Select(p => new PenaltyRowDto(
                p.Date.ToString(AuthConstants.IsoDateFormat),
                classById.TryGetValue(p.ClassId, out var cName) ? cName : $"Lớp #{p.ClassId}",
                snapshot.PenaltyRuleNames.TryGetValue(p.PenaltyRuleId, out var rName) ? rName : "Vi phạm nội quy",
                p.Amount,
                p.Note))
            .ToList();
    }

    private static string ComposeParentComment(
        string studentName,
        IReadOnlyList<string> classNames,
        AttendanceStatDto att,
        decimal? overallAvg,
        int testCount,
        int penaltyCount)
    {
        var classLabel = string.Join(", ", classNames);
        var attLine =
            $"- Chuyên cần: Có mặt {att.PresentCount}/{att.TotalSessions} buổi " +
            $"(Đi muộn: {att.LateCount}, Vắng: {att.AbsentCount} • Tỷ lệ {att.AttendanceRate}%).";
        var parts = new List<string>
        {
            $"Kính gửi Quý Phụ huynh em {studentName} (Lớp {classLabel}),",
            "Trung tâm xin gửi tình hình học tập trong kỳ vừa qua:",
            attLine
        };

        if (overallAvg.HasValue)
        {
            parts.Add($"- Kết quả kiểm tra: Điểm TB {overallAvg.Value:0.00}/10 qua {testCount} bài kiểm tra.");
        }

        parts.Add(penaltyCount > 0
            ? $"- Nề nếp: Ghi nhận {penaltyCount} lần nhắc nhở nội quy, " +
              "rất mong Gia đình phối hợp đôn đốc thêm cùng Giáo viên."
            : "- Nề nếp: Em chấp hành tốt nội quy lớp học, ý thức học tập nghiêm túc.");

        parts.Add("Trân trọng cảm ơn Quý Phụ huynh đã đồng hành!");
        return string.Join("\n", parts);
    }

    private static decimal NormalizeScore10(decimal score, decimal maxScore) =>
        maxScore > 0m ? Math.Round(score / maxScore * 10m, 2) : 0m;
}
