# PM-AI: cài token bot Zalo trên web

## Mục đích
Admin bật bot Zalo ngay trên trang **Cài Đặt Zalo** (FCT System :3000), không phải sửa `.env` hay khởi động lại
dịch vụ. Trang có hướng dẫn lấy token. Người dùng thường biết khi bot chưa bật.

## Cách làm đã chọn
- **Lưu token:** trong `.env` của PM-AI (`PMAI_ZALO_TOKEN`). Đây vẫn là nơi lưu hiện tại, và token không vào bản sao lưu DB.
  Trước khi ghi, sao bản cũ ra `.env.backup-zalo` (ghi đè). Các dòng khác giữ nguyên.
- **Bật bot không cần khởi động lại:** pmai-web dừng luồng bot cũ (nếu có) rồi chạy luồng mới với token mới, ngay
  trong tiến trình. Chat web không bị ảnh hưởng.
- **Kiểm tra token trước khi lưu:**
  - token phải đúng dạng `số:chuỗi`;
  - gọi `getMe` của Zalo bằng token đó; lỗi thì báo và không lưu gì.
- **Tắt bot:** xóa dòng token và dừng bot. Liên kết của mọi người giữ nguyên.
- **Bí mật:**
  - Không bao giờ trả token về trình duyệt; chỉ trả tên bot và 4 ký tự cuối, và chỉ cho admin.
  - Không ghi token vào log.
  - Chỉ admin (nhóm `is_admin` của FCT System) mới đổi được token; yêu cầu đổi phải có header chống CSRF.

## Giao diện (trang Cài Đặt Zalo)
**Khung "Bot Zalo" (chỉ admin thấy):**
- Trạng thái: "Đang chạy: <tên bot> (…<4 ký tự cuối>)" / "Chưa bật" / "Token không dùng được: <lỗi>".
- Ô token dạng mật khẩu và nút "Kiểm tra & lưu".
- Nút "Tắt bot" (có hỏi xác nhận).
- Hướng dẫn lấy token, theo tài liệu chính thức bot.zaloplatforms.com (8/12/2026):
  1. Trong ứng dụng Zalo, tìm OA **Zalo Bot Manager**, chọn **Tạo bot** ở menu khung chat (mở **Zalo Bot Creator**).
  2. Đặt tên bot bắt đầu bằng "Bot" (ví dụ "Bot PM-AI"), điền thông tin, bấm **Tạo Bot**.
  3. Zalo gửi tin nhắn kèm **Bot Token** (dạng `12345689:abc-xyz`). Chép token dán vào đây.
  4. Lộ token: vào Zalo Bot Creator → thiết lập → đổi token, rồi dán token mới vào đây.

**Người không phải admin, khi bot chưa bật:** thay dòng "Nhắn bất kỳ cho bot…" bằng "Bot Zalo chưa bật, liên hệ quản trị".

## API (PM-AI, `/api/web`)
- `GET /zalo` thêm `bot`:
  - mọi người: `{state: "off"|"running"|"error"}`;
  - chỉ admin có thêm `botName`, `tokenTail` và `error`.
- `POST /zalo/bot-token {token}`: chỉ admin. 200 kèm `bot`, hoặc 400 `bad_token` "Token không dùng được: …".
- `POST /zalo/bot-off`: chỉ admin. 200 kèm `bot`.
- Người không phải admin gọi hai API trên: 403 `forbidden`.

## Không làm
- Không lưu nhiều bot.
- Không mã hóa `.env` (giữ như hiện tại).
- Không tự xóa liên kết khi đổi sang bot khác (admin gỡ ở bảng "Tất cả liên kết" nếu cần).
