import React, { useCallback, useEffect, useState } from 'react';
import { Plus, Save, Trash2, ShieldCheck, Loader2 } from 'lucide-react';
import { AccountsApi, errorMessage } from '../services/auth';
import { MODULES } from '../modules';

// Quyền đặc biệt: chỉ có mức Sửa (backend chỉ tính khi được cấp "edit").
const SPECIALS = [
  { key: 'machine.control', label: 'Điều khiển máy: gửi lệnh, gán, xóa máy' },
  { key: 'accounts.manage', label: 'Quản trị tài khoản (duyệt, khóa, nhóm quyền)' },
];

// Module có `requires` (Quản trị) không phải quyền trang.
const PAGE_MODULES = MODULES.filter(m => !m.requires);

const empty = () => ({ id: null, name: '', description: '', grants: {}, isAdmin: false });

/** Nhóm quyền: tên, mô tả, ma trận Xem/Sửa theo trang + quyền đặc biệt. */
export default function AdminGroups() {
  const [groups, setGroups] = useState([]);
  const [edit, setEdit] = useState(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);

  const load = useCallback(async (selectId) => {
    setError('');
    try {
      const g = await AccountsApi.groups();
      setGroups(g);
      const pick = g.find(x => x.id === selectId) || null;
      if (pick) setEdit({ ...pick, description: pick.description || '', grants: { ...pick.grants } });
    } catch (err) {
      setError(errorMessage(err));
    }
  }, []);

  useEffect(() => { load(); }, [load]);

  const select = (g) => { setNotice(''); setError(''); setEdit({ ...g, description: g.description || '', grants: { ...g.grants } }); };

  const readOnly = !!edit?.isAdmin;

  const setLevel = (key, lvl) => setEdit(e => {
    const grants = { ...e.grants };
    if (lvl) grants[key] = lvl; else delete grants[key];
    return { ...e, grants };
  });

  // Tích Sửa tự có Xem; bỏ Xem thì bỏ luôn Sửa; bỏ Sửa thì còn Xem.
  const toggleView = (key) => setLevel(key, edit.grants[key] ? null : 'view');
  const toggleEdit = (key) => setLevel(key, edit.grants[key] === 'edit' ? 'view' : 'edit');

  const setModule = (m, lvl) => setEdit(e => {
    const grants = { ...e.grants };
    for (const g of m.groups) for (const i of g.items) {
      if (lvl) grants[i.id] = lvl; else delete grants[i.id];
    }
    return { ...e, grants };
  });

  const save = async () => {
    setBusy(true); setError(''); setNotice('');
    const body = { name: edit.name, description: edit.description || null, grants: edit.grants };
    try {
      if (edit.id == null) {
        const created = await AccountsApi.createGroup(body);
        await load(created.id);
      } else {
        await AccountsApi.updateGroup(edit.id, body);
        await load(edit.id);
      }
      setNotice('Đã lưu. Quyền mới có hiệu lực với người dùng trong vòng khoảng 30 giây.');
    } catch (err) {
      setError(errorMessage(err));
    } finally { setBusy(false); }
  };

  const remove = async () => {
    if (!window.confirm(`Xóa nhóm "${edit.name}"?`)) return;
    setBusy(true); setError(''); setNotice('');
    try {
      await AccountsApi.deleteGroup(edit.id);
      setEdit(null);
      await load();
    } catch (err) {
      setError(errorMessage(err));
    } finally { setBusy(false); }
  };

  const box = (checked, onChange) => (
    <input type="checkbox" className="w-4 h-4 accent-blue-600" checked={checked} onChange={onChange} disabled={readOnly} />
  );

  return (
    <div className="grid grid-cols-1 lg:grid-cols-[280px_1fr] gap-4">
      <div className="glass-panel border border-slate-200 p-3 space-y-1 self-start">
        <button type="button" onClick={() => { setNotice(''); setError(''); setEdit(empty()); }}
          className="w-full mb-2 inline-flex items-center justify-center gap-1 px-3 py-2 rounded-xl bg-blue-600 text-white text-sm font-semibold hover:bg-blue-500">
          <Plus className="w-4 h-4" /> Tạo nhóm mới
        </button>
        {groups.map(g => (
          <button key={g.id} type="button" onClick={() => select(g)}
            className={`w-full text-left px-3 py-2 rounded-xl text-sm ${edit?.id === g.id ? 'bg-slate-800 text-white' : 'hover:bg-slate-100 text-slate-800'}`}>
            <div className="font-semibold flex items-center gap-1">
              {g.isAdmin && <ShieldCheck className="w-4 h-4" />} {g.name}
            </div>
            <div className={`text-xs ${edit?.id === g.id ? 'text-slate-300' : 'text-slate-500'}`}>{g.memberCount} thành viên</div>
          </button>
        ))}
      </div>

      <div className="glass-panel border border-slate-200 p-4">
        {!edit && <p className="text-sm text-slate-500">Chọn một nhóm bên trái hoặc tạo nhóm mới.</p>}
        {edit && (
          <div className="space-y-4">
            {readOnly && (
              <div className="px-4 py-2 rounded-xl bg-slate-100 text-sm text-slate-700">
                Nhóm Quản trị luôn có mọi quyền và không sửa được.
              </div>
            )}
            <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
              <input className="px-3 py-2 rounded-lg border border-slate-300 text-sm" placeholder="Tên nhóm" value={edit.name}
                onChange={(e) => setEdit({ ...edit, name: e.target.value })} disabled={readOnly} />
              <input className="px-3 py-2 rounded-lg border border-slate-300 text-sm" placeholder="Mô tả" value={edit.description}
                onChange={(e) => setEdit({ ...edit, description: e.target.value })} disabled={readOnly} />
            </div>

            {!readOnly && (
              <table className="w-full text-sm">
                <thead className="text-xs uppercase text-slate-500">
                  <tr><th className="text-left py-1">Trang</th><th className="w-16">Xem</th><th className="w-16">Sửa</th></tr>
                </thead>
                {PAGE_MODULES.map(m => (
                  <tbody key={m.id} className="divide-y divide-slate-100">
                    <tr className="bg-slate-50">
                      <td className="py-2 px-2 font-bold text-slate-800" colSpan={3}>
                        <div className="flex items-center gap-2">
                          <span className="flex-1">{m.title}</span>
                          <button type="button" className="text-xs text-blue-700 hover:underline" onClick={() => setModule(m, 'view')}>Xem hết</button>
                          <button type="button" className="text-xs text-blue-700 hover:underline" onClick={() => setModule(m, 'edit')}>Sửa hết</button>
                          <button type="button" className="text-xs text-slate-500 hover:underline" onClick={() => setModule(m, null)}>Bỏ hết</button>
                        </div>
                      </td>
                    </tr>
                    {m.groups.flatMap(g => g.items).map(i => (
                      <tr key={i.id}>
                        <td className="py-1.5 px-2 pl-6 text-slate-700">{i.label}</td>
                        <td className="text-center">{box(!!edit.grants[i.id], () => toggleView(i.id))}</td>
                        <td className="text-center">{box(edit.grants[i.id] === 'edit', () => toggleEdit(i.id))}</td>
                      </tr>
                    ))}
                  </tbody>
                ))}
                <tbody className="divide-y divide-slate-100">
                  <tr className="bg-slate-50"><td className="py-2 px-2 font-bold text-slate-800" colSpan={3}>Quyền đặc biệt</td></tr>
                  {SPECIALS.map(s => (
                    <tr key={s.key}>
                      <td className="py-1.5 px-2 pl-6 text-slate-700">{s.label}</td>
                      <td />
                      <td className="text-center">{box(edit.grants[s.key] === 'edit', () => setLevel(s.key, edit.grants[s.key] === 'edit' ? null : 'edit'))}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}

            {error && <div className="px-4 py-2 rounded-xl bg-rose-50 border border-rose-200 text-sm text-rose-800">{error}</div>}
            {notice && <div className="px-4 py-2 rounded-xl bg-emerald-50 border border-emerald-200 text-sm text-emerald-800">{notice}</div>}

            {!readOnly && (
              <div className="flex gap-2">
                <button type="button" onClick={save} disabled={busy || !edit.name.trim()}
                  className="inline-flex items-center gap-1 px-4 py-2 rounded-xl bg-blue-600 text-white text-sm font-semibold hover:bg-blue-500 disabled:opacity-50">
                  {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Save className="w-4 h-4" />} Lưu
                </button>
                {edit.id != null && (
                  <button type="button" onClick={remove} disabled={busy}
                    className="inline-flex items-center gap-1 px-4 py-2 rounded-xl bg-white border border-rose-300 text-rose-700 text-sm font-semibold hover:bg-rose-50 disabled:opacity-50">
                    <Trash2 className="w-4 h-4" /> Xóa nhóm
                  </button>
                )}
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
