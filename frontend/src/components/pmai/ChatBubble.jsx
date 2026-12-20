import React, { useState } from 'react';
import { Maximize2, Plus, X } from 'lucide-react';
import assistantAvatar from '../../assets/mai-avatar.jpg'; // ảnh AI tạo (dấu Jimeng AI), người dùng chọn từ gaixinhbikini.com qua Bing
import { useAuth } from '../../auth/AuthContext';
import ChatView from './ChatView';
import { OPEN_KEY } from './ChatPage';
import { shouldShowBubble } from './chatUtils';
import { PmaiApi } from '../../services/pmai';

const BUBBLE_KEY = 'pmai.bubbleConversation';

/** Bong bóng trợ lý góc dưới phải ở mọi trang; dùng chung kho cuộc trò chuyện với trang Trợ lý. */
export default function ChatBubble({ activeTab }) {
  const { me } = useAuth();
  const [open, setOpen] = useState(false);
  const [conversationId, setConversationId] = useState(() => Number(sessionStorage.getItem(BUBBLE_KEY)) || null);

  if (!shouldShowBubble(me, activeTab)) return null;

  const remember = (id) => {
    setConversationId(id);
    if (id) sessionStorage.setItem(BUBBLE_KEY, String(id));
    else sessionStorage.removeItem(BUBBLE_KEY);
  };

  const create = async (mode) => {
    const c = await PmaiApi.create(mode);
    remember(c.id);
    return c.id;
  };

  const expand = () => {
    if (conversationId) sessionStorage.setItem(OPEN_KEY, String(conversationId));
    setOpen(false);
    window.location.hash = 'pmai/chat';
  };

  return (
    <>
      {open && (
        <div className="fixed bottom-24 right-6 z-50 w-[380px] max-w-[calc(100vw-2rem)] h-[520px] max-h-[calc(100vh-8rem)] flex flex-col rounded-2xl border border-slate-200 bg-white shadow-2xl overflow-hidden">
          <div className="flex items-center gap-2 px-3 py-2 bg-gradient-to-r from-violet-600 to-indigo-600 text-white">
            <img src={assistantAvatar} alt="" className="w-7 h-7 rounded-full object-cover ring-1 ring-white/70" />
            <span className="flex-1 text-sm font-semibold">Mai – Trợ lý PM</span>
            <button type="button" onClick={() => remember(null)} title="Cuộc mới" className="p-1 rounded hover:bg-white/20"><Plus className="w-4 h-4" /></button>
            <button type="button" onClick={expand} title="Mở trang Trợ lý" className="p-1 rounded hover:bg-white/20"><Maximize2 className="w-4 h-4" /></button>
            <button type="button" onClick={() => setOpen(false)} title="Đóng" className="p-1 rounded hover:bg-white/20"><X className="w-4 h-4" /></button>
          </div>
          <div className="flex-1 min-h-0">
            <ChatView conversationId={conversationId} mode="pm" compact onCreate={create} onMissing={() => remember(null)} />
          </div>
        </div>
      )}
      <button type="button" onClick={() => setOpen(o => !o)} title="Mai – Trợ lý AI"
        className="fixed bottom-6 right-6 z-50 w-14 h-14 rounded-full overflow-hidden bg-gradient-to-br from-violet-600 to-indigo-600 text-white shadow-lg ring-2 ring-white flex items-center justify-center hover:scale-105 transition-transform">
        {open ? <X className="w-6 h-6" /> : <img src={assistantAvatar} alt="" className="w-full h-full object-cover" />}
      </button>
    </>
  );
}
