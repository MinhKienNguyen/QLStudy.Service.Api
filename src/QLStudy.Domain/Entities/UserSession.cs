using System.Text.Json.Serialization;

namespace QLStudy.Domain.Entities;

public class UserSession : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public int UserId { get; set; }
    public string SessionKey { get; set; } = string.Empty;
    public string TokenFamily { get; set; } = string.Empty;

    [JsonIgnore]
    public string RefreshTokenHash { get; set; } = string.Empty;

    [JsonIgnore]
    public string? PreviousRefreshTokenHash { get; set; }

    public DateTime? RotatedAt { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastActiveAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public bool IsRevoked { get; set; }
    public string? RevokedReason { get; set; }

    [JsonIgnore]
    public User? User { get; set; }

    [JsonIgnore]
    public Center? Center { get; set; }
}
