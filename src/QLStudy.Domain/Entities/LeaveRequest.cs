using System.Text.Json.Serialization;
using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Entities;

public class LeaveRequest : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public int StudentId { get; set; }
    public int ClassId { get; set; }
    public DateTime LeaveDate { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = EntityStatuses.Pending;
    public int? RequestedByUserId { get; set; }
    public string RequestedByName { get; set; } = string.Empty;
    public string? ReviewedByName { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }

    [JsonIgnore]
    public Center? Center { get; set; }

    [JsonIgnore]
    public Student? Student { get; set; }

    [JsonIgnore]
    public Class? Class { get; set; }
}
