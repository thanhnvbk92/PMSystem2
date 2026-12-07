# Pin/Fakra Maintenance Tracking — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ghi lịch sử thay chân pin/fakra jig (bấm trên Backup_Log2 → về server) và một trang web theo dõi trạng thái mòn, cảnh báo jig sắp đến hạn (≤10 ngày) và quá hạn.

**Architecture:** Server đã có mọi lượt cắm trong `pcb_results` theo `channel_id`. Mỗi lần "thay" chỉ ghi một mốc (`pin_reset_events`, lưu baseline = số lượt cắm tại thời điểm đó). Trạng thái mòn = lượt cắm kể từ mốc; dự báo đến hạn theo tốc độ cắm 14 ngày gần nhất. BOM theo **station** (part nào có trên jig của trạm); mòn/đếm/reset theo **channel** (jig). Client POST REST; frontend là trang React mới; cấu hình pin/fakra + BOM trong Master Data.

**Tech Stack:** .NET 8 + EF Core + PostgreSQL (backend); React/Vite + axios (frontend); WPF .NET 8 + Newtonsoft (Backup_Log2 client).

**Spec:** `docs/superpowers/specs/2026-12-07-pin-maintenance-tracking-design.md`

## Global Constraints

- Backend API base: controllers expose BOTH `[Route("api/v1/...")]` và `[Route("api/...")]` (client dùng cả hai tiền tố). Frontend axios base = `http://<host>:5000/api/v1`.
- Schema tạo/migrate bằng khối `ExecuteSqlRawAsync` idempotent trong `backend/Program.cs` (CREATE TABLE IF NOT EXISTS / ALTER ... IF NOT EXISTS), mỗi nhóm trong `try` riêng. KHÔNG dùng EF Migrations (project không có thư mục Migrations).
- Phân loại Main/NAD qua `station.model_group_id` (BMW Wave Main=5, BMW Wave NAD=14), KHÔNG dùng `pcb_results.model_id` (không đáng tin).
- Mọi truy vấn trên `pcb_results` phải lọc `inspect_time` hợp lệ: `>= '2020-01-01' AND inspect_time < NOW() + INTERVAL '1 day'` (có timestamp rác `-infinity`/năm 2165).
- Cột DB đặt snake_case qua `[Column(...)]`; entity theo pattern `backend/Models/MasterData.cs`.
- Backup_Log2 nằm ở repo lồng riêng `D:\1. Project\PMSystem2\Backup_Log2` (KHÔNG trong worktree); sửa & commit ở repo đó, nhánh riêng.
- Ngôn ngữ UI: tiếng Việt.
- Ngưỡng cảnh báo mặc định: 10 ngày. Cửa sổ tính tốc độ: 14 ngày.

## Review Focus

- **Jig chưa từng reset (no event):** `GetStatusAsync` phải trả `state=Unknown`, `remaining=null`, không crash chia 0 — test ở Task 2 & 4.
- **Tốc độ cắm = 0 (jig đã dừng chạy):** `daysToDue=null`, `state=Unknown` nếu còn remaining>0; không Infinity/NaN — test ở Task 2.
- **remaining ≤ 0:** luôn `state=Overdue` kể cả khi rate=0 — test ở Task 2.
- **Reset part không thuộc BOM của trạm chứa channel:** `POST /reset` trả 400, không tạo event — test/verify ở Task 4.
- **Timestamp rác trong pcb_results:** đếm `used`/`rate` phải loại `-infinity`/2165 — verify ở Task 4 (endpoint trả số hữu hạn).

---

## Task 1: DB schema + EF entities + seed

**Files:**
- Create: `backend/Models/PinMaintenance.cs`
- Modify: `backend/Data/AppDbContext.cs` (thêm DbSet + OnModelCreating)
- Modify: `backend/Program.cs` (thêm khối SQL idempotent + gọi seed sau master data seed)
- Modify: `infrastructure/postgres/init-db.sql` (thêm 3 bảng cho DB tạo mới)

**Interfaces:**
- Produces: entities `PinPart`, `StationBomItem`, `PinResetEvent`; DbSet `PinParts`, `StationBomItems`, `PinResetEvents`.

