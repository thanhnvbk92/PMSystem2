import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Check, X, Lock, Unlock, KeyRound, LogOut, MonitorPlay, RefreshCw, Copy, Loader2 } from 'lucide-react';
import { AccountsApi, errorMessage } from '../services/auth';

const STATUS = {
  pending: { label: 'Chờ duyệt', cls: 'bg-amber-100 text-amber-800' },
  active: { label: 'Đang dùng', cls: 'bg-emerald-100 text-emerald-800' },
  locked: { label: 'Đã khóa', cls: 'bg-rose-100 text-rose-800' },
  rejected: { label: 'Từ chối', cls: 'bg-slate-200 text-slate-700' },
};

const fmt = (d) => (d ? new Date(d).toLocaleString('vi-VN') : '—');

const btn = 'inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg text-xs font-semibold disabled:opacity-50';

/** Sao chép được cả khi trang chạy http (navigator.clipboard chỉ có trên https/localhost). */
async function copyText(text) {
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch { /* thử cách cũ bên dưới */ }
  const ta = document.createElement('textarea');
  ta.value = text;
  ta.setAttribute('readonly', '');
  ta.style.position = 'fixed';
  ta.style.opacity = '0';
  document.body.appendChild(ta);
  ta.select();
  let ok = false;
  try { ok = document.execCommand('copy'); } catch { ok = false; }
  document.body.removeChild(ta);
  return ok;
}

function Modal({ title, children, onClose }) {
  return (
    <div className="fixed inset-0 z-50 bg-slate-900/40 flex items-center justify-center p-4" onMouseDown={onClose}>
      <div className="bg-white rounded-2xl shadow-xl w-full max-w-md p-6" onMouseDown={(e) => e.stopPropagation()}>
        <div className="flex items-center justify-between mb-4">
          <h3 className="text-base font-bold text-slate-900">{title}</h3>
          <button type="button" onClick={onClose} className="text-slate-400 hover:text-slate-700"><X className="w-5 h-5" /></button>
        </div>
        {children}
      </div>
    </div>
  );
}

function TempPasswordModal({ info, onClose }) {
  const [copied, setCopied] = useState(null);
  return (
    <Modal title="Mật khẩu tạm" onClose={onClose}>
      <p className="text-sm text-slate-600 mb-3">
        Mật khẩu tạm của <b>{info.username}</b>. Chỉ hiện một lần — hãy gửi cho người dùng. Họ sẽ phải đổi mật khẩu khi đăng nhập.
      </p>
      <div className="flex items-center gap-2">
        <code className="flex-1 px-3 py-2 rounded-lg bg-slate-100 text-lg font-mono tracking-wider select-all">{info.password}</code>
        <button type="button" className={`${btn} bg-blue-600 text-white hover:bg-blue-500`}
          onClick={async () => setCopied(await copyText(info.password))}>
          <Copy className="w-4 h-4" /> Sao chép
        </button>
      </div>
      {copied === true && <p className="text-xs text-emerald-700 mt-2">Đã sao chép.</p>}
      {copied === false && <p className="text-xs text-rose-700 mt-2">Không sao chép được, hãy bôi đen và chép tay.</p>}
    </Modal>
  );
}

