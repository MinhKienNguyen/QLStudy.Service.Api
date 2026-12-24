using System.Text.Json.Serialization;
using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Entities;

public class Center
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? LogoUrl { get; set; }
    public string LogoIcon { get; set; } = UiTemplateDefaults.LogoIcon;
    public string UiTemplate { get; set; } = UiTemplateDefaults.Template;
    public string UiColorMode { get; set; } = UiTemplateDefaults.ColorMode;
    public string UiAccentTheme { get; set; } = UiTemplateDefaults.AccentTheme;
    public string? UiBackgroundColor { get; set; }
    public string? Domain { get; set; }
    public string Status { get; set; } = EntityStatuses.Active;
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountName { get; set; }
    public string? PaymentQrCode { get; set; }

    [JsonIgnore]
    public string? PayOSClientId { get; set; }

    [JsonIgnore]
    public string? PayOSApiKey { get; set; }

    [JsonIgnore]
    public string? PayOSChecksumKey { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