- [ ] **Step 1: Tạo `backend/Models/PinMaintenance.cs`** — 3 entity + DTO/record, theo pattern `MasterData.cs`:
  - `PinPart` [Table("pin_parts")]: `Id`, `Code`(unique), `Name`, `Category`, `DefaultLifetime`, `Enabled`, `UpdatedAt`.
  - `StationBomItem` [Table("station_bom_items")]: `Id`(long), `StationId`, `PinPartId`, `Quantity`(default 1), `LifetimeOverride`(int?), `Enabled`, `Note`, nav `Station`, `PinPart`.
  - `PinResetEvent` [Table("pin_reset_events")]: `Id`(long), `ChannelId`, `PinPartId`, `ResetAt`, `BaselineCount`(long), `Operator`(string?), `Source`, `Note`(string?), `CreatedAt`, nav `Channel`, `PinPart`.
  - records: `PinPartDto`, `StationBomItemDto`, `PinWearStatusDto`, `PinResetEventDto`, `ResetPinRequest`, `UpsertStationBomItemRequest`, `UpdatePinPartRequest` (chữ ký chính xác ở Task 2/4/5 Interfaces).

- [ ] **Step 2: Đăng ký trong `AppDbContext.cs`** — 3 DbSet; trong `OnModelCreating`: FK `StationBomItem→Station/PinPart`, `PinResetEvent→Channel/PinPart`; unique index `station_bom_items(station_id, pin_part_id)`; unique `pin_parts(code)`; index `pin_reset_events(channel_id, pin_part_id, reset_at desc)`.

- [ ] **Step 3: Thêm khối SQL khởi động trong `Program.cs`** (sau khối PC monitoring, `try` riêng): CREATE TABLE IF NOT EXISTS cho `pin_parts`, `station_bom_items`, `pin_reset_events` (khớp cột entity); `CREATE INDEX IF NOT EXISTS IX_pcb_results_channel_inspect ON pcb_results(channel_id, inspect_time);`. Dùng SQL không có dấu `{}`.

- [ ] **Step 4: Seed** — trong `IMasterDataService.SeedDefaultDataIfEmptyAsync` hoặc gọi riêng sau nó ở `Program.cs`: nếu `pin_parts` rỗng → insert 3 dòng (`pin_main`/pin/20000, `fakra`/fakra/70000, `pin_nad`/pin/100000). Seed BOM gọi `PinMaintenanceService.SeedBomByRuleAsync()` (Task 3) — idempotent.

- [ ] **Step 5: Build backend** — Run: `dotnet build backend` · Expected: Build succeeded.

- [ ] **Step 6: Verify schema + seed** — chạy backend một lần, rồi:
  Run: `psql -h localhost -p 5432 -U postgres -d pmsystem2 -c "SELECT code,default_lifetime FROM pin_parts ORDER BY id;"`
  Expected: 3 dòng pin_main=20000, fakra=70000, pin_nad=100000.

- [ ] **Step 7: Commit** — `git add backend/Models/PinMaintenance.cs backend/Data/AppDbContext.cs backend/Program.cs infrastructure/postgres/init-db.sql && git commit -m "feat(pin): schema + entities + seed cho bảo trì pin/fakra"`

---

## Task 2: Pure logic — tính trạng thái mòn (TDD)

**Files:**
- Create: `backend/Services/PinMaintenanceMath.cs`
- Create: `tests/PinMaintenanceChecks/PinMaintenanceChecks.csproj` (console, net8.0, ProjectReference tới backend)
- Create: `tests/PinMaintenanceChecks/Program.cs`

**Interfaces:**
- Produces: `enum PinState { Ok, Warn, Overdue, Unknown }`; `record PinStatusResult(long? Remaining, double? DaysToDue, PinState State)`; `static PinStatusResult PinMaintenanceMath.Evaluate(long lifetime, long? used, double? ratePerDay, int warnDays)`.

- [ ] **Step 1: Viết test thất bại** `tests/PinMaintenanceChecks/Program.cs` — assert và `Environment.Exit(1)` nếu sai:
```csharp
// used=null -> Unknown, Remaining null, DaysToDue null
Assert(Evaluate(20000, null, 500, 10) is { State: PinState.Unknown, Remaining: null, DaysToDue: null });
// remaining>0, rate>0, còn xa -> Ok
Assert(Evaluate(20000, 5000, 500, 10) is { State: PinState.Ok, Remaining: 15000 });      // 30 ngày
// remaining>0, rate>0, <=10 ngày -> Warn
Assert(Evaluate(20000, 16000, 500, 10) is { State: PinState.Warn, Remaining: 4000 });     // 8 ngày
// remaining<=0 -> Overdue (kể cả rate=0)
Assert(Evaluate(20000, 21000, 0, 10) is { State: PinState.Overdue, Remaining: -1000 });
// remaining>0 nhưng rate=0/null -> Unknown, DaysToDue null (không chia 0)
Assert(Evaluate(20000, 5000, 0, 10) is { State: PinState.Unknown, DaysToDue: null });
Assert(Evaluate(20000, 5000, null, 10) is { State: PinState.Unknown, DaysToDue: null });
```

