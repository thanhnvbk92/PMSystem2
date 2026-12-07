using Microsoft.EntityFrameworkCore;
using PMSystem2.Api.Data;
using PMSystem2.Api.Models;

namespace PMSystem2.Api.Services
{
    public interface IPinMaintenanceService
    {
        Task<List<PinWearStatusDto>> GetStatusAsync(int? lineId, int? stationId, int? channelId, string? state);
        Task<PinWearStatusDto> ResetAsync(ResetPinRequest req);
        Task<List<PinResetEventDto>> GetHistoryAsync(int? lineId, int? stationId, int? channelId, string? pinCode, DateTime? from, DateTime? to);

        Task<List<PinPartDto>> GetPartsAsync();
        Task<PinPartDto> UpdatePartAsync(int id, UpdatePinPartRequest req);

        Task<List<StationJigDto>> GetStationJigsAsync(int stationId);
        Task<StationJigDto> UpsertJigAsync(UpsertStationJigRequest req);
        Task DeleteJigAsync(long id);
        Task SetJigModelsAsync(long stationJigId, List<int> modelIds);

        Task<StationJigBomDto> UpsertJigBomAsync(UpsertStationJigBomRequest req);
        Task DeleteJigBomAsync(long id);

        Task<int> SeedScaffoldAsync();
        Task<int> BootstrapAsync();
    }

    public class PinMaintenanceService : IPinMaintenanceService
    {
        private const int WarnDays = 10;
        private const int RateWindowDays = 14;
        // BMW Wave model groups: 5 = Main, 14 = NAD. Used only for scaffold seeding.
        private const int MainModelGroupId = 5;
        private const int NadModelGroupId = 14;

        private static readonly DateTime MinValidTime = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime BootstrapStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly AppDbContext _db;
        public PinMaintenanceService(AppDbContext db) => _db = db;

        private static DateTime MaxValidTime => DateTime.UtcNow.AddDays(1);

        // --- counting -------------------------------------------------------

        // jobFiles == null -> count ALL insertions on the channel (body jig).
        // jobFiles != null -> count only insertions whose job_file maps to the insert's models.
        private async Task<long> CountAsync(int channelId, List<string>? jobFiles, DateTime? since)
        {
            var q = _db.PcbResults.AsNoTracking()
                .Where(p => p.ChannelId == channelId
                            && p.InspectTime >= MinValidTime && p.InspectTime < MaxValidTime);
            if (since.HasValue) q = q.Where(p => p.InspectTime > since.Value);
            if (jobFiles != null) q = q.Where(p => p.JobFile != null && jobFiles.Contains(p.JobFile));
            return await q.LongCountAsync();
        }

        private async Task<List<string>?> JobFilesForJigAsync(StationJig jig, Dictionary<long, List<int>> modelsByJig,
            Dictionary<int, List<string>> jobFilesByModel)
        {
            if (jig.Scope != "insert") return null; // body: all insertions
            var modelIds = modelsByJig.TryGetValue(jig.Id, out var m) ? m : new List<int>();
            var files = new List<string>();
            foreach (var mid in modelIds)
                if (jobFilesByModel.TryGetValue(mid, out var jf)) files.AddRange(jf);
            return files.Distinct().ToList();
        }

        // --- status ---------------------------------------------------------

        public async Task<List<PinWearStatusDto>> GetStatusAsync(int? lineId, int? stationId, int? channelId, string? state)
        {
            var channels = await ChannelsInScopeAsync(lineId, stationId, channelId);
            if (channels.Count == 0) return new();

            var stationIds = channels.Select(c => c.StationId).Distinct().ToList();
            var jigs = await _db.StationJigs.AsNoTracking()
                .Where(j => stationIds.Contains(j.StationId) && j.Enabled).ToListAsync();
            var jigIds = jigs.Select(j => j.Id).ToList();

            var bom = await _db.StationJigBom.AsNoTracking()
                .Where(b => jigIds.Contains(b.StationJigId) && b.Enabled)
                .Join(_db.PinParts, b => b.PinPartId, p => p.Id, (b, p) => new BomRow(b, p))
                .ToListAsync();

            var modelsByJig = await ModelsByJigAsync(jigIds);
            var jobFilesByModel = await JobFilesByModelAsync(modelsByJig.Values.SelectMany(x => x).Distinct().ToList());
            var modelNamesByGroup = await ModelNamesByGroupAsync(stationIds);
            var modelNameById = await _db.Models.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name);

