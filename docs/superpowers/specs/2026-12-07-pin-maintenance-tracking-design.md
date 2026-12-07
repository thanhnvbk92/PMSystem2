# Thiết kế: Theo dõi & ghi lịch sử thay chân pin / fakra jig

**Ngày:** 2026-12-07
**Trạng thái:** Đã duyệt (2026-12-07) — phạm vi: TOÀN BỘ trạm/line
**Phạm vi:** PMSystem2 (backend + frontend) và Backup_Log2 (WPF client)

---

## 1. Ý định & lý do

Hiện việc thay chân pin / fakra trên jig test **không được ghi lịch sử**. Khi
audit hỏi "thay khi nào, jig nào", không có dữ liệu — dẫn tới nguy cơ phải dựng
hồ sơ đối phó. Giải pháp gốc: **ghi nhận tự động mỗi lần thay thật**, và **dự báo
jig sắp đến hạn** để chủ động thay trước khi hỏng.

Vì pin mòn theo **số lần cắm** (life-time), mà hệ thống đã có sẵn toàn bộ lượt
test theo từng jig trong `pcb_results`, ta tận dụng dữ liệu đó: thao tác "thay"
chỉ cần đánh một mốc, phần còn lại server tự tính.

## 2. Goals / Non-goals / Anti-goals

**Phạm vi:** Phủ **toàn bộ trạm/line** (mọi model group). Seed tự động BOM cho các trạm
BMW Wave Main/NAD (có rule rõ ràng); các trạm khác để BOM trống, cấu hình trong Master
Data khi cần. Trang theo dõi hiển thị mọi trạm đã có BOM.

**Goals**
- Thao tác "đã thay" ngay trên Backup_Log2, tự ghi về server (channel + loại pin + thời điểm + người thực hiện).
- Trang web theo dõi: lịch sử thay, danh sách jig **sắp đến hạn (≤10 ngày)** và **quá hạn**.
- Life-time của từng loại (pin main / fakra / pin NAD) cấu hình được trong Master Data.

**Non-goals**
- Backfill / tái dựng lịch sử quá khứ (bản ước tính theo sản lượng đã có riêng ở `Reports/LichSu_ThayPin_2026.xlsx`). Hệ thống này chỉ ghi **từ thời điểm triển khai trở đi**.
- Quản lý tồn kho pin, lịch bảo trì tổng thể (CMMS đầy đủ).
- Đếm từng chân pin riêng lẻ trên một jig; đơn vị là 1 "món mòn" (pin main / fakra / pin NAD) trên 1 jig.

**Anti-goals**
- Tạo bản ghi trông như checksheet gốc tại thời điểm trong khi thực chất là ước tính. Mọi dòng ở hệ thống này là **sự kiện thật do người bấm tại hiện trường**.

## 3. Ràng buộc

- Backend .NET + EF Core + PostgreSQL (`pmsystem2`), frontend React/Vite, Backup_Log2 WPF (.NET 8).
- Mỗi Backup_Log2 = đúng 1 channel, đã tự resolve `channel_id` qua MAC/IP (`CommandSignalRClientService` / `LogApiService.ResolveChannelAsync`).
- `pcb_results` ~32 triệu dòng, có timestamp rác (`-infinity`, năm 2165...) → **phải lọc** `inspect_time` về khoảng hợp lệ.
- `pcb_results.model_id` không đáng tin → phân loại Main/NAD qua `station.model_group_id` (BMW Wave Main=5, BMW Wave NAD=14), không qua model_id.

## 4. Mô hình vật lý đã chốt

- **Đơn vị mòn = (1 channel/jig vật lý, 1 loại pin).** 1 channel có 1 body dùng chung **chỉ cho channel đó**; mọi model chạy trên jig đều làm mòn cùng body ⇒ đếm theo `channel_id`, không chia model.
- Một jig có thể có nhiều món mòn vòng đời khác nhau:
  - Jig **Main** mọi trạm → **pin main** (mặc định 20.000 lượt).
  - Jig **Main** ở trạm **RF4G / RF5G / CV2X / GPS_Audio** → thêm **fakra** (mặc định 70.000).
  - Jig **NAD** → **pin NAD** (mặc định 100.000). (NAD không có fakra.)
- **Reset theo từng món**: thay pin main không ảnh hưởng mốc của fakra và ngược lại.
- Mỗi **station** có một **BOM (bill of materials)**: danh sách các món mòn mà một jig ở trạm đó có — loại pin/fakra nào, số lượng, life-time. Mọi jig (channel) thuộc trạm **dùng chung BOM của trạm** (các jig cùng trạm là fixture giống nhau). Món nào có trong BOM trạm thì mới theo dõi & reset cho các jig của trạm đó. BOM là **cấu hình**, không suy cứng theo rule (rule chỉ dùng để seed ban đầu).
- Lưu ý: BOM theo trạm, nhưng **mòn / đếm / reset vẫn theo từng jig** — mỗi jig mòn độc lập; "món mòn của 1 jig" = (jig đó) × (mỗi part trong BOM của trạm nó).
- Cần **mapping model↔jig** để hiển thị 1 jig phục vụ những model nào (ICON25 + ICON25SF + Wave High chạy chung jig). Mapping phục vụ hiển thị/đối soát, không ảnh hưởng cách đếm (đếm theo channel đã gộp mọi model).

