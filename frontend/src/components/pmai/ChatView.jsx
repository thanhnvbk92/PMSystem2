import React, { useEffect, useRef, useState } from 'react';
import { Bot, Check, Copy, Database, Loader2, MessageCircle, RotateCcw, Send, Square } from 'lucide-react';
import Markdown from './Markdown';
import useConversation from './useConversation';

const MODES = [
  { id: 'pm', label: 'PM - Trợ lý', icon: Database, hint: 'Số liệu NTF / Re-test / RTY, sự cố đã ghi nhận của nhà máy' },
  { id: 'free', label: 'Hỏi tự do', icon: MessageCircle, hint: 'Hỏi chung, dịch, viết… (không dùng số liệu nhà máy)' },
];

function CopyButton({ text }) {
  const [done, setDone] = useState(false);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
    } catch {
      // http (không phải https): clipboard API có thể bị chặn → dùng cách cũ
      const ta = document.createElement('textarea');
      ta.value = text;
      document.body.appendChild(ta);
      ta.select();
      document.execCommand('copy');
      ta.remove();
    }
    setDone(true);
    setTimeout(() => setDone(false), 1500);
  };
  return (
    <button type="button" onClick={copy} className="inline-flex items-center gap-1 text-xs text-slate-500 hover:text-slate-800">
      {done ? <Check className="w-3.5 h-3.5" /> : <Copy className="w-3.5 h-3.5" />} {done ? 'Đã chép' : 'Chép'}
    </button>
  );
}

/**
 * Khung trò chuyện dùng chung cho trang Trợ lý và bong bóng.
 * Chưa có conversationId: chọn chế độ (trừ bản thu gọn = PM), gửi tin đầu thì gọi onCreate(mode) → id.
 */
