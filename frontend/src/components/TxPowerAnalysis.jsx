import React, { useState, useMemo, useCallback } from 'react';
import { Radio, RefreshCw, Filter, AlertTriangle, Activity, Layers, ArrowDownToLine } from 'lucide-react';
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

// Stable DOM id for a band card, so the worst-5 list can scroll to it.
const bandDomId = (b) => `txband-${b.modelGroupId ?? 'x'}-${(b.stepName || '').replace(/[^a-z0-9]+/gi, '-')}`;

const cpkTone = (cpk) => cpk == null ? { text: 'text-slate-400', bg: '#cbd5e1' }
  : cpk >= 1.67 ? { text: 'text-emerald-700', bg: '#10b981' }
  : cpk >= 1.33 ? { text: 'text-teal-700', bg: '#14b8a6' }
  : cpk >= 1.0 ? { text: 'text-amber-700', bg: '#f59e0b' }
  : { text: 'text-rose-700', bg: '#f43f5e' };

// X domain of one spread track: covers the spec window and the data, with a little padding.
function domainOf(min, max, specMin, specMax) {
  const vals = [min, max];
  if (specMin != null) vals.push(specMin);
  if (specMax != null) vals.push(specMax);
  let lo = Math.min(...vals), hi = Math.max(...vals);
  if (!(hi > lo)) hi = lo + 1;
  const pad = (hi - lo) * 0.06; lo -= pad; hi += pad;
  return { lo, hi, pos: (v) => `${((v - lo) / (hi - lo)) * 100}%` };
}

/** One jig's spread on a track: whisker P5–P95, box mean±σ, dot mean, red spec lines; coloured by Cpk. */
function SpreadRow({ c, specMin, specMax, pos, label }) {
  const tone = cpkTone(c.cpk);
  return (
    <div className="flex items-center gap-2 text-[11px]"
      title={`n=${c.count}  mean=${fmt(c.mean)}  σ=${fmt(c.std, 3)}  P5–P95 ${fmt(c.p5, 2)}–${fmt(c.p95, 2)}  Cpk=${fmt(c.cpk)}  ${c.outOfSpec} ngoài spec`}>
      {label}
      <div className="relative flex-1 h-4">
        {specMin != null && <div className="absolute top-0 bottom-0 w-px bg-rose-400" style={{ left: pos(specMin) }} />}
        {specMax != null && <div className="absolute top-0 bottom-0 w-px bg-rose-400" style={{ left: pos(specMax) }} />}
        <div className="absolute top-1/2 h-px bg-slate-300" style={{ left: pos(c.p5), width: `calc(${pos(c.p95)} - ${pos(c.p5)})` }} />
        <div className="absolute top-1/2 -translate-y-1/2 h-2 rounded-sm opacity-60"
          style={{ left: pos(c.mean - c.std), width: `calc(${pos(c.mean + c.std)} - ${pos(c.mean - c.std)})`, background: tone.bg }} />
        <div className="absolute top-1/2 -translate-x-1/2 -translate-y-1/2 h-2 w-2 rounded-full ring-1 ring-white" style={{ left: pos(c.mean), background: tone.bg }} />
      </div>
      <span className={`w-10 shrink-0 text-right font-mono font-bold ${tone.text}`}>{c.cpk == null ? '—' : fmt(c.cpk)}</span>
      <span className="w-10 shrink-0 text-right font-mono text-slate-400">{c.count}</span>
    </div>
  );
}

