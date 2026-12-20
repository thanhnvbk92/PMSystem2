import { useCallback, useEffect, useRef, useState } from 'react';
import { PmaiApi, errorText, streamReply } from '../../services/pmai';
import { createIdGuard, isMissingConversation } from './chatUtils';

/**
 * Tin nhắn của một cuộc trò chuyện + gửi / dừng / hỏi lại.
 * onChanged() được gọi khi server đã lưu xong (để danh sách cuộc tải lại tiêu đề, thứ tự).
 * onMissing() được gọi khi cuộc đang xem không còn (404, đã xóa ở nơi khác).
 */
export default function useConversation(conversationId, onChanged, onMissing) {
  const [messages, setMessages] = useState([]);
  const [loading, setLoading] = useState(false);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState(null);
  const abortRef = useRef(null);
  // Cuộc vừa tạo khi gửi tin đầu: khi id này về qua props thì không tải lại / không hủy câu trả lời đang chạy.
  const adoptRef = useRef(null);
  const changedRef = useRef(onChanged);
  changedRef.current = onChanged;
  const missingRef = useRef(onMissing);
  missingRef.current = onMissing;
  // Cuộc đang xem: kết quả muộn của cuộc đã rời (đổi cuộc giữa lúc trả lời) bị bỏ qua.
  const guardRef = useRef(null);
  if (!guardRef.current) guardRef.current = createIdGuard(conversationId);
  const guard = guardRef.current;

  const reload = useCallback(async (id = conversationId) => {
    if (!id) { guard.ifCurrent(id, () => setMessages([])); return; }
    try {
      const msgs = await PmaiApi.messages(id);
      guard.ifCurrent(id, () => setMessages(msgs));
    } catch (err) {
      guard.ifCurrent(id, () => setError(errorText(err)));
    }
  }, [conversationId, guard]);

  useEffect(() => {
    guard.set(conversationId);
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
      .catch(err => {
        if (!alive) return;
        setError(errorText(err));
        if (isMissingConversation(err)) missingRef.current?.();
      })
      .finally(() => { if (alive) setLoading(false); });
    return () => { alive = false; };
  }, [conversationId, guard]);

  useEffect(() => () => abortRef.current?.abort(), []);

  // images: [{ base64, preview }] — gửi base64, hiện preview ngay trong tin tạm (tải lại thì dùng id ảnh từ server).
  const run = useCallback(async (id, content, regenerate, images = []) => {
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    setSending(true);
    setError(null);
    const pendingId = `pending-${Date.now()}`;
    setMessages(prev => {
      let base = prev;
      if (regenerate && base.length && base[base.length - 1].role === 'assistant') base = base.slice(0, -1);
      if (!regenerate) {
        base = [...base, { id: `user-${Date.now()}`, role: 'user', content, previews: images.map(i => i.preview) }];
      }
      return [...base, { id: pendingId, role: 'assistant', content: '', pending: true }];
    });
    const setPending = (fn) => setMessages(prev => prev.map(m => (m.id === pendingId ? fn(m) : m)));
    let finished = false;
    try {
      await streamReply({
        conversationId: id,
        content,
        images: images.map(i => i.base64),
        regenerate,
        signal: ctrl.signal,
        onEvent: (ev) => {
          if (ev.t) setPending(m => ({ ...m, content: m.content + ev.t }));
          else if (ev.done) {
            finished = true;
            setPending(m => ({ ...m, content: ev.content, pending: false }));
          } else if (ev.error) {
            finished = true;
            guard.ifCurrent(id, () => setError(ev.error));
            setMessages(prev => prev.filter(m => m.id !== pendingId));
          }
        },
      });
      if (ctrl.signal.aborted) {
        // Server tự lưu phần đã có; đợi một chút rồi tải lại bản đã lưu.
        await new Promise(r => setTimeout(r, 300));
        await reload(id);
      } else if (!finished) {
        guard.ifCurrent(id, () => setError('Mất kết nối với trợ lý giữa chừng'));
        await reload(id);
      } else {
        await reload(id);
      }
    } catch (err) {
      // Không gửi được (mạng / PM-AI tắt): bỏ tin tạm để không kẹt "Đang trả lời…".
      setMessages(prev => prev.filter(m => m.id !== pendingId));
      guard.ifCurrent(id, () => {
        setError(errorText(err));
        if (isMissingConversation(err)) missingRef.current?.();
      });
      if (!isMissingConversation(err)) await reload(id);
    } finally {
      // Chỉ lượt đang chạy mới tắt "đang gửi" (lượt cũ của cuộc đã rời không đụng lượt mới).
      if (abortRef.current === ctrl) {
        abortRef.current = null;
        setSending(false);
      }
      changedRef.current?.();
    }
  }, [reload, guard]);

  /** Gửi câu hỏi (kèm ảnh). `id` cho phép gửi vào cuộc vừa tạo (state chưa kịp cập nhật). */
  const send = useCallback((text, id = conversationId, images = []) => {
    if (id !== conversationId) {
      adoptRef.current = id;
      guard.set(id);
    }
    return run(id, text, false, images);
  }, [conversationId, run, guard]);
  const regenerate = useCallback(() => run(conversationId, undefined, true), [conversationId, run]);
  const stop = useCallback(() => abortRef.current?.abort(), []);

  return { messages, loading, sending, error, send, stop, regenerate, reload };
}
