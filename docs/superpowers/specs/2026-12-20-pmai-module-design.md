# Module PM-AI trên FCT System (:3000) — thiết kế

Ngày: 2026-12-20 · Nhánh: PMSystem2 `pmai-module` (từ `auth-login`), PM-AI `pmai-web-chat` (từ `pms2-auth`).

## 1. Mục đích

Nhân viên PM chỉ dùng **một trang** (FCT System :3000) để xem số liệu và hỏi trợ lý AI, bằng **một bộ tài khoản** (tài khoản FCT System vừa triển khai). Dần bỏ Open WebUI và trang PM-AI Web :8082.

Đợt này: trang chat kiểu Open WebUI, bong bóng chat ở mọi trang, cài đặt Zalo. Các trang Ghi ca / Cảnh báo / Danh mục của :8082 để đợt sau.

## 2. Mục tiêu / không làm / không được

**Mục tiêu**
- Module **PM-AI** ở trang chủ :3000 với 2 trang: **Trợ lý** (`pmai/chat`) và **Cài đặt Zalo** (`pmai/zalo`).
- Trang Trợ lý kiểu Open WebUI: nhiều cuộc trò chuyện, chữ chạy dần, dừng, chép, trả lời lại, 2 chế độ (PM - Trợ lý / Hỏi tự do).
- Bong bóng 💬 góc dưới phải ở mọi trang, cùng kho cuộc trò chuyện.
- Phân quyền qua bảng Nhóm Quyền có sẵn.

**Không làm đợt này**: tải file/ảnh lên; chọn model; chuyển lịch sử Open WebUI; Ghi ca/Cảnh báo/Danh mục; tắt Open WebUI (anh tự quyết khi module chạy ổn); chia tải giữa 2 instance Ollama.

**Không được (anti-goal)**
- Không làm chậm hay chặn việc máy FCT đẩy dữ liệu (không đụng cổng 5000, không thêm tải DB của PMSystem2 ngoài 1 lệnh `GET /api/auth/me` có cache).
- Không giữ kết nối DB của PM-AI trong lúc model đang sinh chữ (role `pmai_app` chỉ có 3 kết nối, pool web tối đa 2).
- Người này không đọc/xóa được cuộc trò chuyện của người khác.
- Không đụng bảng của PMSystem2; mọi bảng mới nằm trong schema `ai`.

## 3. Cách làm (approaches)

| Cách | Mô tả | Được | Mất |
|---|---|---|---|
| **A (chọn)** | React gọi thẳng PM-AI :8082 bằng `fetch(..., credentials:'include')`. Cookie `pms2_auth` đi kèm vì cùng máy chủ. PM-AI hỏi PMSystem2 `GET /api/auth/me` để biết ai, quyền gì. | Không thêm code proxy vào .NET; stream chữ trực tiếp; đúng quyết định trước ("PM-AI kiểm cookie qua /api/auth/me"). | PM-AI phải bật CORS có credentials cho các origin :3000. |
| B | Backend .NET làm proxy `/api/pmai/*` → PM-AI. | Một origin duy nhất. | Thêm phụ thuộc, stream qua 2 lớp, backend :5000/5100 gánh thêm. |
| C | Nhúng Open WebUI bằng iframe. | Nhanh. | Hai bộ tài khoản, trái mục đích. |

## 4. Thiết kế

### 4.1 Định danh và quyền (PM-AI)

- Dependency `pms2_user(request)`: đọc cookie `pms2_auth`; không có → 401 `not_logged_in`. Gọi `GET {PMAI_PMS2_URL}/api/auth/me` kèm header `Cookie: pms2_auth=<giá trị>`; 200 → `me` (`username, fullName, kind, isAdmin, permissions`); 401 → 401. Cache theo SHA-256 của cookie **30 giây** (giống chu kỳ kiểm lại của PMSystem2), tối đa vài trăm mục. Không log cookie.
- Chặn: `kind == "screen"` → 403; `mustChangePassword == true` → 403 `must_change_password` (giống PMSystem2 chặn mọi API khác) *(tôi quyết)*. Trang Trợ lý cần `canView(me,'pmai/chat')`; Zalo cần `canView(me,'pmai/zalo')`; admin Zalo (xem/gỡ của mọi người) cần `me.isAdmin`. Quy tắc `canView` giống frontend (admin = tất cả; `'view'|'edit'`).
- CSRF: mọi lệnh ghi (POST/PATCH/DELETE) phải có header `X-PMS2: 1` (giống PMSystem2) → trình duyệt buộc preflight → CORS chỉ cho origin cho phép.
- CORS: `PMAI_WEB_ORIGINS` (mặc định 3 origin như `Auth:AllowedOrigins` của PMSystem2), `allow_credentials=True`, chỉ cho route `/api/web/*`.

