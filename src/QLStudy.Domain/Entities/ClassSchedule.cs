using System.Text.Json.Serialization;

namespace QLStudy.Domain.Entities
{
    public class ClassSchedule : ITenantScoped
    {
        public int Id { get; set; }
        public int CenterId { get; set; }
        public int ClassId { get; set; }
        public string DayOfWeek { get; set; } = string.Empty; // T2, T3, T4, T5, T6, T7, CN
        public string TimeSlot { get; set; } = string.Empty; // e.g., 07:30-09:00
        public string? Room { get; set; }

        [JsonIgnore]
        public Center? Center { get; set; }

        [JsonIgnore]
        public Class? Class { get; set; }
    }
}
