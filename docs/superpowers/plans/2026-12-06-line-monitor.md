# Line Monitor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** App WPF desktop khoá 1 line, theo dõi realtime online + trạng thái lệnh từng máy, và gửi change-model cho các máy đã chọn trong line.

**Architecture:** WPF .NET 8 (MVVM + DI host). Tầng logic thuần (parse config, dựng tree, map/correlate trạng thái lệnh, HTTP client) tách khỏi UI để test được. Giao tiếp PMSystem2: REST `/api/v1/master/*` + `/api/v1/commands/send|status`, SignalR `ProductionHub`. Change-model theo **Cách A**: gửi 1 lệnh/máy, map theo `command_id`.

**Tech Stack:** net8.0-windows, WPF, CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting/DependencyInjection, Microsoft.AspNetCore.SignalR.Client, System.Text.Json, xUnit (test).

**Spec:** `docs/line-monitor/2026-12-06-design.md`

## Global Constraints
- Target `net8.0-windows`, WPF, SDK-style csproj, `Nullable enable` (giống Backup_Log2).
- MVVM bằng CommunityToolkit.Mvvm; DI bằng Microsoft.Extensions.Hosting.
- JSON: System.Text.Json với `PropertyNameCaseInsensitive = true` (backend trả camelCase; một số key là snake_case — xem dưới).
- **Key JSON cố định (copy từ mã backend/client):** gửi `POST /api/v1/commands/send` body `{ "command":"model.change", "data":{ "model_name":"<tên>" }, "channelId":<int> }`; đáp `{ "status":"success", "command_id":"<hex>", "message":"..." }`. Report trạng thái có `commandId`, `status` ∈ {`running`,`success`,`failed`}, `progress`, `error`. Máy khác program trả `status=success` với `data.skipped=true, reason="NOT_LINKER_KOSANJA_PROGRAM"`.
- Một app = một line. KHÔNG sửa backend/PMSystem2 và KHÔNG sửa client Backup_Log2.
- Mọi text UI/log bằng tiếng Việt.
- Không mật khẩu Setup.

## Review Focus
1. **Máy offline khi gửi:** `/commands/send` trả HTTP 409 Conflict (không có client kết nối) → máy đó hiện "Lỗi gửi", app không treo. → test ở Task 3.
2. **Mất kết nối SignalR giữa chừng:** tự reconnect + re-join nhóm `Line_{lineId}` + nạp lại trạng thái; UI hiện "mất kết nối". → test/kiểm ở Task 5.
3. **Report đến với `commandId` app không biết** (lệnh nguồn khác/cũ): bỏ qua, không crash, không tạo dòng lạ. → test ở Task 4.
4. **Line cấu hình rỗng/không tồn tại:** app báo rõ "chưa cấu hình line", không gửi gì, tree trống. → test ở Task 1 + Task 2.
5. **`success` kèm `skipped=true`:** hiển thị "Bỏ qua (program khác)", KHÔNG phải "Xong". → test ở Task 4.

---

### Task 1: Scaffold solution + DI host + logger + config (ISetupStore)

**Files:**
- Create: `LineMonitor/LineMonitor.sln`, `LineMonitor/src/LineMonitor/LineMonitor.csproj` (WPF), `LineMonitor/tests/LineMonitor.Tests/LineMonitor.Tests.csproj` (xUnit)
- Create: `src/LineMonitor/Services/ISetupStore.cs`, `Services/SetupStore.cs`, `Models/AppConfig.cs`, `Services/ILoggerService.cs`, `Services/FileLoggerService.cs`
- Create: `src/LineMonitor/App.xaml(.cs)` với Host/DI; `appsettings`/`config.json` cạnh exe
- Test: `tests/LineMonitor.Tests/SetupStoreTests.cs`

**Interfaces:**
- Produces: `record AppConfig(int LineId, string ApiBaseUrl, string HubUrl)`; `interface ISetupStore { AppConfig Current { get; } bool IsLineConfigured { get; } void Save(AppConfig cfg); }`; `interface ILoggerService { void Info(string m); void Warn(string m); void Error(string m, Exception? ex=null); }`; `static App.Services` (IServiceProvider).

