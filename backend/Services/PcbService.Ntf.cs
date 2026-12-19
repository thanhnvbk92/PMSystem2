using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using NpgsqlTypes;
using PMSystem2.Api.Models;

namespace PMSystem2.Api.Services
{
    /// <summary>
    /// NTF (No-Trouble-Found) analytics matrix — the same shape as the retest BI matrix
    /// (<see cref="GetBiMatrixAsync"/>) but built on the PID-Station cohort instead of every
    /// test attempt.
    ///
    /// Cohort = rows of pcb_ntf_summaries whose first_test_time falls in the period and that match
    /// the filters (one row per PID + Station). "NG" = the PID failed at least once at that Station
    /// (ever_ng); when an error code is selected it is the PID-Stations whose FIRST NG was that code.
    /// "OK" = never NG at that Station. Yield = OK / Total.
    ///
    /// Breakdowns mirror the retest matrix. The Machine breakdown is special: the summary only keeps
    /// the jig (and error code) of the FIRST NG, so "Machine" is the distribution of NTF-NG units by
    /// that first-NG jig, and the Channel filter narrows to that jig (OK units have no jig).
    ///
    /// Time convention matches CohortQualityAsync: the page sends the factory clock with a UTC marker;
    /// first_test_time is the real instant, so the bounds are the factory wall clock at the server
    /// offset and the trend buckets read the factory wall (first_test_time AT TIME ZONE TimeZone).
    /// </summary>
    public partial class PcbService
    {
        public async Task<BiAnalyticsMatrixDto> GetNtfMatrixAsync(
            int? lineId = null,
            int? stationId = null,
            int? channelId = null,
            int? modelId = null,
            string? errorCode = null,
            string? jobFile = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            int hours = 24)
        {
            var requestedEnd = endDate ?? DateTime.UtcNow;
            var requestedStart = startDate ?? requestedEnd.AddHours(-hours);
            var span = requestedEnd - requestedStart;
            string unit = span.TotalDays > 180 ? "month" : span.TotalHours > 48 ? "day" : "hour";

            long cacheStartTicks = span.TotalHours > 48 ? requestedStart.Date.Ticks : requestedStart.Ticks;
            long cacheEndTicks = span.TotalHours > 48
                ? new DateTime(requestedEnd.Year, requestedEnd.Month, requestedEnd.Day,
                    requestedEnd.Hour, requestedEnd.Minute / 15 * 15, 0).Ticks
                : requestedEnd.Ticks;
            var cacheKey = string.Join('|', "ntf-matrix-v1", lineId, stationId, channelId, modelId,
                errorCode ?? "", jobFile ?? "", cacheStartTicks, cacheEndTicks, hours);
            if (_memoryCache.TryGetValue<BiAnalyticsMatrixDto>(cacheKey, out var cached) && cached != null)
                return cached;

            var stations = await _masterDataService.GetStationsAsync();
            var lines = await _masterDataService.GetLinesAsync();
            var channels = await _masterDataService.GetChannelsAsync();

            var connectionString = _db.Database.GetConnectionString()!;
            var inspectType = _inspectTimeType ??= await ScalarTextAsync(connectionString, @"
                SELECT data_type FROM information_schema.columns
                WHERE table_name = 'pcb_results' AND column_name = 'inspect_time' LIMIT 1") ?? "";
            bool tz = inspectType == "timestamp with time zone";
            string Bound(string name) => tz ? $"@{name}" : $"(@{name} AT TIME ZONE current_setting('TimeZone'))";
            NpgsqlParameter BoundParam(string name, DateTime wall) => tz
                ? new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
                    { Value = new DateTimeOffset(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified),
                        TimeZoneInfo.Local.GetUtcOffset(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified))).ToUniversalTime() }
                : new NpgsqlParameter(name, NpgsqlDbType.Timestamp)
                    { Value = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified) };

            int[]? scopeStations = stationId.HasValue
                ? new[] { stationId.Value }
                : lineId.HasValue
                    ? stations.Where(s => s.LineId == lineId.Value).Select(s => s.Id).ToArray()
                    : null;

            // Scope WHERE (excludes the error-code cross-filter, which only narrows NG counting).
            var where = "pid <> 'None'";
            if (startDate.HasValue) where += $" AND first_test_time >= {Bound("from")}";
            if (endDate.HasValue) where += $" AND first_test_time <= {Bound("to")}";
            if (scopeStations != null) where += " AND station_id = ANY(@stations)";
            if (channelId.HasValue) where += " AND first_ng_channel_id = @cid";
            if (modelId.HasValue) where += " AND model_id = @mid";
            if (!string.IsNullOrWhiteSpace(jobFile)) where += " AND job_file = @job";

            bool hasErr = !string.IsNullOrWhiteSpace(errorCode);
            string ngExpr = hasErr ? "(ever_ng AND first_ng_error_code = @err)" : "ever_ng";

