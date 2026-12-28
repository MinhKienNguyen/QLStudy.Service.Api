using System.Text.Json.Serialization;

namespace QLStudy.Domain.Entities;

public class ClassLessonLog : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public int ClassId { get; set; }
    public DateTime SessionDate { get; set; }
    public string Topic { get; set; } = string.Empty;
    public string Homework { get; set; } = string.Empty;
    public string? MaterialUrl { get; set; }
    public string? TeacherNotes { get; set; }
    public string UpdatedByName { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Center? Center { get; set; }

    [JsonIgnore]
    public Class? Class { get; set; }
}