- [ ] **Step 2: Chạy test, xác nhận FAIL** — Run: `dotnet run --project tests/PinMaintenanceChecks` · Expected: FAIL (chưa có `PinMaintenanceMath`).

- [ ] **Step 3: Cài đặt `PinMaintenanceMath.Evaluate`** — logic: used null→Unknown; remaining=lifetime-used; remaining≤0→Overdue; rate null/≤0→Unknown(DaysToDue null); còn lại DaysToDue=remaining/rate, Warn nếu ≤warnDays else Ok.

- [ ] **Step 4: Chạy test, xác nhận PASS** — Run: `dotnet run --project tests/PinMaintenanceChecks` · Expected: tất cả PASS, exit 0.

- [ ] **Step 5: Commit** — `git add backend/Services/PinMaintenanceMath.cs tests/PinMaintenanceChecks && git commit -m "feat(pin): logic tính trạng thái mòn + test"`

---

## Task 3: Service — status, reset, history, BOM, seed

**Files:**
- Create: `backend/Services/PinMaintenanceService.cs` (interface `IPinMaintenanceService` + impl)
- Modify: `backend/Program.cs` (DI: `AddScoped<IPinMaintenanceService, PinMaintenanceService>()`)

**Interfaces:**
- Consumes: `AppDbContext`, `PinMaintenanceMath.Evaluate`.
- Produces:
  - `Task<List<PinWearStatusDto>> GetStatusAsync(int? lineId, int? stationId, int? channelId, string? state)`
  - `Task<PinWearStatusDto> ResetAsync(ResetPinRequest req)` — ném `InvalidOperationException` nếu part không thuộc BOM của trạm chứa channel.
  - `Task<List<PinResetEventDto>> GetHistoryAsync(int? lineId, int? stationId, int? channelId, string? pinCode, DateTime? from, DateTime? to)`
  - `Task<List<PinPartDto>> GetPartsAsync()` · `Task<PinPartDto> UpdatePartAsync(int id, UpdatePinPartRequest req)`
  - `Task<List<StationBomItemDto>> GetStationBomAsync(int stationId)` · `Task<StationBomItemDto> UpsertBomItemAsync(UpsertStationBomItemRequest req)` · `Task DeleteBomItemAsync(long id)`
  - `Task SeedBomByRuleAsync()` — idempotent: với mỗi station có channel & model_group∈{5,14}: trạm → `pin_main`; trạm Main ở {RF4G,RF5G,CV2X,GPS_Audio} → thêm `fakra`; trạm NAD → `pin_nad`. Bỏ qua cặp đã tồn tại.

- [ ] **Step 1: Cài đặt helpers đếm lượt cắm** — `GetCountSinceAsync(channelId, DateTime? since)` và `GetRatePerDayAsync(channelId)` (count 14 ngày / 14) trên `pcb_results`, luôn kèm bộ lọc timestamp hợp lệ (Global Constraints). `used` = count since `lastReset.ResetAt`.

- [ ] **Step 2: Cài đặt `GetStatusAsync`** — build danh sách (channel × part trong BOM của station chứa channel); với mỗi cặp: lifetime = `LifetimeOverride ?? DefaultLifetime`, `lastReset` mới nhất, `used`=count-since(hoặc null nếu chưa reset), `rate`, rồi `PinMaintenanceMath.Evaluate`; join tên jig/line/station + models (từ `models` theo model_group của station). Lọc theo `lineId/stationId/channelId/state` nếu có.

- [ ] **Step 3: Cài đặt `ResetAsync`** — validate part∈BOM(station của channel); `baseline_count` = count-since(null) = tổng lượt cắm hợp lệ của channel hiện tại; insert `pin_reset_events`; trả trạng thái mới của cặp đó (gọi lại logic status cho 1 cặp).

- [ ] **Step 4: Cài đặt `GetHistoryAsync`, parts CRUD, BOM CRUD, `SeedBomByRuleAsync`** theo chữ ký Interfaces.

- [ ] **Step 5: DI trong `Program.cs`**.

- [ ] **Step 6: Build** — Run: `dotnet build backend` · Expected: succeeded.

