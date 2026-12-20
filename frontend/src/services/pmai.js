// Gọi PM-AI (:8082) trực tiếp từ trình duyệt; cookie đăng nhập FCT System (pms2_auth) đi kèm vì cùng máy chủ.
// VITE_PMAI_PORT cho phép chạy thử với PM-AI ở cổng khác.
import { api } from './api';
import { createNdjsonParser, fitSize } from '../components/pmai/chatUtils';

const host = typeof window !== 'undefined' ? window.location.hostname : 'localhost';
const port = import.meta.env?.VITE_PMAI_PORT || '8082';

export const PMAI_ORIGIN = `http://${host}:${port}`;
const WEB = `${PMAI_ORIGIN}/api/web`;
const conv = (id) => `${WEB}/conversations/${id}`;

export const PmaiApi = {
  me: () => api.get(`${WEB}/me`).then(r => r.data),
  conversations: (q) => api.get(`${WEB}/conversations`, { params: { q: q || undefined } }).then(r => r.data),
  create: (mode) => api.post(`${WEB}/conversations`, { mode }).then(r => r.data),
  rename: (id, title) => api.patch(conv(id), { title }),
  remove: (id) => api.delete(conv(id)),
  messages: (id) => api.get(`${conv(id)}/messages`).then(r => r.data),
  zalo: () => api.get(`${WEB}/zalo`).then(r => r.data),
  zaloLink: (code) => api.post(`${WEB}/zalo/link`, { code }).then(r => r.data),
  zaloAlerts: (on) => api.post(`${WEB}/zalo/alerts`, { on }),
  zaloUnlink: () => api.post(`${WEB}/zalo/unlink`),
  zaloAdminUnlink: (chatId) => api.post(`${WEB}/zalo/admin-unlink`, { chatId }),
  zaloBotToken: (token) => api.post(`${WEB}/zalo/bot-token`, { token }).then(r => r.data),
  zaloBotOff: () => api.post(`${WEB}/zalo/bot-off`).then(r => r.data),
  imageUrl: (id) => `${WEB}/images/${id}`,
};

/**
 * Thu nhỏ ảnh (cạnh dài ≤ 1600px) thành JPEG 0.85.
 * Trả { base64 (không tiền tố, để gửi PM-AI), preview (data URL, để hiện ngay) }.
 */
export async function encodeImage(file) {
  const url = URL.createObjectURL(file);
  try {
    const img = await new Promise((resolve, reject) => {
      const el = new Image();
      el.onload = () => resolve(el);
      el.onerror = () => reject(new Error('Không đọc được ảnh'));
      el.src = url;
    });
    const { width, height } = fitSize(img.naturalWidth, img.naturalHeight);
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext('2d');
    ctx.fillStyle = '#ffffff'; // ảnh PNG nền trong suốt → nền trắng thay vì đen khi thành JPEG
    ctx.fillRect(0, 0, width, height);
    ctx.drawImage(img, 0, 0, width, height);
    const preview = canvas.toDataURL('image/jpeg', 0.85);
    return { base64: preview.slice(preview.indexOf(',') + 1), preview };
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** Lỗi API thành câu tiếng Việt để hiện. */
export const errorText = (err, fallback = 'Không kết nối được trợ lý (PM-AI). Thử lại sau.') =>
  err?.response?.data?.message || (err?.code === 'ERR_NETWORK' ? fallback : err?.message) || fallback;

/**
 * Gửi câu hỏi (hoặc hỏi lại câu cuối) và đọc câu trả lời dạng NDJSON.
 * onEvent nhận {t} (mảnh chữ), {done, content} hoặc {error}. Hủy bằng signal (nút Dừng) thì trả về bình thường.
 */
export async function streamReply({ conversationId, content, images, regenerate = false, signal, onEvent }) {
  const url = `${conv(conversationId)}/${regenerate ? 'regenerate' : 'messages'}`;
  try {
    const res = await fetch(url, {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-PMS2': '1' },
      body: JSON.stringify({ content, host: window.location.hostname, images: images?.length ? images : undefined }),
      signal,
    });
    if (!res.ok) {
      let data = {};
      try { data = await res.json(); } catch { /* không phải JSON */ }
      if (res.status === 401) window.dispatchEvent(new Event('pms2:unauthorized'));
      else if (res.status === 403 && data.code === 'must_change_password') window.dispatchEvent(new Event('pms2:must-change'));
      const err = new Error(data.message || `Lỗi ${res.status}`);
      err.status = res.status;
      err.code = data.code;
      throw err;
    }
    const reader = res.body.getReader();
    const decoder = new TextDecoder('utf-8');
    const parser = createNdjsonParser(onEvent);
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      parser.push(decoder.decode(value, { stream: true }));
    }
    parser.push(decoder.decode());
    parser.end();
  } catch (err) {
    if (err?.name === 'AbortError') return;
    if (err instanceof TypeError) throw new Error('Không kết nối được trợ lý (PM-AI). Thử lại sau.');
    throw err;
  }
}
