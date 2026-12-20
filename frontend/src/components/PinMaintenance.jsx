import React, { useState, useEffect, useCallback, useMemo } from 'react';
import { AlertTriangle, AlertCircle, RotateCcw, Wrench, Plus, Trash2, Save, Zap } from 'lucide-react';
import { PinMaintenanceApi } from '../services/api';
import { useCan } from '../auth/AuthContext';

const STATE_STYLE = {
  overdue: { label: 'Quá hạn', badge: 'bg-rose-100 text-rose-700 border-rose-300' },
  warn: { label: 'Sắp đến hạn', badge: 'bg-amber-100 text-amber-700 border-amber-300' },
  ok: { label: 'Bình thường', badge: 'bg-emerald-100 text-emerald-700 border-emerald-300' },
  unknown: { label: 'Chưa thiết lập', badge: 'bg-slate-100 text-slate-600 border-slate-300' },
};
const fmt = (n) => (n === null || n === undefined) ? '—' : Number(n).toLocaleString();
const fmtDays = (d) => (d === null || d === undefined) ? '—' : `${Math.round(d)} ngày`;
const fmtDate = (s) => s ? new Date(s).toLocaleDateString('vi-VN') : '—';

export default function PinMaintenance({ initialTab = 'monitor', lines = [], stations = [], models = [], onRefresh }) {
  const canReset = useCan('pin-maintenance').edit;
  const [tab, setTab] = useState(initialTab);
  const [lineId, setLineId] = useState('');
  const [stationId, setStationId] = useState('');
  const [status, setStatus] = useState([]);
  const [loading, setLoading] = useState(false);
  const [msg, setMsg] = useState(null);

  const filteredStations = useMemo(
    () => stations.filter(s => !lineId || String(s.lineId) === String(lineId)),
    [stations, lineId]);

  const loadStatus = useCallback(async () => {
    setLoading(true);
    try {
      const data = await PinMaintenanceApi.getStatus({
        lineId: lineId || undefined, stationId: stationId || undefined });
      setStatus(data || []);
    } catch (e) { setMsg({ type: 'err', text: 'Không tải được trạng thái: ' + (e.message || e) }); }
    finally { setLoading(false); }
  }, [lineId, stationId]);

  useEffect(() => { if (tab === 'monitor') loadStatus(); }, [tab, loadStatus]);

  const overdue = status.filter(s => s.state === 'overdue');
  const warn = status.filter(s => s.state === 'warn');

  const doReset = async (row) => {
    if (!window.confirm(`Xác nhận ĐÃ THAY "${row.pinPartName}" cho jig ${row.jigName} (${row.stationName})?`)) return;
    try {
      await PinMaintenanceApi.reset({ channelId: row.channelId, stationJigId: row.stationJigId, pinCode: row.pinPartCode, source: 'web' });
      setMsg({ type: 'ok', text: `Đã ghi nhận thay ${row.pinPartName} cho ${row.jigName}.` });
      loadStatus();
    } catch (e) {
      setMsg({ type: 'err', text: 'Lỗi reset: ' + (e.response?.data?.error || e.message) });
    }
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center gap-2 border-b border-slate-200">
        {[['monitor', 'Theo dõi'], ['history', 'Lịch sử'], ['config', 'Cấu hình']].map(([id, label]) => (
          <button key={id} onClick={() => setTab(id)}
            className={`px-4 py-2 text-sm font-semibold border-b-2 -mb-px ${tab === id ? 'border-amber-600 text-amber-700' : 'border-transparent text-slate-500 hover:text-slate-700'}`}>
            {label}
          </button>
        ))}
      </div>

      {msg && (
        <div className={`p-3 rounded-xl text-sm flex items-center justify-between ${msg.type === 'ok' ? 'bg-emerald-50 text-emerald-700' : 'bg-rose-50 text-rose-700'}`}>
          <span>{msg.text}</span>
          <button onClick={() => setMsg(null)} className="text-xs underline">đóng</button>
        </div>
      )}

      {tab === 'monitor' && (
        <>
          <div className="flex flex-wrap gap-3 items-end">
            <Field label="Line">
              <select value={lineId} onChange={e => { setLineId(e.target.value); setStationId(''); }} className="input">
                <option value="">Tất cả</option>
                {lines.map(l => <option key={l.id} value={l.id}>{l.name}</option>)}
              </select>
            </Field>
            <Field label="Trạm">
              <select value={stationId} onChange={e => setStationId(e.target.value)} className="input">
                <option value="">Tất cả</option>
                {filteredStations.map(s => <option key={s.id} value={s.id}>{s.lineName} · {s.name}</option>)}
              </select>
            </Field>
            <button onClick={loadStatus} className="btn-secondary">{loading ? 'Đang tải…' : 'Làm mới'}</button>
          </div>

          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <AlertBlock title="⛔ Quá hạn" color="rose" rows={overdue} onReset={canReset ? doReset : null} />
            <AlertBlock title="🟠 Sắp đến hạn (≤10 ngày)" color="amber" rows={warn} onReset={canReset ? doReset : null} />
          </div>

          <StatusTable rows={status} onReset={canReset ? doReset : null} loading={loading} />
        </>
      )}

      {tab === 'history' && <HistoryTab lines={lines} stations={stations} />}

      {tab === 'config' && (
        <ConfigTab stations={stations} models={models} setMsg={setMsg} onRefresh={onRefresh} />
      )}
    </div>
  );
}

