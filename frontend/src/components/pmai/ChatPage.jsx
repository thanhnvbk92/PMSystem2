import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Check, Loader2, Pencil, Plus, Search, Trash2, X } from 'lucide-react';
import ChatView from './ChatView';
import { groupConversations } from './chatUtils';
import { PmaiApi, errorText } from '../../services/pmai';

export const OPEN_KEY = 'pmai.openConversation';

function ConversationItem({ c, active, onOpen, onRename, onDelete }) {
  const [editing, setEditing] = useState(false);
  const [title, setTitle] = useState(c.title);
  const save = async () => {
    const t = title.trim();
    if (t && t !== c.title) await onRename(c, t);
    setEditing(false);
  };
  if (editing) {
    return (
      <div className="flex items-center gap-1 px-2 py-1">
        <input autoFocus value={title} maxLength={100} onChange={e => setTitle(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter') save(); if (e.key === 'Escape') setEditing(false); }}
          className="flex-1 min-w-0 rounded border border-slate-300 px-2 py-1 text-sm" />
        <button type="button" onClick={save} title="Lưu" className="p-1 text-emerald-600"><Check className="w-4 h-4" /></button>
        <button type="button" onClick={() => setEditing(false)} title="Hủy" className="p-1 text-slate-500"><X className="w-4 h-4" /></button>
      </div>
    );
  }
  return (
    <div className={`group flex items-center gap-1 rounded-lg px-2 py-1.5 cursor-pointer ${active ? 'bg-violet-100 text-violet-900' : 'hover:bg-slate-100 text-slate-700'}`}
      onClick={() => onOpen(c.id)}>
      <span className="flex-1 min-w-0 truncate text-sm" title={c.title}>{c.title}</span>
      {c.mode === 'free' && <span className="text-[10px] rounded bg-slate-200 text-slate-600 px-1">tự do</span>}
      <button type="button" title="Đổi tên" onClick={e => { e.stopPropagation(); setTitle(c.title); setEditing(true); }}
        className="p-1 opacity-0 group-hover:opacity-100 text-slate-500 hover:text-slate-800"><Pencil className="w-3.5 h-3.5" /></button>
      <button type="button" title="Xóa" onClick={e => { e.stopPropagation(); onDelete(c); }}
        className="p-1 opacity-0 group-hover:opacity-100 text-slate-500 hover:text-rose-600"><Trash2 className="w-3.5 h-3.5" /></button>
    </div>
  );
}

/** Trang Trợ lý kiểu Open WebUI: danh sách cuộc trò chuyện bên trái, khung chat bên phải. */
export default function ChatPage() {
  const [list, setList] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [query, setQuery] = useState('');
  const [selected, setSelected] = useState(() => {
    const v = Number(sessionStorage.getItem(OPEN_KEY));
    sessionStorage.removeItem(OPEN_KEY);
    return v > 0 ? v : null;
  });

  const load = useCallback(async (q = query) => {
    try {
      setList(await PmaiApi.conversations(q));
      setError(null);
    } catch (err) {
      setError(errorText(err));
    } finally {
      setLoading(false);
    }
  }, [query]);

  useEffect(() => {
    const t = setTimeout(() => load(query), 300);
    return () => clearTimeout(t);
  }, [query, load]);

  const groups = useMemo(() => groupConversations(list), [list]);
  const current = list.find(c => c.id === selected);

  const create = async (mode) => {
    const c = await PmaiApi.create(mode);
    setList(prev => [c, ...prev]);
    setSelected(c.id);
    return c.id;
  };

  const rename = async (c, title) => {
    try {
      await PmaiApi.rename(c.id, title);
      setList(prev => prev.map(x => (x.id === c.id ? { ...x, title } : x)));
    } catch (err) {
      window.alert(errorText(err));
    }
  };

  const remove = async (c) => {
    if (!window.confirm(`Xóa cuộc trò chuyện "${c.title}"?`)) return;
    try {
      await PmaiApi.remove(c.id);
      setList(prev => prev.filter(x => x.id !== c.id));
      if (selected === c.id) setSelected(null);
    } catch (err) {
      window.alert(errorText(err));
    }
  };

  return (
    <div className="flex h-[calc(100vh-11rem)] min-h-[480px] rounded-xl border border-slate-200 bg-white overflow-hidden shadow-sm">
      <aside className="w-64 shrink-0 border-r border-slate-200 flex flex-col bg-slate-50">
        <div className="p-3 space-y-2">
          <button type="button" onClick={() => setSelected(null)}
            className="w-full inline-flex items-center justify-center gap-1.5 rounded-lg bg-violet-600 text-white text-sm font-semibold py-2 hover:bg-violet-700">
            <Plus className="w-4 h-4" /> Cuộc mới
          </button>
          <div className="relative">
            <Search className="w-4 h-4 absolute left-2.5 top-2.5 text-slate-400" />
            <input value={query} onChange={e => setQuery(e.target.value)} placeholder="Tìm cuộc trò chuyện"
              className="w-full rounded-lg border border-slate-300 pl-8 pr-2 py-1.5 text-sm bg-white" />
          </div>
        </div>
        <div className="flex-1 min-h-0 overflow-y-auto px-2 pb-3">
          {loading && <div className="flex items-center gap-2 text-slate-500 text-sm px-2"><Loader2 className="w-4 h-4 animate-spin" /> Đang tải…</div>}
          {error && <div className="text-rose-600 text-xs px-2">{error}</div>}
          {!loading && !error && list.length === 0 && (
            <div className="text-slate-400 text-xs px-2">{query ? 'Không thấy cuộc nào.' : 'Chưa có cuộc trò chuyện nào.'}</div>
          )}
          {groups.map(g => (
            <div key={g.label} className="mb-2">
              <div className="text-[11px] font-semibold uppercase tracking-wide text-slate-400 px-2 py-1">{g.label}</div>
              {g.items.map(c => (
                <ConversationItem key={c.id} c={c} active={c.id === selected} onOpen={setSelected} onRename={rename} onDelete={remove} />
              ))}
            </div>
          ))}
        </div>
      </aside>
      <section className="flex-1 min-w-0">
        <ChatView conversationId={selected} mode={current?.mode}
          onChanged={() => load(query)} onCreate={create} />
      </section>
    </div>
  );
}
