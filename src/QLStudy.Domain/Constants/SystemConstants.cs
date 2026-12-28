namespace QLStudy.Domain.Constants;

public static class UserRoles
{
    public const string SystemAdmin = "SystemAdmin";
    public const string Manager = "Manager";
    public const string Teacher = "Teacher";
    public const string Student = "Student";
    public const string Parent = "Parent";

    public static bool IsValid(string? role) =>
        role is SystemAdmin or Manager or Teacher or Student or Parent;

    public static bool IsCenterRole(string? role) =>
        role is Manager or Teacher or Student or Parent;

    public static bool IsManagerAssignable(string? role) =>
        role is Teacher or Student or Parent;
}

public static class EntityStatuses
{
    public const string Active = "Active";
    public const string Locked = "Locked";
    public const string Paused = "Paused";
    public const string Stopped = "Stopped";
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Paid = "Paid";
    public const string Cancelled = "Cancelled";
}

public static class AdmissionStatuses
{
    public const string New = "New";
    public const string TrialScheduled = "TrialScheduled";
    public const string TrialCompleted = "TrialCompleted";
    public const string Converted = "Converted";
    public const string Dropped = "Dropped";

    public static bool IsValid(string? status) =>
        status is New or TrialScheduled or TrialCompleted or Converted or Dropped;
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
    public const string Admissions = "admissions";
    public const string FormulaLibrary = "formula-library";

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
        PaymentConfig,
        Admissions,
        FormulaLibrary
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
        Reports,
        FormulaLibrary
    ];
}

public static class AuthConstants
{
    public const string SessionCookieName = "qlstudy_session";
    public const string RefreshCookieName = "qlstudy_refresh";
    public const string CenterCodeHeader = "X-Center-Code";
    public const string CsrfHeaderName = "X-Requested-With";
    public const string CsrfHeaderValue = "QLStudy-Portal";
    public const string CenterIdClaim = "center_id";
    public const string TokenVersionClaim = "token_ver";
    public const string SessionKeyClaim = "sid";
    public const string TokenPurposeClaim = "purpose";
    public const string AccessTokenPurpose = "access";
    public const string TwoFactorChallengePurpose = "2fa_challenge";
    public const string TwoFactorSetupPurpose = "2fa_setup";
    public const string JwtIssuer = "QLStudy.API";
    public const string JwtAudience = "QLStudy.Frontend";
    public const string IsoDateFormat = "yyyy-MM-dd";
    public const string MaskedSecret = "********";
    public const int AccessTokenMinutes = 30;
    public const int RefreshTokenDays = 7;
    public const int TwoFactorChallengeMinutes = 5;
    public const int MaxActiveSessionsPerUser = 5;
    public const int MaxFailedLoginAttempts = 5;
    public const int AccountLockoutMinutes = 15;
    public const int MinPasswordLength = 8;
    public const int RefreshRotationGraceSeconds = 10;
}

public static class AuditSeverities
{
    public const string Info = "Info";
    public const string Warning = "Warning";
    public const string Critical = "Critical";
}

public static class SecurityAuditEvents
{
    public const string LoginSuccess = "LOGIN_SUCCESS";
    public const string LoginFailed = "LOGIN_FAILED";
    public const string AccountLocked = "ACCOUNT_LOCKED";
    public const string AccountUnlocked = "ACCOUNT_UNLOCKED";
    public const string Logout = "LOGOUT";
    public const string SessionRevoked = "SESSION_REVOKED";
    public const string TokenReplayBlocked = "TOKEN_REPLAY_BLOCKED";
    public const string PasswordChanged = "PASSWORD_CHANGED";
    public const string TwoFactorEnabled = "2FA_ENABLED";
    public const string TwoFactorDisabled = "2FA_DISABLED";
    public const string TwoFactorRecoveryUsed = "2FA_RECOVERY_USED";
    public const string TwoFactorRecoveryRegenerated = "2FA_RECOVERY_REGENERATED";
    public const string TwoFactorResetByManager = "2FA_RESET_BY_MANAGER";
    public const string UserCreated = "USER_CREATED";
    public const string UserUpdated = "USER_UPDATED";
    public const string UserDeleted = "USER_DELETED";
    public const string PermissionsUpdated = "PERMISSIONS_UPDATED";
    public const string PaymentConfigUpdated = "PAYMENT_CONFIG_UPDATED";
    public const string StudentDeleted = "STUDENT_DELETED";
    public const string TuitionModified = "TUITION_MODIFIED";
    public const string CenterCreated = "CENTER_CREATED";
    public const string CenterUpdated = "CENTER_UPDATED";
    public const string CenterDeleted = "CENTER_DELETED";
    public const string CenterSwitched = "CENTER_SWITCHED";
    public const string SemesterCreated = "SEMESTER_CREATED";
    public const string ItAdminCreated = "IT_ADMIN_CREATED";
    public const string ItAdminUpdated = "IT_ADMIN_UPDATED";
    public const string CenterManagerManaged = "CENTER_MANAGER_MANAGED";
    public const string FamilyAccountsProvisioned = "FAMILY_ACCOUNTS_PROVISIONED";
    public const string TransferConfirmationReviewed = "TRANSFER_CONFIRMATION_REVIEWED";
    public const string AdmissionLeadConverted = "ADMISSION_LEAD_CONVERTED";
}

public static class UiTemplateDefaults
{
    public const string Template = "minimal-bento";
    public const string ColorMode = "light";
    public const string AccentTheme = "emerald";
    public const string LogoIcon = "auto_stories";
}