- [ ] **Step 7: Commit** — `git add backend/Services/PinMaintenanceService.cs backend/Program.cs && git commit -m "feat(pin): service status/reset/history/BOM + seed theo rule"`

---

## Task 4: Controller — REST endpoints

**Files:**
- Create: `backend/Controllers/PinMaintenanceController.cs`

**Interfaces:**
- Consumes: `IPinMaintenanceService`.
- Produces (routes `api/v1/pin-maintenance` + `api/pin-maintenance`):
  - `GET /status?lineId&stationId&channelId&state` → `List<PinWearStatusDto>`
  - `POST /reset` body `ResetPinRequest{ ChannelId, PinCode, Operator?, Note?, Source? }` → `PinWearStatusDto`; 400 nếu part∉BOM.
  - `GET /history?lineId&stationId&channelId&pinCode&from&to` → `List<PinResetEventDto>`
  - `GET /parts` · `PUT /parts/{id}` (`UpdatePinPartRequest{ Name, DefaultLifetime, Enabled }`)
  - `GET /stations/{stationId}/bom` · `POST /bom` (`UpsertStationBomItemRequest{ Id?, StationId, PinPartId, Quantity, LifetimeOverride?, Enabled, Note? }`) · `DELETE /bom/{id}`
  - `POST /seed` → chạy `SeedBomByRuleAsync`.

- [ ] **Step 1: Cài đặt controller** — theo pattern `MasterDataController` (2 Route attribute, `[ApiController]`), map 1-1 sang service; `ResetAsync` bắt `InvalidOperationException` → `BadRequest`.

- [ ] **Step 2: Build** — Run: `dotnet build backend` · Expected: succeeded.

- [ ] **Step 3: Verify endpoint thật** (backend đang chạy, DB thật):
  Run: `curl -s "http://localhost:5000/api/v1/pin-maintenance/status?stationId=21" | head -c 800`
  Expected: JSON mảng các món (RF4G Line 3-2) có `pinPartCode` gồm `pin_main` và `fakra`, `used`/`remaining` là số hữu hạn, `state` ∈ ok/warn/overdue/unknown.

- [ ] **Step 4: Verify reset + chặn part lạ:**
  Run: `curl -s -X POST http://localhost:5000/api/v1/pin-maintenance/reset -H "Content-Type: application/json" -d '{"channelId":202,"pinCode":"pin_main","source":"web"}'`
  Expected: 200 + trạng thái mới (remaining≈lifetime, state ok/unknown). Lặp với `"pinCode":"pin_nad"` trên channel main → Expected: HTTP 400.

- [ ] **Step 5: Commit** — `git add backend/Controllers/PinMaintenanceController.cs && git commit -m "feat(pin): REST endpoints bảo trì pin"`

---

## Task 5: Frontend — API client + trang theo dõi + cấu hình

**Files:**
- Modify: `frontend/src/services/api.js` (thêm `PinMaintenanceApi`)
- Modify: `frontend/src/modules.js` (thêm item nav)
- Modify: `frontend/src/App.jsx` (render page theo tab mới)
- Create: `frontend/src/components/PinMaintenance.jsx`

**Interfaces:**
- Consumes: endpoints Task 4.
- Produces: `PinMaintenanceApi.{ getStatus, reset, getHistory, getParts, updatePart, getStationBom, upsertBomItem, deleteBomItem }`; component `<PinMaintenance initialTab lines stations channels onRefresh />`.

- [ ] **Step 1: `PinMaintenanceApi` trong `api.js`** — các hàm gọi đúng path `/pin-maintenance/...` (axios base đã có `/api/v1`).

- [ ] **Step 2: Nav** — `modules.js`: trong module `fct` group "Vận hành" thêm `{ id: 'pin-maintenance', label: 'Bảo Trì Pin Jig', icon: <chọn lucide>, color, activeBg }`; trong module `master` thêm group "Bảo trì" item `{ id: 'pin-maintenance-config', label: 'Cấu Hình Pin / BOM', ... }`.

- [ ] **Step 3: `App.jsx`** — import `PinMaintenance`; render khi `activeTab==='pin-maintenance'` (initialTab="monitor") và `activeTab==='pin-maintenance-config'` (initialTab="config"), truyền `lines, stations, channels`.

