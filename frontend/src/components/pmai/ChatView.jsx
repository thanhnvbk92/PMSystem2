import React, { useEffect, useRef, useState } from 'react';
import { Bot, Check, Copy, Database, Loader2, MessageCircle, Paperclip, RotateCcw, Send, Square, X } from 'lucide-react';
import Markdown from './Markdown';
import useConversation from './useConversation';
import { createIdGuard, MAX_IMAGES, pickImages } from './chatUtils';
import { PmaiApi, encodeImage } from '../../services/pmai';

/** Ảnh trong tin của người dùng: ảnh vừa gửi (preview data URL) hoặc ảnh đã lưu (id → PM-AI). */
function MessageImages({ m }) {
  const saved = (m.images || []).map(id => ({ key: id, src: PmaiApi.imageUrl(id), href: PmaiApi.imageUrl(id) }));
  const fresh = (m.previews || []).map((src, i) => ({ key: `p${i}`, src, href: null }));
  const list = saved.length ? saved : fresh;
  if (!list.length) return null;
  return (
    <div className="flex flex-wrap justify-end gap-1.5 mb-1">
      {list.map(x => {
        const img = <img src={x.src} alt="Ảnh đã gửi" className="max-h-40 max-w-[12rem] rounded-lg border border-violet-200 object-cover" />;
        return x.href
          ? <a key={x.key} href={x.href} target="_blank" rel="noreferrer" title="Xem ảnh">{img}</a>
          : <span key={x.key}>{img}</span>;
      })}
    </div>
  );
}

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
  const [attachments, setAttachments] = useState([]); // [{ base64, preview }]
  const [attachError, setAttachError] = useState(null);
  const [encoding, setEncoding] = useState(false);
  const endRef = useRef(null);
  const fileRef = useRef(null);

  const attachGuard = useRef(null);
  if (!attachGuard.current) attachGuard.current = createIdGuard(conversationId);

  useEffect(() => { endRef.current?.scrollIntoView({ block: 'end' }); }, [messages]);

  // Ảnh chờ gửi thuộc về cuộc đang mở: đổi cuộc thì bỏ (ảnh đang xử lý dở cũng không rơi sang cuộc khác).
  useEffect(() => {
    attachGuard.current.set(conversationId);
    setAttachments([]);
    setAttachError(null);
    setEncoding(false);
  }, [conversationId]);

  const addFiles = async (files) => {
    const target = conversationId;
    const { accepted, error: pickError } = pickImages(attachments.length, files);
    setAttachError(pickError);
    if (!accepted.length) return;
    setEncoding(true);
    try {
      const encoded = await Promise.all(accepted.map(encodeImage));
      attachGuard.current.ifCurrent(target, () => setAttachments(prev => [...prev, ...encoded].slice(0, MAX_IMAGES)));
    } catch {
      attachGuard.current.ifCurrent(target, () => setAttachError('Không đọc được ảnh'));
    } finally {
      attachGuard.current.ifCurrent(target, () => setEncoding(false));
    }
  };

  const onPaste = (e) => {
    const files = [...(e.clipboardData?.files || [])].filter(f => f.type.startsWith('image/'));
    if (files.length) {
      e.preventDefault();
      addFiles(files);
    }
  };

  const canSend = (text.trim() || attachments.length > 0) && !creating && !encoding;

  const submit = async () => {
    const q = text.trim();
    if (!canSend || sending) return;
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
    const imgs = attachments;
    setText('');
    setAttachments([]);
    setAttachError(null);
    send(q, id, imgs);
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
            <div className="text-sm">Dạ, em là <b>Mai</b> 😊 Anh/chị cần em hỗ trợ gì ạ? Ví dụ: <i>“NTF hôm nay theo trạm”</i>, <i>“router báo cylinder error”</i>, hoặc gửi ảnh màn hình lỗi.</div>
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
          <div key={m.id} className="flex flex-col items-end">
            <MessageImages m={m} />
            {m.content && (
              <div className="max-w-[85%] rounded-2xl rounded-br-sm bg-violet-600 text-white px-3.5 py-2 text-sm whitespace-pre-wrap break-words">{m.content}</div>
            )}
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
        {(attachments.length > 0 || encoding) && (
          <div className="flex flex-wrap gap-2 mb-2">
            {attachments.map((a, i) => (
              <div key={i} className="relative">
                <img src={a.preview} alt="Ảnh chờ gửi" className="h-16 w-16 object-cover rounded-md border border-slate-200" />
                <button type="button" title="Bỏ ảnh" onClick={() => setAttachments(prev => prev.filter((_, j) => j !== i))}
                  className="absolute -top-1.5 -right-1.5 w-5 h-5 rounded-full bg-slate-800 text-white flex items-center justify-center">
                  <X className="w-3 h-3" />
                </button>
              </div>
            ))}
            {encoding && <div className="h-16 w-16 rounded-md border border-dashed border-slate-300 flex items-center justify-center"><Loader2 className="w-4 h-4 animate-spin text-slate-400" /></div>}
          </div>
        )}
        {attachError && <div className="text-xs text-rose-600 mb-1">{attachError}</div>}
        <div className="flex items-end gap-2">
          <input ref={fileRef} type="file" accept="image/*" multiple className="hidden"
            onChange={e => { addFiles([...e.target.files]); e.target.value = ''; }} />
          <button type="button" title={`Đính kèm ảnh (tối đa ${MAX_IMAGES}, hoặc dán Ctrl+V)`} onClick={() => fileRef.current?.click()}
            disabled={sending || creating || attachments.length >= MAX_IMAGES}
            className="h-10 w-10 shrink-0 rounded-lg border border-slate-300 text-slate-600 inline-flex items-center justify-center hover:bg-slate-50 disabled:opacity-40">
            <Paperclip className="w-4 h-4" />
          </button>
          <textarea
            value={text}
            onChange={e => setText(e.target.value)}
            onKeyDown={onKeyDown}
            onPaste={onPaste}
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
            <button type="button" onClick={submit} disabled={!canSend} title="Gửi"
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
