# Thiết kế: Theo dõi & ghi lịch sử thay chân pin / fakra jig

**Ngày:** 2026-12-07
**Trạng thái:** Đã duyệt (2026-12-07) — phạm vi: TOÀN BỘ trạm/line
**Phạm vi:** PMSystem2 (backend + frontend) và Backup_Log2 (WPF client)

---

## 1. Ý định & lý do

Việc thay chân pin / fakra trên jig test hiện ghi nhận **cục bộ trên từng Backup_Log2**
(đếm `Usage` theo vòng linker, cảnh báo popup tại máy, cấu hình tay từng PC) — dữ liệu
rời rạc, dễ lệch, không tập trung, và khi audit hỏi "thay khi nào, jig nào" thì không có
lịch sử tin cậy. Giải pháp: chuyển sang **một nguồn sự thật ở server**, dựa trên số lượt
cắm thật (đã có trong `pcb_results`), ghi lịch sử mỗi lần thay, và dự báo jig sắp đến hạn.

## 2. Goals / Non-goals / Anti-goals

**Phạm vi:** Phủ **toàn bộ trạm/line**. Cấu hình (jig/BOM/model-map) nhập trong Master
Data; trang theo dõi hiển thị mọi trạm đã cấu hình.

**Goals**
- Thao tác "đã thay" ngay trên Backup_Log2, tự ghi về server (channel + jig + loại pin + thời điểm + người thực hiện).
- Trang web: lịch sử thay, danh sách jig **sắp đến hạn (≤10 ngày)** và **quá hạn**.
- Cấu hình trong Master Data: loại pin/fakra + life-time; cấu trúc jig (body/insert) theo trạm; map model→insert; BOM từng jig.
- **Thay thế** chế độ đếm pin cục bộ ở Backup_Log2 bằng chế độ server.

**Non-goals**
- Quản lý tồn kho pin, CMMS đầy đủ.
- Giữ lại cơ chế đếm `Usage` cục bộ cũ (sẽ gỡ).

**Anti-goals**
- Tạo bản ghi trông như checksheet gốc tại thời điểm. Mốc bootstrap đầu năm được đánh dấu rõ `source='estimate'` và bị ghi đè khi có reset thật.

## 3. Ràng buộc

- Backend .NET + EF Core + PostgreSQL, frontend React/Vite, Backup_Log2 WPF .NET 8.
- Mỗi Backup_Log2 = 1 channel, tự resolve `channel_id` qua MAC/IP.
- `pcb_results` ~32M dòng, có timestamp rác (`-infinity`, 2165) → **luôn lọc** `inspect_time >= '2020-01-01' AND < NOW()+1 ngày`.
- **Nhận diện model mỗi lượt test qua `job_file` → `job_file_model_mappings.model_id`** (job_file 100% có dữ liệu; `pcb_results.model_id` KHÔNG đáng tin). Phân loại Main/NAD của trạm qua `station.model_group_id` (BMW Wave Main=5, NAD=14).
- Schema tạo/migrate bằng khối SQL idempotent trong `Program.cs`; không dùng EF Migrations.

## 4. Mô hình vật lý đã chốt

- 1 **channel** chạy **nhiều model**. Trên channel có 2 phần vật lý:
  - **Body jig** (1, dùng chung mọi model): pin/fakra trên body mòn theo **toàn bộ** lượt cắm của channel.
  - **Jig insert** (1..N): mỗi insert do **một tập model** dùng (có thể 1 model, có thể nhiều model chung 1 insert). Pin/fakra trên insert mòn chỉ theo lượt cắm của **đúng các model dùng insert đó**.
- Mỗi món pin/fakra gắn vào **một jig cụ thể** (body hoặc 1 insert).
- Các channel cùng **station** có fixture giống hệt → **cấu hình jig/BOM/model-map khai theo station**; **mòn/đếm/reset theo từng channel** (mỗi channel mòn độc lập).

## 5. Các phương án đã cân nhắc

**PA1 — Server tự tính từ `pcb_results`, client chỉ báo "đã thay" (ĐÃ CHỌN).** Tái dùng dữ liệu sẵn có, một nguồn sự thật, không lệch.

**PA2 — Client tự đếm cục bộ (chế độ HIỆN TẠI, sẽ GỠ).** Lệch giữa các máy, cấu hình tay từng PC, không tập trung.

## 6. Quyết định "how" (đã chốt với người dùng)