            var resets = await LatestResetsAsync(channels.Select(c => c.Id).ToList(), jigIds);

            var results = new List<PinWearStatusDto>();
            var now = DateTime.UtcNow;

            foreach (var ch in channels)
            {
                var stationJigs = jigs.Where(j => j.StationId == ch.StationId);
                foreach (var jig in stationJigs)
                {
                    var jobFiles = await JobFilesForJigAsync(jig, modelsByJig, jobFilesByModel);
                    var models = jig.Scope == "insert"
                        ? (modelsByJig.TryGetValue(jig.Id, out var mids)
                            ? mids.Select(id => modelNameById.GetValueOrDefault(id, $"#{id}")).ToList()
                            : new List<string>())
                        : (ch.ModelGroupId != null && modelNamesByGroup.TryGetValue(ch.ModelGroupId.Value, out var gn)
                            ? gn : new List<string>());

                    foreach (var row in bom.Where(b => b.Bom.StationJigId == jig.Id))
                    {
                        long lifetime = row.Bom.LifetimeOverride ?? row.Part.DefaultLifetime;
                        resets.TryGetValue((ch.Id, jig.Id, row.Part.Id), out var last);
                        long? used = last == null ? null : await CountAsync(ch.Id, jobFiles, last.ResetAt);
                        double? rate = null;
                        if (used != null)
                            rate = await CountAsync(ch.Id, jobFiles, now.AddDays(-RateWindowDays)) / (double)RateWindowDays;
                        var ev = PinMaintenanceMath.Evaluate(lifetime, used, rate, WarnDays);
                        DateTime? due = ev.DaysToDue.HasValue ? now.AddDays(ev.DaysToDue.Value) : null;

                        results.Add(new PinWearStatusDto(
                            ch.Id, ch.Name, jig.Id, jig.Scope,
                            ch.StationId, ch.StationName, ch.LineId, ch.LineName,
                            row.Part.Id, row.Part.Code, row.Part.Name,
                            lifetime, used, ev.Remaining, rate, due, ev.DaysToDue,
                            ev.State.ToString().ToLowerInvariant(),
                            last?.ResetAt, last?.Source, models));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(state))
                results = results.Where(r => r.State == state.ToLowerInvariant()).ToList();
            return results;
        }

        // --- reset ----------------------------------------------------------

        public async Task<PinWearStatusDto> ResetAsync(ResetPinRequest req)
        {
            var ch = (await ChannelsInScopeAsync(null, null, req.ChannelId)).FirstOrDefault()
                ?? throw new InvalidOperationException($"Channel {req.ChannelId} không tồn tại.");
            var jig = await _db.StationJigs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == req.StationJigId)
                ?? throw new InvalidOperationException($"Jig {req.StationJigId} không tồn tại.");
            if (jig.StationId != ch.StationId)
                throw new InvalidOperationException("Jig không thuộc trạm của channel.");
            var part = await _db.PinParts.AsNoTracking().FirstOrDefaultAsync(p => p.Code == req.PinCode)
                ?? throw new InvalidOperationException($"Loại pin '{req.PinCode}' không tồn tại.");
            var inBom = await _db.StationJigBom.AsNoTracking()
                .AnyAsync(b => b.StationJigId == jig.Id && b.PinPartId == part.Id && b.Enabled);
            if (!inBom) throw new InvalidOperationException($"'{req.PinCode}' không nằm trong BOM của jig này.");

            var modelsByJig = await ModelsByJigAsync(new List<long> { jig.Id });
            var jobFilesByModel = await JobFilesByModelAsync(modelsByJig.Values.SelectMany(x => x).Distinct().ToList());
            var jobFiles = await JobFilesForJigAsync(jig, modelsByJig, jobFilesByModel);

            var now = DateTime.UtcNow;
            var baseline = await CountAsync(req.ChannelId, jobFiles, null);
            _db.PinResetEvents.Add(new PinResetEvent
            {
                ChannelId = req.ChannelId,
                StationJigId = jig.Id,
                PinPartId = part.Id,
                ResetAt = now,
                BaselineCount = baseline,
                Operator = req.Operator,
                Source = string.IsNullOrWhiteSpace(req.Source) ? "web" : req.Source,
                Note = req.Note,
            });
            await _db.SaveChangesAsync();

            var status = await GetStatusAsync(null, null, req.ChannelId, null);
            return status.First(s => s.StationJigId == jig.Id && s.PinPartId == part.Id);
        }