function ScreenModal({ groups, onClose, onCreated }) {
  const [form, setForm] = useState({ username: '', fullName: '', groupId: groups.find(g => !g.isAdmin)?.id ?? '', password: '', confirm: '' });
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const set = (k) => (e) => setForm(f => ({ ...f, [k]: e.target.value }));

  const submit = async (e) => {
    e.preventDefault();
    if (form.password !== form.confirm) { setError('Mật khẩu nhập lại không khớp'); return; }
    setBusy(true); setError('');
    try {
      await AccountsApi.createScreen({ username: form.username, fullName: form.fullName, groupId: Number(form.groupId), password: form.password });
      onCreated();
    } catch (err) {
      setError(errorMessage(err));
    } finally { setBusy(false); }
  };

  const input = 'w-full px-3 py-2 rounded-lg border border-slate-300 text-sm';
  return (
    <Modal title="Tạo tài khoản màn hình" onClose={onClose}>
      <p className="text-xs text-slate-500 mb-3">Dùng cho màn hình theo dõi: chỉ có quyền Xem của nhóm, đăng nhập giữ 365 ngày.</p>
      <form onSubmit={submit} className="space-y-3">
        <input className={input} placeholder="Mã tài khoản (vd: tv-line1)" value={form.username} onChange={set('username')} required />
        <input className={input} placeholder="Tên màn hình" value={form.fullName} onChange={set('fullName')} required />
        <select className={input} value={form.groupId} onChange={set('groupId')} required>
          {groups.map(g => <option key={g.id} value={g.id}>{g.name}</option>)}
        </select>
        <input className={input} type="password" placeholder="Mật khẩu" value={form.password} onChange={set('password')} required autoComplete="new-password" />
        <input className={input} type="password" placeholder="Nhập lại mật khẩu" value={form.confirm} onChange={set('confirm')} required autoComplete="new-password" />
        {error && <p className="text-sm text-rose-700">{error}</p>}
        <button type="submit" disabled={busy} className="w-full py-2 rounded-lg bg-blue-600 text-white text-sm font-semibold hover:bg-blue-500 disabled:opacity-50">
          {busy ? 'Đang tạo…' : 'Tạo tài khoản'}
        </button>
      </form>
    </Modal>
  );
}