- PA1; life-time + cấu hình jig/BOM/model-map trong Master Data.
- Transport client→server: REST.
- Reset theo từng (channel, jig, part). Ngưỡng cảnh báo 10 ngày; tốc độ cắm bình quân 14 ngày.
- Gỡ chế độ đếm cục bộ cũ; **giữ popup cảnh báo tại máy** nhưng lấy từ trạng thái server.
- Migration: **bootstrap mốc ước tính từ đầu 2026** (`source='estimate'`), bị ghi đè khi reset thật. Chạy sau khi đã cấu hình xong jig/BOM/model-map.

## 7. Thiết kế dữ liệu

### 7.1 `pin_parts` — catalog loại món mòn (Master Data)
`id` · `code`(unique: pin_main/fakra/pin_nad…) · `name` · `category`(pin/fakra) · `default_lifetime`(int) · `enabled` · `updated_at`

### 7.2 `station_jigs` — các jig của 1 trạm
`id` · `station_id`(FK) · `name` · `scope`(`body`|`insert`) · `enabled` · `note` · UNIQUE(`station_id`,`name`). Mỗi trạm thường 1 `body` + N `insert`.

### 7.3 `station_jig_models` — insert này gồm model nào
`id` · `station_jig_id`(FK) · `model_id`(FK models) · UNIQUE(`station_jig_id`,`model_id`). Chỉ cần cho jig `insert`; `body` = mọi model (không khai).

### 7.4 `station_jig_bom` — BOM của từng jig
`id` · `station_jig_id`(FK) · `pin_part_id`(FK) · `quantity`(default 1) · `lifetime_override`(int?) · `enabled` · `note` · UNIQUE(`station_jig_id`,`pin_part_id`). `lifetime` hiệu lực = `lifetime_override ?? pin_parts.default_lifetime`.

### 7.5 `pin_reset_events` — lịch sử thay (mốc)
`id` · `channel_id`(FK) · `station_jig_id`(FK) · `pin_part_id`(FK) · `reset_at` · `baseline_count`(bigint) · `operator`(string?) · `source`(`estimate`|`client`|`web`) · `note` · `created_at`. Index (`channel_id`,`station_jig_id`,`pin_part_id`,`reset_at` desc).

Thêm index: `pcb_results(channel_id, inspect_time)`.

## 8. Tính toán phía server

Đơn vị trạng thái = với mỗi `channel`, mỗi `station_jig` của trạm chứa channel, mỗi part trong BOM của jig đó.

- **Tập lượt cắm của món** (từ `pcb_results` của channel, luôn lọc timestamp hợp lệ):
  - part trên **body** → **mọi** lượt cắm của channel.
  - part trên **insert** → chỉ lượt cắm có model ∈ `station_jig_models` của insert, model suy từ `job_file`→`job_file_model_mappings.model_id`. (Lượt có job_file chưa map → không thuộc insert nào; ghi chú: nếu mapping thiếu sẽ đếm thiếu — cần map đủ job_file.)
- `last_reset` = `pin_reset_events` mới nhất của (channel, jig, part). Chưa có → `Unknown`.
- `lifetime` = override ?? default. `used` = |tập lượt cắm từ `last_reset.reset_at`|. `remaining` = lifetime − used.
- `rate` = lượt cắm (cùng tập) 14 ngày gần nhất ÷ 14. `days_to_due` = remaining/rate (rate≤0 → null).
- `state`: `overdue` nếu remaining≤0; `warn` nếu 0<days_to_due≤10; `unknown` nếu chưa reset / rate≤0; còn lại `ok` (dùng `PinMaintenanceMath.Evaluate`).

## 9. Migration / bootstrap

Sau khi đã cấu hình jig/BOM/model-map và life-time: với mỗi (channel, jig, part) **chưa có** event thật, tính từ 2026-01-01 theo tập lượt cắm của món (body = toàn bộ; insert = theo model của insert): đánh số thứ tự theo thời gian, mốc crossing **bội số life-time cuối cùng** ≤ hiện tại cho ra `reset_at` ước tính + `baseline_count`; chèn `pin_reset_events` với `source='estimate'`. Lần reset thật đầu tiên (client/web) ghi đè. Idempotent (bỏ qua nếu đã có event của cặp đó).

## 10. API backend (`/api/pin-maintenance` + `/api/v1/...`)

