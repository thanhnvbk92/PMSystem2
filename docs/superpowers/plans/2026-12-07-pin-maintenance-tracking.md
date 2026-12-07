# Pin/Fakra Maintenance Tracking — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ghi lịch sử thay chân pin/fakra jig (bấm trên Backup_Log2 → server), trang web theo dõi + cảnh báo jig sắp đến hạn (≤10 ngày)/quá hạn, và thay thế chế độ đếm pin cục bộ cũ của Backup_Log2.

**Architecture:** Server đã có mọi lượt cắm trong `pcb_results` (per `channel_id`). Mỗi lần thay ghi 1 mốc (`pin_reset_events`, lưu baseline). Cấu hình theo station: mỗi station có nhiều **jig** (`body` dùng chung mọi model, `insert` theo tập model), mỗi jig có BOM part (pin/fakra) + life-time. Mòn/đếm/reset theo **channel**: part trên body đếm mọi lượt cắm; part trên insert đếm lượt cắm của đúng model của insert (model suy từ `job_file`→`job_file_model_mappings`). Dự báo theo tốc độ 14 ngày, cảnh báo ≤10 ngày. Migration: bootstrap mốc `source='estimate'` từ đầu 2026.

**Tech Stack:** .NET 8 + EF Core + PostgreSQL; React/Vite + axios; WPF .NET 8 + Newtonsoft.

**Spec:** `docs/superpowers/specs/2026-12-07-pin-maintenance-tracking-design.md`

## Global Constraints

- API base kép: `[Route("api/v1/...")]` + `[Route("api/...")]`; frontend axios base `http://<host>:5000/api/v1`.
- Schema qua khối `ExecuteSqlRawAsync` idempotent trong `backend/Program.cs` (mỗi nhóm `try` riêng, SQL không chứa `{}`); KHÔNG EF Migrations.
- Nhận diện model mỗi lượt test qua `job_file`→`job_file_model_mappings.model_id`; KHÔNG dùng `pcb_results.model_id`. Main/NAD của trạm qua `station.model_group_id` (5/14).
- Mọi truy vấn `pcb_results` lọc `inspect_time >= '2020-01-01' AND inspect_time < NOW() + INTERVAL '1 day'`.
- Backup_Log2 ở repo lồng riêng `D:\1. Project\PMSystem2\Backup_Log2` (ngoài worktree); sửa & commit ở repo đó, nhánh riêng.
- UI tiếng Việt. Ngưỡng cảnh báo 10 ngày; cửa sổ tốc độ 14 ngày.

## Review Focus

- **Part trên insert + job_file chưa map model:** lượt đó không được tính cho insert nào (đếm thiếu) — Task 3 phải loại đúng, Task 5 hiển thị cảnh báo "có job_file chưa map".
- **Jig chưa reset & chưa bootstrap:** `state=Unknown`, `remaining=null`, không chia 0 — Task 2 & 3.
- **rate=0 (jig dừng chạy) / remaining≤0:** không Infinity/NaN; remaining≤0 luôn `overdue` — Task 2.
- **Reset part/jig không thuộc channel:** `POST /reset` 400 — Task 4.
- **Bootstrap chạy lại 2 lần:** không nhân đôi event; mốc `estimate` bị reset thật ghi đè — Task 3 (idempotent) & 4.

---

## Task 1: DB schema + EF entities + seed parts

**Files:** Create `backend/Models/PinMaintenance.cs`; Modify `backend/Data/AppDbContext.cs`, `backend/Program.cs`, `infrastructure/postgres/init-db.sql`.

**Interfaces — Produces:** entities `PinPart`, `StationJig`, `StationJigModel`, `StationJigBom`, `PinResetEvent`; DbSets tương ứng.

- [ ] **Step 1:** `PinMaintenance.cs` — 5 entity theo pattern `MasterData.cs`:
  - `PinPart`[pin_parts]: Id, Code(unique), Name, Category, DefaultLifetime, Enabled, UpdatedAt.
  - `StationJig`[station_jigs]: Id(long), StationId, Name, Scope('body'|'insert'), Enabled, Note; nav Station. UNIQUE(StationId,Name).
  - `StationJigModel`[station_jig_models]: Id(long), StationJigId, ModelId; nav. UNIQUE(StationJigId,ModelId).
  - `StationJigBom`[station_jig_bom]: Id(long), StationJigId, PinPartId, Quantity(def 1), LifetimeOverride(int?), Enabled, Note. UNIQUE(StationJigId,PinPartId).
  - `PinResetEvent`[pin_reset_events]: Id(long), ChannelId, StationJigId, PinPartId, ResetAt, BaselineCount(long), Operator?, Source, Note?, CreatedAt.
  - records (chữ ký ở Task 3/4 Interfaces): `PinPartDto`, `StationJigDto`, `StationJigModelDto`, `StationJigBomDto`, `PinWearStatusDto`, `PinResetEventDto`, `ResetPinRequest`, `UpsertStationJigRequest`, `UpsertStationJigBomRequest`, `UpdatePinPartRequest`.