## 5. Các phương án đã cân nhắc

**PA1 — Server tự tính, client chỉ báo "đã thay" (ĐÃ CHỌN).**
Bảng `pin_reset_events` lưu mốc reset; "đã dùng" = số lượt cắm của channel kể từ mốc
(server đọc `pcb_results`); dự báo đến hạn theo tốc độ cắm gần đây. Backup_Log2 chỉ
POST sự kiện reset.
*Ưu:* tái dùng pipeline sẵn có, client nhẹ, chính xác, không lệch dữ liệu.
*Nhược:* phụ thuộc `pcb_results` đầy đủ & kịp thời (chấp nhận được — đó là nguồn thật).

**PA2 — Client tự đếm số lần cắm, tự quản lý, đồng bộ lên server (LOẠI).**
*Nhược:* trùng dữ liệu server đã có; dễ lệch/mất khi client restart hoặc PC đổi
channel; phức tạp hơn nhiều mà không thêm giá trị.

## 6. Quyết định "how" (đã chốt với người dùng)

- **PA1.** Life-time cấu hình trong **Master Data** (không hard-code).
- **Transport:** REST endpoint client→server (không dùng CommandHub — hub đó để server đẩy lệnh xuống client).
- Reset **theo từng món** (pin main / fakra / pin NAD độc lập).
- Ngưỡng cảnh báo sớm: **≤10 ngày**.

## 7. Thiết kế dữ liệu

### 7.1 Bảng `pin_parts` — catalog loại món mòn (Master Data)
| cột | kiểu | ghi chú |
|---|---|---|
| id | serial PK | |
| code | varchar | `pin_main` / `fakra` / `pin_nad` (duy nhất); thêm loại khác được |
| name | varchar | tên hiển thị tiếng Việt |
| category | varchar | `pin` / `fakra` |
| default_lifetime | int | mốc lượt cắm mặc định (20000/70000/100000) |
| enabled | bool | |
| updated_at | timestamptz | |

### 7.2 Bảng `station_bom_items` — BOM của từng station
| cột | kiểu | ghi chú |
|---|---|---|
| id | bigserial PK | |
| station_id | int FK stations | |
| pin_part_id | int FK pin_parts | món mòn trong BOM của trạm |
| quantity | int default 1 | số lượng trên jig (thông tin; 1 dòng BOM = 1 "món" để reset) |
| lifetime_override | int null | nếu set, dùng thay cho `default_lifetime` của part |
| enabled | bool | |
| note | text null | |
| UNIQUE | (station_id, pin_part_id) | |

Món mòn của 1 jig = với mỗi `channel` thuộc `station`, lấy từng dòng BOM của trạm đó
(cùng một channel chịu mọi part trong BOM).

**Seeding ban đầu (khi migrate):** tự sinh BOM cho các **station** trong phạm vi theo rule
mục 4 (trạm Main → `pin_main`; trạm Main là RF4G/RF5G/CV2X/GPS_Audio → thêm `fakra`;
trạm NAD → `pin_nad`). Sau đó người dùng sửa/thêm/bớt trong Master Data. `lifetime` hiệu
lực = `lifetime_override` nếu có, ngược lại `pin_parts.default_lifetime`.

### 7.3 Bảng `pin_reset_events`
| cột | kiểu | ghi chú |
|---|---|---|
| id | bigserial PK | |
| channel_id | int FK channels | jig vật lý được thay |
| pin_part_id | int FK pin_parts | món được thay (phải nằm trong BOM của trạm chứa channel) |
| reset_at | timestamptz | thời điểm thay (mặc định NOW) |
| baseline_count | bigint | số lượt cắm cộng dồn của channel tại thời điểm reset (server tính, lưu để tra cứu) |
| operator | varchar null | người thực hiện (từ client/thủ công) |
| source | varchar | `client` / `web` |
| note | text null | |
| created_at | timestamptz | |

Index đề xuất thêm: `pcb_results(channel_id, inspect_time)` để đếm "lượt cắm từ `reset_at`" nhanh.

## 8. Tính toán phía server

Cho mỗi (channel thuộc trạm, part trong BOM của trạm):
- `lifetime` = `lifetime_override` của dòng BOM nếu có, ngược lại `pin_parts.default_lifetime`.
- `last_reset` = `pin_reset_events` mới nhất của (channel, part) đó. Nếu **chưa có** → trạng thái `chưa thiết lập` (chờ lần reset đầu lập mốc); không dự báo.
- `used` = `count(*)` của `pcb_results` với `channel_id` = jig và `inspect_time > last_reset.reset_at` (lọc timestamp hợp lệ).
- `remaining` = `lifetime − used`.
- `rate` = lượt cắm bình quân/ngày trong **14 ngày gần nhất** của channel đó.
- `days_to_due` = `remaining / rate` (rate=0 → `null`, hiển thị "chưa đủ dữ liệu").
- `due_date` = hôm nay + `days_to_due`.
- `state`: `overdue` nếu `remaining ≤ 0`; `warn` nếu `0 < days_to_due ≤ 10`; `ok` còn lại; `unknown` nếu thiếu dữ liệu/chưa thiết lập.