/** Quản trị người dùng: duyệt đăng ký, đổi nhóm, khóa, đặt lại mật khẩu, tài khoản màn hình. */
export default function AdminUsers() {
  const [tab, setTab] = useState('pending');
  const [statusFilter, setStatusFilter] = useState('');
  const [users, setUsers] = useState([]);
  const [groups, setGroups] = useState([]);
  const [approveGroup, setApproveGroup] = useState({});
  const [loading, setLoading] = useState(false);
  const [busyId, setBusyId] = useState(null);
  const [error, setError] = useState('');
  const [tempPw, setTempPw] = useState(null);
  const [showScreen, setShowScreen] = useState(false);

  const defaultGroupId = useMemo(() => groups.find(g => !g.isAdmin)?.id ?? groups[0]?.id, [groups]);

  const load = useCallback(async () => {
    setLoading(true); setError('');
    try {
      const [u, g] = await Promise.all([
        AccountsApi.users(tab === 'pending' ? 'pending' : statusFilter || null),
        AccountsApi.groups(),
      ]);
      setUsers(u); setGroups(g);
    } catch (err) {
      setError(errorMessage(err));
    } finally { setLoading(false); }
  }, [tab, statusFilter]);

  useEffect(() => { load(); }, [load]);

  const act = async (id, fn, confirmText) => {
    if (confirmText && !window.confirm(confirmText)) return;
    setBusyId(id); setError('');
    try {
      await fn();
      await load();
    } catch (err) {
      setError(errorMessage(err));
    } finally { setBusyId(null); }
  };

  const resetPassword = async (u) => {
    if (!window.confirm(`Đặt lại mật khẩu cho ${u.username}? Mật khẩu cũ sẽ không dùng được nữa.`)) return;
    setBusyId(u.id); setError('');
    try {
      const password = await AccountsApi.resetPassword(u.id);
      setTempPw({ username: u.username, password });
      await load();
    } catch (err) {
      setError(errorMessage(err));
    } finally { setBusyId(null); }
  };

  const groupSelect = (value, onChange, disabled) => (
    <select className="px-2 py-1.5 rounded-lg border border-slate-300 text-xs bg-white" value={value ?? ''} onChange={onChange} disabled={disabled}>
      {value == null && <option value="">— chọn nhóm —</option>}
      {groups.map(g => <option key={g.id} value={g.id}>{g.name}</option>)}
    </select>
  );

  const tabBtn = (id, label) => (
    <button type="button" onClick={() => setTab(id)}
      className={`px-4 py-2 rounded-xl text-sm font-semibold ${tab === id ? 'bg-slate-800 text-white' : 'bg-white text-slate-700 border border-slate-200 hover:bg-slate-50'}`}>
      {label}
    </button>
  );

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-2">
        {tabBtn('pending', 'Chờ duyệt')}
        {tabBtn('all', 'Tất cả')}
        {tab === 'all' && (
          <select className="px-3 py-2 rounded-xl border border-slate-200 text-sm bg-white" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)}>
            <option value="">Mọi trạng thái</option>
            {Object.entries(STATUS).map(([k, s]) => <option key={k} value={k}>{s.label}</option>)}
          </select>
        )}
        <div className="flex-1" />
        <button type="button" onClick={load} className={`${btn} bg-white border border-slate-200 text-slate-700 hover:bg-slate-50`}>
          <RefreshCw className={`w-4 h-4 ${loading ? 'animate-spin' : ''}`} /> Tải lại
        </button>
        <button type="button" onClick={() => setShowScreen(true)} className={`${btn} bg-blue-600 text-white hover:bg-blue-500`}>
          <MonitorPlay className="w-4 h-4" /> Tạo tài khoản màn hình
        </button>
      </div>

      {error && <div className="px-4 py-2 rounded-xl bg-rose-50 border border-rose-200 text-sm text-rose-800">{error}</div>}

      <div className="glass-panel border border-slate-200 overflow-x-auto">
        <table className="w-full text-sm">
          <thead className="bg-slate-50 text-slate-600 text-xs uppercase">
            {tab === 'pending' ? (
              <tr>
                <th className="px-3 py-2 text-left">Mã</th><th className="px-3 py-2 text-left">Họ tên</th>
                <th className="px-3 py-2 text-left">Bộ phận</th><th className="px-3 py-2 text-left">Email</th>
                <th className="px-3 py-2 text-left">Ngày đăng ký</th><th className="px-3 py-2 text-left">Nhóm</th>
                <th className="px-3 py-2" />
              </tr>
            ) : (
              <tr>
                <th className="px-3 py-2 text-left">Mã</th><th className="px-3 py-2 text-left">Họ tên</th>
                <th className="px-3 py-2 text-left">Loại</th><th className="px-3 py-2 text-left">Nhóm</th>
                <th className="px-3 py-2 text-left">Trạng thái</th><th className="px-3 py-2 text-left">Đăng nhập gần nhất</th>
                <th className="px-3 py-2" />
              </tr>
            )}
          </thead>
          <tbody className="divide-y divide-slate-100">
            {users.length === 0 && !loading && (
              <tr><td colSpan={7} className="px-3 py-8 text-center text-slate-500">
                {tab === 'pending' ? 'Không có đăng ký nào chờ duyệt.' : 'Không có tài khoản nào.'}
              </td></tr>
            )}
            {tab === 'pending' && users.map(u => {
              const gid = approveGroup[u.id] ?? defaultGroupId;
              const busy = busyId === u.id;
              return (
                <tr key={u.id}>
                  <td className="px-3 py-2 font-mono">{u.username}</td>
                  <td className="px-3 py-2">{u.fullName}</td>
                  <td className="px-3 py-2">{u.department || '—'}</td>
                  <td className="px-3 py-2">{u.email || '—'}</td>
                  <td className="px-3 py-2 whitespace-nowrap">{fmt(u.createdAt)}</td>
                  <td className="px-3 py-2">{groupSelect(gid, (e) => setApproveGroup(a => ({ ...a, [u.id]: Number(e.target.value) })), busy)}</td>
                  <td className="px-3 py-2 whitespace-nowrap text-right space-x-1">
                    <button type="button" disabled={busy || gid == null} className={`${btn} bg-emerald-600 text-white hover:bg-emerald-500`}
                      onClick={() => act(u.id, () => AccountsApi.approve(u.id, gid))}>
                      {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Check className="w-4 h-4" />} Duyệt
                    </button>
                    <button type="button" disabled={busy} className={`${btn} bg-white border border-slate-300 text-slate-700 hover:bg-slate-50`}
                      onClick={() => act(u.id, () => AccountsApi.reject(u.id), `Từ chối đăng ký của ${u.username}?`)}>
                      <X className="w-4 h-4" /> Từ chối
                    </button>
                  </td>
                </tr>
              );
            })}
            {tab === 'all' && users.map(u => {
              const busy = busyId === u.id;
              const st = STATUS[u.status] || { label: u.status, cls: 'bg-slate-100 text-slate-700' };
              const approved = u.status === 'active' || u.status === 'locked';
              return (
                <tr key={u.id}>
                  <td className="px-3 py-2 font-mono">{u.username}</td>
                  <td className="px-3 py-2">{u.fullName}</td>
                  <td className="px-3 py-2">{u.kind === 'screen' ? 'Màn hình' : 'Người dùng'}</td>
                  <td className="px-3 py-2">
                    {approved
                      ? groupSelect(u.groupId, (e) => act(u.id, () => AccountsApi.setGroup(u.id, Number(e.target.value))), busy)
                      : (u.groupName || '—')}
                  </td>
                  <td className="px-3 py-2"><span className={`px-2 py-0.5 rounded-full text-xs font-semibold ${st.cls}`}>{st.label}</span></td>
                  <td className="px-3 py-2 whitespace-nowrap">{fmt(u.lastLoginAt)}</td>
                  <td className="px-3 py-2 whitespace-nowrap text-right space-x-1">
                    {(u.status === 'pending' || u.status === 'rejected') && (
                      <button type="button" disabled={busy || defaultGroupId == null} className={`${btn} bg-emerald-600 text-white hover:bg-emerald-500`}
                        onClick={() => act(u.id, () => AccountsApi.approve(u.id, defaultGroupId))}
                        title="Duyệt vào nhóm mặc định, đổi nhóm sau">
                        <Check className="w-4 h-4" /> Duyệt
                      </button>
                    )}
                    {u.status === 'active' && (
                      <button type="button" disabled={busy} className={`${btn} bg-white border border-rose-300 text-rose-700 hover:bg-rose-50`}
                        onClick={() => act(u.id, () => AccountsApi.lock(u.id), `Khóa tài khoản ${u.username}? Người này sẽ bị đăng xuất.`)}>
                        <Lock className="w-4 h-4" /> Khóa
                      </button>
                    )}
                    {u.status === 'locked' && (
                      <button type="button" disabled={busy} className={`${btn} bg-white border border-emerald-300 text-emerald-700 hover:bg-emerald-50`}
                        onClick={() => act(u.id, () => AccountsApi.unlock(u.id))}>
                        <Unlock className="w-4 h-4" /> Mở khóa
                      </button>
                    )}
                    {approved && (
                      <>
                        <button type="button" disabled={busy} className={`${btn} bg-white border border-slate-300 text-slate-700 hover:bg-slate-50`}
                          onClick={() => resetPassword(u)}>
                          <KeyRound className="w-4 h-4" /> Đặt lại mật khẩu
                        </button>
                        <button type="button" disabled={busy} className={`${btn} bg-white border border-slate-300 text-slate-700 hover:bg-slate-50`}
                          onClick={() => act(u.id, () => AccountsApi.revoke(u.id), `Đăng xuất ${u.username} khỏi mọi máy?`)}>
                          <LogOut className="w-4 h-4" /> Đăng xuất mọi nơi
                        </button>
                      </>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      {tempPw && <TempPasswordModal info={tempPw} onClose={() => setTempPw(null)} />}
      {showScreen && (
        <ScreenModal groups={groups} onClose={() => setShowScreen(false)}
          onCreated={() => { setShowScreen(false); setTab('all'); load(); }} />
      )}
    </div>
  );
}