- [ ] **Step 1:** Viết test `SetupStore_LoadsLineAndUrls` (đọc config.json mẫu → LineId/ApiBaseUrl/HubUrl đúng) và `SetupStore_MissingLine_IsNotConfigured` (file thiếu/LineId<=0 → `IsLineConfigured==false`) — Review #4.
- [ ] **Step 2:** Chạy test → FAIL (chưa có type).
- [ ] **Step 3:** Tạo solution + 2 project; cài gói (CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting). Cài đặt `AppConfig`, `SetupStore` (đọc/ghi JSON cạnh exe, `IsLineConfigured = LineId > 0`), `FileLoggerService`.
- [ ] **Step 4:** Chạy test → PASS.
- [ ] **Step 5:** `App.OnStartup` dựng Host, đăng ký DI (ISetupStore, ILoggerService), mở MainWindow (tạm trống). Build `dotnet build` sạch.
- [ ] **Step 6:** Commit `feat: scaffold LineMonitor (DI host + config + logger)`.

---

### Task 2: Domain models + dựng tree theo line (ILineTreeBuilder)

**Files:**
- Create: `src/LineMonitor/Models/MasterData.cs` (LineDto, StationDto, ChannelDto), `Models/TreeNodes.cs` (LineNode/StationNode/MachineNode, có IsChecked), `Services/ILineTreeBuilder.cs`, `Services/LineTreeBuilder.cs`
- Test: `tests/LineMonitor.Tests/LineTreeBuilderTests.cs`

**Interfaces:**
- Consumes: —
- Produces: `record ChannelDto(int Id, int StationId, int LineId, string Name, string? MacAddress, string? Status)` (và LineDto{Id,Name}, StationDto{Id,LineId,Name}); `interface ILineTreeBuilder { LineNode? Build(IReadOnlyList<LineDto> lines, IReadOnlyList<StationDto> stations, IReadOnlyList<ChannelDto> channels, int lineId); }`; `MachineNode { int ChannelId; string Name; int StationId; }`.

- [ ] **Step 1:** Viết test `Build_FiltersToConfiguredLineOnly` (dữ liệu 2 line → chỉ station/máy của line cấu hình) và `Build_UnknownLine_ReturnsNull` (lineId không có → null) — Review #4.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Cài `LineTreeBuilder.Build` (lọc stations theo lineId, channels theo stationId; sắp xếp theo tên; null nếu line không tồn tại).
- [ ] **Step 4:** Chạy → PASS.
- [ ] **Step 5:** Commit `feat: line tree builder + master-data models`.

---

### Task 3: PM API client (IPmApiClient)

**Files:**
- Create: `src/LineMonitor/Services/IPmApiClient.cs`, `Services/PmApiClient.cs`, `Models/ModelDto.cs`, `Models/SendResult.cs`
- Test: `tests/LineMonitor.Tests/PmApiClientTests.cs` (dùng `HttpMessageHandler` giả)

**Interfaces:**
- Consumes: ChannelDto… (Task 2)
- Produces: `interface IPmApiClient { Task<IReadOnlyList<LineDto>> GetLinesAsync(); Task<IReadOnlyList<StationDto>> GetStationsAsync(); Task<IReadOnlyList<ChannelDto>> GetChannelsAsync(); Task<IReadOnlyList<ModelDto>> GetModelsAsync(); Task<SendResult> SendModelChangeAsync(int channelId, string modelName, CancellationToken ct=default); }`; `record SendResult(bool Ok, string? CommandId, string? Error)`.

- [ ] **Step 1:** Viết test: `SendModelChange_ParsesCommandId` (handler trả `{"status":"success","command_id":"ab12"}` → `Ok && CommandId=="ab12"`, body gửi đúng `command=model.change`, `data.model_name`, `channelId`); `SendModelChange_Conflict_ReturnsError` (handler trả 409 → `Ok==false, Error!=null`) — Review #1.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Cài `PmApiClient` trên `HttpClient` (BaseAddress từ config). GET master endpoints; `SendModelChangeAsync` POST `api/v1/commands/send` body đúng Global Constraints; 2xx→parse `command_id`, non-2xx→`SendResult(false,null,<status/body>)`. STJ case-insensitive.
- [ ] **Step 4:** Chạy → PASS.
- [ ] **Step 5:** Đăng ký `HttpClient` + `IPmApiClient` vào DI. Commit `feat: PMSystem2 REST client (master data + send model.change)`.

