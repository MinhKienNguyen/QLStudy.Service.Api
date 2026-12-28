using System.Text.Json.Serialization;
using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Entities;

public class AdmissionLead : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string? ParentName { get; set; }
    public string? GradeOrNote { get; set; }
    public int? TargetSubjectId { get; set; }
    public int? TrialClassId { get; set; }
    public DateTime? TrialDate { get; set; }
    public string Status { get; set; } = AdmissionStatuses.New;
    public string? TeacherFeedback { get; set; }
    public int? ConvertedStudentId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Center? Center { get; set; }

    [JsonIgnore]
    public Subject? TargetSubject { get; set; }

    [JsonIgnore]
    public Class? TrialClass { get; set; }
}
