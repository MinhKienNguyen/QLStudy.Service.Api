using System.Text.Json.Serialization;
using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Entities;

public class SecurityAuditLog : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public int? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string ActorRole { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Severity { get; set; } = AuditSeverities.Info;
    public string? TargetDisplay { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public string? DeviceInfo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Center? Center { get; set; }
}