/** One band (within a model group): header + a spread row per channel on a shared scale. */
function BandCard({ band, highlight }) {
  const { lo, hi, pos } = domainOf(band.min, band.max, band.specMin, band.specMax);
  const channels = band.channels || [];
  return (
    <div id={bandDomId(band)} className={`glass-panel border p-4 space-y-3 scroll-mt-24 transition-shadow ${highlight ? 'border-fuchsia-400 ring-2 ring-fuchsia-300' : 'border-slate-200'}`}>
      <div className="flex items-center gap-2 min-w-0">
        <span className="truncate text-sm font-bold text-slate-900 font-display" title={band.stepName}>{band.band}</span>
        {band.tech && <span className="shrink-0 rounded bg-slate-100 px-1.5 py-0.5 text-[10px] font-semibold text-slate-600">{band.tech}</span>}
        <span className="ml-auto shrink-0 text-[11px] text-slate-500">{channels.length} ch · {band.count.toLocaleString()} mẫu · spec {fmt(band.specMin)}–{fmt(band.specMax)}</span>
      </div>

      <div className="relative h-4 text-[9px] text-slate-400 font-mono">
        <span className="absolute left-0">{fmt(lo, 1)}</span>
        {band.specMin != null && <span className="absolute -translate-x-1/2 text-rose-600" style={{ left: pos(band.specMin) }}>{fmt(band.specMin, 1)}</span>}
        {band.specMax != null && <span className="absolute -translate-x-1/2 text-rose-600" style={{ left: pos(band.specMax) }}>{fmt(band.specMax, 1)}</span>}
        <span className="absolute right-0">{fmt(hi, 1)}</span>
      </div>

      <div className="space-y-1 max-h-72 overflow-y-auto pr-1">
        {channels.map((c) => (
          <SpreadRow key={c.channelId} c={c} specMin={band.specMin} specMax={band.specMax} pos={pos}
            label={(
              <span className="w-44 shrink-0 truncate font-medium text-slate-700">
                {(c.line || c.station) && <span className="text-slate-400">{[c.line, c.station].filter(Boolean).join(' · ')} · </span>}
                {c.channelName}
              </span>
            )} />
        ))}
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
  const [tech, setTech] = useState('');
  const [highlightId, setHighlightId] = useState(null);

  // Jump to a band card from the worst-5 list and flash it, to compare the jig against the whole band.
  const goToBand = useCallback((band) => {
    const id = bandDomId(band);
    const el = document.getElementById(id);
    if (el) {
      el.scrollIntoView({ behavior: 'smooth', block: 'center' });
      setHighlightId(id);
      setTimeout(() => setHighlightId((cur) => (cur === id ? null : cur)), 2500);
    }
  }, []);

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

  const allBands = useMemo(() => data?.bands || [], [data]);
  const techOptions = useMemo(() => [...new Set(allBands.map(b => b.tech).filter(Boolean))].sort(), [allBands]);
  const bands = useMemo(() => tech ? allBands.filter(b => b.tech === tech) : allBands, [allBands, tech]);

  // Bands grouped by model group (spec can differ per group); backend already sorts by group then band.
  const groups = useMemo(() => {
    const m = new Map();
    for (const b of bands) { if (!m.has(b.modelGroup)) m.set(b.modelGroup, []); m.get(b.modelGroup).push(b); }
    for (const list of m.values()) list.sort((a, b) => (a.band || '').localeCompare(b.band || '', undefined, { numeric: true }));
    return [...m.entries()].sort((a, b) => a[0].localeCompare(b[0], undefined, { numeric: true }));
  }, [bands]);

  // Top 5 worst channels (lowest Cpk) across the bands in view, needing enough samples to be meaningful.
  const worstChannels = useMemo(() => {
    const rows = [];
    for (const b of bands) for (const c of b.channels) if (c.cpk != null && c.count >= 5) rows.push({ c, band: b });
    return rows.sort((a, b) => a.c.cpk - b.c.cpk).slice(0, 5);
  }, [bands]);

  const totalOos = allBands.reduce((s, b) => s + b.channels.reduce((t, c) => t + c.outOfSpec, 0), 0);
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
          </>
        )}
        {durationMs != null && <span className="text-[10px] font-mono text-slate-400">{(durationMs / 1000).toFixed(2)}s</span>}
        <span className="ml-auto text-[11px] text-slate-500">● trung bình · hộp = ±σ · vạch mảnh = P5–P95 · vạch đỏ = spec · màu theo Cpk</span>
      </div>

      {error && (
        <div className="p-4 rounded-2xl bg-rose-500/10 border border-rose-500/30 text-rose-700 text-sm flex items-center justify-between">
          <span>{error}</span>
          <button onClick={load} className="px-3 py-1.5 rounded-lg bg-rose-600 text-white text-xs font-semibold">Thử lại</button>
        </div>
      )}

      {!error && (
        <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
          <Kpi icon={Layers} label="Model group" value={loading && !data ? '…' : groups.length} tone="bg-fuchsia-100 text-fuchsia-700" />
          <Kpi icon={Radio} label="Số band" value={loading && !data ? '…' : (tech ? `${bands.length}/${allBands.length}` : bands.length)} tone="bg-slate-100 text-slate-700" />
          <Kpi icon={Activity} label="Tổng mẫu đo" value={(data?.totalValues || 0).toLocaleString()} tone="bg-slate-100 text-slate-700" />
          <Kpi icon={AlertTriangle} label="Mẫu ngoài spec" value={totalOos.toLocaleString()} tone={totalOos ? 'bg-rose-100 text-rose-700' : 'bg-emerald-100 text-emerald-700'} />
        </div>
      )}

      {!error && worstChannels.length > 0 && (
        <div className="glass-panel border border-rose-200 p-4">
          <div className="flex items-center gap-2 mb-3">
            <AlertTriangle className="w-4 h-4 text-rose-600" />
            <span className="text-sm font-bold text-slate-900 font-display">Top 5 channel phân tán nhất</span>
            <span className="text-[11px] text-slate-500">Cpk thấp nhất (≥5 mẫu){tech ? ` · ${tech}` : ''}</span>
          </div>
          <div className="space-y-1.5">
            {worstChannels.map(({ c, band }, i) => {
              const { pos } = domainOf(c.min, c.max, band.specMin, band.specMax);
              return (
                <SpreadRow key={`${band.modelGroupId}-${band.stepName}-${c.channelId}`} c={c} specMin={band.specMin} specMax={band.specMax} pos={pos}
                  label={(
                    <span className="w-64 shrink-0 flex items-center gap-1 min-w-0">
                      <button onClick={() => goToBand(band)} title="Xem toàn bộ band này ở dưới (so jig với cả band)"
                        className="shrink-0 w-5 h-5 rounded-md bg-fuchsia-100 hover:bg-fuchsia-200 text-fuchsia-700 flex items-center justify-center">
                        <ArrowDownToLine className="w-3 h-3" />
                      </button>
                      <span className="truncate" title={`${band.band} · ${band.modelGroup} · ${[c.line, c.station, c.channelName].filter(Boolean).join(' · ')} · spec ${fmt(band.specMin)}–${fmt(band.specMax)}`}>
                        <span className="font-mono text-slate-400">#{i + 1}</span>{' '}
                        <span className="font-bold text-slate-800">{band.band}</span>
                        <span className="text-slate-400"> · {band.modelGroup} · {[c.line, c.station, c.channelName].filter(Boolean).join(' · ')}</span>
                      </span>
                    </span>
                  )} />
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
        <div className="space-y-6">
          {groups.map(([mg, mgBands]) => (
            <div key={mg} className="space-y-3">
              <div className="flex items-center gap-2">
                <Layers className="w-4 h-4 text-fuchsia-600" />
                <span className="text-sm font-bold text-slate-900 font-display">{mg}</span>
                <span className="text-[11px] text-slate-500">{mgBands.length} band</span>
                <div className="flex-1 h-px bg-slate-200" />
              </div>
              <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
                {mgBands.map(b => <BandCard key={`${b.modelGroupId}-${b.stepName}`} band={b} highlight={highlightId === bandDomId(b)} />)}
              </div>
            </div>
          ))}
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
