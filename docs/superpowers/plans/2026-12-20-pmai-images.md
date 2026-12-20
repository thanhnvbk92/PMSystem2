# PM-AI gửi ảnh + gemma4:latest — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nhân viên PM gửi tối đa 3 ảnh kèm câu hỏi cho trợ lý (trang Trợ lý + bong bóng); mọi nơi dùng `gemma4:latest`.

**Architecture:** Trình duyệt thu nhỏ ảnh → JSON base64 trong `POST .../messages` → PM-AI kiểm, lưu `ai.web_images` cùng tin user (một kết nối ngắn) → worker gửi ảnh câu hiện tại trong trường `images` của tin user cuối tới Ollama (`think: false`). Ảnh xem lại qua `GET /api/web/images/{id}` (chỉ chủ cuộc).

**Tech Stack:** FastAPI + psycopg (PM-AI, pytest với PG test 5439); React 19 + Vite (PMSystem2 frontend, `node --test`).

**Spec:** `PMSystem2/docs/superpowers/specs/2026-12-20-pmai-images-design.md`

Repos/branches: PM-AI `D:/1. Project/PM-AI` nhánh `pmai-images` (Tasks 1–4); PMSystem2 nhánh `pmai-images` (Tasks 5–6).
Tests: PM-AI `.venv/Scripts/python -m pytest -q`; frontend `npm test` + `npx vite build --outDir <scratch> --emptyOutDir`.

## Global Constraints

- Mô hình: `gemma4:latest` mặc định ở web chat, Zalo, preset Open WebUI; mọi `/api/chat` gửi `"think": false`.
- Tối đa 3 ảnh/câu; ảnh sau giải mã ≤ 3MB (3*1024*1024 byte); chỉ JPEG/PNG/WebP theo chữ ký byte.
- Trình duyệt: cạnh dài ≤ 1600px, JPEG 0.85; tệp gốc > 20MB báo lỗi không gửi.
- Được gửi ảnh không chữ; chữ rỗng + không ảnh → 400 `bad_content`.
- Lịch sử gửi model chỉ chữ; tin cũ có ảnh thêm ghi chú `(kèm N ảnh)`.
- PM mode + câu chỉ có ảnh: không gọi `prepare`, dùng `FREE_PROMPT`.
- Tiêu đề tự đặt khi chỉ có ảnh: `Ảnh`.
- Ảnh người khác → 404 `not_found`. Không giữ kết nối DB khi model chạy. Câu báo lỗi tiếng Việt.

## Review Focus

1. Ảnh quá lớn / không phải ảnh / base64 hỏng / >3 ảnh → 400 tiếng Việt, **không lưu gì** (Task 4 `test_bad_images_rejected_nothing_saved`).
2. Người B đọc ảnh của A theo id → 404 (Task 4 `test_image_of_other_user_is_404`).
3. Câu chỉ có ảnh ở chế độ PM → không gọi prepare, vẫn trả lời (Task 3 `test_pm_image_only_skips_prepare`).
4. Trả lời lại sau câu có ảnh → gửi lại đúng ảnh đã lưu (Task 2 `test_regenerate_carries_images`, Task 4 `test_regenerate_resends_images`).
5. Mô hình "suy nghĩ" làm câu trả lời im lặng lâu → mọi request có `think: false` (Task 1 tests).

---

### Task 1: Đổi mô hình sang gemma4:latest, tắt think (PM-AI)

**Files:** Modify `pmai/config.py`, `pmai/preset.py`, `pmai/webchat/reply.py`, `pmai/zalo/chat.py`, `README.md`, `.env.example`. Test: `tests/test_webchat_store.py` (settings), `tests/test_webchat_reply.py`, `tests/test_zalo_chat.py`, `tests/test_preset.py`.

**Interfaces:** Produces `Settings.chat_model == "gemma4:latest"`, `preset.DEFAULT_MODEL == "gemma4:latest"`.

