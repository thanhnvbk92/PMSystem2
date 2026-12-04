import React, { useState, useMemo, useCallback } from 'react';
import { Radio, RefreshCw, Filter, AlertTriangle, Activity } from 'lucide-react';
import { ProductionApi } from '../services/api';

// The production API uses the factory clock with a UTC marker, like the dashboard.
const toFactoryClockIso = (date) => {
  const d = new Date(date);
  return new Date(Date.UTC(d.getFullYear(), d.getMonth(), d.getDate(),
    d.getHours(), d.getMinutes(), d.getSeconds(), d.getMilliseconds())).toISOString();
};

const PRESETS = [
  ['8h', '8 giờ gần nhất', () => [new Date(Date.now() - 8 * 3600e3), new Date()]],
  ['24h', '24 giờ gần nhất', () => [new Date(Date.now() - 24 * 3600e3), new Date()]],
  ['today', 'Hôm nay', () => { const n = new Date(); return [new Date(n.getFullYear(), n.getMonth(), n.getDate()), n]; }],
  ['week', 'Tuần này', () => { const n = new Date(); const s = new Date(n.getFullYear(), n.getMonth(), n.getDate() - ((n.getDay() + 6) % 7)); return [s, n]; }],
];

const fmt = (v, d = 2) => (v == null || Number.isNaN(v) ? '-' : Number(v).toFixed(d));

const cpkTone = (cpk) => cpk == null ? { text: 'text-slate-400', bg: '#cbd5e1' }
  : cpk >= 1.67 ? { text: 'text-emerald-700', bg: '#10b981' }
  : cpk >= 1.33 ? { text: 'text-teal-700', bg: '#14b8a6' }
  : cpk >= 1.0 ? { text: 'text-amber-700', bg: '#f59e0b' }
  : { text: 'text-rose-700', bg: '#f43f5e' };