        // --- history --------------------------------------------------------

        public async Task<List<PinResetEventDto>> GetHistoryAsync(int? lineId, int? stationId, int? channelId,
            string? pinCode, DateTime? from, DateTime? to)
        {
            var q = _db.PinResetEvents.AsNoTracking()
                .Join(_db.Channels, e => e.ChannelId, c => c.Id, (e, c) => new { e, c })
                .Join(_db.StationJigs, x => x.e.StationJigId, j => j.Id, (x, j) => new { x.e, x.c, j })
                .Join(_db.Stations, x => x.c.StationId, s => s.Id, (x, s) => new { x.e, x.c, x.j, s })
                .Join(_db.Lines, x => x.s.LineId, l => l.Id, (x, l) => new { x.e, x.c, x.j, x.s, l })
                .Join(_db.PinParts, x => x.e.PinPartId, p => p.Id, (x, p) => new { x.e, x.c, x.j, x.s, x.l, p });
            if (lineId.HasValue) q = q.Where(x => x.l.Id == lineId);
            if (stationId.HasValue) q = q.Where(x => x.s.Id == stationId);
            if (channelId.HasValue) q = q.Where(x => x.c.Id == channelId);
            if (!string.IsNullOrWhiteSpace(pinCode)) q = q.Where(x => x.p.Code == pinCode);
            if (from.HasValue) q = q.Where(x => x.e.ResetAt >= from.Value);
            if (to.HasValue) q = q.Where(x => x.e.ResetAt <= to.Value);

            return await q.OrderByDescending(x => x.e.ResetAt)
                .Select(x => new PinResetEventDto(x.e.Id, x.c.Id, x.c.Name, x.j.Id, x.j.Scope,
                    x.s.Name, x.l.Name, x.p.Id, x.p.Code, x.p.Name,
                    x.e.ResetAt, x.e.BaselineCount, x.e.Operator, x.e.Source, x.e.Note))
                .Take(2000).ToListAsync();
        }

        // --- parts CRUD -----------------------------------------------------

        public async Task<List<PinPartDto>> GetPartsAsync() =>
            await _db.PinParts.AsNoTracking().OrderBy(p => p.Id)
                .Select(p => new PinPartDto(p.Id, p.Code, p.Name, p.Category, p.DefaultLifetime, p.Enabled))
                .ToListAsync();

        public async Task<PinPartDto> UpdatePartAsync(int id, UpdatePinPartRequest req)
        {
            var p = await _db.PinParts.FindAsync(id) ?? throw new InvalidOperationException("Part không tồn tại.");
            p.Name = req.Name; p.DefaultLifetime = req.DefaultLifetime; p.Enabled = req.Enabled; p.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return new PinPartDto(p.Id, p.Code, p.Name, p.Category, p.DefaultLifetime, p.Enabled);
        }

        // --- jigs / BOM CRUD ------------------------------------------------

        public async Task<List<StationJigDto>> GetStationJigsAsync(int stationId)
        {
            var jigs = await _db.StationJigs.AsNoTracking().Where(j => j.StationId == stationId).ToListAsync();
            var jigIds = jigs.Select(j => j.Id).ToList();
            var modelsByJig = await ModelsByJigAsync(jigIds);
            var modelNameById = await _db.Models.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name);
            var boms = await _db.StationJigBom.AsNoTracking().Where(b => jigIds.Contains(b.StationJigId))
                .Join(_db.PinParts, b => b.PinPartId, p => p.Id, (b, p) => new BomRow(b, p)).ToListAsync();
            var station = await _db.Stations.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stationId);
            var lineName = station == null ? "" : (await _db.Lines.AsNoTracking().FirstOrDefaultAsync(l => l.Id == station.LineId))?.Name ?? "";