- [ ] **Step 4: `PinMaintenance.jsx`** — tabs nội bộ:
  - **Theo dõi**: bộ lọc Line/Trạm; khối "⛔ Quá hạn" + "🟠 Sắp đến hạn ≤10 ngày" (thẻ từ status state overdue/warn); bảng tất cả món (jig|trạm|món|đã dùng|còn|rate|dự báo ngày|state). Màu theo state.
  - **Lịch sử**: bảng `getHistory` lọc Line/Trạm/khoảng ngày.
  - **Cấu hình**: bảng `getParts` (sửa life-time) + chọn trạm → `getStationBom` thêm/bớt part, quantity, lifetime_override. Nút "Seed BOM theo rule".
  - (reset chủ yếu từ client; có thể thêm nút reset thủ công ở bảng theo dõi, `source:"web"`.)

- [ ] **Step 5: Build frontend** — Run: `cd frontend && npm run build` · Expected: build thành công, không lỗi import.

- [ ] **Step 6: Verify UI** — chạy frontend (prod theo `deploy-frontend.ps1`), mở trang, xác nhận khối cảnh báo + bảng hiển thị dữ liệu thật từ `/status`, tab Cấu hình sửa được life-time.

- [ ] **Step 7: Commit** — `git add frontend/src && git commit -m "feat(pin): trang theo dõi bảo trì pin + cấu hình BOM"`

---

## Task 6: Backup_Log2 client — nút reset (repo lồng riêng)

**Files (repo `D:\1. Project\PMSystem2\Backup_Log2`, nhánh riêng):**
- Modify: `Backup_Log2/Core/Interfaces/ILogApiService.cs`
- Modify: `Backup_Log2/Services/Business/LogApiService.cs`
- Create: `Backup_Log2/Models/Api/PinMaintenanceModels.cs`
- Create: `Backup_Log2/Views/UserControls/PinMaintenanceUC.xaml` (+ .cs)
- Create: `Backup_Log2/ViewModels/PinMaintenanceViewModel.cs`
- Modify: `Backup_Log2/ViewModels/MainViewModel.cs` (đăng ký tab/UC theo pattern LinkerKosanja)

**Interfaces:**
- Consumes: `_machineProvider.Machine.LogApiChannelId`, `BaseUrl`, endpoints Task 4.
- Produces: `Task<PinMaintenanceStatusResponse?> ILogApiService.GetPinStatusAsync()`; `Task<bool> ResetPinAsync(string pinCode, string? operatorName, string? note)`.

- [ ] **Step 1: Models** — `PinWearStatus{ pinPartCode, pinPartName, lifetime, used, remaining, state, daysToDue }`, `PinMaintenanceStatusResponse` = `List<PinWearStatus>`.

- [ ] **Step 2: `LogApiService`** — `GetPinStatusAsync`: GET `{BaseUrl}/api/v1/pin-maintenance/status?channelId={LogApiChannelId}`. `ResetPinAsync`: POST `{BaseUrl}/api/v1/pin-maintenance/reset` body `{ channelId=LogApiChannelId, pinCode, operator=operatorName ?? Environment.UserName, note, source="client" }`. Theo pattern Newtonsoft + HttpClient sẵn có; disable nút khi `LogApiChannelId<=0`.

- [ ] **Step 3: ViewModel + UC** — `PinMaintenanceViewModel`: load status cho channel của máy → hiển thị mỗi món 1 dòng (tên, đã dùng/còn, state) + nút "Đã thay"; bấm → xác nhận → `ResetPinAsync` → toast + reload. UC render danh sách nút theo món trả về (không hard-code loại).

- [ ] **Step 4: Gắn tab** trong `MainViewModel` theo pattern UC hiện có (vd LinkerKosanja), nhãn "Bảo Trì Pin".

- [ ] **Step 5: Build client** — Run: `dotnet build "Backup_Log2/Backup_Log2.csproj"` (net8.0-windows) · Expected: succeeded.

- [ ] **Step 6: Verify thủ công** — chạy client trỏ về server, mở tab "Bảo Trì Pin": thấy các món của jig máy đó; bấm "Đã thay pin main" → server tạo event → trang web (Task 5) hiện 1 dòng lịch sử mới + món đó reset còn ≈ full.

- [ ] **Step 7: Commit (repo Backup_Log2)** — `git -C "D:/1. Project/PMSystem2/Backup_Log2" add -A && git -C ... commit -m "feat(pin): tab bảo trì pin gửi reset về server"`

---

## Thứ tự & phụ thuộc

Task 1 → 2 → 3 → 4 (backend, tuần tự). Task 5 (frontend) và Task 6 (client) đều phụ thuộc Task 4; có thể làm song song sau đó. Mỗi task kết thúc bằng deliverable chạy/verify được.