- [ ] **Step 2:** `AppDbContext.cs` — 5 DbSet; FK + unique index (mục 7 spec); `pin_reset_events(channel_id,station_jig_id,pin_part_id,reset_at desc)`; `pin_parts(code)` unique.
- [ ] **Step 3:** `Program.cs` — khối SQL idempotent CREATE TABLE IF NOT EXISTS cho 5 bảng + `CREATE INDEX IF NOT EXISTS IX_pcb_results_channel_inspect ON pcb_results(channel_id, inspect_time);`.
- [ ] **Step 4:** Seed `pin_parts` 3 dòng mặc định nếu rỗng (pin_main/20000, fakra/70000, pin_nad/100000).
- [ ] **Step 5:** Build — `dotnet build backend` → succeeded.
- [ ] **Step 6:** Verify — `psql ... -c "SELECT code,default_lifetime FROM pin_parts ORDER BY id;"` → 3 dòng đúng.
- [ ] **Step 7:** Commit — `feat(pin): schema jig/BOM/reset + entities + seed parts`.

---

## Task 2: Pure logic trạng thái mòn (TDD) — như trước

**Files:** Create `backend/Services/PinMaintenanceMath.cs`, `tests/PinMaintenanceChecks/` (csproj + Program.cs).

**Interfaces — Produces:** `enum PinState{Ok,Warn,Overdue,Unknown}`; `record PinStatusResult(long? Remaining,double? DaysToDue,PinState State)`; `static PinStatusResult Evaluate(long lifetime,long? used,double? ratePerDay,int warnDays)`.

- [ ] **Step 1:** Test thất bại (console assert, exit 1 nếu sai):
```csharp
Assert(Evaluate(20000, null, 500, 10) is { State: PinState.Unknown, Remaining: null, DaysToDue: null });
Assert(Evaluate(20000, 5000, 500, 10) is { State: PinState.Ok, Remaining: 15000 });
Assert(Evaluate(20000, 16000, 500, 10) is { State: PinState.Warn, Remaining: 4000 });
Assert(Evaluate(20000, 21000, 0, 10) is { State: PinState.Overdue, Remaining: -1000 });
Assert(Evaluate(20000, 5000, 0, 10) is { State: PinState.Unknown, DaysToDue: null });
Assert(Evaluate(20000, 5000, null, 10) is { State: PinState.Unknown, DaysToDue: null });
```
- [ ] **Step 2:** `dotnet run --project tests/PinMaintenanceChecks` → FAIL.
- [ ] **Step 3:** Cài `Evaluate` (logic mục 8 spec).
- [ ] **Step 4:** `dotnet run --project tests/PinMaintenanceChecks` → PASS.
- [ ] **Step 5:** Commit — `feat(pin): logic trạng thái mòn + test`.

---

## Task 3: Service — đếm per-model, status, reset, history, config CRUD, seed-scaffold, bootstrap

**Files:** Create `backend/Services/PinMaintenanceService.cs` (IPinMaintenanceService + impl); Modify `backend/Program.cs` (DI scoped).

**Interfaces — Consumes:** `AppDbContext`, `PinMaintenanceMath.Evaluate`. **Produces:**
- `Task<List<PinWearStatusDto>> GetStatusAsync(int? lineId,int? stationId,int? channelId,string? state)`
- `Task<PinWearStatusDto> ResetAsync(ResetPinRequest req)` — ném `InvalidOperationException` nếu jig∉trạm(channel) hoặc part∉BOM(jig).
- `Task<List<PinResetEventDto>> GetHistoryAsync(int? lineId,int? stationId,int? channelId,string? pinCode,DateTime? from,DateTime? to)`
- parts: `GetPartsAsync()`, `UpdatePartAsync(int id,UpdatePinPartRequest)`
- jigs: `GetStationJigsAsync(int stationId)`, `UpsertJigAsync(UpsertStationJigRequest)`, `DeleteJigAsync(long id)`
- model-map: `SetJigModelsAsync(long stationJigId, List<int> modelIds)`
- bom: `UpsertJigBomAsync(UpsertStationJigBomRequest)`, `DeleteJigBomAsync(long id)`
- `SeedScaffoldAsync()` (mục 11 spec), `BootstrapAsync()` (mục 9 spec, idempotent).

