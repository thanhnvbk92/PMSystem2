// Hàm thuần cho trang Trợ lý / bong bóng chat (có test node).
import { canView } from '../../auth/permissions.js';

const DAY = 24 * 60 * 60 * 1000;

/** Nhóm cuộc trò chuyện (đã sắp mới nhất trước) theo ngày lịch máy người dùng. Bỏ nhóm rỗng. */
export const groupConversations = (list, now = new Date()) => {
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
  const weekAgo = today - 7 * DAY;
  const groups = [
    { label: 'Hôm nay', items: [] },
    { label: '7 ngày qua', items: [] },
    { label: 'Cũ hơn', items: [] },
  ];
  for (const c of list) {
    const t = new Date(c.updatedAt).getTime();
    groups[t >= today ? 0 : t >= weekAgo ? 1 : 2].items.push(c);
  }
  return groups.filter(g => g.items.length > 0);
};

/** Tách luồng NDJSON (mảnh có thể bị cắt giữa dòng). push(text) nhiều lần, end() khi hết. */
export const createNdjsonParser = (onEvent) => {
  let buf = '';
  const handle = (line) => {
    if (!line.trim()) return;
    let ev;
    try {
      ev = JSON.parse(line);
    } catch {
      ev = { error: 'Phản hồi không hợp lệ từ trợ lý' };
    }
    onEvent(ev);
  };
  return {
    push(text) {
      buf += text;
      let i;
      while ((i = buf.indexOf('\n')) >= 0) {
        const line = buf.slice(0, i);
        buf = buf.slice(i + 1);
        handle(line);
      }
    },
    end() {
      const rest = buf;
      buf = '';
      handle(rest);
    },
  };
};

/** Bong bóng chat: cần quyền xem Trợ lý, không phải tài khoản màn hình, không hiện trên chính trang Trợ lý. */
export const shouldShowBubble = (me, tab) =>
  Boolean(me) && me.kind !== 'screen' && canView(me, 'pmai/chat') && tab !== 'pmai/chat';

/** Ảnh gửi kèm câu hỏi: tối đa 3 ảnh, tệp gốc ≤ 20MB, thu nhỏ cạnh dài ≤ 1600px trước khi gửi. */
export const MAX_IMAGES = 3;
export const MAX_SOURCE_BYTES = 20 * 1024 * 1024;
export const MAX_SIDE = 1600;

/** Kích thước sau thu nhỏ (giữ tỉ lệ; ảnh nhỏ giữ nguyên). */
export const fitSize = (width, height, max = MAX_SIDE) => {
  const k = Math.min(1, max / Math.max(width, height));
  return { width: Math.round(width * k), height: Math.round(height * k) };
};

/** Lọc tệp người dùng chọn/dán: chỉ ảnh, ≤ 20MB, không vượt số chỗ còn lại. error = lỗi đầu tiên gặp. */
export const pickImages = (existingCount, files) => {
  const accepted = [];
  let error = null;
  const fail = (msg) => { if (!error) error = msg; };
  for (const f of files) {
    if (!f?.type?.startsWith('image/')) fail('Chỉ gửi được ảnh');
    else if (f.size > MAX_SOURCE_BYTES) fail('Ảnh quá lớn (tối đa 20MB)');
    else if (existingCount + accepted.length >= MAX_IMAGES) fail(`Tối đa ${MAX_IMAGES} ảnh mỗi câu`);
    else accepted.push(f);
  }
  return { accepted, error };
};

/** Cuộc trò chuyện không còn (đã xóa ở trang khác): lỗi 404 `not_found` từ axios hoặc từ streamReply. */
export const isMissingConversation = (err) =>
  (err?.response?.data?.code ?? err?.code) === 'not_found';

/**
 * Cuộc đang hiển thị. Kết quả trả về muộn của cuộc đã rời (tải lại sau khi trả lời xong, lỗi)
 * chỉ được áp dụng khi id vẫn là cuộc đang xem — tránh hiện tin cuộc A dưới cuộc B.
 */
export const createIdGuard = (initial = null) => {
  let current = initial;
  return {
    set: (id) => { current = id; },
    isCurrent: (id) => id === current,
    ifCurrent: (id, fn) => { if (id === current) fn(); },
  };
};

/**
 * Câu trả lời bị dừng/đang chạy có thể cắt giữa chừng markdown ("Do đó, **qu").
 * Bỏ dấu ** cuối còn lẻ (ngoài code) và đóng khối ``` còn mở, để không hiện ký hiệu thô.
 */
export const tidyPartialMarkdown = (text) => {
  let s = text || '';
  const marks = [];
  const re = /```[\s\S]*?(?:```|$)|`[^`\n]*`|\*\*/g;
  let m;
  while ((m = re.exec(s))) if (m[0] === '**') marks.push(m.index);
  if (marks.length % 2 === 1) {
    const i = marks[marks.length - 1];
    s = s.slice(0, i) + s.slice(i + 2);
  }
  if ((s.match(/^```/gm) || []).length % 2 === 1) s += '\n```';
  return s;
};
