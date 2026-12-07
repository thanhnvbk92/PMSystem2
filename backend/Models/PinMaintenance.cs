using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PMSystem2.Api.Models
{
    // Catalog of wear-part types (pin / fakra). Lifetime in number of insertions.
    [Table("pin_parts")]
    public class PinPart
    {
        [Key, Column("id")] public int Id { get; set; }
        [Required, MaxLength(50), Column("code")] public string Code { get; set; } = string.Empty;
        [Required, MaxLength(100), Column("name")] public string Name { get; set; } = string.Empty;
        [Required, MaxLength(20), Column("category")] public string Category { get; set; } = "pin"; // pin | fakra
        [Column("default_lifetime")] public int DefaultLifetime { get; set; }
        [Column("enabled")] public bool Enabled { get; set; } = true;
        [Column("updated_at")] public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    // A jig of a station: one 'body' (shared by all models on the channel) plus
    // zero or more 'insert' jigs (each used by a set of models).
    [Table("station_jigs")]
    public class StationJig
    {
        [Key, Column("id")] public long Id { get; set; }
        [Column("station_id")] public int StationId { get; set; }
        [Required, MaxLength(100), Column("name")] public string Name { get; set; } = string.Empty;
        [Required, MaxLength(20), Column("scope")] public string Scope { get; set; } = "body"; // body | insert
        [Column("enabled")] public bool Enabled { get; set; } = true;
        [Column("note")] public string? Note { get; set; }
        [Column("created_at")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(StationId))] public Station? Station { get; set; }
        public ICollection<StationJigModel> Models { get; set; } = new List<StationJigModel>();
        public ICollection<StationJigBom> Bom { get; set; } = new List<StationJigBom>();
    }

    // Which models use an 'insert' jig (body jig = all models, no rows needed).
    [Table("station_jig_models")]
    public class StationJigModel
    {
        [Key, Column("id")] public long Id { get; set; }
        [Column("station_jig_id")] public long StationJigId { get; set; }
        [Column("model_id")] public int ModelId { get; set; }

        [ForeignKey(nameof(StationJigId))] public StationJig? StationJig { get; set; }
        [ForeignKey(nameof(ModelId))] public ModelItem? Model { get; set; }
    }

    // A wear part on a jig, with optional per-jig lifetime override.
    [Table("station_jig_bom")]
    public class StationJigBom
    {
        [Key, Column("id")] public long Id { get; set; }
        [Column("station_jig_id")] public long StationJigId { get; set; }
        [Column("pin_part_id")] public int PinPartId { get; set; }
        [Column("quantity")] public int Quantity { get; set; } = 1;
        [Column("lifetime_override")] public int? LifetimeOverride { get; set; }
        [Column("enabled")] public bool Enabled { get; set; } = true;
        [Column("note")] public string? Note { get; set; }

        [ForeignKey(nameof(StationJigId))] public StationJig? StationJig { get; set; }
        [ForeignKey(nameof(PinPartId))] public PinPart? PinPart { get; set; }
    }

    // One recorded replacement of a (channel, jig, part). baseline_count = cumulative
    // insertions counted for that part on the channel at reset time.
    [Table("pin_reset_events")]
    public class PinResetEvent
    {
        [Key, Column("id")] public long Id { get; set; }
        [Column("channel_id")] public int ChannelId { get; set; }
        [Column("station_jig_id")] public long StationJigId { get; set; }
        [Column("pin_part_id")] public int PinPartId { get; set; }
        [Column("reset_at")] public DateTime ResetAt { get; set; } = DateTime.UtcNow;
        [Column("baseline_count")] public long BaselineCount { get; set; }
        [MaxLength(120), Column("operator")] public string? Operator { get; set; }
        [Required, MaxLength(20), Column("source")] public string Source { get; set; } = "web"; // estimate | client | web
        [Column("note")] public string? Note { get; set; }
        [Column("created_at")] public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(ChannelId))] public Channel? Channel { get; set; }
        [ForeignKey(nameof(StationJigId))] public StationJig? StationJig { get; set; }
        [ForeignKey(nameof(PinPartId))] public PinPart? PinPart { get; set; }
    }

    // ---- DTOs / request records ----
    public record PinPartDto(int Id, string Code, string Name, string Category, int DefaultLifetime, bool Enabled);
    public record UpdatePinPartRequest(string Name, int DefaultLifetime, bool Enabled);

    public record StationJigBomDto(long Id, long StationJigId, int PinPartId, string PinPartCode, string PinPartName,
        string Category, int Quantity, int? LifetimeOverride, int EffectiveLifetime, bool Enabled, string? Note);

    public record StationJigDto(long Id, int StationId, string StationName, string LineName, string Name, string Scope,
        bool Enabled, string? Note, List<int> ModelIds, List<string> ModelNames, List<StationJigBomDto> Bom);

    public record UpsertStationJigRequest(long? Id, int StationId, string Name, string Scope, bool Enabled, string? Note);
    public record UpsertStationJigBomRequest(long? Id, long StationJigId, int PinPartId, int Quantity,
        int? LifetimeOverride, bool Enabled, string? Note);

    // One wear item = (channel, jig, part) with computed status.
    public record PinWearStatusDto(int ChannelId, string JigName, long StationJigId, string Scope,
        int StationId, string StationName, int LineId, string LineName,
        int PinPartId, string PinPartCode, string PinPartName,
        long Lifetime, long? Used, long? Remaining, double? RatePerDay, DateTime? DueDate, double? DaysToDue,
        string State, DateTime? LastResetAt, string? LastResetSource, List<string> Models);

    public record PinResetEventDto(long Id, int ChannelId, string JigName, long StationJigId, string Scope,
        string StationName, string LineName, int PinPartId, string PinPartCode, string PinPartName,
        DateTime ResetAt, long BaselineCount, string? Operator, string Source, string? Note);

    public record ResetPinRequest(int ChannelId, long StationJigId, string PinCode, string? Operator, string? Note, string? Source);
}
