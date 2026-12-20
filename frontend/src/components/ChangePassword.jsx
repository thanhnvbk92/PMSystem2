import React, { useState } from 'react';
import { KeyRound, Loader2, LogOut, X } from 'lucide-react';
import { AuthApi, errorMessage } from '../services/auth';
import { useAuth } from '../auth/AuthContext';

const input = 'w-full rounded-xl border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 outline-none focus:border-blue-500 focus:ring-2 focus:ring-blue-500/20';
const label = 'block text-xs font-semibold text-slate-600 mb-1';

/**
 * Đổi mật khẩu. forced: sau khi quản trị viên đặt lại mật khẩu (toàn màn hình, chỉ đổi hoặc đăng xuất).
 * Không forced: hộp thoại mở từ menu người dùng.
 */
export default function ChangePassword({ forced = false, onClose }) {
  const { me, refresh, logout } = useAuth();
  const [form, setForm] = useState({ oldPassword: '', newPassword: '', confirm: '' });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [done, setDone] = useState(false);

  const submit = async (e) => {
    e.preventDefault();
    setError('');
    if (form.newPassword.length < 8) { setError('Mật khẩu mới phải có ít nhất 8 ký tự'); return; }
    if (form.newPassword !== form.confirm) { setError('Hai lần nhập mật khẩu mới không khớp'); return; }
    setBusy(true);
    try {
      await AuthApi.changePassword(form.oldPassword, form.newPassword);
      setDone(true);
      await refresh();
      if (!forced) setTimeout(() => onClose?.(), 800);
    } catch (err) {
      setError(errorMessage(err, 'Không đổi được mật khẩu'));
    } finally { setBusy(false); }
  };

  const panel = (
    <div className="w-full max-w-sm glass-panel border border-slate-200 bg-white p-6 space-y-4">
      <div className="flex items-center justify-between">
        <h2 className="flex items-center gap-2 text-base font-bold text-slate-900"><KeyRound className="w-5 h-5 text-amber-600" /> Đổi mật khẩu</h2>
        {!forced && <button type="button" onClick={onClose} className="text-slate-400 hover:text-slate-700"><X className="w-5 h-5" /></button>}
      </div>
      {forced && (
        <p className="text-sm text-slate-600">
          Xin chào <strong>{me?.fullName}</strong>. Mật khẩu của bạn vừa được đặt lại — hãy đặt mật khẩu mới để tiếp tục.
        </p>
      )}
      {error && <div className="rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-sm text-rose-700">{error}</div>}
      {done && <div className="rounded-xl border border-emerald-200 bg-emerald-50 px-3 py-2 text-sm text-emerald-700">Đã đổi mật khẩu.</div>}
      <form onSubmit={submit} className="space-y-3">
        <div>
          <label className={label}>{forced ? 'Mật khẩu tạm' : 'Mật khẩu hiện tại'}</label>
          <input className={input} type="password" autoComplete="current-password" value={form.oldPassword}
            onChange={e => setForm({ ...form, oldPassword: e.target.value })} required autoFocus />
        </div>
        <div>
          <label className={label}>Mật khẩu mới (≥ 8 ký tự)</label>
          <input className={input} type="password" autoComplete="new-password" value={form.newPassword}
            onChange={e => setForm({ ...form, newPassword: e.target.value })} required />
        </div>
        <div>
          <label className={label}>Nhập lại mật khẩu mới</label>
          <input className={input} type="password" autoComplete="new-password" value={form.confirm}
            onChange={e => setForm({ ...form, confirm: e.target.value })} required />
        </div>
        <button type="submit" disabled={busy}
          className="w-full flex items-center justify-center gap-2 rounded-xl bg-blue-600 px-4 py-2.5 text-sm font-semibold text-white hover:bg-blue-500 disabled:opacity-60">
          {busy && <Loader2 className="w-4 h-4 animate-spin" />} Lưu mật khẩu mới
        </button>
      </form>
      {forced && (
        <button type="button" onClick={logout} className="w-full flex items-center justify-center gap-2 text-sm text-slate-500 hover:text-slate-800">
          <LogOut className="w-4 h-4" /> Đăng xuất
        </button>
      )}
    </div>
  );

  return forced
    ? <div className="min-h-screen bg-slate-50 flex items-center justify-center p-4">{panel}</div>
    : <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 p-4">{panel}</div>;
}