- [ ] **Step 1:** Helper đếm theo món — `CountForItemAsync(channelId, StationJig jig, DateTime? since)` và `RatePerDayAsync(...)`:
  - body: `count(*) pcb_results` where channel_id & time-valid & (since? inspect_time>since).
  - insert: như trên + `job_file IN (SELECT job_file FROM job_file_model_mappings WHERE model_id = ANY(insert.modelIds))`.
- [ ] **Step 2:** `GetStatusAsync` — với mỗi channel (lọc), mỗi `station_jigs` của trạm channel, mỗi part BOM: lifetime=override??default, lastReset, used=CountForItem(since=lastReset.ResetAt) (null nếu chưa reset), rate, `Evaluate`; join jigName/scope/line/station + models list. Lọc theo tham số.
- [ ] **Step 3:** `ResetAsync` — validate jig∈trạm(channel) & part∈BOM(jig); baseline=CountForItem(since=null); insert event; trả trạng thái cặp đó.
- [ ] **Step 4:** `GetHistoryAsync` + parts/jigs/model-map/bom CRUD + `SeedScaffoldAsync`.
- [ ] **Step 5:** `BootstrapAsync` — mỗi (channel,jig,part) chưa có event: lấy chuỗi lượt cắm của món theo thời gian (body=all; insert=theo model), tìm crossing bội số lifetime cuối ≤ now → reset_at + baseline; insert event source='estimate'. Bỏ qua nếu đã có event.
- [ ] **Step 6:** DI trong `Program.cs`. Build `dotnet build backend` → succeeded.
- [ ] **Step 7:** Commit — `feat(pin): service đếm per-model, status/reset/history/config/bootstrap`.

---

## Task 4: Controller REST

**Files:** Create `backend/Controllers/PinMaintenanceController.cs`.

**Interfaces — Produces** (routes `api/v1/pin-maintenance` + `api/pin-maintenance`): `GET /status`; `POST /reset` (`ResetPinRequest{ChannelId,StationJigId,PinCode,Operator?,Note?,Source?}`→`PinWearStatusDto`, 400 nếu không hợp lệ); `GET /history`; `GET /parts`,`PUT /parts/{id}`; `GET /stations/{id}/jigs`,`POST /jigs`,`DELETE /jigs/{id}`,`PUT /jigs/{id}/models`; `POST /bom`,`DELETE /bom/{id}`; `POST /seed-jigs`; `POST /bootstrap`.

- [ ] **Step 1:** Controller theo pattern `MasterDataController` (2 Route, `[ApiController]`); `InvalidOperationException`→`BadRequest`.
- [ ] **Step 2:** Build → succeeded.
- [ ] **Step 3:** Verify (backend chạy, DB thật): `POST /seed-jigs`; `POST /bootstrap`; `curl ".../status?stationId=21"` → mảng món body có pin_main, used/remaining hữu hạn, có dòng estimate.
- [ ] **Step 4:** Verify chặn: `POST /reset` với pinCode không thuộc BOM của jig → HTTP 400.
- [ ] **Step 5:** Commit — `feat(pin): REST endpoints bảo trì pin`.

---

## Task 5: Frontend — API + trang theo dõi + cấu hình

**Files:** Modify `frontend/src/services/api.js`, `frontend/src/modules.js`, `frontend/src/App.jsx`; Create `frontend/src/components/PinMaintenance.jsx`.

**Interfaces — Produces:** `PinMaintenanceApi.{getStatus,reset,getHistory,getParts,updatePart,getStationJigs,upsertJig,deleteJig,setJigModels,upsertBom,deleteBom,seedJigs,bootstrap}`; `<PinMaintenance initialTab lines stations channels models onRefresh/>`.