### 4.2 Lưu trữ (`db/006_web_chat.sql`, schema `ai`)

```sql
ai.web_conversations (id bigserial PK, owner text NOT NULL,  -- mã nhân viên PMSystem2
                      title text NOT NULL, mode text NOT NULL CHECK (mode IN ('pm','free')),
                      created_at timestamptz DEFAULT now(), updated_at timestamptz DEFAULT now())
  index (owner, updated_at DESC)
ai.web_messages (id bigserial PK, conversation_id bigint REFERENCES ai.web_conversations ON DELETE CASCADE,
                 role text CHECK (role IN ('user','assistant')), content text NOT NULL,
                 created_at timestamptz DEFAULT now())
  index (conversation_id, id)
```

Mọi truy vấn lọc `owner = me.username`; cuộc của người khác trả **404** (không lộ là có tồn tại).
Zalo: `ai.zalo_links.user_email` từ nay chứa **mã nhân viên PMSystem2** (giữ tên cột, ghi chú trong SQL). Đã kiểm ngày 2026-12-20: `zalo_links` = 0, `zalo_codes` = 0. Bước triển khai kiểm lại; nếu > 0 thì **dừng triển khai** và báo anh (không tự xóa).

### 4.3 API PM-AI (`/api/web/*`, JSON)

| Method | Đường dẫn | Ghi chú |
|---|---|---|
| GET | `/api/web/me` | `{username, fullName, canChat, canZalo, isAdmin}` — frontend dùng để hiện/ẩn |
| GET | `/api/web/conversations?q=` | 200 cuộc mới nhất của tôi `{id,title,mode,updatedAt}`; `q` tìm theo tiêu đề |
| POST | `/api/web/conversations` | `{mode}` → tạo cuộc rỗng, tiêu đề "Cuộc mới" |
| PATCH | `/api/web/conversations/{id}` | `{title}` (1–100 ký tự) |
| DELETE | `/api/web/conversations/{id}` | xóa cuộc + tin |
| GET | `/api/web/conversations/{id}/messages` | toàn bộ tin |
| POST | `/api/web/conversations/{id}/messages` | `{content, host}` → **stream NDJSON** (xem 4.4) |
| POST | `/api/web/conversations/{id}/regenerate` | bỏ câu trả lời cuối, hỏi lại câu hỏi cuối → stream |
| GET/POST | `/api/web/zalo`, `/zalo/link {code}`, `/zalo/alerts {on}`, `/zalo/unlink`, `/zalo/admin-unlink {chatId}` | như trang :8082 hiện nay nhưng theo mã nhân viên |

Trang `/zalo*` HTML cũ trên :8082 bỏ; các trang còn lại của :8082 (Ghi ca, Cảnh báo, Danh mục) giữ nguyên đăng nhập Open WebUI tới đợt sau *(tôi quyết)*. Link `/alerts` trong tin cảnh báo Zalo giữ nguyên đợt này (nội dung cảnh báo đã đủ trong tin; trang Cảnh báo chuyển sang :3000 ở đợt sau) *(tôi quyết)*; tin bot Zalo đổi thành "Đăng nhập FCT System → PM-AI → Cài đặt Zalo và nhập mã này" kèm đường dẫn `PMAI_ZALO_LINK_URL` (mặc định `http://10.7.12.61:3000/#pmai/zalo`).

### 4.4 Trả lời có stream

1. Kết nối ngắn: kiểm quyền sở hữu, lưu tin `user`, đọc lịch sử (PM: 5 lượt cuối, Tự do: 10 lượt cuối), nếu là tin đầu thì đặt tiêu đề = 60 ký tự đầu câu hỏi. **Trả kết nối.**
2. Chế độ `pm`: nếu `prepare` trả `kind == "clarify"` thì **không gọi Ollama**: gọi `finish(message_id, "")` lấy câu hỏi lại do code viết, gửi thẳng dòng `done` (chữ không bị thay giữa chừng) *(tôi quyết)*. Còn lại: `Assistant.prepare(question, message_id, history_questions, base_url)` → ghép system prompt giống `Chatter` (prompt `pm-tro-ly.system.md` + giờ nhà máy + context). Chế độ `free`: system prompt ngắn "trợ lý tiếng Việt cho nhân viên nhà máy" + giờ nhà máy, không gọi Assistant.
3. Gọi Ollama `/api/chat` `stream: true` (temperature 0.3), mỗi mảnh gửi dòng `{"t":"..."}`.
4. Xong: chế độ `pm` gọi `Assistant.finish(message_id, full)` (gắn bảng/biểu đồ) → dòng cuối `{"done":true,"content":<bản cuối>}`, frontend thay nội dung đang hiện bằng bản cuối (thường là thêm bảng/biểu đồ ở cuối); `free` gửi `content = full`. Kết nối ngắn: lưu tin `assistant`, cập nhật `updated_at`.
5. Người dùng bấm Dừng (đóng kết nối) → server ngừng đọc Ollama, gọi `finish(message_id,"")` để dọn, lưu phần đã có (kể cả rỗng thì lưu "(đã dừng)").
6. Ollama lỗi/timeout 120 s → dòng `{"error":"Trợ lý đang bận, thử lại sau"}`, gọi `finish(message_id,"")`, không lưu tin assistant.

