import React from 'react';
import { ShieldOff } from 'lucide-react';

/** Mở thẳng một trang (#trang) mà nhóm của người dùng không có quyền Xem. */
export default function NoAccess({ onHome }) {
  return (
    <div className="glass-panel border border-slate-200 p-10 flex flex-col items-center text-center gap-3">
      <ShieldOff className="w-10 h-10 text-rose-500" />
      <h2 className="text-lg font-bold text-slate-900">Không có quyền truy cập</h2>
      <p className="text-sm text-slate-600 max-w-md">
        Nhóm quyền của bạn chưa được xem trang này. Liên hệ quản trị viên nếu bạn cần dùng trang này.
      </p>
      <button type="button" onClick={onHome} className="mt-2 px-4 py-2 rounded-xl bg-blue-600 text-white text-sm font-semibold hover:bg-blue-500">
        Về trang chủ
      </button>
    </div>
  );
}