/** Per-channel spread chart for one band: each row a jig; whisker P5–P95, box mean±σ, dot mean, spec lines. */
function BandCard({ band }) {
  const specMin = band.specMin, specMax = band.specMax;
  // X domain covers the spec window and the actual data, with a little padding.
  const vals = [band.min, band.max, ...(specMin != null ? [specMin] : []), ...(specMax != null ? [specMax] : [])];
  let lo = Math.min(...vals), hi = Math.max(...vals);
  if (hi <= lo) hi = lo + 1;
  const pad = (hi - lo) * 0.06; lo -= pad; hi += pad;
  const pos = (v) => `${((v - lo) / (hi - lo)) * 100}%`;
  const channels = band.channels || [];
  const worstCpk = channels.reduce((m, c) => (c.cpk != null && (m == null || c.cpk < m) ? c.cpk : m), null);

  return (
    <div className="glass-panel border border-slate-200 p-4 space-y-3">
      <div className="flex items-start justify-between gap-2">
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <span className="truncate text-sm font-bold text-slate-900 font-display" title={band.stepName}>{band.band}</span>
            {band.tech && <span className="shrink-0 rounded bg-slate-100 px-1.5 py-0.5 text-[10px] font-semibold text-slate-600">{band.tech}</span>}
          </div>
          <div className="text-[11px] text-slate-500">{band.count.toLocaleString()} mẫu · {channels.length} channel · spec {fmt(specMin)}–{fmt(specMax)} dBm</div>
        </div>
        <div className="shrink-0 text-right">
          <div className={`text-base font-black font-mono ${cpkTone(band.cpk).text}`}>{band.cpk == null ? '—' : `Cpk ${fmt(band.cpk)}`}</div>
          <div className="text-[11px] text-slate-500">chung · thấp nhất {worstCpk == null ? '—' : fmt(worstCpk)}</div>
        </div>
      </div>

      {/* Scale: spec min .. spec max with the mean markers of the channels. */}
      <div className="relative h-4 text-[9px] text-slate-400 font-mono">
        <span className="absolute left-0">{fmt(lo, 1)}</span>
        {specMin != null && <span className="absolute -translate-x-1/2 text-rose-600" style={{ left: pos(specMin) }}>{fmt(specMin, 1)}</span>}
        {specMax != null && <span className="absolute -translate-x-1/2 text-rose-600" style={{ left: pos(specMax) }}>{fmt(specMax, 1)}</span>}
        <span className="absolute right-0">{fmt(hi, 1)}</span>
      </div>

      <div className="space-y-1 max-h-72 overflow-y-auto pr-1">
        {channels.map((c) => {
          const tone = cpkTone(c.cpk);
          return (
            <div key={c.channelId} className="flex items-center gap-2 text-[11px]"
              title={`${c.channelName}${c.station ? ` · ${c.station}` : ''}${c.line ? ` · ${c.line}` : ''}\n`
                + `n=${c.count}  mean=${fmt(c.mean)}  σ=${fmt(c.std, 3)}  P5–P95 ${fmt(c.p5, 2)}–${fmt(c.p95, 2)}  Cpk=${fmt(c.cpk)}  ${c.outOfSpec} ngoài spec`}>
              <span className="w-44 shrink-0 truncate font-medium text-slate-700">
                {(c.line || c.station) && <span className="text-slate-400">{[c.line, c.station].filter(Boolean).join(' · ')} · </span>}
                {c.channelName}
              </span>
              <div className="relative flex-1 h-4">
                {/* spec limits */}
                {specMin != null && <div className="absolute top-0 bottom-0 w-px bg-rose-400" style={{ left: pos(specMin) }} />}
                {specMax != null && <div className="absolute top-0 bottom-0 w-px bg-rose-400" style={{ left: pos(specMax) }} />}
                {/* whisker P5–P95 */}
                <div className="absolute top-1/2 h-px bg-slate-300" style={{ left: pos(c.p5), width: `calc(${pos(c.p95)} - ${pos(c.p5)})` }} />
                {/* box mean ± σ */}
                <div className="absolute top-1/2 -translate-y-1/2 h-2 rounded-sm opacity-60"
                  style={{ left: pos(c.mean - c.std), width: `calc(${pos(c.mean + c.std)} - ${pos(c.mean - c.std)})`, background: tone.bg }} />
                {/* mean dot */}
                <div className="absolute top-1/2 -translate-x-1/2 -translate-y-1/2 h-2 w-2 rounded-full ring-1 ring-white" style={{ left: pos(c.mean), background: tone.bg }} />
              </div>
              <span className={`w-10 shrink-0 text-right font-mono font-bold ${tone.text}`}>{c.cpk == null ? '—' : fmt(c.cpk)}</span>
              <span className="w-10 shrink-0 text-right font-mono text-slate-400">{c.count}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}

export default function TxPowerAnalysis({ lines = [], stations = [] }) {
  const [lineId, setLineId] = useState('');
  const [stationId, setStationId] = useState('');
  const [preset, setPreset] = useState('8h');
  const [data, setData] = useState(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState(null);
  const [durationMs, setDurationMs] = useState(null);

  const lineStations = useMemo(() => stations.filter(s => !lineId || String(s.lineId) === lineId)
    .sort((a, b) => (a.name || '').localeCompare(b.name || '', undefined, { numeric: true })), [stations, lineId]);

  const load = useCallback(async () => {
    setLoading(true); setError(null);
    const [start, end] = (PRESETS.find(p => p[0] === preset) || PRESETS[0])[2]();
    const started = performance.now();
    try {
      const res = await ProductionApi.getTxPowerDispersion(
        lineId ? parseInt(lineId) : null, stationId ? parseInt(stationId) : null, null,
        toFactoryClockIso(start), toFactoryClockIso(end));
      setData(res); setDurationMs(performance.now() - started);
    } catch (err) {
      setError(err?.response?.status === 404 ? 'Backend chưa có API phân tán TxPower (khởi động lại backend bản mới).' : 'Không tải được dữ liệu TxPower.');
      setData(null);
    } finally { setLoading(false); }
  }, [lineId, stationId, preset]);

  // No auto-load: there can be ~100 bands over millions of measurements, so the query is only run
  // when the user asks (pressing Xem), and the scope is theirs to choose.

  const allBands = useMemo(() => data?.bands || [], [data]);
  const techOptions = useMemo(() => [...new Set(allBands.map(b => b.tech).filter(Boolean))].sort(), [allBands]);
  const [tech, setTech] = useState('');
  const [sort, setSort] = useState('worst'); // worst Cpk first | most samples
  const bands = useMemo(() => {
    let list = tech ? allBands.filter(b => b.tech === tech) : allBands;
    list = [...list];
    if (sort === 'worst') list.sort((a, b) => (a.cpk ?? 99) - (b.cpk ?? 99));
    else list.sort((a, b) => b.count - a.count);
    return list;
  }, [allBands, tech, sort]);
  const totalOos = allBands.reduce((s, b) => s + b.channels.reduce((t, c) => t + c.outOfSpec, 0), 0);
  const worst = allBands.filter(b => b.cpk != null).sort((a, b) => a.cpk - b.cpk)[0];
  // Top 5 worst channels (lowest Cpk) across the bands in view, needing enough samples to be meaningful.
  const worstChannels = useMemo(() => {
    const rows = [];
    for (const b of bands) for (const c of b.channels) {
      if (c.cpk != null && c.count >= 5) rows.push({ ...c, bandLabel: b.band, bandTech: b.tech });
    }
    return rows.sort((a, b) => a.cpk - b.cpk).slice(0, 5);
  }, [bands]);
  const select = 'bg-slate-50/80 border border-slate-300 rounded-xl px-3 py-2 text-xs focus:outline-none focus:border-fuchsia-500';

  return (
    <div className="space-y-5">
      <div className="glass-panel border border-slate-200 p-4 flex flex-wrap items-center gap-2">
        <Filter className="w-4 h-4 text-slate-500" />
        <select value={lineId} onChange={e => { setLineId(e.target.value); setStationId(''); }} className={select}>
          <option value="">Tất cả dây chuyền</option>
          {[...lines].sort((a, b) => (a.name || '').localeCompare(b.name || '', undefined, { numeric: true })).map(l => <option key={l.id} value={String(l.id)}>{l.name}</option>)}
        </select>
        <select value={stationId} onChange={e => setStationId(e.target.value)} className={select}>
          <option value="">Tất cả trạm</option>
          {lineStations.map(s => <option key={s.id} value={String(s.id)}>{s.name}{s.lineName ? ` · ${s.lineName}` : ''}</option>)}
        </select>
        <select value={preset} onChange={e => setPreset(e.target.value)} className={select}>
          {PRESETS.map(([k, label]) => <option key={k} value={k}>{label}</option>)}
        </select>
        <button onClick={load} disabled={loading} className="px-3 py-2 rounded-xl bg-fuchsia-600 hover:bg-fuchsia-700 disabled:opacity-60 text-white text-xs font-semibold flex items-center gap-1.5">
          <RefreshCw className={`w-3.5 h-3.5 ${loading ? 'animate-spin' : ''}`} /> {loading ? 'Đang tải…' : 'Xem dữ liệu'}
        </button>
        {data && (
          <>
            <span className="w-px h-5 bg-slate-200" />
            <select value={tech} onChange={e => setTech(e.target.value)} className={select} title="Lọc theo công nghệ">
              <option value="">Mọi công nghệ ({allBands.length} band)</option>
              {techOptions.map(t => <option key={t} value={t}>{t}</option>)}
            </select>
            <select value={sort} onChange={e => setSort(e.target.value)} className={select} title="Sắp xếp band">
              <option value="worst">Cpk kém nhất trước</option>
              <option value="count">Nhiều mẫu nhất trước</option>
            </select>
          </>
        )}
        {durationMs != null && <span className="text-[10px] font-mono text-slate-400">{(durationMs / 1000).toFixed(2)}s</span>}
        <span className="ml-auto text-[11px] text-slate-500">Mỗi dòng = một channel (jig): ● trung bình, hộp = ±σ, vạch mảnh = P5–P95, vạch đỏ = spec. Màu theo Cpk.</span>
      </div>

      {error && (
        <div className="p-4 rounded-2xl bg-rose-500/10 border border-rose-500/30 text-rose-700 text-sm flex items-center justify-between">
          <span>{error}</span>
          <button onClick={load} className="px-3 py-1.5 rounded-lg bg-rose-600 text-white text-xs font-semibold">Thử lại</button>
        </div>
      )}

      {!error && (
        <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
          <Kpi icon={Radio} label="Số band" value={loading && !data ? '…' : (tech ? `${bands.length}/${allBands.length}` : bands.length)} tone="bg-fuchsia-100 text-fuchsia-700" />
          <Kpi icon={Activity} label="Tổng mẫu đo" value={(data?.totalValues || 0).toLocaleString()} tone="bg-slate-100 text-slate-700" />
          <Kpi icon={AlertTriangle} label="Mẫu ngoài spec" value={totalOos.toLocaleString()} tone={totalOos ? 'bg-rose-100 text-rose-700' : 'bg-emerald-100 text-emerald-700'} />
          <Kpi icon={Radio} label="Band Cpk thấp nhất" value={worst ? `${worst.band} (${fmt(worst.cpk)})` : '—'} tone="bg-amber-100 text-amber-700" small />
        </div>
      )}

      {!error && worstChannels.length > 0 && (
        <div className="glass-panel border border-rose-200 p-4">
          <div className="flex items-center gap-2 mb-3">
            <AlertTriangle className="w-4 h-4 text-rose-600" />
            <span className="text-sm font-bold text-slate-900 font-display">Top 5 channel phân tán nhất</span>
            <span className="text-[11px] text-slate-500">Cpk thấp nhất (≥5 mẫu){tech ? ` · ${tech}` : ''}</span>
          </div>
          <div className="grid grid-cols-1 md:grid-cols-5 gap-3">
            {worstChannels.map((c, i) => {
              const tone = cpkTone(c.cpk);
              return (
                <div key={`${c.bandLabel}-${c.channelId}`} className="rounded-xl border border-slate-200 bg-slate-50/60 p-3">
                  <div className="flex items-center justify-between">
                    <span className="text-[10px] font-bold text-slate-400">#{i + 1}</span>
                    <span className={`text-lg font-black font-mono ${tone.text}`}>{fmt(c.cpk)}</span>
                  </div>
                  <div className="mt-1 text-xs font-bold text-slate-900 truncate" title={c.bandLabel}>{c.bandLabel}
                    {c.bandTech && <span className="ml-1 text-[9px] font-semibold text-slate-500">{c.bandTech}</span>}
                  </div>
                  <div className="text-[11px] text-slate-600 truncate" title={`${c.line || ''} ${c.station || ''} ${c.channelName}`}>
                    {[c.line, c.station, c.channelName].filter(Boolean).join(' · ')}
                  </div>
                  <div className="mt-1 flex items-center gap-2 text-[10px] font-mono text-slate-500">
                    <span>σ {fmt(c.std, 3)}</span><span>x̄ {fmt(c.mean)}</span><span>{c.count} mẫu</span>
                    {c.outOfSpec > 0 && <span className="text-rose-600 font-bold">{c.outOfSpec} ngoài spec</span>}
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}

      {loading && !data ? (
        <div className="py-16 text-center text-slate-500 text-sm">Đang tính độ phân tán TxPower theo channel… (có thể mất tới 1–2 phút cho phạm vi rộng nếu chưa tạo index)</div>
      ) : !data && !error ? (
        <div className="py-16 text-center text-slate-500 text-sm">Chọn dây chuyền / trạm / thời gian rồi bấm <b>Xem dữ liệu</b>.<br />Phạm vi càng hẹp, kết quả càng nhanh.</div>
      ) : bands.length === 0 && !error ? (
        <div className="py-16 text-center text-slate-500 text-sm">Không có dữ liệu đo TxPower trong phạm vi đã chọn.</div>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {bands.map(b => <BandCard key={b.stepName} band={b} />)}
        </div>
      )}
    </div>
  );
}

function Kpi({ icon: Icon, label, value, tone, small }) {
  return (
    <div className="glass-panel border border-slate-200 px-3 py-2.5 flex items-center gap-3">
      <div className={`w-9 h-9 shrink-0 rounded-xl flex items-center justify-center ${tone}`}><Icon className="w-4 h-4" /></div>
      <div className="min-w-0">
        <div className="text-[10px] uppercase tracking-wider text-slate-500 font-semibold">{label}</div>
        <div className={`font-bold text-slate-900 font-mono ${small ? 'text-sm truncate' : 'text-xl'}`}>{value}</div>
      </div>
    </div>
  );
}