- [ ] Step 1: Tests: `test_settings_defaults` thêm `assert s.chat_model == "gemma4:latest"`; trong `test_webchat_reply.py` test mới `test_request_disables_thinking` (body có `"think": False`, `"stream": True`); `test_zalo_chat.py` dòng 39–40 thêm `assert body["think"] is False`; `test_preset.py` test mới `test_payload_enables_vision_and_no_think`: `build_payload("p", "gemma4:latest")["meta"]["capabilities"]["vision"] is True` và `["params"]["think"] is False`, và `DEFAULT_MODEL == "gemma4:latest"`.
- [ ] Step 2: Chạy → FAIL.
- [ ] Step 3: Sửa: default model hai nơi; thêm `"think": False` vào body `_stream` và `Chatter.answer`; preset `capabilities.vision=True`, `params.think=False`; README/.env.example nhắc model mới.
- [ ] Step 4: Chạy toàn bộ pytest → PASS.
- [ ] Step 5: Commit `feat: gemma4:latest mac dinh, tat think`.

### Task 2: Bảng ảnh + kho (PM-AI)

**Files:** Create `db/007_web_images.sql`. Modify `pmai/webchat/store.py`, `tests/conftest.py` (chạy 007; thêm `web_images` đầu `AI_DATA_TABLES`). Test `tests/test_webchat_store.py`.

**Interfaces:**
- `Image = tuple[str, bytes]` (mime, data).
- `Turn(mode, question, history, replaces=None, images: tuple[bytes, ...] = ())`.
- `begin_turn(conn, owner, cid, question, images: Sequence[Image] = ()) -> Turn | None` — lưu tin user + ảnh; tiêu đề `Ảnh` nếu chữ rỗng.
- `begin_regenerate(...)` — `Turn.images` = ảnh đã lưu của tin user cuối.
- `list_messages(...)` — mỗi dòng thêm `images: list[int]` (id, theo thứ tự lưu).
- `get_image(conn, owner, image_id) -> Image | None` (join tới owner của cuộc).
- `_pairs` thêm `(kèm N ảnh)` vào câu user có ảnh.

SQL: `ai.web_images(id bigserial PK, message_id bigint NOT NULL REFERENCES ai.web_messages(id) ON DELETE CASCADE, mime text NOT NULL, data bytea NOT NULL, created_at timestamptz NOT NULL DEFAULT now())` + index `(message_id, id)`.

- [ ] Step 1: Tests: `test_turn_saves_images_and_lists_ids` (2 ảnh → `list_messages` tin user có 2 id, `get_image` trả đúng mime/bytes, `Turn.images` = 2 bytes); `test_image_only_title` (chữ rỗng → tiêu đề `Ảnh`); `test_get_image_other_owner_none`; `test_regenerate_carries_images`; `test_history_notes_images` (lượt cũ có 1 ảnh → history `("q (kèm 1 ảnh)", "a")`); `test_delete_conversation_removes_images`.
- [ ] Step 2: FAIL. Step 3: cài đặt. Step 4: pytest toàn bộ PASS. Step 5: Commit `webchat: luu anh kem cau hoi`.

### Task 3: Gửi ảnh cho model (PM-AI)

**Files:** Modify `pmai/zalo/chat.py` (`build_messages(..., images: Sequence[bytes] = ())` → tin user cuối có `"images": [base64 ascii]` khi có ảnh), `pmai/webchat/reply.py`. Test `tests/test_webchat_reply.py`, `tests/test_zalo_chat.py`.

- [ ] Step 1: Tests: `test_images_sent_on_last_user_message` (Turn có 1 ảnh → body messages[-1]["images"] == [base64], tin history không có `images`); `test_pm_image_only_skips_prepare` (Turn pm, question "", 1 ảnh → assistant.prepared rỗng, system bắt đầu bằng FREE_PROMPT, done); `test_build_messages_without_images_has_no_key`.
- [ ] Step 2: FAIL. Step 3: cài đặt. Step 4: PASS toàn bộ. Step 5: Commit `webchat: gui anh cho model`.

### Task 4: API ảnh (PM-AI)

**Files:** Modify `pmai/webchat/routes.py`. Test `tests/test_webchat_api.py`.

