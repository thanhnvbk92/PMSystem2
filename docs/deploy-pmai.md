# Triển khai module PM-AI trên FCT System (:3000)

Module gồm: trang **PM-AI → Trợ lý** (kiểu Open WebUI), bong bóng chat ở mọi trang, trang **PM-AI → Cài đặt Zalo**.
Trình duyệt gọi thẳng PM-AI (cổng 8082) kèm cookie đăng nhập FCT System; PM-AI hỏi lại PMSystem2
`GET /api/auth/me` (cổng 5100, nhớ 30 giây) để biết người dùng và quyền.

Nhánh: PMSystem2 `pmai-module`, PM-AI `pmai-web-chat`. Mỗi bước có khởi động lại dịch vụ: báo trước người dùng.

## 0. Kiểm tra trước

- Chưa ai liên kết Zalo (cột `user_email` cũ chứa email Open WebUI, từ nay chứa mã nhân viên):
  `SELECT count(*) FROM ai.zalo_links;` → phải là `0`. Khác 0: **dừng**, gỡ liên kết cũ hoặc báo từng người liên kết lại.
- Tường lửa mở cổng 8082 (rule "PM-AI port 8082") và 5100 cho các máy trong mạng.

## 1. PM-AI

1. Sao lưu `.env` ra ngoài repo (ví dụ `D:\PM-AI-runtime\backup\`).
2. Chuyển thư mục chạy dịch vụ sang nhánh đã duyệt (`git switch pmai-web-chat` hoặc merge vào nhánh đang chạy).
3. Tạo bảng (bằng `pmai_app`, chủ schema `ai`):
   `psql -h 127.0.0.1 -d pmsystem2 -U pmai_app -f db/006_web_chat.sql`
4. `.env` (không bắt buộc, để trống = mặc định):
   - `PMAI_PMS2_URL=http://127.0.0.1:5100` (đã có)
   - `PMAI_WEB_ORIGINS=` — các origin :3000 được phép (mặc định `http://10.224.189.245:3000,http://10.7.12.61:3000,http://localhost:3000`).
   - `PMAI_ZALO_LINK_URL=` — link trong tin mã liên kết Zalo (mặc định `http://10.7.12.61:3000/#pmai/zalo`).
5. `Restart-Service pmai-web`.
6. Kiểm tra:
   - `curl -i http://127.0.0.1:8082/api/web/me` → `401` `not_logged_in`.
   - `curl -i -X OPTIONS http://127.0.0.1:8082/api/web/conversations -H "Origin: http://10.7.12.61:3000" -H "Access-Control-Request-Method: POST" -H "Access-Control-Request-Headers: content-type,x-pms2"`
     → `200`, có `access-control-allow-origin: http://10.7.12.61:3000` và `access-control-allow-credentials: true`.
   - `http://127.0.0.1:8082/zalo` → `404` (trang cũ đã bỏ).

## 2. PMSystem2 backend (thêm 2 quyền trang `pmai/chat`, `pmai/zalo`)

1. Dừng scheduled task `PMSystem2-Backend-Prod` và tiến trình `PMSystem2.Api.exe` (nếu không, publish bị khóa DLL).
2. Chạy `deploy-backend.ps1` (sao lưu `backend\publish` trước).
3. Kiểm tra `GET http://127.0.0.1:5100/api/auth/permissions` có `pmai/chat` và `pmai/zalo`; cổng 5000 vẫn nhận dữ liệu máy.

## 3. Frontend

1. Sao lưu `frontend\dist`.
2. Build vào `dist` bằng quy trình deploy frontend đang dùng; scheduled task `PMSystem2-Frontend-Prod` phục vụ lại.
3. Mở :3000 bằng cả 3 địa chỉ; đăng nhập; trang chủ có ô **PM-AI** (nếu có quyền).

## 4. Cấp quyền

**Quản Trị → Nhóm Quyền**: cấp **Xem** cho "Trợ Lý AI" (`pmai/chat`) và "Cài Đặt Zalo" (`pmai/zalo`) cho các nhóm PM.
Tài khoản màn hình không thấy module PM-AI. Admin thấy bảng mọi liên kết Zalo và gỡ được.

## Gỡ lại (rollback)

- Frontend: chép lại `dist` đã sao lưu.
- Backend: chép lại `publish` đã sao lưu, chạy lại task.
- PM-AI: về nhánh cũ, khôi phục `.env`, restart `pmai-web`. Bảng `ai.web_*` để nguyên không ảnh hưởng.
