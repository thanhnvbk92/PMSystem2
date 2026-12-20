import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { Loader2, ServerCrash } from 'lucide-react';
import { AuthApi } from '../services/auth';
import { stopSignalR } from '../services/signalr';
import { canEdit, canView } from './permissions';
import Login from '../components/Login';
import ChangePassword from '../components/ChangePassword';

const AuthContext = createContext({ me: null, status: 'loading', refresh: async () => null, logout: async () => {}, setMe: () => {} });

const stateFor = (me) => ({ status: me.mustChangePassword ? 'mustChange' : 'ready', me });

/** Phiên đăng nhập: loading | anonymous | mustChange | ready | error (không kết nối được máy chủ). */
export function AuthProvider({ children }) {
  const [state, setState] = useState({ status: 'loading', me: null });

  const refresh = useCallback(async () => {
    try {
      const me = await AuthApi.me();
      setState(stateFor(me));
      return me;
    } catch (err) {
      setState(err?.response?.status === 401 ? { status: 'anonymous', me: null } : { status: 'error', me: null });
      return null;
    }
  }, []);

  const logout = useCallback(async () => {
    try { await AuthApi.logout(); } catch { /* vẫn đăng xuất phía giao diện */ }
    await stopSignalR();
    setState({ status: 'anonymous', me: null });
  }, []);

  const setMe = useCallback((me) => setState(stateFor(me)), []);

  useEffect(() => { refresh(); }, [refresh]);

  useEffect(() => {
    const onUnauthorized = () => {
      stopSignalR();
      setState({ status: 'anonymous', me: null });
    };
    const onMustChange = () => refresh();
    window.addEventListener('pms2:unauthorized', onUnauthorized);
    window.addEventListener('pms2:must-change', onMustChange);
    return () => {
      window.removeEventListener('pms2:unauthorized', onUnauthorized);
      window.removeEventListener('pms2:must-change', onMustChange);
    };
  }, [refresh]);

  const value = useMemo(() => ({ ...state, refresh, logout, setMe }), [state, refresh, logout, setMe]);
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export const useAuth = () => useContext(AuthContext);

/** Quyền Xem/Sửa của trang `pageId` cho người đang đăng nhập. */
export const useCan = (pageId) => {
  const { me } = useAuth();
  return { view: canView(me, pageId), edit: canEdit(me, pageId) };
};

/** Chỉ hiện ứng dụng khi đã đăng nhập; còn lại hiện trang đăng nhập / đổi mật khẩu bắt buộc. */
export function AuthGate({ children }) {
  const { status, refresh } = useAuth();
  if (status === 'loading') {
    return (
      <div className="min-h-screen flex items-center justify-center bg-slate-50 text-slate-600 gap-2">
        <Loader2 className="w-5 h-5 animate-spin" /> Đang tải…
      </div>
    );
  }
  if (status === 'error') {
    return (
      <div className="min-h-screen flex flex-col items-center justify-center bg-slate-50 text-slate-700 gap-3">
        <ServerCrash className="w-8 h-8 text-rose-600" />
        <p>Không kết nối được máy chủ FCT System.</p>
        <button type="button" onClick={refresh} className="px-4 py-2 rounded-xl bg-blue-600 text-white text-sm font-semibold hover:bg-blue-500">
          Thử lại
        </button>
      </div>
    );
  }
  if (status === 'anonymous') return <Login />;
  if (status === 'mustChange') return <ChangePassword forced />;
  return children;
}
