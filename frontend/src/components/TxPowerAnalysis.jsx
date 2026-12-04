import React, { useState, useMemo, useEffect, useCallback } from 'react';
import {
  BarChart, Bar, XAxis, YAxis, Tooltip, ResponsiveContainer, ReferenceLine, Cell,
} from 'recharts';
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

/** Cpk color: >=1.67 excellent, >=1.33 good, >=1.0 marginal, else poor. */
const cpkTone = (cpk) => cpk == null ? 'text-slate-400'
  : cpk >= 1.67 ? 'text-emerald-700' : cpk >= 1.33 ? 'text-teal-700' : cpk >= 1.0 ? 'text-amber-700' : 'text-rose-700';

function BandCard({ band }) {
  const { histLo, histHi, histogram, specMin, specMax, mean, std } = band;
  const bins = histogram.length;
  const width = (histHi - histLo) || 1;
  const data = histogram.map((c, i) => ({
    x: histLo + (i + 0.5) * (width / bins),
    count: c,
    inSpec: (specMin == null || histLo + (i + 1) * (width / bins) >= specMin)
      && (specMax == null || histLo + i * (width / bins) <= specMax),
  }));
  const peak = Math.max(1, ...histogram);
  const oos = band.outOfSpec > 0;
  return (
    <div className="glass-panel border border-slate-200 p-4 space-y-3">
      <div className="flex items-start justify-between gap-2">
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <span className="truncate text-sm font-bold text-slate-900 font-display" title={band.stepName}>{band.band}</span>
            {band.tech && <span className="shrink-0 rounded bg-slate-100 px-1.5 py-0.5 text-[10px] font-semibold text-slate-600">{band.tech}</span>}
          </div>
          <div className="text-[11px] text-slate-500">{band.count.toLocaleString()} mẫu · spec {fmt(specMin)} – {fmt(specMax)} dBm</div>
        </div>
        <div className="shrink-0 text-right">
          <div className={`text-lg font-black font-mono ${cpkTone(band.cpk)}`}>{band.cpk == null ? '—' : `Cpk ${fmt(band.cpk)}`}</div>
          <div className={`text-[11px] font-semibold ${oos ? 'text-rose-700' : 'text-emerald-700'}`}>{fmt(band.passRate, 1)}% đạt{oos ? ` · ${band.outOfSpec} ngoài spec` : ''}</div>
        </div>
      </div>

      <div className="h-28 w-full">
        <ResponsiveContainer width="100%" height="100%">
          <BarChart data={data} margin={{ top: 4, right: 6, left: -26, bottom: 0 }} barCategoryGap={0}>
            <XAxis dataKey="x" type="number" domain={[histLo, histHi]} tickFormatter={(v) => fmt(v, 1)} fontSize={9} stroke="#94a3b8" tickCount={5} />
            <YAxis fontSize={9} stroke="#94a3b8" allowDecimals={false} domain={[0, peak]} width={34} />
            <Tooltip cursor={{ fill: '#f1f5f9' }} formatter={(v) => [v, 'Số mẫu']} labelFormatter={(v) => `${fmt(v, 2)} dBm`}
              contentStyle={{ fontSize: 11, borderRadius: 8, borderColor: '#e2e8f0' }} />
            {specMin != null && <ReferenceLine x={specMin} stroke="#e11d48" strokeDasharray="3 3" />}
            {specMax != null && <ReferenceLine x={specMax} stroke="#e11d48" strokeDasharray="3 3" />}
            <ReferenceLine x={mean} stroke="#334155" strokeWidth={1.5} />
            <Bar dataKey="count" radius={[2, 2, 0, 0]}>
              {data.map((d, i) => <Cell key={i} fill={d.inSpec ? '#8b5cf6' : '#f43f5e'} />)}
            </Bar>
          </BarChart>
        </ResponsiveContainer>
      </div>

      <div className="grid grid-cols-4 gap-2 text-center text-[11px]">
        <Stat label="Trung bình" value={`${fmt(mean)}`} />
        <Stat label="Độ lệch σ" value={fmt(std, 3)} tone={std > (specMax - specMin) / 6 ? 'text-amber-700' : 'text-slate-900'} />
        <Stat label="Min–Max" value={`${fmt(band.min, 1)}–${fmt(band.max, 1)}`} />
        <Stat label="P5–P95" value={`${fmt(band.p5, 1)}–${fmt(band.p95, 1)}`} />
      </div>
    </div>
  );
}

function Stat({ label, value, tone = 'text-slate-900' }) {
  return (
    <div>
      <div className="text-[10px] uppercase tracking-wider text-slate-500">{label}</div>
      <div className={`font-mono font-bold ${tone}`}>{value}</div>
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

  useEffect(() => { load(); }, [load]);

  const bands = data?.bands || [];
  const totalOos = bands.reduce((s, b) => s + b.outOfSpec, 0);
  const worst = bands.filter(b => b.cpk != null).sort((a, b) => a.cpk - b.cpk)[0];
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
        <button onClick={load} className="px-3 py-2 rounded-xl bg-slate-100 hover:bg-slate-200 border border-slate-200 text-xs font-semibold flex items-center gap-1.5">
          <RefreshCw className={`w-3.5 h-3.5 text-fuchsia-700 ${loading ? 'animate-spin' : ''}`} /> Tải lại
        </button>
        {durationMs != null && <span className="text-[10px] font-mono text-slate-400">{(durationMs / 1000).toFixed(2)}s</span>}
        <span className="ml-auto text-[11px] text-slate-500">Mỗi band = một bước đo TxPower; histogram cho thấy độ phân tán quanh spec</span>
      </div>

      {error && (
        <div className="p-4 rounded-2xl bg-rose-500/10 border border-rose-500/30 text-rose-700 text-sm flex items-center justify-between">
          <span>{error}</span>
          <button onClick={load} className="px-3 py-1.5 rounded-lg bg-rose-600 text-white text-xs font-semibold">Thử lại</button>
        </div>
      )}

      {!error && (
        <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
          <Kpi icon={Radio} label="Số band" value={loading && !data ? '…' : bands.length} tone="bg-fuchsia-100 text-fuchsia-700" />
          <Kpi icon={Activity} label="Tổng mẫu đo" value={(data?.totalValues || 0).toLocaleString()} tone="bg-slate-100 text-slate-700" />
          <Kpi icon={AlertTriangle} label="Mẫu ngoài spec" value={totalOos.toLocaleString()} tone={totalOos ? 'bg-rose-100 text-rose-700' : 'bg-emerald-100 text-emerald-700'} />
          <Kpi icon={Radio} label="Band Cpk thấp nhất" value={worst ? `${worst.band} (${fmt(worst.cpk)})` : '—'} tone="bg-amber-100 text-amber-700" small />
        </div>
      )}

      {loading && !data ? (
        <div className="py-16 text-center text-slate-500 text-sm">Đang tính độ phân tán TxPower…</div>
      ) : bands.length === 0 && !error ? (
        <div className="py-16 text-center text-slate-500 text-sm">Không có dữ liệu đo TxPower trong phạm vi đã chọn.</div>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-2 xl:grid-cols-3 gap-4">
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