**Interfaces:** `MessageIn.images: list[str] = []`. Response tin nhắn thêm `"images": [id]`. `GET /api/web/images/{image_id}` → bytes, `media_type=mime`, `Cache-Control: private, max-age=86400`. Lỗi ảnh → 400 `bad_image` (“Ảnh không hợp lệ hoặc quá 3MB”) / `too_many_images` (“Tối đa 3 ảnh mỗi câu”).

- [ ] Step 1: Tests: `test_send_with_image_streams_and_lists` (ảnh PNG nhỏ hợp lệ, chữ rỗng → stream done; messages tin user `images` 1 id; GET ảnh 200 đúng bytes + content-type); `test_bad_images_rejected_nothing_saved` (parametrize: base64 hỏng, bytes không phải ảnh, > 3MB, 4 ảnh → 400 đúng code, messages rỗng); `test_image_of_other_user_is_404`; `test_image_requires_login` (401); `test_regenerate_resends_images` (Ollama handler ghi body; lần regenerate body messages[-1]["images"] có ảnh).
- [ ] Step 2: FAIL. Step 3: cài đặt (kiểm ảnh trước khi mở kết nối DB). Step 4: PASS toàn bộ. Step 5: Commit `webchat: API gui va xem anh`.

### Task 5: Hàm thuần cho ảnh (PMSystem2 frontend)

**Files:** Modify `frontend/src/components/pmai/chatUtils.js`, `chatUtils.test.mjs`.

**Interfaces:** `MAX_IMAGES = 3`, `MAX_SOURCE_BYTES = 20 * 1024 * 1024`, `fitSize(w, h, max = 1600) -> {width, height}`, `pickImages(existingCount, files) -> {accepted: File[], error: string|null}` (lọc `type.startsWith('image/')`, cắt theo chỗ còn trống, báo “Tối đa 3 ảnh mỗi câu” / “Chỉ gửi được ảnh” / “Ảnh quá lớn (tối đa 20MB)”).

- [ ] Step 1: Tests `fit_size_keeps_ratio_and_small_images`, `pick_images_limits_and_errors`. Step 2: FAIL. Step 3: cài đặt. Step 4: `npm test` PASS. Step 5: Commit.

### Task 6: Giao diện gửi/xem ảnh (PMSystem2 frontend)

**Files:** Modify `frontend/src/services/pmai.js` (`streamReply({..., images})` gửi `images` base64; `PmaiApi.imageUrl(id)`; `encodeImage(file) -> Promise<string>` vẽ canvas theo `fitSize`, `toDataURL('image/jpeg', 0.85)`, bỏ tiền tố), `useConversation.js` (`send(text, id, images = [])`: tin tạm user có `previews` data URL; regenerate không đổi), `ChatView.jsx` (nút 📎 + input file ẩn `accept="image/*" multiple`, dán Ctrl+V vào textarea, hàng ảnh chờ gửi có ×, gửi được khi có chữ hoặc ảnh; tin user hiện ảnh thu nhỏ `max-h-40` từ `previews` hoặc `imageUrl(id)`, bấm mở tab mới).

- [ ] Step 1: Không có harness React: kiểm bằng `npm test` (Task 5) + build. Step 2: cài đặt. Step 3: `npm test` PASS, build exit 0. Step 4: Commit `feat(pmai): gui anh cho tro ly`.

## Sau Task 6

1. Review toàn nhánh (người soát mới, opus) theo Review Focus.
2. Thử trình duyệt trên môi trường thử cách ly (backend build ra thư mục nháp, xóa `appsettings.Local.json`, trỏ 5441; PM-AI thử 8092 → 5439; Ollama thật): gửi ảnh, dán ảnh, chỉ ảnh, PM + ảnh, trả lời lại, xem ảnh to.
3. Triển khai (đã được duyệt): 007 bằng pmai_app; dỡ qwen3 (API `keep_alive: 0`) trên 11434/11435; kiểm VRAM card 1 chứa gemma4 + bge-m3 (không vừa → dừng, báo); 5 câu hỏi PM so qwen3; restart `pmai-web`; preset Open WebUI `--model gemma4:latest`; deploy frontend.