`base_url` cho ảnh biểu đồ: `http://{host}:8082` (đã kiểm: :8082 trả lời trên cả 10.7.12.61 và 10.224.189.245, tường lửa đã mở) với `host` lấy từ body và **chỉ chấp nhận** host có trong `PMAI_WEB_ORIGINS`; sai → dùng `PMAI_PUBLIC_URL`.

### 4.5 Frontend (PMSystem2 `frontend/`)

- `modules.js`: module `pmai` "PM-AI" với nhóm "Trợ lý AI": `pmai/chat` (Trợ lý), `pmai/zalo` (Cài đặt Zalo). Backend `Permissions.Pages` thêm 2 id này (check `pages_match_modules_js`).
- `src/services/pmai.js`: `PMAI_ORIGIN = http://${host}:${VITE_PMAI_PORT||8082}`; hàm CRUD; `streamReply(id, body, onToken, signal)` đọc NDJSON bằng `fetch` + `ReadableStream`, `credentials:'include'`, header `X-PMS2: 1`.
- `components/pmai/ChatPage.jsx`: cột trái (Cuộc mới, ô tìm, danh sách nhóm Hôm nay / 7 ngày qua / Cũ hơn, đổi tên, xóa có xác nhận), khung phải (chọn chế độ khi cuộc chưa có tin, danh sách tin, ô nhập Enter gửi / Shift+Enter xuống dòng, nút Dừng khi đang trả lời, Chép, Trả lời lại ở câu trả lời cuối).
- `components/pmai/ChatBubble.jsx`: nút tròn cố định góc dưới phải; mở khung ~380×520; mỗi lần mở dùng cuộc gần nhất tạo từ bong bóng trong phiên, hoặc tạo cuộc mới chế độ PM; nút ⤢ mở `#pmai/chat` với cuộc đó; ẩn khi không có quyền, khi tài khoản màn hình, và khi đang ở trang `pmai/chat`.
- `components/pmai/Markdown.jsx`: `react-markdown` + `remark-gfm` (bảng, danh sách, đậm), ảnh hiện tối đa rộng khung, link mở tab mới.
- `components/pmai/ZaloSettings.jsx`: trạng thái liên kết, ô nhập mã, bật/tắt cảnh báo, gỡ; admin thấy bảng mọi liên kết + nút gỡ.
- Hàm thuần có test node: nhóm cuộc theo ngày, tách dòng NDJSON (mảnh bị cắt giữa dòng), kiểm quyền hiện bong bóng.

**Zalo khi mất quyền (anh chốt: cách 2):** bot không tự kiểm lại quyền. Khi có người nghỉ / bị khóa, admin gỡ tay ở trang Cài đặt Zalo (bảng mọi liên kết + nút gỡ). Không thêm API nào vào PMSystem2 cho việc này.
Người có quyền xem `pmai/zalo` liên kết được và hỏi trợ lý qua Zalo; không cần thêm quyền `pmai/chat` *(tôi quyết)*.

## 5. Ràng buộc

- PM-AI: FastAPI sync endpoint chạy threadpool; pool DB 2; mọi thao tác DB là kết nối ngắn ngoài vòng stream.
- Ollama `OLLAMA_NUM_PARALLEL=5` trên `PMAI_CHAT_URL` (11434); quá tải thì chờ, timeout 120 s.
- Không ghi log nội dung cookie / câu hỏi đầy đủ (chỉ độ dài, mã cuộc).
- `PMAI_PMS2_URL` mặc định trong code và `.env.example` đổi sang `http://127.0.0.1:5100` (cổng web, như `.env` thật) *(tôi quyết)*.
- Triển khai: backend PMSystem2 (thêm 2 trang quyền), frontend, `db/006` bằng `pmai_app`, restart `pmai-web` — hỏi anh trước khi khởi động lại.

## 6. Để người làm tự quyết

Giao diện chi tiết (màu, icon lucide), số tin tải mỗi lần, cách hiện "đang trả lời…", tên file component phụ, thư viện markdown tương đương nếu `react-markdown` có vấn đề với React 19.