function Field({ label, children }) {
  return (
    <div className="flex flex-col gap-1">
      <label className="text-[11px] font-semibold text-slate-500 uppercase tracking-wide">{label}</label>
      {children}
    </div>
  );
}

function StateBadge({ state }) {
  const s = STATE_STYLE[state] || STATE_STYLE.unknown;
  return <span className={`px-2 py-0.5 rounded-full text-[11px] font-semibold border ${s.badge}`}>{s.label}</span>;
}

function AlertBlock({ title, color, rows, onReset }) {
  return (
    <div className={`rounded-2xl border p-4 ${color === 'rose' ? 'border-rose-200 bg-rose-50/40' : 'border-amber-200 bg-amber-50/40'}`}>
      <div className="flex items-center gap-2 font-bold text-slate-800 mb-3">
        {color === 'rose' ? <AlertCircle className="w-4 h-4 text-rose-600" /> : <AlertTriangle className="w-4 h-4 text-amber-600" />}
        {title} <span className="text-sm font-mono text-slate-500">({rows.length})</span>
      </div>
      {rows.length === 0 ? <div className="text-sm text-slate-400">Không có</div> : (
        <div className="space-y-2 max-h-64 overflow-y-auto">
          {rows.map((r, i) => (
            <div key={i} className="flex items-center justify-between bg-white rounded-xl border border-slate-200 px-3 py-2 text-sm">
              <div>
                <div className="font-semibold text-slate-800">{r.lineName} · {r.stationName} · {r.jigName}</div>
                <div className="text-xs text-slate-500">{r.pinPartName} · còn {fmt(r.remaining)} · dự báo {fmtDays(r.daysToDue)}</div>
              </div>
              {onReset && <button onClick={() => onReset(r)} className="btn-reset"><RotateCcw className="w-3.5 h-3.5" /> Đã thay</button>}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

function StatusTable({ rows, onReset, loading }) {
  return (
    <div className="rounded-2xl border border-slate-200 bg-white overflow-hidden">
      <div className="px-4 py-2 font-bold text-slate-700 text-sm border-b border-slate-200">Trạng thái tất cả jig ({rows.length})</div>
      <div className="overflow-x-auto max-h-[480px]">
        <table className="w-full text-sm">
          <thead className="bg-slate-50 text-slate-500 text-[11px] uppercase sticky top-0">
            <tr>
              {['Line', 'Trạm', 'Jig', 'Scope', 'Món', 'Đã dùng', 'Còn', 'Lượt/ngày', 'Dự báo', 'Trạng thái', ''].map(h =>
                <th key={h} className="px-3 py-2 text-left font-semibold whitespace-nowrap">{h}</th>)}
            </tr>
          </thead>
          <tbody>
            {loading && <tr><td colSpan={11} className="px-3 py-6 text-center text-slate-400">Đang tải…</td></tr>}
            {!loading && rows.length === 0 && <tr><td colSpan={11} className="px-3 py-6 text-center text-slate-400">Chưa có dữ liệu. Hãy cấu hình jig/BOM và chạy bootstrap.</td></tr>}
            {rows.map((r, i) => (
              <tr key={i} className="border-t border-slate-100 hover:bg-slate-50">
                <td className="px-3 py-2 whitespace-nowrap">{r.lineName}</td>
                <td className="px-3 py-2 whitespace-nowrap">{r.stationName}</td>
                <td className="px-3 py-2 whitespace-nowrap">{r.jigName}</td>
                <td className="px-3 py-2 text-xs text-slate-500">{r.scope}</td>
                <td className="px-3 py-2 whitespace-nowrap">{r.pinPartName}</td>
                <td className="px-3 py-2 text-right tabular-nums">{fmt(r.used)}</td>
                <td className="px-3 py-2 text-right tabular-nums">{fmt(r.remaining)}</td>
                <td className="px-3 py-2 text-right tabular-nums">{r.ratePerDay ? Math.round(r.ratePerDay).toLocaleString() : '—'}</td>
                <td className="px-3 py-2 whitespace-nowrap">{fmtDays(r.daysToDue)}</td>
                <td className="px-3 py-2"><StateBadge state={r.state} /></td>
                <td className="px-3 py-2">{onReset && <button onClick={() => onReset(r)} className="btn-reset"><RotateCcw className="w-3.5 h-3.5" /></button>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function HistoryTab({ lines, stations }) {
  const [lineId, setLineId] = useState('');
  const [stationId, setStationId] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [rows, setRows] = useState([]);
  const [loading, setLoading] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setRows(await PinMaintenanceApi.getHistory({
        lineId: lineId || undefined, stationId: stationId || undefined,
        from: from || undefined, to: to || undefined }) || []);
    } finally { setLoading(false); }
  }, [lineId, stationId, from, to]);
  useEffect(() => { load(); }, [load]);

  const fStations = stations.filter(s => !lineId || String(s.lineId) === String(lineId));
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap gap-3 items-end">
        <Field label="Line"><select value={lineId} onChange={e => { setLineId(e.target.value); setStationId(''); }} className="input"><option value="">Tất cả</option>{lines.map(l => <option key={l.id} value={l.id}>{l.name}</option>)}</select></Field>
        <Field label="Trạm"><select value={stationId} onChange={e => setStationId(e.target.value)} className="input"><option value="">Tất cả</option>{fStations.map(s => <option key={s.id} value={s.id}>{s.lineName} · {s.name}</option>)}</select></Field>
        <Field label="Từ ngày"><input type="date" value={from} onChange={e => setFrom(e.target.value)} className="input" /></Field>
        <Field label="Đến ngày"><input type="date" value={to} onChange={e => setTo(e.target.value)} className="input" /></Field>
        <button onClick={load} className="btn-secondary">{loading ? 'Đang tải…' : 'Lọc'}</button>
      </div>
      <div className="rounded-2xl border border-slate-200 bg-white overflow-x-auto max-h-[560px]">
        <table className="w-full text-sm">
          <thead className="bg-slate-50 text-slate-500 text-[11px] uppercase sticky top-0">
            <tr>{['Ngày', 'Line', 'Trạm', 'Jig', 'Món', 'Người', 'Nguồn'].map(h => <th key={h} className="px-3 py-2 text-left font-semibold">{h}</th>)}</tr>
          </thead>
          <tbody>
            {rows.length === 0 && <tr><td colSpan={7} className="px-3 py-6 text-center text-slate-400">Chưa có lịch sử.</td></tr>}
            {rows.map(r => (
              <tr key={r.id} className="border-t border-slate-100 hover:bg-slate-50">
                <td className="px-3 py-2 whitespace-nowrap">{new Date(r.resetAt).toLocaleString('vi-VN')}</td>
                <td className="px-3 py-2">{r.lineName}</td>
                <td className="px-3 py-2">{r.stationName}</td>
                <td className="px-3 py-2">{r.jigName}</td>
                <td className="px-3 py-2">{r.pinPartName}</td>
                <td className="px-3 py-2">{r.operator || '—'}</td>
                <td className="px-3 py-2">
                  <span className={`px-2 py-0.5 rounded-full text-[11px] font-semibold ${r.source === 'estimate' ? 'bg-slate-100 text-slate-500' : 'bg-blue-100 text-blue-700'}`}>
                    {r.source === 'estimate' ? 'ước tính' : r.source === 'client' ? 'máy' : 'web'}
                  </span>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function ConfigTab({ stations, models, setMsg, onRefresh }) {
  const canEdit = useCan('pin-maintenance-config').edit;
  const [parts, setParts] = useState([]);
  const [stationId, setStationId] = useState('');
  const [jigs, setJigs] = useState([]);
  const [busy, setBusy] = useState(false);

  const loadParts = useCallback(async () => setParts(await PinMaintenanceApi.getParts() || []), []);
  const loadJigs = useCallback(async () => {
    if (!stationId) { setJigs([]); return; }
    setJigs(await PinMaintenanceApi.getStationJigs(stationId) || []);
  }, [stationId]);
  useEffect(() => { loadParts(); }, [loadParts]);
  useEffect(() => { loadJigs(); }, [loadJigs]);

  const station = stations.find(s => String(s.id) === String(stationId));
  const stationModels = models.filter(m => station && m.modelGroupId === station.modelGroupId);

  const savePart = async (p, lifetime) => {
    await PinMaintenanceApi.updatePart(p.id, { name: p.name, defaultLifetime: Number(lifetime), enabled: p.enabled });
    setMsg({ type: 'ok', text: `Đã lưu life-time ${p.name}.` }); loadParts();
  };
  const addJig = async (scope) => {
    const name = window.prompt(scope === 'body' ? 'Tên body jig:' : 'Tên insert jig:', scope === 'body' ? 'Body' : 'Insert 1');
    if (!name) return;
    await PinMaintenanceApi.upsertJig({ stationId: Number(stationId), name, scope, enabled: true });
    loadJigs();
  };
  const delJig = async (j) => { if (window.confirm(`Xóa jig ${j.name}?`)) { await PinMaintenanceApi.deleteJig(j.id); loadJigs(); } };
  const addBom = async (j, pinPartId) => { await PinMaintenanceApi.upsertBom({ stationJigId: j.id, pinPartId: Number(pinPartId), quantity: 1, enabled: true }); loadJigs(); };
  const delBom = async (b) => { await PinMaintenanceApi.deleteBom(b.id); loadJigs(); };
  const setBomLifetime = async (b, v) => { await PinMaintenanceApi.upsertBom({ id: b.id, stationJigId: b.stationJigId, pinPartId: b.pinPartId, quantity: b.quantity, lifetimeOverride: v === '' ? null : Number(v), enabled: b.enabled }); loadJigs(); };
  const toggleModel = async (j, modelId, checked) => {
    const next = checked ? [...j.modelIds, modelId] : j.modelIds.filter(x => x !== modelId);
    await PinMaintenanceApi.setJigModels(j.id, next); loadJigs();
  };
  const runSeed = async () => { setBusy(true); try { const r = await PinMaintenanceApi.seedJigs(); setMsg({ type: 'ok', text: `Seed scaffold: tạo ${r.created} body jig.` }); loadJigs(); } finally { setBusy(false); } };
  const runBootstrap = async () => {
    if (!window.confirm('Chạy bootstrap: tạo mốc ƯỚC TÍNH từ đầu năm cho các jig chưa có lịch sử. Tiếp tục?')) return;
    setBusy(true);
    try { const r = await PinMaintenanceApi.bootstrap(); setMsg({ type: 'ok', text: `Bootstrap: tạo ${r.inserted} mốc ước tính.` }); }
    finally { setBusy(false); }
  };

  return (
    <div className="space-y-5">
      <section className="rounded-2xl border border-slate-200 bg-white p-4">
        <div className="font-bold text-slate-700 mb-3 flex items-center gap-2"><Wrench className="w-4 h-4" /> Loại pin / fakra (life-time mặc định)</div>
        <table className="text-sm w-full max-w-xl">
          <thead className="text-slate-500 text-[11px] uppercase"><tr>{['Mã', 'Tên', 'Loại', 'Life-time', ''].map(h => <th key={h} className="px-2 py-1 text-left">{h}</th>)}</tr></thead>
          <tbody>
            {parts.map(p => (
              <tr key={p.id} className="border-t border-slate-100">
                <td className="px-2 py-1 font-mono text-xs">{p.code}</td>
                <td className="px-2 py-1">{p.name}</td>
                <td className="px-2 py-1 text-xs">{p.category}</td>
                <td className="px-2 py-1"><input defaultValue={p.defaultLifetime} className="input w-28" id={`part-${p.id}`} readOnly={!canEdit} /></td>
                <td className="px-2 py-1">{canEdit && <button onClick={() => savePart(p, document.getElementById(`part-${p.id}`).value)} className="btn-secondary"><Save className="w-3.5 h-3.5" /></button>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>

      <section className="rounded-2xl border border-slate-200 bg-white p-4 space-y-4">
        <div className="flex flex-wrap items-end gap-3">
          <Field label="Chọn trạm để cấu hình jig/BOM">
            <select value={stationId} onChange={e => setStationId(e.target.value)} className="input min-w-[260px]">
              <option value="">— Chọn trạm —</option>
              {stations.map(s => <option key={s.id} value={s.id}>{s.lineName} · {s.name}</option>)}
            </select>
          </Field>
          {canEdit && <>
          <button onClick={runSeed} disabled={busy} className="btn-secondary"><Plus className="w-3.5 h-3.5" /> Seed scaffold (BMW Wave)</button>
          <button onClick={runBootstrap} disabled={busy} className="btn-primary"><Zap className="w-3.5 h-3.5" /> Chạy bootstrap ước tính</button>
          </>}
        </div>

        {stationId && (
          <div className="space-y-3">
            {canEdit && <div className="flex gap-2">
              <button onClick={() => addJig('body')} className="btn-secondary"><Plus className="w-3.5 h-3.5" /> Thêm body jig</button>
              <button onClick={() => addJig('insert')} className="btn-secondary"><Plus className="w-3.5 h-3.5" /> Thêm insert jig</button>
            </div>}
            {jigs.length === 0 && <div className="text-sm text-slate-400">Trạm chưa có jig. Thêm body/insert hoặc dùng Seed scaffold.</div>}
            {jigs.map(j => (
              <div key={j.id} className="rounded-xl border border-slate-200 p-3 space-y-2">
                <div className="flex items-center justify-between">
                  <div className="font-semibold text-slate-800">{j.name} <span className="text-xs font-normal text-slate-500">({j.scope})</span></div>
                  {canEdit && <button onClick={() => delJig(j)} className="text-rose-600 hover:text-rose-700"><Trash2 className="w-4 h-4" /></button>}
                </div>

                {j.scope === 'insert' && (
                  <div className="text-xs">
                    <div className="text-slate-500 mb-1">Model dùng insert này:</div>
                    <div className="flex flex-wrap gap-2">
                      {stationModels.length === 0 && <span className="text-slate-400">Trạm chưa gán model group có model.</span>}
                      {stationModels.map(m => (
                        <label key={m.id} className="flex items-center gap-1 bg-slate-50 border border-slate-200 rounded px-2 py-0.5">
                          <input type="checkbox" disabled={!canEdit} checked={j.modelIds.includes(m.id)} onChange={e => toggleModel(j, m.id, e.target.checked)} />
                          {m.name}
                        </label>
                      ))}
                    </div>
                  </div>
                )}

                <div>
                  <div className="text-xs text-slate-500 mb-1">BOM (pin/fakra trên jig này):</div>
                  <table className="text-sm w-full max-w-lg">
                    <tbody>
                      {j.bom.map(b => (
                        <tr key={b.id} className="border-t border-slate-100">
                          <td className="px-2 py-1">{b.pinPartName}</td>
                          <td className="px-2 py-1 text-xs text-slate-500">life-time:</td>
                          <td className="px-2 py-1"><input defaultValue={b.lifetimeOverride ?? ''} placeholder={b.effectiveLifetime} readOnly={!canEdit} onBlur={e => { if (canEdit) setBomLifetime(b, e.target.value); }} className="input w-28" /></td>
                          <td className="px-2 py-1">{canEdit && <button onClick={() => delBom(b)} className="text-rose-600"><Trash2 className="w-3.5 h-3.5" /></button>}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  {canEdit && <div className="mt-1 flex items-center gap-2">
                    <select className="input" id={`addbom-${j.id}`}>
                      {parts.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
                    </select>
                    <button onClick={() => addBom(j, document.getElementById(`addbom-${j.id}`).value)} className="btn-secondary"><Plus className="w-3.5 h-3.5" /> Thêm part</button>
                  </div>}
                </div>
              </div>
            ))}
          </div>
        )}
      </section>
    </div>
  );
}
