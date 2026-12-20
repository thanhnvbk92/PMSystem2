import { useCallback, useEffect, useRef, useState } from 'react';
import { PmaiApi, errorText, streamReply } from '../../services/pmai';

/**
 * Tin nhắn của một cuộc trò chuyện + gửi / dừng / hỏi lại.
 * onChanged() được gọi khi server đã lưu xong (để danh sách cuộc tải lại tiêu đề, thứ tự).
 */
export default function useConversation(conversationId, onChanged) {
  const [messages, setMessages] = useState([]);
  const [loading, setLoading] = useState(false);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState(null);
  const abortRef = useRef(null);
  // Cuộc vừa tạo khi gửi tin đầu: khi id này về qua props thì không tải lại / không hủy câu trả lời đang chạy.
  const adoptRef = useRef(null);
  const changedRef = useRef(onChanged);
  changedRef.current = onChanged;

  const reload = useCallback(async (id = conversationId) => {
    if (!id) { setMessages([]); return; }
    try {
      setMessages(await PmaiApi.messages(id));
    } catch (err) {
      setError(errorText(err));
    }
  }, [conversationId]);

  useEffect(() => {
    if (conversationId && conversationId === adoptRef.current) {
      adoptRef.current = null;
      return undefined;
    }
    abortRef.current?.abort();
    setError(null);
    setSending(false);
    if (!conversationId) { setMessages([]); return undefined; }
    let alive = true;
    setLoading(true);
    PmaiApi.messages(conversationId)
      .then(m => { if (alive) setMessages(m); })
      .catch(err => { if (alive) setError(errorText(err)); })
      .finally(() => { if (alive) setLoading(false); });
    return () => { alive = false; };
  }, [conversationId]);

  useEffect(() => () => abortRef.current?.abort(), []);

  const run = useCallback(async (id, content, regenerate) => {
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    setSending(true);
    setError(null);
    const pendingId = `pending-${Date.now()}`;
    setMessages(prev => {
      let base = prev;
      if (regenerate && base.length && base[base.length - 1].role === 'assistant') base = base.slice(0, -1);
      if (!regenerate) base = [...base, { id: `user-${Date.now()}`, role: 'user', content }];
      return [...base, { id: pendingId, role: 'assistant', content: '', pending: true }];
    });
    const setPending = (fn) => setMessages(prev => prev.map(m => (m.id === pendingId ? fn(m) : m)));
    let finished = false;
    try {
      await streamReply({
        conversationId: id,
        content,
        regenerate,
        signal: ctrl.signal,
        onEvent: (ev) => {
          if (ev.t) setPending(m => ({ ...m, content: m.content + ev.t }));
          else if (ev.done) {
            finished = true;
            setPending(m => ({ ...m, content: ev.content, pending: false }));
          } else if (ev.error) {
            finished = true;
            setError(ev.error);
            setMessages(prev => prev.filter(m => m.id !== pendingId));
          }
        },
      });
      if (ctrl.signal.aborted) {
        // Server tự lưu phần đã có; đợi một chút rồi tải lại bản đã lưu.
        await new Promise(r => setTimeout(r, 300));
        await reload(id);
      } else if (!finished) {
        setError('Mất kết nối với trợ lý giữa chừng');
        await reload(id);
      } else {
        await reload(id);
      }
    } catch (err) {
      // Không gửi được (mạng / PM-AI tắt): bỏ tin tạm để không kẹt "Đang trả lời…".
      setMessages(prev => prev.filter(m => m.id !== pendingId));
      setError(errorText(err));
      await reload(id);
    } finally {
      if (abortRef.current === ctrl) abortRef.current = null;
      setSending(false);
      changedRef.current?.();
    }
  }, [reload]);

  /** Gửi câu hỏi. `id` cho phép gửi vào cuộc vừa tạo (state chưa kịp cập nhật). */
  const send = useCallback((text, id = conversationId) => {
    if (id !== conversationId) adoptRef.current = id;
    return run(id, text, false);
  }, [conversationId, run]);
  const regenerate = useCallback(() => run(conversationId, undefined, true), [conversationId, run]);
  const stop = useCallback(() => abortRef.current?.abort(), []);

  return { messages, loading, sending, error, send, stop, regenerate, reload };
}