export default function ChatView({ conversationId, mode, compact = false, onChanged, onCreate, onMissing }) {
  const { messages, loading, sending, error, send, stop, regenerate } = useConversation(conversationId, onChanged, onMissing);
  const [text, setText] = useState('');
  const [draftMode, setDraftMode] = useState('pm');
  const [creating, setCreating] = useState(false);
  const [createError, setCreateError] = useState(null);
  const endRef = useRef(null);

  useEffect(() => { endRef.current?.scrollIntoView({ block: 'end' }); }, [messages]);

  const submit = async () => {
    const q = text.trim();
    if (!q || sending || creating) return;
    let id = conversationId;
    if (!id) {
      setCreating(true);
      setCreateError(null);
      try {
        id = await onCreate(compact ? 'pm' : draftMode);
      } catch (err) {
        setCreateError(err?.response?.data?.message || 'Không tạo được cuộc trò chuyện');
        return;
      } finally {
        setCreating(false);
      }
    }
    setText('');
    send(q, id);
  };

  const onKeyDown = (e) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
      e.preventDefault();
      submit();
    }
  };

  const lastAssistant = [...messages].reverse().find(m => m.role === 'assistant');
  const shownMode = conversationId ? mode : (compact ? 'pm' : draftMode);
  const empty = !loading && messages.length === 0;

  return (
    <div className="flex flex-col h-full min-h-0">
      <div className={`flex-1 min-h-0 overflow-y-auto ${compact ? 'px-3 py-3' : 'px-4 sm:px-8 py-6'} space-y-4`}>
        {loading && <div className="flex items-center gap-2 text-slate-500 text-sm"><Loader2 className="w-4 h-4 animate-spin" /> Đang tải…</div>}
        {empty && (
          <div className="flex flex-col items-center justify-center text-center text-slate-500 gap-3 py-8">
            <Bot className="w-10 h-10 text-violet-500" />
            <div className="text-sm">Hỏi trợ lý bất cứ điều gì, ví dụ: <i>“NTF hôm nay theo trạm”</i>, <i>“router báo cylinder error”</i>.</div>
            {!conversationId && !compact && (
              <div className="flex flex-col sm:flex-row gap-2 mt-2">
                {MODES.map(m => (
                  <button key={m.id} type="button" onClick={() => setDraftMode(m.id)}
                    className={`flex items-start gap-2 text-left rounded-lg border px-3 py-2 w-64 ${draftMode === m.id ? 'border-violet-500 bg-violet-50 text-violet-800' : 'border-slate-200 bg-white hover:border-slate-300'}`}>
                    <m.icon className="w-4 h-4 mt-0.5 shrink-0" />
                    <span><span className="block text-sm font-semibold">{m.label}</span><span className="block text-xs text-slate-500">{m.hint}</span></span>
                  </button>
                ))}
              </div>
            )}
          </div>
        )}
        {messages.map(m => (m.role === 'user' ? (
          <div key={m.id} className="flex justify-end">
            <div className="max-w-[85%] rounded-2xl rounded-br-sm bg-violet-600 text-white px-3.5 py-2 text-sm whitespace-pre-wrap break-words">{m.content}</div>
          </div>
        ) : (
          <div key={m.id} className="flex gap-2">
            {!compact && <div className="w-7 h-7 rounded-full bg-violet-100 text-violet-700 flex items-center justify-center shrink-0"><Bot className="w-4 h-4" /></div>}
            <div className="min-w-0 flex-1">
              {m.pending && !m.content
                ? <div className="flex items-center gap-2 text-slate-500 text-sm py-1"><Loader2 className="w-4 h-4 animate-spin" /> Đang trả lời…</div>
                : <Markdown text={m.content} />}
              {!m.pending && (
                <div className="flex items-center gap-3 mt-1">
                  <CopyButton text={m.content} />
                  {m === lastAssistant && !sending && (
                    <button type="button" onClick={regenerate} className="inline-flex items-center gap-1 text-xs text-slate-500 hover:text-slate-800">
                      <RotateCcw className="w-3.5 h-3.5" /> Trả lời lại
                    </button>
                  )}
                </div>
              )}
            </div>
          </div>
        )))}
        {(error || createError) && (
          <div className="rounded-lg border border-rose-200 bg-rose-50 text-rose-700 text-sm px-3 py-2 flex items-center justify-between gap-2">
            <span>{error || createError}</span>
            {error && !sending && messages.length > 0 && messages[messages.length - 1].role === 'user' && (
              <button type="button" onClick={regenerate} className="inline-flex items-center gap-1 text-xs font-semibold hover:underline">
                <RotateCcw className="w-3.5 h-3.5" /> Thử lại
              </button>
            )}
          </div>
        )}
        <div ref={endRef} />
      </div>

      <div className={`border-t border-slate-200 bg-white ${compact ? 'p-2' : 'p-3 sm:px-8'}`}>
        <div className="flex items-end gap-2">
          <textarea
            value={text}
            onChange={e => setText(e.target.value)}
            onKeyDown={onKeyDown}
            rows={compact ? 2 : 3}
            maxLength={4000}
            disabled={sending || creating}
            placeholder={sending ? 'Đang trả lời…' : 'Nhập câu hỏi (Enter để gửi, Shift+Enter xuống dòng)'}
            className="flex-1 resize-none rounded-lg border border-slate-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-violet-500 disabled:bg-slate-50"
          />
          {sending ? (
            <button type="button" onClick={stop} title="Dừng" className="h-10 px-3 rounded-lg bg-slate-800 text-white inline-flex items-center gap-1 text-sm">
              <Square className="w-4 h-4" /> Dừng
            </button>
          ) : (
            <button type="button" onClick={submit} disabled={!text.trim() || creating} title="Gửi"
              className="h-10 px-3 rounded-lg bg-violet-600 text-white inline-flex items-center gap-1 text-sm disabled:opacity-40">
              {creating ? <Loader2 className="w-4 h-4 animate-spin" /> : <Send className="w-4 h-4" />} Gửi
            </button>
          )}
        </div>
        {!compact && shownMode && (
          <div className="text-[11px] text-slate-400 mt-1">Chế độ: {MODES.find(m => m.id === shownMode)?.label}</div>
        )}
      </div>
    </div>
  );
}
