using System.Text.Json.Serialization;
using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Entities;

public class User : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;

    [JsonIgnore]
    public string PasswordHash { get; set; } = string.Empty;

    public string Role { get; set; } = UserRoles.Teacher;
    public string Status { get; set; } = EntityStatuses.Active;
    public bool IsSuperAdmin { get; set; }

    [JsonIgnore]
    public string? Token { get; set; }

    [JsonIgnore]
    public int TokenVersion { get; set; } = 1;

    [JsonIgnore]
    public string? RefreshTokenHash { get; set; }

    [JsonIgnore]
    public DateTime? RefreshTokenExpiresAt { get; set; }

    public bool MustChangePassword { get; set; }

    [JsonIgnore]
    public int FailedLoginCount { get; set; }

    [JsonIgnore]
    public DateTime? LockoutEndAt { get; set; }

    public bool TwoFactorEnabled { get; set; }

    [JsonIgnore]
    public string? TwoFactorSecret { get; set; }

    [JsonIgnore]
    public string? TwoFactorRecoveryCodesHash { get; set; }

    public int? StudentId { get; set; }

    [JsonIgnore]
    public Student? Student { get; set; }

    [JsonIgnore]
    public ICollection<Student> AssociatedStudents { get; set; } = new List<Student>();

    [JsonIgnore]
    public Center? Center { get; set; }

    [JsonIgnore]
    public ICollection<UserSubject> UserSubjects { get; set; } = new List<UserSubject>();

    [JsonIgnore]
    public ICollection<UserSession> Sessions { get; set; } = new List<UserSession>();
}
