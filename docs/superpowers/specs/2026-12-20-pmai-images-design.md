# PM-AI: gửi ảnh cho trợ lý + đổi mô hình sang gemma4:latest

> **Cập nhật 2026-12-21:** gemma4:latest không nhìn được ảnh trên Ollama Windows (ollama/ollama#16597).
> Sau khi so 8 mô hình (PM-AI `docs/vision-models-2026-12-21.md`), anh chọn **`qwen3-vl:4b-instruct`**. Mọi chỗ
> ghi `gemma4:latest` bên dưới đọc là `qwen3-vl:4b-instruct`; phương án C (một mô hình cho mọi nơi) giữ nguyên.

Ngày: 2026-12-20. Liên quan: `2026-12-20-pmai-module-design.md` (module PM-AI trên :3000).

## Mục đích

Nhân viên PM gửi ảnh (chụp màn hình máy báo lỗi, ảnh jig/linh kiện hỏng, ảnh bảng số liệu…) kèm câu hỏi cho
trợ lý ở trang **PM-AI → Trợ lý** và bong bóng chat, thay vì phải gõ mô tả. Mô hình hiện tại `qwen3:4b-instruct`
không đọc được ảnh; `gemma4:latest` (8B, có `vision`) đã có sẵn trong Ollama.

## Mục tiêu / không làm / tránh

- Làm: gửi tối đa 3 ảnh mỗi câu hỏi (nút đính kèm + dán Ctrl+V), xem lại ảnh trong lịch sử, trợ lý đọc ảnh.
- Làm: thay `qwen3` bằng `gemma4:latest` ở **mọi nơi** (trang Trợ lý, bong bóng, bot Zalo, preset Open WebUI).
- Không làm: Zalo nhận ảnh; sửa/vẽ ảnh; OCR riêng; kéo-thả ảnh.
- Tránh: ảnh làm treo khung chat hoặc làm đầy kết nối DB; người khác xem được ảnh của mình; câu trả lời hiện
  chậm vì mô hình "suy nghĩ" trước.

## Các cách đã cân nhắc (bộ nhớ card)

Mỗi Titan X 12GB đang dùng ~8GB (card 0: qwen3; card 1: qwen3 cho Open WebUI + bge-m3). gemma4:latest 9,6GB.

- A. Đổi chỗ qwen3/gemma4 trên card 0 khi cần: không đụng Open WebUI, nhưng chờ nạp mỗi lần xen kẽ.
- B. Dành card 1 cho gemma4 + bge-m3: ảnh nhanh, chữ nhanh, nhưng Open WebUI còn một card.
- **C. Thay hẳn qwen3 bằng gemma4 (anh chọn).** Một mô hình, không chờ nạp, mọi câu đọc được ảnh; đổi lại khi
  nhiều người hỏi cùng lúc chậm hơn (đo trước: 5 người ~12 so với ~23 token/giây mỗi người).

## Thiết kế

### Mô hình
- `PMAI_CHAT_MODEL` mặc định `gemma4:latest` (web chat + Zalo). Mọi yêu cầu `/api/chat` gửi `"think": false`.
- Preset Open WebUI đổi base model bằng `python -m pmai.preset --model gemma4:latest` (dùng thông tin đã lưu).
- Triển khai: dỡ qwen3 khỏi hai card (API Ollama `keep_alive: 0`, không dùng CLI), nạp gemma4 trên card 0 và card 1.
  Card 1 phải chứa được gemma4 + bge-m3 (~10,8GB/12GB): đo thật; không vừa thì **dừng và báo**, không tự đổi cấu hình
  Ollama.
- Trước khi bật: chạy 5 câu hỏi PM quen thuộc (NTF hôm nay theo trạm, Re-test tuần này, sự cố cylinder error…)
  qua gemma4, so với qwen3; lời dặn trợ lý (prompt) chỉ chỉnh nếu câu trả lời sai định dạng.

### Gửi ảnh (trình duyệt)
- Khung nhập có nút 📎 và nhận dán ảnh (Ctrl+V). Tối đa 3 ảnh/câu; chỉ ảnh (JPEG/PNG/WebP…).
- Trình duyệt thu nhỏ trước khi gửi: cạnh dài ≤ 1600px, JPEG chất lượng 0,85. Ảnh gốc > 20MB thì báo lỗi, không gửi.
- Ảnh chờ gửi hiện thu nhỏ dưới ô nhập, có nút × bỏ từng ảnh. Được gửi ảnh không kèm chữ.
- Tin nhắn có ảnh hiện ảnh thu nhỏ; bấm mở ảnh to ở tab mới.

### PM-AI (máy chủ)
- `POST .../messages` nhận thêm `images: [base64]` (không tiền tố `data:`). Kiểm: ≤ 3 ảnh, mỗi ảnh sau giải mã ≤ 3MB,
  đúng chữ ký JPEG/PNG/WebP; sai → 400 với câu báo tiếng Việt. Chữ rỗng + không ảnh → 400 như cũ.
- Bảng mới `ai.web_images(id, message_id → web_messages ON DELETE CASCADE, mime, data bytea, created_at)`;
  lưu cùng giao dịch với tin user (xóa cuộc là xóa ảnh).
- `GET .../messages` trả thêm `images: [id…]` cho tin user. `GET /api/web/images/{id}` trả ảnh, chỉ cho chủ cuộc
  (khác người → 404), `Cache-Control: private, max-age=86400`.
- Gửi mô hình: ảnh của **câu hiện tại** vào trường `images` của tin user cuối; lịch sử chỉ gửi chữ, tin cũ có ảnh thì
  thêm ghi chú "(kèm N ảnh)". Hỏi lại (regenerate) dùng lại ảnh đã lưu của câu cuối.
- Chế độ PM: vẫn tra số liệu theo phần chữ; câu chỉ có ảnh (không chữ) thì bỏ bước tra số liệu, trả lời như hỏi tự do.
- Tiêu đề tự đặt: theo chữ; chỉ có ảnh thì "Ảnh".
- Không giữ kết nối DB khi đọc/ghi ảnh lâu: ghi ảnh trong `begin_turn` (một kết nối ngắn), đọc ảnh cho regenerate
  cũng vậy; worker giữ ảnh trong bộ nhớ.

## Để người làm tự quyết

Tên hàm/biến, cách vẽ ô ảnh chờ gửi, thứ tự kiểm lỗi; cách đo bộ nhớ card khi triển khai.
