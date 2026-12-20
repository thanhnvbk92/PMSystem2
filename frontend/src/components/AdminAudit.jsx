import React, { useCallback, useEffect, useState } from 'react';
import { RefreshCw } from 'lucide-react';
import { AccountsApi, errorMessage } from '../services/auth';

const ACTIONS = {
  register: 'Đăng ký',
  login: 'Đăng nhập',
  login_failed: 'Đăng nhập sai',
  approve: 'Duyệt',
  reject: 'Từ chối',
  lock: 'Khóa',
  unlock: 'Mở khóa',
  set_group: 'Đổi nhóm',
  reset_password: 'Đặt lại mật khẩu',
  change_password: 'Đổi mật khẩu',
  revoke_sessions: 'Đăng xuất mọi nơi',
  screen_create: 'Tạo TK màn hình',
  create_admin: 'Tạo quản trị (CLI)',
  group_create: 'Tạo nhóm',
  group_update: 'Sửa nhóm',
  group_delete: 'Xóa nhóm',
};

const fmt = (d) => (d ? new Date(d).toLocaleString('vi-VN') : '—');
const th = 'px-3 py-2 text-left';

/** Nhật ký thao tác tài khoản + các lời gọi lạ trên cổng máy (5000). */
export default function AdminAudit() {
  const [audit, setAudit] = useState([]);
  const [portLog, setPortLog] = useState([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const load = useCallback(async () => {
    setLoading(true); setError('');
    try {
      const [a, p] = await Promise.all([AccountsApi.audit(200), AccountsApi.machinePortLog()]);
      setAudit(a);
      setPortLog([...p].sort((x, y) => Number(x.isMachineApi) - Number(y.isMachineApi) || y.count - x.count));
    } catch (err) {
      setError(errorMessage(err));
    } finally { setLoading(false); }
  }, []);

  useEffect(() => { load(); }, [load]);

  return (
    <div className="space-y-4">
      <div className="flex items-center">
        <h2 className="flex-1 text-base font-bold text-slate-900">Nhật ký thao tác (200 dòng mới nhất)</h2>
        <button type="button" onClick={load}
          className="inline-flex items-center gap-1 px-3 py-1.5 rounded-lg text-xs font-semibold bg-white border border-slate-200 text-slate-700 hover:bg-slate-50">
          <RefreshCw className={`w-4 h-4 ${loading ? 'animate-spin' : ''}`} /> Tải lại
        </button>
      </div>

      {error && <div className="px-4 py-2 rounded-xl bg-rose-50 border border-rose-200 text-sm text-rose-800">{error}</div>}

      <div className="glass-panel border border-slate-200 overflow-x-auto max-h-[480px] overflow-y-auto">
        <table className="w-full text-sm">
          <thead className="bg-slate-50 text-slate-600 text-xs uppercase sticky top-0">
            <tr><th className={th}>Thời gian</th><th className={th}>Người làm</th><th className={th}>Thao tác</th><th className={th}>Đối tượng</th><th className={th}>Ghi chú</th></tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {audit.length === 0 && !loading && <tr><td colSpan={5} className="px-3 py-8 text-center text-slate-500">Chưa có nhật ký.</td></tr>}
            {audit.map(r => (
              <tr key={r.id}>
                <td className="px-3 py-1.5 whitespace-nowrap">{fmt(r.at)}</td>
                <td className="px-3 py-1.5">{r.actorName || '—'}</td>
                <td className="px-3 py-1.5">{ACTIONS[r.action] || r.action}</td>
                <td className="px-3 py-1.5 font-mono text-xs">{r.target || '—'}</td>
                <td className="px-3 py-1.5 text-slate-600">{r.note || ''}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <div>
        <h2 className="text-base font-bold text-slate-900">Gọi lạ trên cổng máy (5000)</h2>
        <p className="text-xs text-slate-500 mt-1">
          Các request tới cổng dành cho máy FCT kể từ lần khởi động backend gần nhất. Dòng “không phải API máy” sẽ bị chặn khi chuyển sang chế độ enforce —
          cần cho máy/chương trình đó dùng cổng web 5100 trước.
        </p>
      </div>
      <div className="glass-panel border border-slate-200 overflow-x-auto">
        <table className="w-full text-sm">
          <thead className="bg-slate-50 text-slate-600 text-xs uppercase">
            <tr><th className={th}>Loại</th><th className={th}>Method</th><th className={th}>Route</th><th className={th}>IP nhận</th><th className={th}>Số lần</th><th className={th}>Lần cuối</th><th className={th}>Máy gọi</th></tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {portLog.length === 0 && !loading && <tr><td colSpan={7} className="px-3 py-8 text-center text-slate-500">Chưa ghi nhận request nào.</td></tr>}
            {portLog.map((r, idx) => (
              <tr key={`${r.method}-${r.route}-${r.localIp}-${idx}`} className={r.isMachineApi ? '' : 'bg-amber-50'}>
                <td className="px-3 py-1.5 whitespace-nowrap">{r.isMachineApi ? 'API máy' : <b className="text-amber-800">Không phải API máy</b>}</td>
                <td className="px-3 py-1.5 font-mono text-xs">{r.method}</td>
                <td className="px-3 py-1.5 font-mono text-xs">{r.route}</td>
                <td className="px-3 py-1.5 font-mono text-xs">{r.localIp}</td>
                <td className="px-3 py-1.5">{r.count}</td>
                <td className="px-3 py-1.5 whitespace-nowrap">{fmt(r.lastSeen)}</td>
                <td className="px-3 py-1.5 font-mono text-xs" title={(r.remoteIps || []).join(', ')}>
                  {(r.remoteIps || []).slice(0, 5).join(', ')}{(r.remoteIps || []).length > 5 ? ` … (+${r.remoteIps.length - 5})` : ''}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}
