using QLStudy.Domain.Constants;

namespace QLStudy.Service.Api.Services.Attendances;

public sealed class AttendanceItemResponse
{
    public int StudentId { get; init; }
    public string StudentName { get; init; } = string.Empty;
    public string Status { get; init; } = AttendanceStatuses.Present;
    public string Note { get; init; } = string.Empty;
    public int? PenaltyId { get; init; }
    public int? PenaltyRuleId { get; init; }
    public string? PenaltyRuleName { get; init; }
    public decimal? PenaltyAmount { get; init; }
}

public sealed class SaveAttendanceItemRequest
{
    public int StudentId { get; set; }
    public string Status { get; set; } = AttendanceStatuses.Present;
    public string Note { get; set; } = string.Empty;
    public int? PenaltyRuleId { get; set; }
    public decimal? PenaltyAmount { get; set; }
    public bool RemoveDayPenalty { get; set; }
}

public sealed class DailyClassSessionSummary
{
    public int ClassId { get; init; }
    public string ClassName { get; init; } = string.Empty;
    public string? TeacherName { get; init; }
    public bool IsScheduledOnDate { get; init; }
    public IReadOnlyList<string> TimeSlots { get; init; } = [];
    public int ActiveStudentCount { get; init; }
    public bool IsCompleted { get; init; }
    public string SessionStatus { get; init; } = EntityStatuses.Pending;
    public int PresentCount { get; init; }
    public int AbsentCount { get; init; }
    public int LateCount { get; init; }
}

public sealed class DailyAttendanceOverviewResponse
{
    public string Date { get; init; } = string.Empty;
    public string DayCode { get; init; } = string.Empty;
    public string DayLabel { get; init; } = string.Empty;
    public int ScheduledCount { get; init; }
    public int CompletedScheduledCount { get; init; }
    public int PendingScheduledCount { get; init; }
    public IReadOnlyList<DailyClassSessionSummary> Sessions { get; init; } = [];
}

public sealed class QuickCompleteAttendanceRequest
{
    public int ClassId { get; set; }
    public string Date { get; set; } = string.Empty;
}

public sealed class BulkSessionStatusRequest
{
    public int SemesterId { get; set; }
    public string Date { get; set; } = string.Empty;
    public string Status { get; set; } = AttendanceStatuses.Holiday;
    public bool OnlyScheduledClasses { get; set; } = true;
    public string? Note { get; set; }
}

public sealed record SaveAttendanceResult(
    bool IsSuccess,
    string Message,
    int SavedCount,
    int PenaltiesSyncedCount);

public sealed record BulkSessionStatusResult(
    bool IsSuccess,
    string Message,
    int UpdatedClasses,
    int UpdatedRecords);
