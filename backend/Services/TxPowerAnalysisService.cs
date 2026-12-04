using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using PMSystem2.Api.Data;

namespace PMSystem2.Api.Services;

/// <summary>One channel (jig) within a band: the spread of its TxPower measurements.</summary>
public sealed record TxPowerChannelDto(
    int ChannelId, string ChannelName, string? Station, string? Line, long Count,
    double Mean, double Std, double Min, double Max, double P5, double P95,
    long OutOfSpec, double PassRate, double? Cpk);

/// <summary>One TxPower band of one model group (spec can differ per model group), with its channels.</summary>
public sealed record TxPowerBandDto(
    int? ModelGroupId, string ModelGroup, string StepName, string Band, string? Tech, double? SpecMin, double? SpecMax,
    long Count, double Mean, double Std, double Min, double Max, double? Cpk,
    List<TxPowerChannelDto> Channels);

public sealed record TxPowerDispersionDto(DateTime From, DateTime To, long TotalValues, List<TxPowerBandDto> Bands);

/// <summary>
/// Dispersion of the TxPower measurements, per band (the measured step, e.g. "NR5G_MaxPower_Bandn77_Tx
/// Power") and, inside each band, per channel (jig), so jigs can be compared. Reads the raw
/// measurements from test_steps for the pcb_results in scope; a temp table scans test_steps once, then
/// one GROUPING SETS query gives the band total and each channel. A partial index on test_steps makes
/// it fast (see IndexSql); without it the query still works but scans more. Cached briefly per scope.
/// </summary>
public sealed class TxPowerAnalysisService
{
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly IMasterDataService _master;

    public TxPowerAnalysisService(AppDbContext db, IMemoryCache cache, IMasterDataService master)
    {
        _db = db;
        _cache = cache;
        _master = master;
    }

    /// <summary>Optional speed-up index; the user runs it once (CONCURRENTLY) when convenient.</summary>
    public const string IndexSql =
        "CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_test_steps_txpower ON test_steps (pcb_result_id) " +
        "INCLUDE (step_name, step_type, value, spec_min, spec_max) WHERE step_name ~* 'tx[ _]?(power|pwr)'";

    // Values this low are a "not measured" sentinel (e.g. -999), not a real reading.
    private const double ValueFloor = -900;

    public async Task<TxPowerDispersionDto> GetDispersionAsync(
        int? lineId, int? stationId, int? channelId, DateTime? startDate, DateTime? endDate, CancellationToken ct)
    {
        var from = startDate ?? DateTime.Now.AddHours(-8);
        var to = endDate ?? DateTime.Now;
        var cacheKey = $"txpower4:{lineId}:{stationId}:{channelId}:{from.Ticks}:{to.Ticks}";
        if (_cache.TryGetValue<TxPowerDispersionDto>(cacheKey, out var cached) && cached != null) return cached;

        int[]? stationIds = stationId.HasValue
            ? new[] { stationId.Value }
            : lineId.HasValue
                ? (await _master.GetStationsAsync()).Where(s => s.LineId == lineId.Value).Select(s => s.Id).ToArray()
                : null;
        var channelsById = (await _master.GetChannelsAsync()).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        var mgNames = (await _master.GetModelGroupsAsync()).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First().Name);

