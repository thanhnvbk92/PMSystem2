import React, { useCallback, useEffect, useState } from 'react';
import { Bell, BellOff, Link2, Loader2, Smartphone, Unlink } from 'lucide-react';
import { PmaiApi, errorText } from '../../services/pmai';

const fmt = (v) => (v ? new Date(v).toLocaleString('vi-VN') : '');

/** Liên kết Zalo với tài khoản FCT System để hỏi trợ lý và nhận cảnh báo jig qua Zalo. */
export default function ZaloSettings() {
  const [data, setData] = useState(null);
  const [error, setError] = useState(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState(null);

  const load = useCallback(async () => {
    try {
      setData(await PmaiApi.zalo());
      setError(null);
    } catch (err) {
      setError(errorText(err));
    }
  }, []);

  useEffect(() => { load(); }, [load]);

  // where: 'mine' = mục "Zalo của tôi", 'all' = bảng "Tất cả liên kết" (gỡ liên kết người khác).
  const act = async (fn, okText, where = 'mine') => {
    setBusy(true);
    setNotice(null);
    try {
      await fn();
      if (okText) setNotice({ where, text: okText });
      await load();
    } catch (err) {
      setNotice(null);
      window.alert(errorText(err));
    } finally {
      setBusy(false);
    }
  };

  const link = () => act(async () => {
    const r = await PmaiApi.zaloLink(code.trim());
    setCode('');
    return r;
  }, 'Đã liên kết Zalo.');

  const noticeBox = (where) => notice?.where === where && (
    <div className="mb-3 rounded border border-emerald-200 bg-emerald-50 text-emerald-700 text-sm px-3 py-2">{notice.text}</div>
  );

  if (error) return <div className="rounded-lg border border-rose-200 bg-rose-50 text-rose-700 text-sm p-4">{error}</div>;
  if (!data) return <div className="flex items-center gap-2 text-slate-500"><Loader2 className="w-4 h-4 animate-spin" /> Đang tải…</div>;

  return (
    <div className="space-y-6 max-w-4xl">
      <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="flex items-center gap-2 font-semibold text-slate-800 mb-3"><Smartphone className="w-5 h-5 text-violet-600" /> Zalo của tôi</div>
        {noticeBox('mine')}
        {data.link ? (
          <div className="space-y-3 text-sm">
            <div>Đã liên kết với Zalo <b>{data.link.displayName || '(không tên)'}</b> từ {fmt(data.link.linkedAt)}.</div>
            <div className="flex flex-wrap gap-2">
              <button type="button" disabled={busy} onClick={() => act(() => PmaiApi.zaloAlerts(!data.link.alerts))}
                className="inline-flex items-center gap-1.5 rounded-lg border border-slate-300 px-3 py-1.5 hover:bg-slate-50 disabled:opacity-50">
                {data.link.alerts ? <><BellOff className="w-4 h-4" /> Tắt nhận cảnh báo jig</> : <><Bell className="w-4 h-4" /> Bật nhận cảnh báo jig</>}
              </button>
              <button type="button" disabled={busy}
                onClick={() => window.confirm('Bỏ liên kết Zalo này?') && act(() => PmaiApi.zaloUnlink(), 'Đã bỏ liên kết.')}
                className="inline-flex items-center gap-1.5 rounded-lg border border-rose-300 text-rose-700 px-3 py-1.5 hover:bg-rose-50 disabled:opacity-50">
                <Unlink className="w-4 h-4" /> Bỏ liên kết
              </button>
            </div>
            <div className="text-xs text-slate-500">Đang {data.link.alerts ? 'nhận' : 'không nhận'} cảnh báo jig. Trong Zalo: /moi (cuộc mới), /canhbao on|off, /huy, /help.</div>
          </div>
        ) : (
          <div className="space-y-3 text-sm">
            <div className="text-slate-600">Chưa liên kết. Nhắn bất kỳ cho bot Zalo của PM-AI để nhận mã 6 số (hết hạn sau 10 phút), rồi nhập mã vào đây.</div>
            <div className="flex gap-2">
              <input value={code} onChange={e => setCode(e.target.value.replace(/\D/g, '').slice(0, 6))} placeholder="Mã 6 số" inputMode="numeric"
                onKeyDown={e => { if (e.key === 'Enter' && code.length === 6) link(); }}
                className="w-36 rounded-lg border border-slate-300 px-3 py-1.5 tracking-widest" />
              <button type="button" disabled={busy || code.length !== 6} onClick={link}
                className="inline-flex items-center gap-1.5 rounded-lg bg-violet-600 text-white px-3 py-1.5 disabled:opacity-40">
                {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Link2 className="w-4 h-4" />} Liên kết
              </button>
            </div>
          </div>
        )}
      </div>

      {data.links && (
        <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
          <div className="font-semibold text-slate-800 mb-1">Tất cả liên kết</div>
          <div className="text-xs text-slate-500 mb-3">Bot không tự kiểm lại quyền: người nghỉ việc hoặc bị khóa tài khoản cần gỡ liên kết ở đây.</div>
          {noticeBox('all')}
          {data.links.length === 0 ? <div className="text-sm text-slate-400">Chưa có ai liên kết.</div> : (
            <div className="overflow-x-auto">
              <table className="min-w-full text-sm">
                <thead><tr className="text-left text-slate-500 border-b">
                  <th className="py-2 pr-4">Người dùng</th><th className="py-2 pr-4">Tên Zalo</th><th className="py-2 pr-4">Cảnh báo</th><th className="py-2 pr-4">Liên kết lúc</th><th />
                </tr></thead>
                <tbody>
                  {data.links.map(l => (
                    <tr key={l.chatId} className="border-b last:border-0">
                      <td className="py-2 pr-4 font-mono">{l.user}</td>
                      <td className="py-2 pr-4">{l.displayName}</td>
                      <td className="py-2 pr-4">{l.alerts ? 'Bật' : 'Tắt'}</td>
                      <td className="py-2 pr-4 text-slate-500">{fmt(l.linkedAt)}</td>
                      <td className="py-2 text-right">
                        <button type="button" disabled={busy}
                          onClick={() => window.confirm(`Gỡ liên kết Zalo của ${l.user}?`) && act(() => PmaiApi.zaloAdminUnlink(l.chatId), `Đã gỡ liên kết Zalo của ${l.user}.`, 'all')}
                          className="text-rose-600 hover:underline disabled:opacity-50">Gỡ</button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
