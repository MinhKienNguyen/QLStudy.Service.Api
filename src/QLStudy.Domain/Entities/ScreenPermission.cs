using System.Text.Json.Serialization;

namespace QLStudy.Domain.Entities;

public class ScreenPermission : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string ScreenKey { get; set; } = string.Empty;
    public bool IsAllowed { get; set; }

    [JsonIgnore]
    public Center? Center { get; set; }
}