        var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync(ct);
        try
        {
            await using (var drop = conn.CreateCommand())
            {
                drop.CommandText = "DROP TABLE IF EXISTS tx_vals";
                await drop.ExecuteNonQueryAsync(ct);
            }

            var scope = "SELECT p.id, p.channel_id, st.model_group_id AS mg FROM pcb_results p "
                      + "JOIN stations st ON st.id = p.station_id WHERE p.inspect_time >= @from AND p.inspect_time <= @to";
            if (stationIds != null) scope += " AND p.station_id = ANY(@stations)";
            if (channelId.HasValue) scope += " AND p.channel_id = @channel";

            await using (var make = conn.CreateCommand())
            {
                make.CommandTimeout = 300;
                make.CommandText = $@"
                    CREATE TEMP TABLE tx_vals AS
                    WITH scope AS ({scope})
                    SELECT t.step_name, t.step_type, s.channel_id, s.mg,
                           t.value::double precision AS v,
                           NULLIF(t.spec_min, '')::double precision AS smin,
                           NULLIF(t.spec_max, '')::double precision AS smax
                    FROM test_steps t JOIN scope s ON s.id = t.pcb_result_id
                    WHERE t.step_name ~* 'tx[ _]?(power|pwr)'
                      AND t.value ~ '^-?[0-9]+(\.[0-9]+)?$'
                      AND t.value::double precision > {ValueFloor.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                make.Parameters.Add(new NpgsqlParameter("from", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = NormalizeToUtcMarker(from) });
                make.Parameters.Add(new NpgsqlParameter("to", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = NormalizeToUtcMarker(to) });
                if (stationIds != null) make.Parameters.Add(new NpgsqlParameter("stations", stationIds));
                if (channelId.HasValue) make.Parameters.Add(new NpgsqlParameter("channel", channelId.Value));
                await make.ExecuteNonQueryAsync(ct);
            }

            // Band total (channel_id NULL) and one row per channel, in a single pass.
            var bands = new Dictionary<string, BandAcc>();
            await using (var stats = conn.CreateCommand())
            {
                stats.CommandTimeout = 120;
                stats.CommandText = @"
                    SELECT mg, step_name, max(step_type) AS tech, channel_id, count(*) AS n,
                           avg(v) AS mean, coalesce(stddev_samp(v), 0) AS sd, min(v) AS lo, max(v) AS hi,
                           percentile_cont(0.05) WITHIN GROUP (ORDER BY v) AS p5,
                           percentile_cont(0.95) WITHIN GROUP (ORDER BY v) AS p95,
                           min(smin) AS smin, max(smax) AS smax,
                           count(*) FILTER (WHERE smin IS NOT NULL AND v < smin)
                             + count(*) FILTER (WHERE smax IS NOT NULL AND v > smax) AS oos
                    FROM tx_vals
                    GROUP BY GROUPING SETS ((mg, step_name), (mg, step_name, channel_id))";
                await using var r = await stats.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var mg = r.IsDBNull(0) ? (int?)null : r.GetInt32(0);
                    var name = r.GetString(1);
                    var key = $"{(mg?.ToString() ?? "-")}|{name}";
                    if (!bands.TryGetValue(key, out var acc)) bands[key] = acc = new BandAcc { StepName = name, MgId = mg };
                    var row = new Row
                    {
                        Tech = r.IsDBNull(2) ? null : r.GetString(2),
                        ChannelId = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                        Count = r.GetInt64(4),
                        Mean = r.GetDouble(5),
                        Std = r.GetDouble(6),
                        Min = r.GetDouble(7),
                        Max = r.GetDouble(8),
                        P5 = r.GetDouble(9),
                        P95 = r.GetDouble(10),
                        SpecMin = r.IsDBNull(11) ? null : r.GetDouble(11),
                        SpecMax = r.IsDBNull(12) ? null : r.GetDouble(12),
                        OutOfSpec = r.GetInt64(13),
                    };
                    if (row.ChannelId == null) acc.Total = row; else acc.Channels.Add(row);
                }
            }

            long total = 0;
            var list = new List<TxPowerBandDto>();
            foreach (var acc in bands.Values)
            {
                var t = acc.Total;
                if (t == null) continue;
                total += t.Count;
                var channels = acc.Channels
                    .OrderByDescending(c => c.Std) // the most dispersed jig first
                    .Select(c =>
                    {
                        channelsById.TryGetValue(c.ChannelId!.Value, out var ch);
                        return new TxPowerChannelDto(
                            c.ChannelId!.Value, ch?.Name ?? $"Channel {c.ChannelId}", ch?.StationName, ch?.LineName,
                            c.Count, R(c.Mean), R(c.Std), R(c.Min), R(c.Max), R(c.P5), R(c.P95),
                            c.OutOfSpec, c.Count > 0 ? R((c.Count - c.OutOfSpec) * 100.0 / c.Count) : 0, Cpk(c));
                    })
                    .ToList();
                var mgName = acc.MgId.HasValue && mgNames.TryGetValue(acc.MgId.Value, out var n) ? n : "Không xác định";
                list.Add(new TxPowerBandDto(
                    acc.MgId, mgName, acc.StepName, BandLabel(acc.StepName), t.Tech,
                    t.SpecMin.HasValue ? R(t.SpecMin.Value) : null, t.SpecMax.HasValue ? R(t.SpecMax.Value) : null,
                    t.Count, R(t.Mean), R(t.Std), R(t.Min), R(t.Max), Cpk(t), channels));
            }
            list = list.OrderBy(b => b.ModelGroup).ThenBy(b => b.Band, StringComparer.OrdinalIgnoreCase).ToList();

            var result = new TxPowerDispersionDto(from, to, total, list);
            _cache.Set(cacheKey, result, TimeSpan.FromMinutes(3));
            return result;
        }
        finally
        {
            try
            {
                await using var drop = conn.CreateCommand();
                drop.CommandText = "DROP TABLE IF EXISTS tx_vals";
                await drop.ExecuteNonQueryAsync(ct);
            }
            catch { /* best effort */ }
            if (opened) await conn.CloseAsync();
        }
    }

    private static DateTime NormalizeToUtcMarker(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static double R(double v) => Math.Round(v, 3);

    private static double? Cpk(Row b)
    {
        if (b.Std <= 0 || b.SpecMin is not double lo || b.SpecMax is not double hi || hi <= lo) return null;
        return Math.Round(Math.Min((hi - b.Mean) / (3 * b.Std), (b.Mean - lo) / (3 * b.Std)), 2);
    }

    /// <summary>A short band name: "LTE_MaxPower_Band7_AvgTxPwr" -> "LTE Band7", "GSM900 TX POWER" -> "GSM900".</summary>
    private static string BandLabel(string stepName)
    {
        var re = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        var s = System.Text.RegularExpressions.Regex.Replace(stepName, @"(avg|measured)?[ _]?tx[ _]?(power|pwr)", " ", re);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"maxpower|connected[ _]?v2|connected|ftm|_v2", " ", re);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[ _]+", " ").Trim();
        return string.IsNullOrWhiteSpace(s) ? stepName : s;
    }

    private sealed class BandAcc
    {
        public string StepName = "";
        public int? MgId;
        public Row? Total;
        public readonly List<Row> Channels = new();
    }

    private sealed class Row
    {
        public string? Tech;
        public int? ChannelId;
        public long Count;
        public double Mean, Std, Min, Max, P5, P95;
        public double? SpecMin, SpecMax;
        public long OutOfSpec;
    }
}
