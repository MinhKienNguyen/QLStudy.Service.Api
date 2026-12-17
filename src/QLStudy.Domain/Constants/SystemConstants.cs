namespace QLStudy.Domain.Constants;

public static class UserRoles
{
    public const string Manager = "Manager";
    public const string Teacher = "Teacher";
    public const string Student = "Student";
    public const string Parent = "Parent";

    public static bool IsValid(string? role) =>
        role is Manager or Teacher or Student or Parent;
}

public static class EntityStatuses
{
    public const string Active = "Active";
    public const string Locked = "Locked";
    public const string Paused = "Paused";
    public const string Stopped = "Stopped";
    public const string Pending = "Pending";
    public const string Paid = "Paid";
    public const string Cancelled = "Cancelled";
}

public static class AdjustmentTypes
{
    public const string None = "None";
    public const string DiscountPercent = "DiscountPercent";
    public const string DiscountAmount = "DiscountAmount";
    public const string FixedAmount = "FixedAmount";
    public const string Free = "Free";

    public static bool IsValid(string? type) =>
        type is None or DiscountPercent or DiscountAmount or FixedAmount or Free;
}

public static class AttendanceStatuses
{
    public const string Present = "Present";
    public const string Absent = "Absent";
    public const string Late = "Late";
    public const string Holiday = "Holiday";
    public const string ClassOff = "ClassOff";
}

public static class ScreenKeys
{
    public const string Dashboard = "dashboard";
    public const string Schedule = "schedule";
    public const string Tuition = "tuition";
    public const string Students = "students";
    public const string Classes = "classes";
    public const string Attendance = "attendance";
    public const string Penalties = "penalties";
    public const string Announcements = "announcements";
    public const string Reports = "reports";
    public const string Subjects = "subjects";
    public const string Accounts = "accounts";
    public const string PaymentConfig = "payment-config";

    public static readonly string[] All =
    [
        Dashboard,
        Schedule,
        Tuition,
        Students,
        Classes,
        Attendance,
        Penalties,
        Announcements,
        Reports,
        Subjects,
        Accounts,
        PaymentConfig
    ];

    public static readonly string[] DefaultTeacherAllowed =
    [
        Dashboard,
        Schedule,
        Tuition,
        Students,
        Classes,
        Attendance,
        Penalties,
        Announcements,
        Reports
    ];
}

public static class AuthConstants
{
    public const string SessionCookieName = "qlstudy_session";
    public const string RefreshCookieName = "qlstudy_refresh";
    public const string CenterCodeHeader = "X-Center-Code";
    public const string CenterIdClaim = "center_id";
    public const string TokenVersionClaim = "token_ver";
    public const string JwtIssuer = "QLStudy.API";
    public const string JwtAudience = "QLStudy.Frontend";
    public const string IsoDateFormat = "yyyy-MM-dd";
    public const string MaskedSecret = "********";
    public const int AccessTokenMinutes = 30;
    public const int RefreshTokenDays = 7;
}

public static class UiTemplateDefaults
{
    public const string Template = "minimal-bento";
    public const string ColorMode = "light";
    public const string AccentTheme = "emerald";
    public const string LogoIcon = "auto_stories";
}
