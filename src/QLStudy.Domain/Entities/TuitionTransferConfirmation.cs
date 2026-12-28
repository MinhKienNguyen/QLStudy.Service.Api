using System.Text.Json.Serialization;
using QLStudy.Domain.Constants;

namespace QLStudy.Domain.Entities;

public class TuitionTransferConfirmation : ITenantScoped
{
    public int Id { get; set; }
    public int CenterId { get; set; }
    public int StudentId { get; set; }
    public int? ClassId { get; set; }
    public int TuitionPeriodId { get; set; }
    public decimal AmountThousands { get; set; }
    public string TransferNote { get; set; } = string.Empty;
    public string? ReceiptImageDataUrl { get; set; }
    public string Status { get; set; } = EntityStatuses.Pending;
    public string SubmittedByName { get; set; } = string.Empty;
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

    [JsonIgnore]
    public TuitionPeriod? TuitionPeriod { get; set; }
}