            // Fresh parameter list per command (an NpgsqlParameter cannot be shared across commands).
            // includeErr adds @err only for SQL that references it, so Npgsql never sees an unused one.
            List<NpgsqlParameter> Pars(bool includeErr)
            {
                var ps = new List<NpgsqlParameter>();
                if (startDate.HasValue) ps.Add(BoundParam("from", startDate.Value));
                if (endDate.HasValue) ps.Add(BoundParam("to", endDate.Value));
                if (scopeStations != null) ps.Add(new NpgsqlParameter("stations", scopeStations));
                if (channelId.HasValue) ps.Add(new NpgsqlParameter("cid", channelId.Value));
                if (modelId.HasValue) ps.Add(new NpgsqlParameter("mid", modelId.Value));
                if (!string.IsNullOrWhiteSpace(jobFile)) ps.Add(new NpgsqlParameter("job", jobFile));
                if (includeErr && hasErr) ps.Add(new NpgsqlParameter("err", errorCode!));
                return ps;
            }

            async Task<List<object[]>> RunAsync(string sql, bool includeErr)
            {
                var rows = new List<object[]>();
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
                cmd.Parameters.AddRange(Pars(includeErr).ToArray());
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var r = new object[reader.FieldCount];
                    reader.GetValues(r);
                    rows.Add(r);
                }
                return rows;
            }

            static long L(object v) => v is DBNull ? 0 : Convert.ToInt64(v);
            static int I(object v) => v is DBNull ? 0 : Convert.ToInt32(v);
            static double Yield(long total, long ok) => total > 0 ? Math.Round((double)ok / total * 100.0, 2) : 0.0;

            // 1 + 3. Per-station (→ summary, station stats, line stats).
            var stationRows = await RunAsync($@"
                SELECT station_id,
                       count(*) AS total,
                       count(*) FILTER (WHERE NOT ever_ng) AS ok,
                       count(*) FILTER (WHERE {ngExpr}) AS ng
                FROM pcb_ntf_summaries WHERE {where} GROUP BY station_id", includeErr: true);

            long totalInspected = 0, totalOk = 0, totalNg = 0;
            var stationStats = new List<StationYieldStatDto>();
            foreach (var r in stationRows)
            {
                int sid = I(r[0]); long t = L(r[1]), ok = L(r[2]), ng = L(r[3]);
                totalInspected += t; totalOk += ok; totalNg += ng;
                var st = stations.FirstOrDefault(s => s.Id == sid);
                int lId = st?.LineId ?? 0;
                stationStats.Add(new StationYieldStatDto(sid, st?.Name ?? $"Station {sid}", lId,
                    lines.FirstOrDefault(l => l.Id == lId)?.Name ?? $"Line {lId}", t, ok, ng, Yield(t, ok)));
            }
            double overallYieldRate = Yield(totalInspected, totalOk);

            var lineStats = stationStats
                .GroupBy(s => new { s.LineId, s.LineName })
                .Select(g => new LineYieldStatDto(g.Key.LineId, g.Key.LineName,
                    g.Sum(x => x.Total), g.Sum(x => x.Ok), g.Sum(x => x.Ng),
                    Yield(g.Sum(x => x.Total), g.Sum(x => x.Ok))))
                .OrderBy(l => l.LineName).ToList();

            stationStats = stationStats
                .OrderByDescending(r => r.Total > 0 ? (double)r.Ng / r.Total : 0.0)
                .ThenByDescending(r => r.Ng).Take(10).ToList();

            // 2. Time trend (+ per-line contribution), bucketed on the factory wall clock.
            var trendRows = await RunAsync($@"
                SELECT bkt, station_id,
                       count(*) AS total,
                       count(*) FILTER (WHERE NOT ever_ng) AS ok,
                       count(*) FILTER (WHERE {ngExpr}) AS ng
                FROM (SELECT *, date_trunc('{unit}', first_test_time AT TIME ZONE current_setting('TimeZone')) AS bkt
                      FROM pcb_ntf_summaries WHERE {where}) s
                GROUP BY bkt, station_id ORDER BY bkt", includeErr: true);

            var byBucket = trendRows
                .Select(r => new { Bkt = (DateTime)r[0], Sid = I(r[1]), Total = L(r[2]), Ok = L(r[3]), Ng = L(r[4]) })
                .GroupBy(x => new DateTime(((DateTime)x.Bkt).Year, ((DateTime)x.Bkt).Month, ((DateTime)x.Bkt).Day,
                    unit == "hour" ? ((DateTime)x.Bkt).Hour : 0, 0, 0, DateTimeKind.Utc))
                .OrderBy(g => g.Key).ToList();

            var timeTrend = byBucket.Select(g =>
            {
                long t = g.Sum(x => x.Total), ok = g.Sum(x => x.Ok), ng = g.Sum(x => x.Ng);
                var contributions = g
                    .GroupBy(x => stations.FirstOrDefault(s => s.Id == x.Sid)?.LineId ?? 0)
                    .Select(lg =>
                    {
                        long lt = lg.Sum(x => x.Total), lng = lg.Sum(x => x.Ng);
                        return new LineDefectContributionDto(lg.Key,
                            lines.FirstOrDefault(l => l.Id == lg.Key)?.Name ?? $"Line {lg.Key}",
                            lt, lng, lt > 0 ? Math.Round(lng * 100.0 / lt, 4) : 0,
                            t > 0 ? Math.Round(lng * 100.0 / t, 4) : 0);
                    })
                    .Where(x => x.NgCount > 0).OrderByDescending(x => x.ContributionRate).ToList();
                return new HourlyStatDto(g.Key, lineId ?? 0, stationId ?? 0, t, ok, ng, Yield(t, ok), contributions);
            }).ToList();

            // 4. Machine: distribution of NTF-NG units by the jig of their first NG.
            var machineRows = await RunAsync($@"
                SELECT first_ng_channel_id AS cid, count(*) AS ng
                FROM pcb_ntf_summaries
                WHERE {where} AND first_ng_channel_id IS NOT NULL AND {ngExpr}
                GROUP BY first_ng_channel_id", includeErr: true);
            var machineStats = machineRows.Select(r =>
            {
                int cid = I(r[0]); long ng = L(r[1]);
                var ch = channels.FirstOrDefault(c => c.Id == cid);
                var st = stations.FirstOrDefault(s => s.Id == ch?.StationId);
                return new ChannelYieldStatDto(cid, ch?.Name ?? $"Channel #{cid}", ch?.IpAddress ?? "",
                    ch?.StationId ?? 0, st?.Name ?? "Unknown Station", st?.LineId ?? 0,
                    lines.FirstOrDefault(l => l.Id == st?.LineId)?.Name ?? "Unknown Line",
                    ng, 0, ng, 0.0);
            }).OrderByDescending(r => r.Ng).Take(10).ToList();

            // 5. Defect pareto by first-NG error code (all NTF-NG, independent of the error-code filter).
            var defectRows = await RunAsync($@"
                SELECT COALESCE(first_ng_error_code, 'DEFECT_UNSPECIFIED') AS code, count(*) AS cnt
                FROM pcb_ntf_summaries WHERE {where} AND ever_ng
                GROUP BY COALESCE(first_ng_error_code, 'DEFECT_UNSPECIFIED')
                ORDER BY cnt DESC LIMIT 20", includeErr: false);
            long defectTotal = defectRows.Sum(r => L(r[1]));
            var defectStats = defectRows.Select(r => new DefectParetoStatDto((string)r[0], L(r[1]),
                defectTotal > 0 ? Math.Round(L(r[1]) * 100.0 / defectTotal, 2) : 0.0)).ToList();

            // 6. Model stats.
            var modelRows = await RunAsync($@"
                SELECT model_id,
                       count(*) AS total,
                       count(*) FILTER (WHERE NOT ever_ng) AS ok,
                       count(*) FILTER (WHERE {ngExpr}) AS ng
                FROM pcb_ntf_summaries WHERE {where} AND model_id IS NOT NULL
                GROUP BY model_id", includeErr: true);
            var models = await _masterDataService.GetModelsAsync();
            var modelStats = modelRows.Select(r =>
            {
                int mid = I(r[0]); long t = L(r[1]), ok = L(r[2]), ng = L(r[3]);
                return new ModelYieldStatDto(mid, models.FirstOrDefault(m => m.Id == mid)?.Name ?? $"Model #{mid}",
                    t, ok, ng, Yield(t, ok), t > 0 ? Math.Round(ng * 100.0 / t, 2) : 0.0);
            }).Where(x => x.Total >= 10)
              .OrderByDescending(x => x.DefectRate).ThenByDescending(x => x.Ng).ToList();

            // 7. Job file stats.
            var jobRows = await RunAsync($@"
                SELECT COALESCE(job_file, 'DEFAULT_JOB') AS job,
                       count(*) AS total,
                       count(*) FILTER (WHERE NOT ever_ng) AS ok,
                       count(*) FILTER (WHERE {ngExpr}) AS ng
                FROM pcb_ntf_summaries WHERE {where}
                GROUP BY COALESCE(job_file, 'DEFAULT_JOB')", includeErr: true);
            var jobFileStats = jobRows.Select(r =>
            {
                string job = (string)r[0]; long t = L(r[1]), ok = L(r[2]), ng = L(r[3]);
                return new JobFileYieldStatDto(job, t, ok, ng, Yield(t, ok),
                    t > 0 ? Math.Round(ng * 100.0 / t, 2) : 0.0);
            }).Where(g => g.Total >= 10)
              .OrderByDescending(g => g.DefectRate).ThenByDescending(g => g.Ng).ThenBy(g => g.JobFile)
              .Take(15).ToList();

            var matrix = new BiAnalyticsMatrixDto(totalInspected, totalOk, totalNg, overallYieldRate,
                timeTrend, lineStats, modelStats, stationStats, machineStats, defectStats, jobFileStats);
            _memoryCache.Set(cacheKey, matrix, new Microsoft.Extensions.Caching.Memory.MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = span.TotalHours > 48 ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(2),
                SlidingExpiration = span.TotalHours > 48 ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(45)
            });
            return matrix;
        }
    }
}