            return jigs.Select(j =>
            {
                var mids = modelsByJig.TryGetValue(j.Id, out var m) ? m : new List<int>();
                var bomDtos = boms.Where(b => b.Bom.StationJigId == j.Id).Select(b => ToBomDto(b)).ToList();
                return new StationJigDto(j.Id, j.StationId, station?.Name ?? "", lineName, j.Name, j.Scope, j.Enabled, j.Note,
                    mids, mids.Select(id => modelNameById.GetValueOrDefault(id, $"#{id}")).ToList(), bomDtos);
            }).ToList();
        }

        public async Task<StationJigDto> UpsertJigAsync(UpsertStationJigRequest req)
        {
            StationJig jig;
            if (req.Id.HasValue)
            {
                jig = await _db.StationJigs.FindAsync(req.Id.Value) ?? throw new InvalidOperationException("Jig không tồn tại.");
                jig.Name = req.Name; jig.Scope = req.Scope; jig.Enabled = req.Enabled; jig.Note = req.Note;
            }
            else
            {
                jig = new StationJig { StationId = req.StationId, Name = req.Name, Scope = req.Scope, Enabled = req.Enabled, Note = req.Note };
                _db.StationJigs.Add(jig);
            }
            await _db.SaveChangesAsync();
            return (await GetStationJigsAsync(jig.StationId)).First(j => j.Id == jig.Id);
        }

        public async Task DeleteJigAsync(long id)
        {
            var jig = await _db.StationJigs.FindAsync(id);
            if (jig == null) return;
            _db.StationJigs.Remove(jig);
            await _db.SaveChangesAsync();
        }

        public async Task SetJigModelsAsync(long stationJigId, List<int> modelIds)
        {
            var existing = await _db.StationJigModels.Where(m => m.StationJigId == stationJigId).ToListAsync();
            _db.StationJigModels.RemoveRange(existing);
            foreach (var mid in modelIds.Distinct())
                _db.StationJigModels.Add(new StationJigModel { StationJigId = stationJigId, ModelId = mid });
            await _db.SaveChangesAsync();
        }

        public async Task<StationJigBomDto> UpsertJigBomAsync(UpsertStationJigBomRequest req)
        {
            StationJigBom b;
            if (req.Id.HasValue)
            {
                b = await _db.StationJigBom.FindAsync(req.Id.Value) ?? throw new InvalidOperationException("BOM item không tồn tại.");
                b.PinPartId = req.PinPartId; b.Quantity = req.Quantity; b.LifetimeOverride = req.LifetimeOverride;
                b.Enabled = req.Enabled; b.Note = req.Note;
            }
            else
            {
                b = new StationJigBom { StationJigId = req.StationJigId, PinPartId = req.PinPartId, Quantity = req.Quantity,
                    LifetimeOverride = req.LifetimeOverride, Enabled = req.Enabled, Note = req.Note };
                _db.StationJigBom.Add(b);
            }
            await _db.SaveChangesAsync();
            var part = await _db.PinParts.AsNoTracking().FirstAsync(p => p.Id == b.PinPartId);
            return ToBomDto(new BomRow(b, part));
        }

        public async Task DeleteJigBomAsync(long id)
        {
            var b = await _db.StationJigBom.FindAsync(id);
            if (b == null) return;
            _db.StationJigBom.Remove(b);
            await _db.SaveChangesAsync();
        }

        // --- seed scaffold --------------------------------------------------

        public async Task<int> SeedScaffoldAsync()
        {
            var parts = await _db.PinParts.AsNoTracking().ToListAsync();
            int pinMain = parts.First(p => p.Code == "pin_main").Id;
            int pinNad = parts.First(p => p.Code == "pin_nad").Id;

            var stations = await _db.Stations.AsNoTracking()
                .Where(s => s.ModelGroupId == MainModelGroupId || s.ModelGroupId == NadModelGroupId)
                .Where(s => _db.Channels.Any(c => c.StationId == s.Id))
                .ToListAsync();

            int created = 0;
            foreach (var s in stations)
            {
                var body = await _db.StationJigs.FirstOrDefaultAsync(j => j.StationId == s.Id && j.Scope == "body");
                if (body == null)
                {
                    body = new StationJig { StationId = s.Id, Name = "Body", Scope = "body", Enabled = true };
                    _db.StationJigs.Add(body);
                    await _db.SaveChangesAsync();
                    created++;
                }
                int partId = s.ModelGroupId == NadModelGroupId ? pinNad : pinMain;
                bool hasBom = await _db.StationJigBom.AnyAsync(b => b.StationJigId == body.Id && b.PinPartId == partId);
                if (!hasBom)
                {
                    _db.StationJigBom.Add(new StationJigBom { StationJigId = body.Id, PinPartId = partId, Quantity = 1, Enabled = true });
                    await _db.SaveChangesAsync();
                }
            }
            return created;
        }

        // --- bootstrap ------------------------------------------------------

        public async Task<int> BootstrapAsync()
        {
            var channels = await ChannelsInScopeAsync(null, null, null);
            var stationIds = channels.Select(c => c.StationId).Distinct().ToList();
            var jigs = await _db.StationJigs.AsNoTracking().Where(j => stationIds.Contains(j.StationId) && j.Enabled).ToListAsync();
            var jigIds = jigs.Select(j => j.Id).ToList();
            var bom = await _db.StationJigBom.AsNoTracking().Where(b => jigIds.Contains(b.StationJigId) && b.Enabled)
                .Join(_db.PinParts, b => b.PinPartId, p => p.Id, (b, p) => new BomRow(b, p)).ToListAsync();
            var modelsByJig = await ModelsByJigAsync(jigIds);
            var jobFilesByModel = await JobFilesByModelAsync(modelsByJig.Values.SelectMany(x => x).Distinct().ToList());
            var existing = await _db.PinResetEvents.AsNoTracking()
                .Select(e => new { e.ChannelId, e.StationJigId, e.PinPartId }).ToListAsync();
            var existingSet = existing.Select(e => (e.ChannelId, e.StationJigId, e.PinPartId)).ToHashSet();

            int inserted = 0;
            foreach (var ch in channels)
            {
                foreach (var jig in jigs.Where(j => j.StationId == ch.StationId))
                {
                    var jobFiles = await JobFilesForJigAsync(jig, modelsByJig, jobFilesByModel);
                    foreach (var row in bom.Where(b => b.Bom.StationJigId == jig.Id))
                    {
                        if (existingSet.Contains((ch.Id, jig.Id, row.Part.Id))) continue;
                        long lifetime = row.Bom.LifetimeOverride ?? row.Part.DefaultLifetime;
                        if (lifetime <= 0) continue;

                        var seq = _db.PcbResults.AsNoTracking()
                            .Where(p => p.ChannelId == ch.Id && p.InspectTime >= BootstrapStart && p.InspectTime < MaxValidTime);
                        if (jobFiles != null)
                            seq = seq.Where(p => p.JobFile != null && jobFiles.Contains(p.JobFile));

                        long total = await seq.LongCountAsync();
                        if (total == 0) continue; // no data to base an estimate on

                        long k = total / lifetime;             // completed lifetimes
                        long crossing = k * lifetime;          // insertions consumed by past (estimated) replacements
                        int skip = (int)(crossing >= 1 ? crossing - 1 : 0);
                        var resetAt = await seq.OrderBy(p => p.InspectTime).Select(p => p.InspectTime)
                            .Skip(skip).Take(1).FirstOrDefaultAsync();
                        if (resetAt == default) continue;

                        _db.PinResetEvents.Add(new PinResetEvent
                        {
                            ChannelId = ch.Id, StationJigId = jig.Id, PinPartId = row.Part.Id,
                            ResetAt = resetAt, BaselineCount = crossing, Source = "estimate",
                            Note = "Ước tính theo sản lượng đầu năm (bootstrap)",
                        });
                        inserted++;
                    }
                }
                if (inserted > 0 && inserted % 200 == 0) await _db.SaveChangesAsync();
            }
            await _db.SaveChangesAsync();
            return inserted;
        }

        // --- helpers --------------------------------------------------------

        private sealed record BomRow(StationJigBom Bom, PinPart Part);
        private sealed record ChannelRow(int Id, string Name, int StationId, string StationName, int? ModelGroupId, int LineId, string LineName);

        private static StationJigBomDto ToBomDto(BomRow r) => new(
            r.Bom.Id, r.Bom.StationJigId, r.Part.Id, r.Part.Code, r.Part.Name, r.Part.Category,
            r.Bom.Quantity, r.Bom.LifetimeOverride, r.Bom.LifetimeOverride ?? r.Part.DefaultLifetime, r.Bom.Enabled, r.Bom.Note);

        private async Task<List<ChannelRow>> ChannelsInScopeAsync(int? lineId, int? stationId, int? channelId)
        {
            var q = _db.Channels.AsNoTracking()
                .Join(_db.Stations, c => c.StationId, s => s.Id, (c, s) => new { c, s })
                .Join(_db.Lines, x => x.s.LineId, l => l.Id, (x, l) => new { x.c, x.s, l });
            if (channelId.HasValue) q = q.Where(x => x.c.Id == channelId);
            if (stationId.HasValue) q = q.Where(x => x.s.Id == stationId);
            if (lineId.HasValue) q = q.Where(x => x.l.Id == lineId);
            return await q.Select(x => new ChannelRow(x.c.Id, x.c.Name, x.s.Id, x.s.Name, x.s.ModelGroupId, x.l.Id, x.l.Name))
                .ToListAsync();
        }

        private async Task<Dictionary<long, List<int>>> ModelsByJigAsync(List<long> jigIds)
        {
            var rows = await _db.StationJigModels.AsNoTracking()
                .Where(m => jigIds.Contains(m.StationJigId))
                .Select(m => new { m.StationJigId, m.ModelId }).ToListAsync();
            return rows.GroupBy(r => r.StationJigId).ToDictionary(g => g.Key, g => g.Select(r => r.ModelId).ToList());
        }

        private async Task<Dictionary<int, List<string>>> JobFilesByModelAsync(List<int> modelIds)
        {
            if (modelIds.Count == 0) return new();
            var rows = await _db.JobFileModelMappings.AsNoTracking()
                .Where(m => m.ModelId != null && modelIds.Contains(m.ModelId.Value))
                .Select(m => new { ModelId = m.ModelId!.Value, m.JobFile }).ToListAsync();
            return rows.GroupBy(r => r.ModelId).ToDictionary(g => g.Key, g => g.Select(r => r.JobFile).Distinct().ToList());
        }

        private async Task<Dictionary<int, List<string>>> ModelNamesByGroupAsync(List<int> stationIds)
        {
            var groupIds = await _db.Stations.AsNoTracking()
                .Where(s => stationIds.Contains(s.Id) && s.ModelGroupId != null)
                .Select(s => s.ModelGroupId!.Value).Distinct().ToListAsync();
            var rows = await _db.Models.AsNoTracking()
                .Where(m => m.ModelGroupId != null && groupIds.Contains(m.ModelGroupId.Value))
                .Select(m => new { GroupId = m.ModelGroupId!.Value, m.Name }).ToListAsync();
            return rows.GroupBy(r => r.GroupId).ToDictionary(g => g.Key, g => g.Select(r => r.Name).ToList());
        }

        private async Task<Dictionary<(int, long, int), PinResetEvent>> LatestResetsAsync(List<int> channelIds, List<long> jigIds)
        {
            var rows = await _db.PinResetEvents.AsNoTracking()
                .Where(e => channelIds.Contains(e.ChannelId) && jigIds.Contains(e.StationJigId))
                .ToListAsync();
            return rows.GroupBy(e => (e.ChannelId, e.StationJigId, e.PinPartId))
                .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.ResetAt).First());
        }
    }
}
