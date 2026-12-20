# Cài token bot Zalo trên web: kế hoạch

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax.

**Mục tiêu:** admin dán token bot Zalo trên trang Cài Đặt Zalo. PM-AI kiểm tra token, lưu vào `.env` và chạy lại bot
ngay, không cần khởi động lại dịch vụ.

**Kiến trúc:**
- `pmai/zalo/control.py` có `BotControl`, giữ luồng bot đang chạy, đổi và tắt token.
- `app.py` dùng `BotControl` thay cho dict `zalo`.
- `routes.py` thêm 2 API cho admin, và `GET /zalo` trả thêm trạng thái bot.
- `ZaloSettings.jsx` thêm khung "Bot Zalo" có hướng dẫn.

**Công nghệ:** FastAPI, pytest; React, Vite, node --test.

**Spec:** `docs/superpowers/specs/2026-12-21-zalo-token-web-design.md`

## Ràng buộc chung
- Token không bao giờ xuất hiện trong phản hồi API, log, hay thông báo lỗi; chỉ được lộ 4 ký tự cuối, và chỉ cho admin.
- Ghi `.env`: giữ nguyên mọi dòng khác; sao bản cũ ra `.env.backup-zalo` trước khi ghi.
- Token hợp lệ khớp `^\d+:[A-Za-z0-9_-]{8,200}$`.
- Thông báo lỗi bằng tiếng Việt.

## Review Focus
1. Hai yêu cầu đổi token cùng lúc → không chạy hai bot cùng lúc (có khóa). Test: `test_set_token_replaces_running_bot`.
2. Token sai (`getMe` lỗi, sai dạng) → `.env` không đổi, bot đang chạy giữ nguyên. Test: `test_bad_token_changes_nothing`.
3. Token không lọt ra phản hồi API, kể cả khi lỗi. Test: `test_bot_token_never_echoed`.
4. `.env` có `\r\n`, comment, dòng trống → giữ nguyên. Test: `test_write_env_keeps_other_lines`.
5. Người không phải admin (kể cả người có quyền `pmai/zalo`) → 403; thiếu header CSRF → 403. Test: `test_bot_token_admin_only`.

---

### Task 1: BotControl (PM-AI)
**Files:**
- Create: `pmai/zalo/control.py`, `tests/test_zalo_control.py`.
- Modify: `pmai/zalo/runner.py`; `BotThread` lưu `me` và `me_error` sau `getMe`.

**Interfaces (cung cấp cho các task sau):**
- `write_env_value(path: Path, key: str, value: str | None) -> None`
- `class BotControl(settings, pool, get_assistant, env_file: Path, api_factory=ZaloApi, starter=runner.start)`, gồm:
  - `.start()`, `.stop()`;
  - `.status(admin: bool) -> dict`;
  - `.set_token(token: str) -> dict`, ném `BadToken(message)`;
  - `.clear() -> dict`.

- [ ] Viết các test sau, chạy để thấy fail:
  - `test_write_env_keeps_other_lines`
  - `test_bad_token_changes_nothing` (sai dạng: không gọi Zalo; `getMe` lỗi: `.env` không đổi, starter không được gọi)
  - `test_set_token_replaces_running_bot` (bot cũ có `stop` được set; starter nhận settings có token mới; `.env` có dòng mới; có `.env.backup-zalo`)
  - `test_clear_stops_bot_and_removes_line`
  - `test_status_hides_token` (không admin chỉ thấy `state`; admin thấy `tokenTail` 4 ký tự)
- [ ] Code cho tới khi đạt. Chạy cả bộ test. Commit.

### Task 2: API (PM-AI)
**Files:** `pmai/web/app.py`, `pmai/webchat/routes.py`, `tests/test_webchat_api.py`.
- [ ] Viết test, chạy để thấy fail:
  - `test_bot_token_admin_only`
  - `test_bot_token_never_echoed`
  - `test_zalo_get_includes_bot_state`
  - sửa `test_zalo_link_flow` vì `GET /zalo` có thêm `bot`.
- [ ] `create_app(..., bot_control=None)`; mặc định tạo `BotControl` với `.env` thật. `make_router(..., bot=None)`.
- [ ] Code cho tới khi đạt. Chạy cả bộ test. Commit.

### Task 3: Giao diện (PMSystem2)
**Files:** `frontend/src/services/pmai.js` (`zaloBotToken(token)`, `zaloBotOff()`), `frontend/src/components/pmai/ZaloSettings.jsx`.
- [ ] Khung "Bot Zalo" cho admin: trạng thái, ô token dạng mật khẩu, nút "Kiểm tra & lưu", nút "Tắt bot", hướng dẫn 4 bước theo spec.
- [ ] Người không phải admin: khi `bot.state !== 'running'`, hiện "Bot Zalo chưa bật, liên hệ quản trị".
- [ ] `npm test` và build thử ra thư mục nháp. Commit.
- Ruling sẵn: repo không có bộ test React, nên kiểm bằng build cộng thử trên trình duyệt.

## Sau Task 3
1. Thử trên trình duyệt ở môi trường thử cách ly, với Zalo giả: đặt `PMAI_ZALO_API` trỏ vào một máy chủ giả nhỏ, và
   `.env` thử là một file nháp (không phải `.env` thật).
2. Triển khai:
   - sao lưu `.env` và `dist`;
   - khởi động lại pmai-web;
   - `deploy-frontend.ps1`;
   - kiểm tra `GET /zalo` có `bot.state = "off"`.
3. Gộp vào main, đẩy PMSystem2 lên GitHub. Anh đã đồng ý trước cho việc "làm và triển khai"; việc gộp và đẩy em hỏi lại.
