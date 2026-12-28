using System.Text.Json.Serialization;

namespace QLStudy.Domain.Entities;

public class StudyCardAttempt : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public int StudyCardId { get; set; }
    public int? StudentId { get; set; }
    public string StudentDisplayName { get; set; } = string.Empty;
    public string? ClassName { get; set; }
    public int CorrectCount { get; set; }
    public int TotalQuestions { get; set; }
    public decimal Score10 { get; set; }
    public DateTime CompletedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Center? Center { get; set; }

    [JsonIgnore]
    public StudyCard? StudyCard { get; set; }
}
