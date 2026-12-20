# Kiểm kê API máy (cổng :5000) — 2026-12-20

Nguồn: grep mã nguồn ngày 2026-12-20.
- **Backup_Log2**: `Backup_Log2/Backup_Log2` (nhánh hiện tại) và 8 worktree trong `Backup_Log2/.claude/worktrees/*`
  (app-close-reason, automation-refactor, cid-step-patterns, cpu-name, production-ip, time-sync-wallclock,
  update-motw, update-progress) — mọi worktree gọi **cùng một tập route** (9 bản giống nhau; disk-cleanup có ở 4 bản,
  stations/models chỉ ở bản chính).
- **LineMonitor**: `LineMonitor/src/LineMonitor.Core/Services/PmApiClient.cs`, `ProductionHubClient.cs`.
- Các thư mục khác trong `D:\1. Project` (StatusMonitor, TPM, TraceRFMS, Xray View System, PM System, TestProject,
  CompressImage): **không** có chương trình nào trỏ `:5000`. PM-AI chuyển sang :5100 + khóa dịch vụ (không phải API máy).

Mọi dòng trong bảng dưới phải có `[MachineApi]` (check `inventory_routes_are_machine_api` đọc bảng này).
Tham số đường dẫn ghi là `{}`; bỏ query string.

| Method | Route | Bên gọi | Nguồn |
|---|---|---|---|
| POST | api/v1/master/channels/heartbeat | Backup_Log2 | Services/Business/LogApiService.cs:68 |
| GET | api/v1/machines/time | Backup_Log2 | Services/Business/LogApiService.cs:112 |
| GET | api/master/channels/trace/{} | Backup_Log2 | Services/Business/LogApiService.cs:148 |
| GET | api/master/channels/resolve | Backup_Log2 | Services/Business/LogApiService.cs:176 |
| GET | api/master/channels/machine-options | Backup_Log2 | Services/Business/LogApiService.cs:203 |
| PATCH | api/master/channels/{}/station | Backup_Log2 | Services/Business/LogApiService.cs:221 |
| POST | api/master/channels | Backup_Log2 | Services/Business/LogApiService.cs:273 |
| POST | api/master/channels/heartbeat | Backup_Log2 | Services/Business/LogApiService.cs:325 |
| POST | api/production/submit | Backup_Log2 | Services/Business/LogApiService.cs:357 |
| POST | api/production/submit_batch | Backup_Log2 | Services/Business/LogApiService.cs:426 |
| POST | api/production/existing | Backup_Log2 | Services/Business/LogApiService.cs:500 |
| POST | api/v1/commands/status | Backup_Log2 | Services/Command/CommandSignalRClientService.cs:510 |
| GET | api/v1/disk-cleanup/config | Backup_Log2 | Services/Business/DiskCleanupService.cs:119 |
| POST | api/v1/disk-cleanup/reports | Backup_Log2 | Services/Business/DiskCleanupService.cs:631 |
| GET | api/v1/master/stations | Backup_Log2 | ViewModels/LinkerKosanjaViewModel.cs:173 |
| GET | api/v1/master/models | Backup_Log2 | ViewModels/LinkerKosanjaViewModel.cs:174 |
| GET | api/v1/master/lines | LineMonitor | LineMonitor.Core/Services/PmApiClient.cs:21 |
| GET | api/v1/master/stations | LineMonitor | LineMonitor.Core/Services/PmApiClient.cs:24 |
| GET | api/v1/master/channels | LineMonitor | LineMonitor.Core/Services/PmApiClient.cs:27 |
| GET | api/v1/master/models | LineMonitor | LineMonitor.Core/Services/PmApiClient.cs:30 |
| POST | api/v1/commands/send | LineMonitor (chỉ `model.change`) | LineMonitor.Core/Services/PmApiClient.cs:39 |
| GET | api/machines/standard-version | không thấy bên gọi trong mã hiện tại | giữ `[MachineApi]` (chỉ đọc) cho bản client cũ |

**Hub SignalR** (gắn metadata trong `Program.cs`, không thuộc bảng):
- `/hubs/command` — Backup_Log2 (`{BaseUrl}/hubs/command`) → `[MachineApi]`.
- `/hubs/production` — LineMonitor (`ProductionHubClient.cs:31`) → `[MachineApi]` trên :5000, cần đăng nhập trên :5100.

**Không phải PMSystem2** (gọi máy chủ khác, `{baseUri.Authority}` của dịch vụ trace :8000):
`api/machines/heartbeat`, `api/pcbs/trace/search` (TraceService.cs:51, :132).

**Do web gọi, không phải máy** (không gắn `[MachineApi]`): `POST api/v1/commands/share-log-folders`
(`frontend/src/services/api.js:144`) → cần `machine.control`.

Chế độ `log` ghi lại mọi request trên :5000 kèm IP cục bộ; xem trang Quản trị → Nhật ký → "Gọi lạ trên cổng máy"
trước khi chuyển `enforce`.
