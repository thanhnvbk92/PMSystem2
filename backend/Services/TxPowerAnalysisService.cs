using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using PMSystem2.Api.Data;

namespace PMSystem2.Api.Services;

/// <summary>One TxPower band: the spread of its measured values over the selected scope.</summary>
public sealed record TxPowerBandDto(
    string StepName, string Band, string? Tech, long Count,
    double Mean, double Std, double Min, double Max, double P5, double P95,
    double? SpecMin, double? SpecMax, long OutOfSpec, double PassRate, double? Cpk,
    double HistLo, double HistHi, int[] Histogram);

public sealed record TxPowerDispersionDto(DateTime From, DateTime To, int Bins, long TotalValues, List<TxPowerBandDto> Bands);

/// <summary>
/// Dispersion of the TxPower measurements, one row per band (the step itself is the band, e.g.
/// "NR5G_MaxPower_Bandn77_Tx Power", "GSM900 TX POWER"). Reads the raw measurements from test_steps
/// for the pcb_results in scope; a temp table scans test_steps once, then the stats and the histogram
/// are read from it. A partial index on test_steps makes it fast (see GetIndexSql); without it the
/// query still works but scans more. Results are cached briefly per scope.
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
        "INCLUDE (step_name, step_type, value, spec_min, spec_max) WHERE step_name ~* 'tx[ _]?power'";

    private const int Bins = 24;
    // Values this low are a "not measured" sentinel (e.g. -999), not a real reading.
    private const double ValueFloor = -900;

    public async Task<TxPowerDispersionDto> GetDispersionAsync(
        int? lineId, int? stationId, int? channelId, DateTime? startDate, DateTime? endDate, CancellationToken ct)
    {
        var from = startDate ?? DateTime.Now.AddHours(-8);
        var to = endDate ?? DateTime.Now;
        var cacheKey = $"txpower:{lineId}:{stationId}:{channelId}:{from.Ticks}:{to.Ticks}";
        if (_cache.TryGetValue<TxPowerDispersionDto>(cacheKey, out var cached) && cached != null) return cached;

        int[]? stationIds = stationId.HasValue
            ? new[] { stationId.Value }
            : lineId.HasValue
                ? (await _master.GetStationsAsync()).Where(s => s.LineId == lineId.Value).Select(s => s.Id).ToArray()
                : null;

        var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync(ct);
        try
        {
            // The factory clock is stored with a UTC marker; the page sends it the same way.
            var fromTs = NormalizeToUtcMarker(from);
            var toTs = NormalizeToUtcMarker(to);

            await using (var drop = conn.CreateCommand())
            {
                drop.CommandText = "DROP TABLE IF EXISTS tx_vals";
                await drop.ExecuteNonQueryAsync(ct);
            }

            var scope = "SELECT p.id FROM pcb_results p WHERE p.inspect_time >= @from AND p.inspect_time <= @to";
            if (stationIds != null) scope += " AND p.station_id = ANY(@stations)";
            if (channelId.HasValue) scope += " AND p.channel_id = @channel";

            await using (var make = conn.CreateCommand())
            {
                make.CommandTimeout = 300;
                make.CommandText = $@"
                    CREATE TEMP TABLE tx_vals AS
                    WITH scope AS ({scope})
                    SELECT t.step_name, t.step_type,
                           t.value::double precision AS v,
                           NULLIF(t.spec_min, '')::double precision AS smin,
                           NULLIF(t.spec_max, '')::double precision AS smax
                    FROM test_steps t JOIN scope s ON s.id = t.pcb_result_id
                    WHERE t.step_name ~* 'tx[ _]?power'
                      AND t.value ~ '^-?[0-9]+(\.[0-9]+)?$'
                      AND t.value::double precision > {ValueFloor.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                make.Parameters.Add(new NpgsqlParameter("from", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = fromTs });
                make.Parameters.Add(new NpgsqlParameter("to", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = toTs });
                if (stationIds != null) make.Parameters.Add(new NpgsqlParameter("stations", stationIds));
                if (channelId.HasValue) make.Parameters.Add(new NpgsqlParameter("channel", channelId.Value));
                await make.ExecuteNonQueryAsync(ct);
            }

            var bands = new Dictionary<string, Band>();
            long total = 0;
            await using (var stats = conn.CreateCommand())
            {
                stats.CommandTimeout = 120;
                stats.CommandText = @"
                    SELECT step_name, max(step_type) AS tech, count(*) AS n,
                           avg(v) AS mean, coalesce(stddev_samp(v), 0) AS sd,
                           min(v) AS lo, max(v) AS hi,
                           percentile_cont(0.05) WITHIN GROUP (ORDER BY v) AS p5,
                           percentile_cont(0.95) WITHIN GROUP (ORDER BY v) AS p95,
                           min(smin) AS smin, max(smax) AS smax,
                           count(*) FILTER (WHERE smin IS NOT NULL AND v < smin)
                             + count(*) FILTER (WHERE smax IS NOT NULL AND v > smax) AS oos
                    FROM tx_vals GROUP BY step_name";
                await using var r = await stats.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var name = r.GetString(0);
                    var b = new Band
                    {
                        StepName = name,
                        Tech = r.IsDBNull(1) ? null : r.GetString(1),
                        Count = r.GetInt64(2),
                        Mean = r.GetDouble(3),
                        Std = r.GetDouble(4),
                        Min = r.GetDouble(5),
                        Max = r.GetDouble(6),
                        P5 = r.GetDouble(7),
                        P95 = r.GetDouble(8),
                        SpecMin = r.IsDBNull(10) ? null : r.GetDouble(10),
                        SpecMax = r.IsDBNull(11) ? null : r.GetDouble(11),
                        OutOfSpec = r.GetInt64(12),
                        Hist = new int[Bins]
                    };
                    bands[name] = b;
                    total += b.Count;
                }
            }

            if (bands.Count > 0)
            {
                await using var hist = conn.CreateCommand();
                hist.CommandTimeout = 120;
                hist.CommandText = $@"
                    WITH b AS (SELECT step_name, min(v) lo, max(v) hi FROM tx_vals GROUP BY step_name)
                    SELECT v.step_name,
                           width_bucket(v.v, b.lo, b.hi + 1e-9, {Bins}) AS bucket, count(*) AS c
                    FROM tx_vals v JOIN b USING (step_name)
                    WHERE b.hi > b.lo
                    GROUP BY 1, 2";
                await using var r = await hist.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    if (!bands.TryGetValue(r.GetString(0), out var b)) continue;
                    var bucket = r.GetInt32(1);
                    var idx = Math.Clamp(bucket - 1, 0, Bins - 1);
                    b.Hist[idx] += (int)Math.Min(int.MaxValue, r.GetInt64(2));
                }
            }

            var list = bands.Values
                .Select(b => new TxPowerBandDto(
                    b.StepName, BandLabel(b.StepName), b.Tech, b.Count,
                    Round(b.Mean), Round(b.Std), Round(b.Min), Round(b.Max), Round(b.P5), Round(b.P95),
                    b.SpecMin.HasValue ? Round(b.SpecMin.Value) : null,
                    b.SpecMax.HasValue ? Round(b.SpecMax.Value) : null,
                    b.OutOfSpec, b.Count > 0 ? Round((b.Count - b.OutOfSpec) * 100.0 / b.Count) : 0,
                    Cpk(b), Round(b.Min), Round(b.Max), b.Hist))
                .OrderByDescending(b => b.Count)
                .ToList();

            var result = new TxPowerDispersionDto(from, to, Bins, total, list);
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

    private static DateTime NormalizeToUtcMarker(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };

    private static double Round(double v) => Math.Round(v, 3);

    /// <summary>Process capability: how the spread sits inside the spec window (null without specs or spread).</summary>
    private static double? Cpk(Band b)
    {
        if (b.Std <= 0 || b.SpecMin is not double lo || b.SpecMax is not double hi || hi <= lo) return null;
        var cpu = (hi - b.Mean) / (3 * b.Std);
        var cpl = (b.Mean - lo) / (3 * b.Std);
        return Math.Round(Math.Min(cpu, cpl), 2);
    }

    /// <summary>A short band name from the step name (drops the "Tx Power" tail and FTM/MaxPower noise).</summary>
    private static string BandLabel(string stepName)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(stepName, @"(?i)[ _]?tx[ _]?power", "");
        s = s.Replace("_FTM_TxPower", "").Replace("MaxPower_", "").Replace("_", " ").Trim();
        return string.IsNullOrWhiteSpace(s) ? stepName : s;
    }

    private sealed class Band
    {
        public string StepName = "";
        public string? Tech;
        public long Count;
        public double Mean, Std, Min, Max, P5, P95;
        public double? SpecMin, SpecMax;
        public long OutOfSpec;
        public int[] Hist = Array.Empty<int>();
    }
}
