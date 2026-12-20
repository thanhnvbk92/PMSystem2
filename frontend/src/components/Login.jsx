import React, { useState } from 'react';
import { Activity, LogIn, UserPlus, Loader2 } from 'lucide-react';
import { AuthApi, errorMessage } from '../services/auth';
import { useAuth } from '../auth/AuthContext';

const input = 'w-full rounded-xl border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 outline-none focus:border-blue-500 focus:ring-2 focus:ring-blue-500/20';
const label = 'block text-xs font-semibold text-slate-600 mb-1';

/** Trang đăng nhập / đăng ký (đăng ký xong phải chờ quản trị viên duyệt). */
export default function Login() {
  const { setMe } = useAuth();
  const [tab, setTab] = useState('login');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [login, setLogin] = useState({ username: '', password: '' });
  const [reg, setReg] = useState({ username: '', fullName: '', department: '', email: '', password: '', confirm: '' });

  const submitLogin = async (e) => {
    e.preventDefault();
    setError(''); setNotice(''); setBusy(true);
    try {
      setMe(await AuthApi.login(login.username.trim(), login.password));
    } catch (err) {
      setError(errorMessage(err, 'Đăng nhập không thành công'));
    } finally { setBusy(false); }
  };

  const submitRegister = async (e) => {
    e.preventDefault();
    setError(''); setNotice('');
    if (reg.password.length < 8) { setError('Mật khẩu phải có ít nhất 8 ký tự'); return; }
    if (reg.password !== reg.confirm) { setError('Hai lần nhập mật khẩu không khớp'); return; }
    setBusy(true);
    try {
      const r = await AuthApi.register({
        username: reg.username.trim(), fullName: reg.fullName.trim(),
        department: reg.department.trim() || null, email: reg.email.trim() || null, password: reg.password,
      });
      setNotice(r?.message || 'Đã gửi đăng ký, chờ quản trị viên duyệt');
      setLogin({ username: reg.username.trim(), password: '' });
      setReg({ username: '', fullName: '', department: '', email: '', password: '', confirm: '' });
      setTab('login');
    } catch (err) {
      setError(errorMessage(err, 'Đăng ký không thành công'));
    } finally { setBusy(false); }
  };

  const tabBtn = (id, Icon, text) => (
    <button type="button" onClick={() => { setTab(id); setError(''); }}
      className={`flex-1 flex items-center justify-center gap-2 rounded-xl px-3 py-2 text-sm font-semibold transition ${tab === id ? 'bg-white text-blue-700 shadow' : 'text-slate-600 hover:text-slate-900'}`}>
      <Icon className="w-4 h-4" /> {text}
    </button>
  );

  return (
    <div className="min-h-screen bg-slate-50 flex items-center justify-center p-4">
      <div className="w-full max-w-md glass-panel border border-slate-200 p-6 space-y-5">
        <div className="flex items-center gap-3">
          <div className="w-12 h-12 rounded-2xl bg-gradient-to-br from-blue-600 to-indigo-600 flex items-center justify-center shadow-lg">
            <Activity className="w-6 h-6 text-white" />
          </div>
          <div>
            <h1 className="text-lg font-bold text-slate-900 font-display">FCT System</h1>
            <p className="text-xs text-slate-500">Đăng nhập bằng mã nhân viên</p>
          </div>
        </div>

        <div className="flex gap-1 rounded-2xl bg-slate-100 p-1">
          {tabBtn('login', LogIn, 'Đăng nhập')}
          {tabBtn('register', UserPlus, 'Đăng ký')}
        </div>

        {error && <div className="rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-sm text-rose-700">{error}</div>}
        {notice && <div className="rounded-xl border border-emerald-200 bg-emerald-50 px-3 py-2 text-sm text-emerald-700">{notice}</div>}

        {tab === 'login' ? (
          <form onSubmit={submitLogin} className="space-y-3">
            <div>
              <label className={label}>Mã nhân viên</label>
              <input className={input} autoFocus autoComplete="username" value={login.username}
                onChange={e => setLogin({ ...login, username: e.target.value })} required />
            </div>
            <div>
              <label className={label}>Mật khẩu</label>
              <input className={input} type="password" autoComplete="current-password" value={login.password}
                onChange={e => setLogin({ ...login, password: e.target.value })} required />
            </div>
            <button type="submit" disabled={busy}
              className="w-full flex items-center justify-center gap-2 rounded-xl bg-blue-600 px-4 py-2.5 text-sm font-semibold text-white hover:bg-blue-500 disabled:opacity-60">
              {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <LogIn className="w-4 h-4" />} Đăng nhập
            </button>
            <p className="text-xs text-slate-500">Quên mật khẩu? Liên hệ quản trị viên để đặt lại.</p>
          </form>
        ) : (
          <form onSubmit={submitRegister} className="space-y-3">
            <div className="grid grid-cols-2 gap-3">
              <div>
                <label className={label}>Mã nhân viên *</label>
                <input className={input} autoComplete="username" value={reg.username}
                  onChange={e => setReg({ ...reg, username: e.target.value })} required />
              </div>
              <div>
                <label className={label}>Bộ phận</label>
                <input className={input} value={reg.department} onChange={e => setReg({ ...reg, department: e.target.value })} />
              </div>
            </div>
            <div>
              <label className={label}>Họ tên *</label>
              <input className={input} value={reg.fullName} onChange={e => setReg({ ...reg, fullName: e.target.value })} required />
            </div>
            <div>
              <label className={label}>Email (tùy chọn)</label>
              <input className={input} type="email" value={reg.email} onChange={e => setReg({ ...reg, email: e.target.value })} />
            </div>
            <div className="grid grid-cols-2 gap-3">
              <div>
                <label className={label}>Mật khẩu * (≥ 8 ký tự)</label>
                <input className={input} type="password" autoComplete="new-password" value={reg.password}
                  onChange={e => setReg({ ...reg, password: e.target.value })} required />
              </div>
              <div>
                <label className={label}>Nhập lại mật khẩu *</label>
                <input className={input} type="password" autoComplete="new-password" value={reg.confirm}
                  onChange={e => setReg({ ...reg, confirm: e.target.value })} required />
              </div>
            </div>
            <button type="submit" disabled={busy}
              className="w-full flex items-center justify-center gap-2 rounded-xl bg-indigo-600 px-4 py-2.5 text-sm font-semibold text-white hover:bg-indigo-500 disabled:opacity-60">
              {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <UserPlus className="w-4 h-4" />} Gửi đăng ký
            </button>
            <p className="text-xs text-slate-500">Tài khoản dùng được sau khi quản trị viên duyệt.</p>
          </form>
        )}
      </div>
    </div>
  );
}