## 9. API backend (`/api/pin-maintenance`)

- `POST /reset` — body `{ channelId, pinCode, operator?, note?, source }` → kiểm tra part thuộc BOM của trạm chứa channel, tạo event, tự tính `baseline_count`. Trả về trạng thái mới của món.
- `GET /status` — query lọc `lineId/stationId/channelId/state` → danh sách các món mòn (channel × part trong BOM trạm) kèm used/remaining/rate/dueDate/daysToDue/state/lastReset/jig/line/station/models. Dùng cho page và cho client (lấy đúng các món của 1 jig).
- `GET /history` — query lọc (line/station/channel/pinCode/khoảng ngày) → danh sách `pin_reset_events` đã join tên jig/line/station.
- Master Data CRUD cho `pin_parts` (catalog: list/update lifetime).
- Master Data CRUD cho `station_bom_items` (BOM theo trạm: thêm/bớt part, quantity, lifetime_override).

## 10. Frontend (page mới)

Thêm mục sidebar trong module giám sát (vd **"Bảo trì Pin Jig"**). Bố cục trên→dưới:

```
┌───────────────────────────────────────────────────────────────┐
│  BẢO TRÌ PIN JIG                              [Line ▼][Trạm ▼] │
├───────────────────────────────────────────────────────────────┤
│  ⛔ QUÁ HẠN (n)        🟠 SẮP ĐẾN HẠN ≤10 NGÀY (n)             │
│  ┌─────────────────┐   ┌─────────────────┐                     │
│  │Line 3-2 RF5G     │   │Line 6-2 FID      │  (thẻ: jig, món,  │
│  │K2 Jig 3 · pin main│  │Jig 4 · pin NAD   │   còn lại, dự báo  │
│  │quá 4.200 lượt    │   │còn ~6 ngày       │   ngày đến hạn)    │
│  └─────────────────┘   └─────────────────┘                     │
├───────────────────────────────────────────────────────────────┤
│  TRẠNG THÁI TẤT CẢ JIG   (bảng: jig|món|đã dùng|còn|rate|dự báo)│
├───────────────────────────────────────────────────────────────┤
│  LỊCH SỬ THAY  (bảng lọc: Ngày|Line|Trạm|Jig|Món|Người|Nguồn)  │
└───────────────────────────────────────────────────────────────┘
```

- Khối trên cùng = "cái đáy"/cảnh báo: quá hạn + sắp đến hạn ≤10 ngày.
- Master Data: (1) catalog `pin_parts` (sửa life-time mặc định); (2) **BOM theo trạm** — chọn trạm, xem/sửa danh sách part (pin/fakra), quantity, lifetime_override.

## 11. Backup_Log2 (client)

- Thêm UI nhỏ "Bảo trì Pin" cho **channel của chính instance** (đã biết `LogApiChannelId`).
- Gọi `GET /status?channelId=<của mình>` để lấy đúng các món theo BOM của trạm + trạng thái → render **một nút cho mỗi món** trả về (không hard-code loại). Ví dụ trạm RF main trả về pin_main + fakra → hiện **[Thay pin main]** **[Thay fakra]**; trạm NAD trả về pin_nad → **[Thay pin NAD]**.
- Bấm → xác nhận ("Xác nhận đã thay <món> cho jig này?") → `POST /reset` với `operator` lấy từ user hiện tại/cấu hình, `source=client`. Hiện toast kết quả + mốc mới.
- Nếu offline/chưa resolve được channel → nút disabled, báo lý do.

## 12. Trường hợp biên

- Timestamp rác trong `pcb_results` → luôn lọc `inspect_time` trong khoảng hợp lệ (vd `>= '2020-01-01' AND < NOW() + 1 ngày`).
- Channel chưa có event reset → `chưa thiết lập`; lần reset đầu lập mốc baseline.
- `rate = 0` (jig vừa dừng chạy) → không dự báo, state `unknown`, vẫn hiển thị used/remaining.
- Re-test tính là 1 lượt cắm (đồng ý) — đếm theo số bản ghi `pcb_results`.
- Món không áp dụng cho jig (vd fakra ở Power) → không tạo, không hiển thị.

## 13. Phần để lại cho người làm (builder)

- Cách tối ưu đếm `used` (query có index vs. bảng counter duy trì) — chọn theo đo thực tế; bắt đầu bằng query + index `(channel_id, inspect_time)`.
- Vị trí chính xác mục sidebar và style theo hệ thống hiện có.
- Cách lấy `operator` ở Backup_Log2 (user Windows / cấu hình app).
- Seed `pin_parts` 3 dòng mặc định (pin_main 20000 / fakra 70000 / pin_nad 100000) + seed `station_bom_items` theo rule mục 4 khi migrate.