- [ ] **Step 1:** `PinMaintenanceApi` trong `api.js` (path `/pin-maintenance/...`).
- [ ] **Step 2:** `modules.js` — FCT group "Vận hành" thêm `{id:'pin-maintenance',label:'Bảo Trì Pin Jig',...}`; master thêm group "Bảo trì" `{id:'pin-maintenance-config',label:'Cấu Hình Pin / BOM',...}`.
- [ ] **Step 3:** `App.jsx` — import + render `pin-maintenance`(initialTab monitor) & `pin-maintenance-config`(initialTab config), truyền lines/stations/channels/models.
- [ ] **Step 4:** `PinMaintenance.jsx` tabs:
  - **Theo dõi**: lọc Line/Trạm; khối Quá hạn + Sắp đến hạn ≤10 ngày; bảng mọi món (jig|scope|part|đã dùng|còn|rate|dự báo|state); nút reset thủ công (source=web).
  - **Lịch sử**: `getHistory`, cột Nguồn phân biệt estimate/thật.
  - **Cấu hình**: `pin_parts` (life-time); chọn trạm → khai `station_jigs`(body/insert), `setJigModels` cho insert (chọn model), `upsertBom`; nút "Seed scaffold" + "Chạy bootstrap"; cảnh báo job_file chưa map (nếu có).
- [ ] **Step 5:** Build — `cd frontend && npm run build` → succeeded.
- [ ] **Step 6:** Verify UI (prod build) — khối cảnh báo + bảng có dữ liệu thật; tab cấu hình khai jig/model/BOM + chạy bootstrap được.
- [ ] **Step 7:** Commit — `feat(pin): trang theo dõi + cấu hình jig/BOM`.

---

## Task 6: Backup_Log2 — thay thế chế độ pincount cũ (repo lồng riêng)

**Files (repo `D:\1. Project\PMSystem2\Backup_Log2`, nhánh riêng):**
- Modify: `Core/Interfaces/ILogApiService.cs`, `Services/Business/LogApiService.cs`
- Create: `Models/Api/PinMaintenanceModels.cs`, `Views/UserControls/PinMaintenanceUC.xaml(.cs)`, `ViewModels/PinMaintenanceViewModel.cs`
- Modify (GỠ đếm cũ): `Models/Automation/LinkerKosanja.cs` (bỏ `pin.Usage++` ~101/~106, `GlobalPins`), `Models/Automation/KosanjaModel.cs` (`PinCount`), `Services/Business/ConfigService.cs` (lưu pin), `ViewModels/MainViewModel.cs` (GlobalPins/ModelPins/Add/Edit/Delete/ByModel), xóa `Views/Windows/PinEditWindow.*`, `Models/Domain/PinCounts.cs`.

**Interfaces — Produces:** `Task<List<PinWearStatus>?> GetPinStatusAsync()`; `Task<bool> ResetPinAsync(long stationJigId,string pinCode,string? note)`.

- [ ] **Step 1:** Models `PinWearStatus{ stationJigId, jigName, scope, pinPartCode, pinPartName, lifetime, used, remaining, state, daysToDue }`.
- [ ] **Step 2:** `LogApiService` — `GetPinStatusAsync`: GET `{BaseUrl}/api/v1/pin-maintenance/status?channelId={LogApiChannelId}`. `ResetPinAsync`: POST `/reset` `{channelId=LogApiChannelId, stationJigId, pinCode, operator=Environment.UserName, note, source="client"}`. Disable khi channelId≤0.
- [ ] **Step 3:** Gỡ cơ chế đếm cục bộ (các file trên); đảm bảo build vẫn pass (bỏ binding/XAML liên quan).
- [ ] **Step 4:** `PinMaintenanceViewModel` + `PinMaintenanceUC`: load status channel máy → mỗi món 1 dòng + nút "Đã thay" → xác nhận → `ResetPinAsync` → reload; **poll định kỳ**, nếu món `warn`/`overdue` → popup cảnh báo tại máy (giữ UX cũ). Render nút theo món trả về.
- [ ] **Step 5:** Gắn tab "Bảo Trì Pin" trong `MainViewModel` theo pattern UC hiện có.
- [ ] **Step 6:** Build — `dotnet build "Backup_Log2/Backup_Log2.csproj"` → succeeded.
- [ ] **Step 7:** Verify thủ công — tab hiện món của jig máy; bấm "Đã thay" → web hiện 1 dòng lịch sử thật (source=client), món reset còn ≈ full; để tới ngưỡng → popup cảnh báo.
- [ ] **Step 8:** Commit (repo Backup_Log2) — `feat(pin): thay chế độ đếm pin cục bộ bằng chế độ server`.

---

## Thứ tự & phụ thuộc

Backend tuần tự 1→4. Cấu hình thực tế (khai jig/model/BOM) rồi `seed-jigs`/`bootstrap` chạy sau khi có Task 4–5. Task 5 (frontend) & Task 6 (client) phụ thuộc Task 4; làm sau. Bootstrap chỉ chạy **sau khi** đã khai BOM/life-time/model-map (yêu cầu nghiệp vụ).