---

### Task 4: Trạng thái lệnh — map + correlate (ICommandTracker)

**Files:**
- Create: `src/LineMonitor/Services/ICommandTracker.cs`, `Services/CommandTracker.cs`, `Models/CommandReportDto.cs`, `Models/MachineCommandState.cs`
- Test: `tests/LineMonitor.Tests/CommandTrackerTests.cs`

**Interfaces:**
- Consumes: —
- Produces: `enum MachineCommandState { None, Sending, Running, Done, Failed, Skipped }`; `record CommandReportDto(string CommandId, string Status, int Progress, string? Error, bool Skipped)`; `interface ICommandTracker { void Register(string commandId, int channelId); int? Resolve(string commandId); MachineCommandState MapStatus(CommandReportDto r); }` — `Resolve` trả channelId đã `Register`, null nếu không biết.

- [ ] **Step 1:** Viết test: `MapStatus_RunningSuccessFailed` (→ Running/Done/Failed); `MapStatus_SuccessSkipped_ReturnsSkipped` (Status=success + Skipped=true → Skipped) — Review #5; `Resolve_UnknownId_ReturnsNull` — Review #3.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Cài `CommandTracker` (dictionary commandId→channelId; `MapStatus`: success→ (Skipped? Skipped : Done), running→Running, failed→Failed).
- [ ] **Step 4:** Chạy → PASS.
- [ ] **Step 5:** Commit `feat: command status mapping + correlation`.

---

### Task 5: ProductionHub client (IProductionHubClient)

**Files:**
- Create: `src/LineMonitor/Services/IProductionHubClient.cs`, `Services/ProductionHubClient.cs`
- Test: không unit-test (SignalR) — verify bằng smoke ở Task 7.

**Interfaces:**
- Consumes: CommandReportDto (Task 4)
- Produces: `interface IProductionHubClient { event Action<int,bool>? MachineOnlineChanged; event Action<CommandReportDto>? CommandStatusReceived; event Action<bool>? ConnectionChanged; Task StartAsync(int lineId); Task StopAsync(); }`.

- [ ] **Step 1:** Cài `ProductionHubClient` dùng `HubConnectionBuilder` tới `HubUrl`, `.WithAutomaticReconnect()`. `.On("ReceiveMachineStatusChanged", ...)` → parse channelId/online → raise `MachineOnlineChanged`. `.On("ReceiveCommandStatus", ...)` → parse `CommandReportDto` (đọc cả `data.skipped` nếu có) → raise `CommandStatusReceived`. `Reconnected`/`Closed` → raise `ConnectionChanged` và **re-join** nhóm line.
- [ ] **Step 2:** `StartAsync(lineId)`: connect rồi gọi hub method join nhóm `Line_{lineId}` — **xác nhận tên method trong `backend/Hubs/ProductionHub.cs`** (vd `JoinLineGroup(int)`); nếu hub không có method join public thì connect kèm query `?line_id=` theo cơ chế hiện có (ghi chú rõ trong code). — Review #2.
- [ ] **Step 3:** Đăng ký DI. `dotnet build` sạch.
- [ ] **Step 4:** Commit `feat: ProductionHub SignalR client (online + command status, auto-reconnect)`.

---

### Task 6: MainViewModel (ghép tree + danh sách máy + gửi change-model)

**Files:**
- Create: `src/LineMonitor/ViewModels/MainViewModel.cs`, `Models/MachineRow.cs` (ObservableObject: ChannelId, Station, Name, IsOnline, CommandState, UpdatedAt)
- Test: `tests/LineMonitor.Tests/MainViewModelTests.cs`

**Interfaces:**
- Consumes: ILineTreeBuilder, IPmApiClient, IProductionHubClient, ICommandTracker, ISetupStore, ILoggerService
- Produces: `MainViewModel { ObservableCollection<LineNode> Tree; ObservableCollection<MachineRow> Machines; ModelDto? SelectedModel; IAsyncRelayCommand SendChangeModelCommand; IAsyncRelayCommand RefreshCommand; }`.