- `GET /status?lineId&stationId&channelId&state` → danh sách món (channel×jig×part) kèm used/remaining/rate/dueDate/daysToDue/state/lastReset/jigName/scope/line/station/models.
- `POST /reset` body `{ channelId, stationJigId, pinCode, operator?, note?, source }` → validate part∈BOM(jig) và jig∈trạm(channel); tạo event; `baseline_count` = |tập lượt cắm hiện tại của món|; trả trạng thái mới. 400 nếu không hợp lệ.
- `GET /history?lineId&stationId&channelId&pinCode&from&to` → `pin_reset_events` join tên.
- Master Data CRUD: `pin_parts`; `station_jigs` (+ scope); `station_jig_models`; `station_jig_bom`.
- `POST /bootstrap` → chạy bootstrap (mục 9). `POST /seed-jigs` → tạo scaffold body-jig + part cơ bản cho trạm trong phạm vi (mục 11).

## 11. Seed/scaffold cấu hình

Vì cấu trúc body/insert và vị trí fakra là tri thức hiện trường, KHÔNG suy tự động được đầy đủ. Seed tối thiểu: với mỗi station có channel & model_group∈{5,14}, tạo 1 `station_jigs` scope=`body` + 1 dòng BOM part cơ bản (`pin_main` cho trạm Main, `pin_nad` cho trạm NAD). Phần **insert, fakra, model→insert** do người dùng khai trong Master Data. (Các trạm ngoài BMW Wave: khai tay toàn bộ.)

## 12. Frontend (page mới)

Mục sidebar FCT "Bảo Trì Pin Jig" + mục Master Data "Cấu Hình Pin / BOM". Trang có tab:
- **Theo dõi**: lọc Line/Trạm; khối ⛔ Quá hạn + 🟠 Sắp đến hạn ≤10 ngày; bảng mọi món (jig|scope|part|đã dùng|còn|rate|dự báo|state). Có nút reset thủ công (source=web).
- **Lịch sử**: bảng `history`, phân biệt dòng `estimate` vs thật.
- **Cấu hình**: `pin_parts` (life-time); theo trạm: khai `station_jigs` (body/insert), `station_jig_models` cho insert, `station_jig_bom`; nút "Seed scaffold" + "Chạy bootstrap".

```
⛔ QUÁ HẠN (n)        🟠 SẮP ĐẾN HẠN ≤10 NGÀY (n)
[thẻ: Line/Trạm · Jig(scope) · Part · còn lại / quá · dự báo ngày]
──────────────────────────────────────────────
BẢNG TẤT CẢ MÓN   | jig | scope | part | đã dùng | còn | rate/ngày | dự báo | state |
──────────────────────────────────────────────
LỊCH SỬ THAY      | Ngày | Line | Trạm | Jig | Part | Người | Nguồn(est/thật) |
```

## 13. Backup_Log2 — thay thế chế độ cũ

**Gỡ:** đếm cục bộ (`PinCounts.Usage++` trong `LinkerKosanja` dòng ~101/~106), collection `GlobalPins`/`ModelPins`, lưu pin trong `ConfigService`, `PinEditWindow`, Add/Edit/Delete pin + `ByModel` trong `MainViewModel`.

**Thêm/giữ (lấy từ server):**
- Tab "Bảo Trì Pin": `GET /status?channelId=<của máy>` → hiển thị mỗi món (jig+part) 1 dòng trạng thái + nút **"Đã thay"** → `POST /reset` (source=client, operator=user Windows) → reload.
- **Giữ cảnh báo tại máy**: poll `/status` định kỳ; khi món `warn`/`overdue` thì popup cảnh báo ngay tại máy (giữ UX cũ), nhưng dựa trên trạng thái server, không đếm cục bộ.

## 14. Trường hợp biên

- Timestamp rác → luôn lọc.
- job_file chưa map model → lượt đó không vào insert nào (đếm thiếu cho insert) → cần map đủ; hiển thị cảnh báo "có job_file chưa map" ở tab cấu hình.
- Channel/món chưa reset và chưa bootstrap → `unknown`.
- rate=0 → không dự báo, `unknown` (nếu remaining>0), nhưng remaining vẫn hiện.
- Reset part/jig không hợp lệ với channel → 400.

## 15. Phần để lại cho builder

- Tối ưu query đếm per-model (join job_file_model_mappings) — bắt đầu bằng query có index, đo rồi tối ưu nếu cần.
- Lấy `operator` ở Backup_Log2 = user Windows.
- Vị trí/style mục sidebar theo hệ thống hiện có.
