using System.Text.Json.Serialization;

namespace QLStudy.Domain.Entities;

public class StudyCard : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public string ShareCode { get; set; } = string.Empty;
    public string SubjectName { get; set; } = "Toán";
    public string GradeLevel { get; set; } = "Lớp 6";
    public string TopicName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string CardHighlightFormula { get; set; } = string.Empty;
    public string ContentJson { get; set; } = "{}";
    public bool IsPublished { get; set; } = true;
    public int ViewCount { get; set; }
    public int AttemptCount { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Center? Center { get; set; }
}