- [ ] **Step 1:** Viết test (VM, không UI): `Send_TickedMachines_RegistersEachCommandId` (2 máy tick → gọi `SendModelChangeAsync` mỗi máy, Register command_id→channel, state=Sending; máy 409 → Failed — Review #1); `ApplyReport_UpdatesCorrectRow` (CommandStatusReceived cho commandId đã register → đúng MachineRow đổi state); `ApplyReport_UnknownId_NoChange` — Review #3; `ApplyReport_Skipped_SetsSkipped` — Review #5. Dùng fake của IPmApiClient/IProductionHubClient/ICommandTracker thật.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Cài `MainViewModel`: `RefreshCommand` nạp master-data → dựng Tree (lineId từ ISetupStore) + đổ Machines; nếu `!IsLineConfigured` → không nạp, đặt thông báo (Review #4). `SendChangeModelCommand`: lấy channelId các máy đang tick, với mỗi máy gọi `SendModelChangeAsync` → Register/đặt state. Đăng ký handler `CommandStatusReceived`/`MachineOnlineChanged` (marshal về UI thread) cập nhật MachineRow qua `ICommandTracker.Resolve`.
- [ ] **Step 4:** Chạy → PASS.
- [ ] **Step 5:** Commit `feat: MainViewModel (monitor + bulk change-model theo line)`.

---

### Task 7: Views + bootstrap + Setup (UI)

**Files:**
- Create: `src/LineMonitor/Views/MainWindow.xaml(.cs)` (TreeView trái + DataGrid phải + combobox model + nút Gửi + status bar), `Views/SetupWindow.xaml(.cs)`, `ViewModels/SetupViewModel.cs`
- Test: smoke thủ công (không unit test UI).

**Interfaces:**
- Consumes: MainViewModel, SetupViewModel, ISetupStore, IProductionHubClient

- [ ] **Step 1:** MainWindow: TreeView bind `Tree` (HierarchicalDataTemplate, checkbox `IsChecked`), DataGrid bind `Machines` (cột Station/Máy/Online/Trạng thái lệnh/Lúc, badge màu theo `CommandState`), combobox model, nút "Gửi đổi model" → `SendChangeModelCommand`; status bar (kết nối + Online x/y + version).
- [ ] **Step 2:** SetupWindow: chọn Line (nạp `/master/lines`), nhập ApiBaseUrl/HubUrl → `ISetupStore.Save`. Khi `!IsLineConfigured` lúc khởi động → mở Setup trước.
- [ ] **Step 3:** App bootstrap: `RefreshCommand` + `IProductionHubClient.StartAsync(lineId)` khi mở MainWindow.
- [ ] **Step 4:** `dotnet build` sạch. Smoke theo Spec §7 trên PC test (ghi lại kết quả). Commit `feat: UI (tree + danh sách máy + setup) & bootstrap`.

---

### Task 8: Auto-update (CustomUpdateLib)

**Files:**
- Modify: `src/LineMonitor/App.xaml.cs` (gọi update lúc khởi động), `Services/IUpdateService.cs`, `Services/UpdateService.cs`
- Test: smoke thủ công.

**Interfaces:**
- Consumes: ILoggerService

- [ ] **Step 1:** Tham chiếu `CustomUpdateLib` (cùng thư viện BackupLog dùng — thêm project reference hoặc gói nội bộ; **xác nhận nguồn/endpoint update của Line Monitor** theo Spec §6). Cài `UpdateService.CheckAndApplyAsync()` gọi API lib.
- [ ] **Step 2:** Gọi `UpdateService` lúc khởi động (trước khi mở MainWindow), log tiến trình.
- [ ] **Step 3:** `dotnet build` sạch. Smoke: dựng 1 bản update thử để xác nhận tự cập nhật. Commit `feat: auto-update qua CustomUpdateLib`.

---

## Ghi chú thực thi
- Khi bắt đầu: tạo repo riêng `LineMonitor` (git init) theo Spec §5.5, hoặc theo chỉ định khác của người dùng.
- 2 điểm cần người dùng xác nhận lúc code (Spec §6): (1) nguồn auto-update; (2) `/commands/*` có cần token không. Nếu cần token → thêm header vào `PmApiClient` + `config.json`.
