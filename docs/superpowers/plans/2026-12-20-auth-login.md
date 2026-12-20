# Đăng nhập, đăng ký có duyệt, phân quyền theo nhóm — Kế hoạch triển khai

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Web FCT System bắt đăng nhập (tài khoản PMSystem2, tự đăng ký + admin duyệt, quyền Xem/Sửa theo trang qua nhóm); máy FCT và LineMonitor vẫn đẩy dữ liệu qua :5000 không cần đăng nhập.

**Architecture:** Một backend nghe 2 cổng: :5000 (API máy, `[MachineApi]`) và :5100 (API người dùng, cookie `pms2_auth`). Một middleware xác định cổng → áp chính sách cổng (log/enforce) → kiểm tra đăng nhập/quyền theo metadata endpoint (`[RequirePermission]`, `[RequireLogin]`, `[PublicApi]`). Tài khoản ở schema `auth` (Npgsql thô, tạo bằng `CREATE … IF NOT EXISTS` lúc khởi động). Frontend thêm cổng đăng nhập, lọc menu theo quyền và module "Quản trị".

**Tech Stack:** .NET 10 (ASP.NET Core cookie authentication, `PasswordHasher<T>`, Npgsql), React 19 + Vite, Node `--test`, PostgreSQL (cluster test tạm PG18).

**Spec:** `docs/superpowers/specs/2026-12-20-auth-login-design.md`

## Global Constraints

- Không đụng bảng/cột/index nào ở schema `public`; chỉ thêm schema `auth`.
- **Không khởi động lại** backend (:5000), frontend (:3000) hay pmai-web khi chưa được anh đồng ý; task 11 chỉ viết hướng dẫn, việc triển khai hỏi riêng.
- Không gọi `Database.Migrate()`; không thêm EF migration.
- Backup_Log2, LineMonitor: không sửa mã.
- Mật khẩu: `PasswordHasher<AuthUser>`; tối thiểu 8 ký tự; không bao giờ log mật khẩu, mật khẩu tạm, cookie hay khóa dịch vụ.
- Cookie `pms2_auth`: HttpOnly, SameSite=Lax, không Secure; người: hết hạn 12 giờ trượt; màn hình: bền 365 ngày trượt.
- Kiểm tra lại phiên với DB khi lần kiểm tra trước > 30 giây.
- Sai mật khẩu 5 lần liên tiếp → `locked_until = now + 15 phút` (chỉ tài khoản `person`); tài khoản `screen` thay bằng giới hạn 10 lần thử / 5 phút / IP.
- Non-GET/HEAD/OPTIONS trên :5100 phải có header `X-PMS2: 1` (trừ request dùng khóa dịch vụ).
- Khóa dịch vụ: header `X-Service-Key`, chỉ chấp nhận từ loopback, chỉ quyền Xem theo danh sách cấu hình.
- Trên :5000, `POST api/v1/commands/send` chỉ nhận `Command == "model.change"`.
- Thông báo lỗi trả về người dùng bằng tiếng Việt; JSON `{ "code": "...", "message": "..." }`.
- Commit theo đường dẫn cụ thể (`git commit -- <paths>`); không `git commit -a`. Cuối commit: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Spec §5.1 nói "đọc/ghi bằng EF Core" — kế hoạch dùng Npgsql thô (Ruling ghi ở Task 1).

## Review Focus

1. **Endpoint máy bị sót** trong `[MachineApi]` → máy FCT/LineMonitor bị chặn khi `enforce`. Mong đợi: kiểm kê đầy đủ (Task 6), chế độ `log` ghi lại thay vì chặn (Task 4 test `log_mode_allows_and_records`).
2. **Mất admin cuối cùng** qua bất kỳ đường nào: khóa, từ chối, đổi nhóm sang nhóm thường, admin tự đổi nhóm mình, sửa nhóm "Quản trị" thành không-admin, xóa nhóm. Mong đợi: luôn bị từ chối với `last_admin` (Task 3 tests).
3. **Phiên cũ còn hiệu lực** sau khi khóa / đặt lại mật khẩu / đổi nhóm / sửa quyền nhóm. Mong đợi: bị từ chối trong ≤ 30 s; quyền nhóm đổi có hiệu lực ngay (Task 4 tests `locked_user_rejected_after_recheck`, `group_change_applies`).
4. **Tài khoản màn hình có quyền Sửa** vì nhóm của nó có quyền Sửa. Mong đợi: `PermissionSet` bỏ mọi Edit và quyền đặc biệt cho `screen` (Task 2 test).
5. **Khóa dịch vụ bị lạm dụng**: gửi từ IP không phải loopback, hoặc dùng cho POST/quyền Sửa. Mong đợi: 401 / 403 (Task 4 tests).

---

## Bố cục file

**Backend (`backend/Auth/`, namespace `PMSystem2.Api.Auth`)**
- `Permissions.cs` — danh sách quyền, `PermLevel`, `PermissionSet`.
- `AuthAttributes.cs` — `MachineApiAttribute`, `RequirePermissionAttribute`, `RequireLoginAttribute`, `PublicApiAttribute`.
- `AuthSchema.cs` — SQL tạo schema `auth` + nhóm mặc định; `EnsureAsync`.
- `AuthStore.cs` — mọi đọc/ghi tài khoản, nhóm, nhật ký; `AuthRuleException`.
- `AuthOptions.cs` — `PortOptions`, `AuthOptions` (cấu hình).
- `PortPolicy.cs` — quyết định thuần theo cổng/chế độ; `MachinePortLog` (gộp log).
- `AccessMiddleware.cs` — chính sách cổng + đăng nhập + quyền + CSRF + khóa dịch vụ.
- `CookieSetup.cs` — cấu hình cookie, kiểm tra lại phiên 30 s, `ClaimsFactory`.
- `LoginRateLimiter.cs` — giới hạn theo IP cho tài khoản màn hình.
- `AdminCli.cs` — lệnh `create-admin`.
- `backend/Controllers/AuthController.cs`, `backend/Controllers/AccountsController.cs`.
- Sửa: `Program.cs`, mọi controller hiện có (gắn attribute), `appsettings.json`.

**Tests**
- `tests/AuthChecks/` — console checks (kiểu `PinMaintenanceChecks`), tham chiếu backend + `Microsoft.AspNetCore.TestHost`; `test-pg.ps1` dựng PG tạm cổng 5441; `.pgtest/` bị gitignore.
- `frontend/src/auth/permissions.test.mjs` — `node --test`.

**Frontend**
- `src/auth/permissions.js`, `src/auth/AuthContext.jsx`, `src/services/auth.js`.
- `src/components/Login.jsx`, `ChangePassword.jsx`, `NoAccess.jsx`, `AdminUsers.jsx`, `AdminGroups.jsx`, `AdminAudit.jsx`.
- Sửa: `services/api.js`, `services/signalr.js`, `main.jsx`/`App.jsx`, `Header.jsx`, `Home.jsx`, `Sidebar.jsx`, `modules.js`, `Improvements.jsx`, các trang có nút sửa.

**PM-AI** (repo riêng, nhánh mới `pms2-auth` từ `zalo-bot`): `pmai/config.py`, `pmai/quality/pms2.py`, test.

**Tài liệu:** `docs/deploy-auth.md` (hướng dẫn triển khai).

---

### Task 1: Nền test + schema `auth`

**Files:**
- Create: `tests/AuthChecks/AuthChecks.csproj`, `tests/AuthChecks/Program.cs`, `tests/AuthChecks/Check.cs`, `tests/AuthChecks/TestDb.cs`, `tests/AuthChecks/test-pg.ps1`, `tests/AuthChecks/SchemaChecks.cs`
- Create: `backend/Auth/AuthSchema.cs`
- Modify: `.gitignore` (thêm `tests/AuthChecks/.pgtest/`)

**Interfaces:**
- Produces: `static class AuthSchema { const string Sql; static Task EnsureAsync(NpgsqlDataSource ds, CancellationToken ct = default); }`
- Produces (test): `class Check { void True(bool cond, string name); void Equal<T>(T expected, T actual, string name); int Failures; }`; `static class TestDb { static Task<NpgsqlDataSource> FreshAsync(); }` (tạo lại DB `pms2_auth_test` trên `127.0.0.1:5441`, chạy `AuthSchema.EnsureAsync`); `Program.cs` chạy các nhóm check theo tên đối số (`dotnet run -- schema store …`; không đối số = tất cả), in `ALL CHECKS PASSED` hoặc thoát mã 1.

- [ ] **Step 1: Ghi Ruling vào ledger**: "Spec §5.1 EF Core → dùng Npgsql thô: các bảng auth nhỏ, SQL tường minh dễ kiểm tra, không chạm `AppDbContext`/`EnsureCreated` — nếu sai: phải viết lại lớp store sang EF, không ảnh hưởng API." Sửa câu tương ứng trong spec cho khớp.
- [ ] **Step 2: Viết `test-pg.ps1`**: initdb (PG18, `C:\Program Files\PostgreSQL\18\bin`, `-U postgres -A trust -E UTF8 --locale=C`) vào `tests/AuthChecks/.pgtest/data` nếu chưa có; `pg_ctl start -w` với `-o "-p 5441 -c listen_addresses=127.0.0.1"` nếu chưa chạy. Chạy: `powershell -File tests/AuthChecks/test-pg.ps1` → Expected: cluster chạy, `pg_ctl status` báo running.
- [ ] **Step 3: Viết check thất bại `SchemaChecks`**:
  - `schema_creates_tables`: sau `EnsureAsync`, `to_regclass` của `auth.users`, `auth.groups`, `auth.group_permissions`, `auth.audit` khác null.
  - `schema_is_idempotent`: gọi `EnsureAsync` lần 2 không lỗi; số nhóm vẫn 2.
  - `default_groups_seeded`: có nhóm `Quản trị` (`is_admin = true`) và `Chỉ xem` (`is_admin = false`) với đúng các quyền Xem của mọi trang thuộc module `fct`, `pc`, `master` (so với `Permissions.Pages` — Task 2; ở Task 1 so với số dòng > 0, Task 2 thắt chặt).
  - `no_public_objects`: sau `EnsureAsync`, `SELECT count(*) FROM information_schema.tables WHERE table_schema='public'` = 0 trong DB test.
- [ ] **Step 4: Chạy** `dotnet run --project tests/AuthChecks -- schema` → Expected: lỗi biên dịch / FAIL vì chưa có `AuthSchema`.
- [ ] **Step 5: Viết `AuthSchema`**: `CREATE SCHEMA IF NOT EXISTS auth`; các bảng theo spec §5.1 + cột `kind VARCHAR(10) NOT NULL DEFAULT 'person'`; `username` duy nhất không phân biệt hoa thường (unique index trên `lower(username)`); `groups.name` unique; `group_permissions` PK `(group_id, permission)`, `level` CHECK `('view','edit')`, FK cascade; `users.group_id` FK `ON DELETE RESTRICT`; `status` CHECK 4 giá trị; `audit(id BIGSERIAL, at TIMESTAMPTZ DEFAULT now(), actor_id, actor_name, action, target, note)`. Seed 2 nhóm bằng `INSERT … ON CONFLICT (name) DO NOTHING`; quyền của "Chỉ xem" chèn chỉ khi nhóm vừa được tạo. Không dùng ký tự `{` `}` trong SQL nếu chạy qua EF (ở đây chạy bằng `NpgsqlCommand` nên không áp dụng).
- [ ] **Step 6: Chạy lại** → Expected: `ALL CHECKS PASSED`.
- [ ] **Step 7: Commit** `git add -- tests/AuthChecks backend/Auth/AuthSchema.cs .gitignore docs/superpowers/specs/2026-12-20-auth-login-design.md` rồi `git commit -m "feat(auth): schema auth + nen test AuthChecks" -- <các path trên>`.

### Task 2: Danh sách quyền và `PermissionSet`

**Files:**
- Create: `backend/Auth/Permissions.cs`, `tests/AuthChecks/PermissionChecks.cs`
- Modify: `backend/Auth/AuthSchema.cs` (seed "Chỉ xem" lấy từ `Permissions.Pages`), `tests/AuthChecks/SchemaChecks.cs`

**Interfaces:**
- Produces:
  - `enum PermLevel { View = 1, Edit = 2 }`
  - `record PermissionDef(string Key, string Label, string Module, bool Special)`
  - `static class Permissions { IReadOnlyList<PermissionDef> All; IReadOnlyList<PermissionDef> Pages; const string MachineControl = "machine.control"; const string AccountsManage = "accounts.manage"; static bool IsKnown(string key); }`
  - `sealed class PermissionSet { static PermissionSet Create(bool isAdmin, string kind, IEnumerable<(string Key, PermLevel Level)> grants); bool IsAdmin; bool Has(string key, PermLevel level); bool HasAny(PermLevel level, params string[] keys); bool HasAnyView; IReadOnlyDictionary<string, PermLevel> Grants; static readonly PermissionSet None; }`

Trang (khóa = id trong `frontend/src/modules.js`): module `fct`: `dashboard, analytics, pcb-search, cpk, txpower, improvements, invalid-results, pin-maintenance`; module `pc`: `pc-overview, pc-list, pc-disk-cleanup, command`; module `master`: `master/lines, master/stations, master/channels, master/buyers, master/model-groups, master/models, master/job-model-mapping, master/station-types, master/device-types, master/devices, pin-maintenance-config`. Đặc biệt: `machine.control` ("Điều khiển máy: gửi lệnh, gán, xóa máy"), `accounts.manage` ("Quản trị tài khoản"). Label tiếng Việt lấy theo label trong `modules.js`.

- [ ] **Step 1: Check thất bại**:
  - `edit_implies_view`: grants `{cpk: Edit}` → `Has("cpk", View)` true.
  - `view_not_edit`: grants `{cpk: View}` → `Has("cpk", Edit)` false.
  - `admin_has_everything`: `Create(true, "person", [])` → `Has("machine.control", Edit)` true.
  - `screen_drops_edit_and_special`: `Create(false, "screen", [(cpk, Edit), (machine.control, Edit), (accounts.manage, Edit)])` → `Has("cpk", View)` true, `Has("cpk", Edit)` false, `Has("machine.control", View)` false, `Has("accounts.manage", View)` false.
  - `screen_admin_group_still_view_only`: `Create(true, "screen", [])` → `IsAdmin` false, `Has("cpk", View)` true, `Has("cpk", Edit)` false.
  - `unknown_keys_ignored`: grant khóa lạ → không có trong `Grants`.
  - `has_any`: `{analytics: View}` → `HasAny(View, "dashboard", "analytics")` true.
  - `pages_match_modules_js`: đọc `frontend/src/modules.js` (đường dẫn tương đối từ repo root), regex `id: '([^']+)'` trong các `items` → tập id trang **bằng** tập khóa `Permissions.Pages`. (Giữ hai nơi đồng bộ.)
  - Thắt chặt `default_groups_seeded`: quyền của "Chỉ xem" = đúng mọi `Pages` mức `view`.
- [ ] **Step 2: Chạy** `dotnet run --project tests/AuthChecks -- permissions schema` → Expected: FAIL/biên dịch lỗi.
- [ ] **Step 3: Viết `Permissions.cs`** theo Interfaces. Admin + `screen` → coi như mọi trang mức View, không quyền đặc biệt.
- [ ] **Step 4: Chạy lại** → Expected: PASS.
- [ ] **Step 5: Commit** `feat(auth): danh sach quyen va PermissionSet`.

### Task 3: `AuthStore` — tài khoản, nhóm, nhật ký

**Files:**
- Create: `backend/Auth/AuthStore.cs`, `tests/AuthChecks/StoreChecks.cs`

**Interfaces:**
- Consumes: `AuthSchema`, `PermissionSet`, `Permissions`.
- Produces:
  - `class AuthRuleException(string code, string message) : Exception` — `Code`.
  - `record AuthUser(long Id, string Username, string FullName, string? Department, string? Email, string Status, string Kind, int? GroupId, string? GroupName, bool GroupIsAdmin, bool MustChangePassword, string SecurityStamp, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt)`
  - `record RegisterInput(string Username, string FullName, string? Department, string? Email, string Password)`
  - `enum LoginStatus { Ok, BadCredentials, Pending, Rejected, Locked, TemporarilyLocked }`
  - `record LoginResult(LoginStatus Status, AuthUser? User, DateTimeOffset? LockedUntil)`
  - `record GroupInfo(int Id, string Name, string? Description, bool IsAdmin, int MemberCount, IReadOnlyDictionary<string, PermLevel> Grants)`
  - `record AuditEntry(long Id, DateTimeOffset At, string? ActorName, string Action, string? Target, string? Note)`
  - `record Actor(long Id, string Username)`
  - `class AuthStore(NpgsqlDataSource ds, TimeProvider clock)`:
    - `Task<AuthUser> RegisterAsync(RegisterInput input)`
    - `Task<LoginResult> LoginAsync(string username, string password)`
    - `Task<AuthUser?> GetUserAsync(long id)`
    - `Task<PermissionSet> GetPermissionsAsync(AuthUser user)`
    - `Task ChangePasswordAsync(long userId, string oldPassword, string newPassword)`
    - `Task<IReadOnlyList<AuthUser>> ListUsersAsync(string? status)`
    - `Task ApproveAsync(Actor actor, long userId, int groupId)`; `Task RejectAsync(Actor actor, long userId)`; `Task LockAsync(Actor actor, long userId)`; `Task UnlockAsync(Actor actor, long userId)`; `Task SetGroupAsync(Actor actor, long userId, int groupId)`
    - `Task<string> ResetPasswordAsync(Actor actor, long userId)` — trả mật khẩu tạm 10 ký tự (bỏ ký tự dễ nhầm `0O1lI`), đặt `must_change_password`.
    - `Task<AuthUser> CreateScreenAsync(Actor actor, string username, string fullName, int groupId, string password)`
    - `Task RevokeSessionsAsync(Actor actor, long userId)` — đổi `security_stamp`.
    - `Task<IReadOnlyList<GroupInfo>> ListGroupsAsync()`; `Task<GroupInfo> CreateGroupAsync(Actor, string name, string? description, IReadOnlyDictionary<string, PermLevel> grants)`; `Task UpdateGroupAsync(Actor, int id, string name, string? description, IReadOnlyDictionary<string, PermLevel> grants)`; `Task DeleteGroupAsync(Actor, int id)`
    - `Task<AuthUser> CreateAdminAsync(string username, string fullName, string password)` — dùng cho CLI; tạo `active`, nhóm admin; nếu đã tồn tại thì báo lỗi `username_taken`.
    - `Task<IReadOnlyList<AuditEntry>> ListAuditAsync(int limit)`
    - `event Action<int>? GroupChanged` (hoặc `long GroupsVersion`) để cache quyền biết làm mới.

Mã lỗi (`AuthRuleException.Code`) và thông điệp: `username_taken` "Mã nhân viên đã được đăng ký", `weak_password` "Mật khẩu phải có ít nhất 8 ký tự", `missing_field` "Thiếu …", `bad_password` "Mật khẩu cũ không đúng", `not_found`, `bad_state` "Tài khoản không ở trạng thái phù hợp", `last_admin` "Không thể thực hiện: đây là quản trị viên cuối cùng đang hoạt động", `group_in_use` "Nhóm còn người dùng", `admin_group` "Không sửa/xóa được nhóm Quản trị", `group_name_taken`, `unknown_permission`.

- [ ] **Step 1: Check thất bại** (mỗi check dùng `TestDb.FreshAsync()`, `FakeTimeProvider` hoặc `TimeProvider` tự viết trong test):
  - `register_creates_pending`; `register_duplicate_case_insensitive` (`ABC` rồi `abc` → `username_taken`); `register_weak_password`.
  - `password_not_stored_plain`: `password_hash` không chứa mật khẩu và khác chuỗi rỗng.
  - `login_pending` → `Pending`; `login_rejected` → `Rejected`; `login_locked` → `Locked`; `login_wrong_password` → `BadCredentials`; `login_unknown_user` → `BadCredentials`.
  - `login_ok_updates_last_login_and_resets_failures`.
  - `five_failures_lock_15_minutes`: 5 lần sai → lần 6 (đúng mật khẩu) `TemporarilyLocked`, `LockedUntil = now+15m`; tiến đồng hồ 15 phút → `Ok`.
  - `screen_never_temporarily_locked`: tài khoản screen sai 10 lần → vẫn đăng nhập được bằng mật khẩu đúng.
  - `approve_sets_group_and_active`; `reject_pending`; `approve_non_pending_bad_state`.
  - `lock_changes_stamp`; `set_group_changes_stamp`; `reset_password_changes_stamp_and_must_change`; `change_password_clears_must_change`; `change_password_wrong_old`.
  - **Admin cuối**: `cannot_lock_last_admin`, `cannot_reject_last_admin` (n/a nếu active — trả `bad_state` hoặc `last_admin`, chấp nhận `last_admin`), `cannot_move_last_admin_to_normal_group`, `cannot_delete_admin_group`, `cannot_update_admin_group`, `second_admin_can_be_locked` (có 2 admin → khóa 1 được).
  - `delete_group_in_use`; `group_unknown_permission`; `group_update_changes_permissions`.
  - `screen_account_created_active_kind_screen`.
  - `audit_records_actions`: approve, lock, reset, group update đều có dòng audit với actor; không dòng nào chứa mật khẩu tạm.
  - `create_admin_cli_path`: `CreateAdminAsync` → user active, nhóm admin.
- [ ] **Step 2: Chạy** `dotnet run --project tests/AuthChecks -- store` → Expected: FAIL.
- [ ] **Step 3: Viết `AuthStore`**. Thao tác đổi trạng thái chạy trong transaction; kiểm tra "admin cuối" bằng `SELECT count(*) … FOR UPDATE` trên các admin active trong cùng transaction. Mọi thao tác quản trị ghi `auth.audit` trong cùng transaction. Băm mật khẩu bằng `PasswordHasher<AuthUser>`; `VerifyHashedPassword` trả `SuccessRehashNeeded` → cập nhật hash.
- [ ] **Step 4: Chạy lại** → Expected: PASS (cả `schema`, `permissions`).
- [ ] **Step 5: Commit** `feat(auth): AuthStore tai khoan, nhom, nhat ky`.

### Task 4: Cookie, chính sách cổng và middleware truy cập

**Files:**
- Create: `backend/Auth/AuthAttributes.cs`, `backend/Auth/AuthOptions.cs`, `backend/Auth/PortPolicy.cs`, `backend/Auth/AccessMiddleware.cs`, `backend/Auth/CookieSetup.cs`, `backend/Auth/LoginRateLimiter.cs`, `tests/AuthChecks/AccessChecks.cs`, `tests/AuthChecks/TestApp.cs`
- Modify: `tests/AuthChecks/AuthChecks.csproj` (thêm `Microsoft.AspNetCore.TestHost`)

**Interfaces:**
- Consumes: `AuthStore`, `PermissionSet`.
- Produces:
  - Attributes (Class|Method, AllowMultiple=false): `MachineApiAttribute`; `RequirePermissionAttribute(PermLevel level, params string[] keys)`; `RequireLoginAttribute`; `PublicApiAttribute`.
  - `class PortOptions { int MachinePort = 5000; int WebPort = 5100; string Mode = "log"; string[] MachineBind = ["10.224.189.245", "127.0.0.1"]; }` (section `Ports`)
  - `class AuthOptions { string[] AllowedOrigins; string? ServiceKey; string[] ServiceViewPermissions; }` (section `Auth`)
  - `enum PortDecision { Continue, ContinueAndRecord, NotFound }`; `static class PortPolicy { static PortDecision Decide(bool isMachinePort, bool endpointIsMachineApi, bool isEnforce); }`
  - `class MachinePortLog` (singleton): `void Record(string method, string route, string localIp, string remoteIp, bool isMachineApi)` — gộp theo (method, route, localIp, isMachineApi) và ghi 1 dòng log/khóa/giờ kèm số lần + vài IP gọi; `IReadOnlyList<…> Snapshot()` cho test và cho endpoint admin.
  - `static class AuthHttp { const string ItemIsMachinePort = "pms2.machinePort"; static bool IsMachinePort(HttpContext ctx); static PermissionSet Permissions(HttpContext ctx); static Actor? Actor(HttpContext ctx); }`
  - `static class CookieSetup { static void Configure(CookieAuthenticationOptions o); static ClaimsPrincipal CreatePrincipal(AuthUser u); }` — claims: `uid`, `name`, `kind`, `stamp`, `chk` (unix giây lần kiểm tra cuối), `mcp` (must change password).
  - `class AccessMiddleware(RequestDelegate next, …)` — dùng bằng `app.UseMiddleware<AccessMiddleware>()` sau `UseRouting` + `UseAuthentication`.
  - `class LoginRateLimiter { bool TryAcquire(string ip); }` (10 / 5 phút / IP).

Thứ tự xử lý trong `AccessMiddleware` (request trên cổng nào thì lấy từ `HttpContext.Connection.LocalPort`):
1. Cổng máy: đặt `Items[ItemIsMachinePort] = true`; `Decide(...)`: endpoint `[MachineApi]` → Continue (không cần đăng nhập) và nếu `Mode=log` thì `Record` (để thấy IP cục bộ); không phải `[MachineApi]`: `log` → ContinueAndRecord (chạy như hôm nay), `enforce` → 404. File tĩnh `/uploads`, `/swagger` coi như không phải API máy.
2. Cổng web: khóa dịch vụ (header khớp `ServiceKey`, `RemoteIpAddress` loopback, method GET/HEAD) → principal dịch vụ với `PermissionSet` chỉ View theo `ServiceViewPermissions`; header khớp nhưng sai IP hoặc không phải GET → 401/403.
3. Cổng web, không phải GET/HEAD/OPTIONS, không phải dịch vụ: thiếu `X-PMS2: 1` → 403 `csrf`.
4. `[PublicApi]` → Continue.
5. Chưa đăng nhập → 401 `not_logged_in`.
6. `mcp` = true → chỉ cho `GET /api/auth/me`, `POST /api/auth/change-password`, `POST /api/auth/logout`; còn lại 403 `must_change_password`.
7. `[RequirePermission(level, keys)]` → `HasAny(level, keys)` hoặc 403 `forbidden`; `[RequireLogin]` → `HasAnyView` hoặc 403; không có attribute nào (kể cả endpoint chỉ `[MachineApi]`) → chỉ admin. `/uploads/*` → View `improvements`; `/swagger*` → admin.
8. Quyền lấy từ cache theo nhóm (làm mới khi `AuthStore` báo nhóm đổi; hết hạn 30 s).

Kiểm tra lại phiên (`CookieAuthenticationEvents.OnValidatePrincipal`): nếu `now - chk > 30 s` → `store.GetUserAsync(uid)`; null / `status != active` / `stamp` khác → `RejectPrincipal()` + `SignOutAsync`; ngược lại thay principal mới (cập nhật `chk`, `mcp`) và `ShouldRenew = true`. `OnRedirectToLogin` → 401 JSON; `OnRedirectToAccessDenied` → 403 JSON.

`TestApp` dựng app tối thiểu bằng `TestServer`: cookie auth thật + `AccessMiddleware` + vài endpoint giả gắn attribute (`/m` `[MachineApi]`, `/v` `[RequirePermission(View,"cpk")]`, `/e` `[RequirePermission(Edit,"cpk")]`, `/l` `[RequireLogin]`, `/p` `[PublicApi]` đăng nhập thử, `/n` không attribute), một middleware test đặt `Connection.LocalPort` / `LocalIpAddress` / `RemoteIpAddress` từ header `X-Test-Port` / `X-Test-Local` / `X-Test-Remote`, `AuthStore` trên DB test, `TimeProvider` giả.

- [ ] **Step 1: Check thất bại**:
  - `port_policy_table`: `Decide` cho cả 6 tổ hợp (máy/web × machineApi × log/enforce) — web luôn Continue; máy+machineApi → Continue; máy+không machineApi → log: ContinueAndRecord, enforce: NotFound.
  - `machine_port_anonymous_machine_api` (`/m` trên 5000 → 200 không cookie).
  - `log_mode_allows_and_records` (`/v` trên 5000, log → 200; `Snapshot` có dòng `/v` kèm IP cục bộ).
  - `enforce_mode_404` (`/v` trên 5000, enforce → 404).
  - `web_requires_login` (`/v` trên 5100 không cookie → 401 JSON code `not_logged_in`).
  - `view_vs_edit` (user nhóm `{cpk: View}`: `/v` 200, `/e` 403 `forbidden`).
  - `no_attribute_admin_only` (`/n`: user thường 403, admin 200).
  - `csrf_header_required` (POST `/e` có quyền nhưng thiếu `X-PMS2` → 403 `csrf`; có header → 200).
  - `locked_user_rejected_after_recheck`: đăng nhập, khóa bằng store, tiến đồng hồ 31 s → `/v` 401.
  - `reset_password_kills_session` (tương tự với `ResetPasswordAsync`).
  - `group_change_applies`: sửa nhóm bỏ `cpk` → `/v` 403 không cần chờ 30 s.
  - `must_change_password_blocks_other_routes`.
  - `service_key_loopback_get_ok` (GET `/v` với khóa, remote 127.0.0.1, `ServiceViewPermissions=["cpk"]` → 200); `service_key_remote_ip_rejected` (remote 10.7.1.5 → 401); `service_key_cannot_post` (POST `/e` → 403); `service_key_wrong_key` → 401.
  - `screen_session_persistent_365_days`: đăng nhập tài khoản screen → cookie có `expires` ≈ 365 ngày; person → cookie phiên (không `expires`) và ticket 12 h.
  - `rate_limiter_per_ip`: 10 lần trong 5 phút OK, lần 11 false; IP khác vẫn OK.
- [ ] **Step 2: Chạy** `dotnet run --project tests/AuthChecks -- access` → Expected: FAIL.
- [ ] **Step 3: Viết các file `backend/Auth/*` của task** theo Interfaces và thứ tự trên.
- [ ] **Step 4: Chạy lại** → Expected: PASS; chạy cả bộ `dotnet run --project tests/AuthChecks` → `ALL CHECKS PASSED`.
- [ ] **Step 5: Commit** `feat(auth): cookie, chinh sach cong, AccessMiddleware`.

### Task 5: API đăng nhập và quản trị tài khoản

**Files:**
- Create: `backend/Controllers/AuthController.cs`, `backend/Controllers/AccountsController.cs`, `tests/AuthChecks/ApiChecks.cs`
- Modify: `tests/AuthChecks/TestApp.cs` (cho phép nạp controller thật của backend)

**Interfaces:**
- Consumes: `AuthStore`, `CookieSetup`, `LoginRateLimiter`, `AuthHttp`, `MachinePortLog`.
- Produces (route gốc `api/auth`, `api/accounts`; JSON camelCase):
  - `POST api/auth/login` `[PublicApi]` body `{username, password}` → 200 `Me`; lỗi 401 `bad_credentials` "Sai mã nhân viên hoặc mật khẩu", 403 `pending`/`rejected`/`locked`, 429 `temporarily_locked` (kèm `lockedUntil`), 429 `rate_limited`.
  - `POST api/auth/register` `[PublicApi]` body `RegisterInput` → 201 `{message: "Đã gửi đăng ký, chờ quản trị viên duyệt"}`; 409 `username_taken`; 400 `weak_password`/`missing_field`.
  - `POST api/auth/logout` `[PublicApi]` → 204.
  - `GET api/auth/me` `[RequireLogin]`* → `Me { id, username, fullName, kind, groupName, isAdmin, mustChangePassword, permissions: { key: "view"|"edit" } }` (*cho phép cả khi `mcp`; người không có quyền Xem nào vẫn gọi được — dùng `[PublicApi]` + tự kiểm tra đăng nhập, trả 401 nếu chưa đăng nhập).
  - `POST api/auth/change-password` body `{oldPassword, newPassword}` → 204; sau đó đăng nhập lại cookie mới (stamp đổi).
  - `GET api/auth/permissions` `[PublicApi]` → danh sách `PermissionDef` (cho bảng tích quyền).
  - `api/accounts/*` toàn bộ `[RequirePermission(Edit, "accounts.manage")]`: `GET users?status=`, `POST users/{id}/approve {groupId}`, `POST users/{id}/reject`, `POST users/{id}/lock`, `POST users/{id}/unlock`, `POST users/{id}/group {groupId}`, `POST users/{id}/reset-password` → `{temporaryPassword}`, `POST users/{id}/revoke`, `POST screens {username, fullName, groupId, password}`, `GET groups`, `POST groups`, `PUT groups/{id}`, `DELETE groups/{id}`, `GET audit?limit=200`, `GET machine-port-log` (snapshot `MachinePortLog`).
  - `AuthRuleException` → 400/404/409 với `{code, message}` (404 cho `not_found`, 409 cho `username_taken`/`group_name_taken`/`last_admin`/`group_in_use`/`admin_group`, còn lại 400).

- [ ] **Step 1: Check thất bại** (qua `TestServer`, cổng web, header `X-PMS2: 1`):
  - `register_then_login_pending` (register 201 → login 403 `pending`).
  - `approve_then_login_ok_me` (admin approve → login 200 → `me` có quyền của nhóm).
  - `login_bad_credentials_401_message_vi`.
  - `login_temporarily_locked_429`.
  - `screen_login_rate_limited_429`.
  - `accounts_requires_accounts_manage` (user thường → 403).
  - `reset_password_returns_temp_once_and_forces_change` (login bằng mật khẩu tạm → `me.mustChangePassword` true; gọi `/v` → 403 `must_change_password`; change-password → 204 → `/v` hợp lệ theo quyền).
  - `last_admin_409` (admin tự khóa mình khi là admin duy nhất).
  - `logout_clears_cookie`.
  - `me_401_without_cookie`.
- [ ] **Step 2: Chạy** `dotnet run --project tests/AuthChecks -- api` → Expected: FAIL.
- [ ] **Step 3: Viết hai controller.** Đăng nhập: kiểm `LoginRateLimiter` trước khi gọi store với tài khoản `screen` (bằng cách: gọi store, nếu user là screen và đăng nhập sai thì trừ lượt; nếu limiter hết lượt thì 429 trước khi xác minh mật khẩu); `SignInAsync` với `IsPersistent=true, ExpiresUtc=now+365d` cho screen, `IsPersistent=false` cho person.
- [ ] **Step 4: Chạy lại** → Expected: PASS; cả bộ PASS.
- [ ] **Step 5: Commit** `feat(auth): API dang nhap, dang ky, quan tri tai khoan`.

### Task 6: Kiểm kê API máy + gắn quyền cho mọi controller hiện có

**Files:**
- Create: `docs/superpowers/specs/2026-12-20-machine-api-inventory.md`, `tests/AuthChecks/CoverageChecks.cs`
- Modify: mọi file trong `backend/Controllers/` (hiện có 11 controller), `backend/Hubs/*` (không đổi logic), `backend/Controllers/CommandController.cs` (giới hạn lệnh trên cổng máy)

**Interfaces:**
- Consumes: attributes Task 4, `AuthHttp.IsMachinePort`.
- Produces: mọi action có ít nhất một trong `[MachineApi]`, `[RequirePermission]`, `[RequireLogin]`, `[PublicApi]` (ở action hoặc controller).

- [ ] **Step 1: Kiểm kê.** Grep mọi chuỗi `/api/` và `hubs/` trong `Backup_Log2/` (mọi thư mục nguồn, kể cả `.claude/worktrees/*` đang có — liệt kê theo phiên bản), `D:\1. Project\LineMonitor\src` và các chương trình khác trỏ `:5000` (grep `10.224.189.245:5000`, `:5000` trong `D:\1. Project`, bỏ qua `node_modules`, `bin`, `obj`). Ghi bảng (method, route, chương trình gọi, file:dòng) vào file inventory. Với `share-log-folders` xác định bên gọi (web hay máy).
- [ ] **Step 2: Check thất bại `CoverageChecks`**:
  - `every_action_annotated`: reflection qua mọi `ControllerBase` trong assembly backend, mọi public action có `Http*Attribute` → có attribute nào đó trong 4 loại (action hoặc controller). In danh sách action thiếu.
  - `inventory_routes_are_machine_api`: với mỗi dòng của inventory (đọc file markdown, bảng `| METHOD | route |`), tìm action khớp (template route + method, cả tiền tố `api/` và `api/v1/`) → có `[MachineApi]`.
  - `dangerous_actions_need_machine_control`: `CommandController` send/change-model/restart/update, `MachinesController` assign/delete, `LogShareController` (nếu web gọi) → `RequirePermission` chứa `machine.control` mức Edit.
  - `writes_need_edit`: mọi action POST/PUT/PATCH/DELETE có `RequirePermission` thì mức là Edit (trừ action chỉ `[MachineApi]` và các action trong `AuthController`).
- [ ] **Step 3: Chạy** `dotnet run --project tests/AuthChecks -- coverage` → Expected: FAIL (liệt kê action thiếu).
- [ ] **Step 4: Gắn attribute** theo quy tắc: xác định trang nào dùng endpoint bằng cách grep frontend (`services/api.js` → component); GET dùng nhiều trang → `RequirePermission(View, <các trang>)`; danh sách master (lines/stations/channels/models/buyers/…) mà gần như mọi trang đều đọc → `[RequireLogin]` cho GET; ghi → Edit của trang master tương ứng; `PinMaintenance` cấu hình/BOM/jig → `pin-maintenance-config`, reset/status/history → `pin-maintenance`; `DiskCleanup` → `pc-disk-cleanup`; `Machines` GET → View `pc-list`,`pc-overview`,`command`; `Command` GET connections/status → View `command`; các endpoint trong inventory thêm `[MachineApi]` (giữ thêm `RequirePermission` nếu web cũng dùng).
- [ ] **Step 5: Giới hạn lệnh trên cổng máy**: trong `CommandController.SendCommand`, nếu `AuthHttp.IsMachinePort(HttpContext)` và `req.Command` khác `"model.change"` (so sánh không phân biệt hoa thường) → 403 `{code:"machine_port_command", message:"Lệnh này chỉ gửi được từ web khi đã đăng nhập"}`. Check `machine_port_only_model_change` (qua TestServer nạp `CommandController` thật với service giả, hoặc tách hàm thuần `CommandPortRule.Allowed(bool isMachinePort, string command)` và test hàm đó + 1 check reflection rằng `SendCommand` gọi nó).
- [ ] **Step 6: Chạy lại** cả bộ → Expected: `ALL CHECKS PASSED`. `dotnet build backend` → 0 lỗi.
- [ ] **Step 7: Commit** `feat(auth): gan quyen cho moi controller, kiem ke API may`.

### Task 7: Nối vào `Program.cs` — 2 cổng, CORS, schema, lệnh `create-admin`

**Files:**
- Create: `backend/Auth/AdminCli.cs`, `tests/AuthChecks/StartupChecks.cs`
- Modify: `backend/Program.cs`, `backend/appsettings.json`, `backend/appsettings.Local.example.json`

**Interfaces:**
- Consumes: mọi thứ ở trên.
- Produces: `static class AdminCli { static Task<int> RunAsync(string[] args, IConfiguration config); }`; `static class AuthStartup { static void AddPms2Auth(this WebApplicationBuilder b, string connectionString); static void UsePms2Auth(this WebApplication app); static void ConfigurePorts(KestrelServerOptions o, PortOptions p); }`

- [ ] **Step 1: Check thất bại `StartupChecks`**:
  - `ports_log_mode`: `ConfigurePorts` với `Mode=log` → danh sách endpoint nghe gồm `0.0.0.0:5000` và `0.0.0.0:5100` (kiểm qua một `IListenRecorder` hoặc tách hàm thuần `PortBindings(PortOptions) -> IReadOnlyList<(string Address, int Port)>`).
  - `ports_enforce_mode`: → `10.224.189.245:5000`, `127.0.0.1:5000`, `0.0.0.0:5100`.
  - `cors_origins_from_config`: origin trong `Auth:AllowedOrigins` được phép kèm credentials; origin lạ không có header `Access-Control-Allow-Origin` (TestServer với pipeline từ `UsePms2Auth`).
  - `create_admin_cli`: `AdminCli.RunAsync(["create-admin", "--username", "a1", "--full-name", "A", "--password-stdin"], config)` với stdin giả → exit 0, user admin tồn tại; chạy lần 2 → exit khác 0, thông báo đã tồn tại.
- [ ] **Step 2: Chạy** `dotnet run --project tests/AuthChecks -- startup` → Expected: FAIL.
- [ ] **Step 3: Sửa `Program.cs`**:
  - Đầu file (sau đọc cấu hình): `if (args.FirstOrDefault() == "create-admin") return await AdminCli.RunAsync(args, builder.Configuration);` (đổi top-level thành trả `int` nếu cần). Không có `--password-stdin` thì đọc mật khẩu từ console không hiện ký tự, hỏi 2 lần.
  - Thay `UseUrls("http://0.0.0.0:5000")` bằng `ConfigureKestrel(o => AuthStartup.ConfigurePorts(o, ports))`.
  - `AddPms2Auth`: đăng ký `NpgsqlDataSource` riêng cho auth (`MaxPoolSize = 5`), `AuthStore`, `TimeProvider.System`, cache quyền, `MachinePortLog`, `LoginRateLimiter`, cookie auth (`CookieSetup.Configure`), options `Ports`/`Auth`.
  - Thay policy CORS "AllowFrontend" (đang cho mọi origin) bằng `WithOrigins(Auth:AllowedOrigins)` + `AllowCredentials` + `AllowAnyHeader/Method`.
  - Pipeline: `UseCors` → `UseRouting` → `UseAuthentication` → `UseMiddleware<AccessMiddleware>` → `UseStaticFiles` (uploads) → `UseAuthorization` → map controllers/hubs. `MapHub<CommandHub>` thêm metadata `MachineApiAttribute`; `MapHub<ProductionHub>` thêm `MachineApiAttribute` và `RequireLoginAttribute`. Swagger giữ nhưng middleware chặn theo §4.
  - Gọi `AuthSchema.EnsureAsync` trong khối khởi tạo DB (try/catch riêng, log lỗi, không làm hỏng phần còn lại).
  - `appsettings.json`: `"Ports": {"MachinePort":5000,"WebPort":5100,"Mode":"log","MachineBind":["10.224.189.245","127.0.0.1"]}`, `"Auth": {"AllowedOrigins":[…3 origin…],"ServiceViewPermissions":["dashboard","analytics","pcb-search","cpk","txpower","improvements","invalid-results","pin-maintenance"]}`; `ServiceKey` chỉ ở `appsettings.Local.json` (ví dụ trống trong `.example`).
- [ ] **Step 4: Chạy lại** cả bộ → PASS; `dotnet build backend -c Release` → 0 lỗi. Chạy thử bản build ở **cổng khác** để không đụng service đang chạy: `$env:Ports__MachinePort=5900; $env:Ports__WebPort=5910; dotnet run --project backend --no-launch-profile` với `ConnectionStrings__DefaultConnection` trỏ DB test 5441 (backend sẽ tạo bảng public trên DB test — chấp nhận vì là cluster tạm; dùng DB riêng `pms2_smoke`). Expected: `GET :5910/api/auth/me` → 401; `POST :5900/api/v1/master/channels/heartbeat` (body tối thiểu) không bị 401/404 vì auth; dừng tiến trình đã khởi chạy (đúng PID).
- [ ] **Step 5: Commit** `feat(auth): noi auth vao Program, 2 cong, create-admin`.

### Task 8: Frontend — cổng đăng nhập, gọi API có cookie, lọc menu

**Files:**
- Create: `frontend/src/auth/permissions.js`, `frontend/src/auth/permissions.test.mjs`, `frontend/src/auth/AuthContext.jsx`, `frontend/src/services/auth.js`, `frontend/src/components/Login.jsx`, `frontend/src/components/ChangePassword.jsx`, `frontend/src/components/NoAccess.jsx`
- Modify: `frontend/src/services/api.js`, `frontend/src/services/signalr.js`, `frontend/src/main.jsx` hoặc `App.jsx`, `frontend/src/components/Header.jsx`, `Home.jsx`, `Sidebar.jsx`, `Improvements.jsx`, `ReportsModal.jsx` (qua `ReportsApi.fileUrl`), `frontend/package.json` (script `"test": "node --test src/auth"`)

**Interfaces:**
- Consumes: API Task 5 (`Me`, `permissions` map).
- Produces:
  - `permissions.js`: `canView(me, pageId) -> bool`, `canEdit(me, pageId) -> bool`, `hasSpecial(me, key) -> bool`, `visibleModules(modules, me) -> modules đã lọc item (bỏ module rỗng)`, `firstAllowedTab(modules, me) -> string | null`. Admin: mọi thứ true; `me.permissions[key]` là `"view"|"edit"`.
  - `AuthContext`: `AuthProvider` (gọi `GET /api/auth/me` khi tải; trạng thái `loading | anonymous | mustChange | ready`), `useAuth() -> { me, refresh, logout }`, `useCan(pageId) -> { view, edit }`.
  - `services/auth.js`: `AuthApi.{login, register, logout, me, changePassword, permissions}`, `AccountsApi.*` theo Task 5.
  - `API_ORIGIN = http://${hostname}:5100` dùng chung ở `api.js`, `signalr.js`, `Improvements.jsx` (`assetUrl`), `ReportsApi.fileUrl`.

- [ ] **Step 1: Test thất bại `permissions.test.mjs`** (node:test + assert): `admin_sees_all`; `view_only_cannot_edit`; `module_hidden_when_no_pages` (me chỉ có `cpk` → chỉ module `fct` với 1 item); `special_requires_grant` (`hasSpecial(me,'machine.control')` false khi không có); `first_allowed_tab` (trả `cpk`); `unknown_page_denied`. Import `MODULES` thật từ `../modules.js` (nếu `modules.js` import `lucide-react` làm node lỗi, tách dữ liệu id ra hoặc test với MODULES giả cùng hình dạng — ghi Ruling).
- [ ] **Step 2: Chạy** `cd frontend; npm test` → Expected: FAIL.
- [ ] **Step 3: Viết `permissions.js`** → `npm test` PASS.
- [ ] **Step 4: Nối giao diện**:
  - `api.js`: `baseURL = ${API_ORIGIN}/api/v1`, `withCredentials: true`, header mặc định `X-PMS2: 1`; interceptor: 401 → `window.dispatchEvent(new Event('pms2:unauthorized'))`; 403 code `must_change_password` → `pms2:must-change`; 403 `forbidden` → thông báo "Bạn không có quyền thực hiện thao tác này" (dùng cơ chế toast/alert hiện có nếu có, không thì `alert`).
  - `signalr.js`: hub `${API_ORIGIN}/hubs/production`, `withCredentials: true`; chỉ khởi động khi đã đăng nhập.
  - `Improvements.jsx`: `assetUrl` dùng `API_ORIGIN`; `fetch(..., { credentials: 'include' })`.
  - `AuthProvider` bọc `App`: `loading` → màn chờ; `anonymous` → `Login`; `mustChange` → `ChangePassword` (bắt buộc); `ready` → App.
  - `Login.jsx`: 2 tab Đăng nhập / Đăng ký (mã nhân viên, họ tên, bộ phận, email tùy chọn, mật khẩu + nhập lại); hiện thông báo theo `code` (pending: "Tài khoản đang chờ duyệt", rejected, locked, temporarily_locked kèm giờ mở, rate_limited). Phong cách Tailwind giống `Home.jsx`.
  - `Header.jsx`: tên, nhóm, menu "Đổi mật khẩu", "Đăng xuất".
  - `Home.jsx`/`Sidebar.jsx`: dùng `visibleModules`; vào `#trang` không có quyền → `NoAccess`; trang mặc định = `firstAllowedTab`.
- [ ] **Step 5: Build** `cd frontend; npm run build` → Expected: build OK, không lỗi. `npm run lint` không lỗi mới.
- [ ] **Step 6: Kiểm tra tay bằng dev server cổng khác** (không đụng :3000): chạy backend thử như Task 7 Step 4 (cổng 5900/5910) và `npx vite --port 3910` với biến môi trường cho `API_ORIGIN` trỏ 5910 (thêm `import.meta.env.VITE_API_PORT` mặc định `5100`). Đăng ký → bị báo chờ duyệt; tạo admin bằng `create-admin`, đăng nhập, thấy menu đủ. Dừng các tiến trình đã khởi chạy.
- [ ] **Step 7: Commit** `feat(auth-ui): dang nhap, dang ky, loc menu theo quyen`.

### Task 9: Frontend — ẩn nút sửa theo quyền + module "Quản trị"

**Files:**
- Create: `frontend/src/components/AdminUsers.jsx`, `AdminGroups.jsx`, `AdminAudit.jsx`
- Modify: `frontend/src/modules.js` (module `admin`), `frontend/src/App.jsx` (route trang admin), `backend/Auth/Permissions.cs` + check `pages_match_modules_js` (trang admin không phải quyền trang — xem dưới), các component có nút ghi: `MasterData.jsx`, `CommandControl.jsx`, `PinMaintenance.jsx`, `Improvements.jsx`, `DiskCleanup.jsx`, `PcMonitor.jsx`, `InvalidPcbResults.jsx`, `Cpk.jsx`/khác nếu có nút ghi.

**Interfaces:**
- Consumes: `useCan`, `hasSpecial`, `AccountsApi`.
- Produces: module `{ id: 'admin', title: 'Quản Trị', requires: 'accounts.manage', groups: [{ label: 'Tài khoản', items: [admin/users, admin/groups, admin/audit] }] }`; `visibleModules` hiểu thuộc tính `requires` (quyền đặc biệt thay cho quyền trang); `pages_match_modules_js` bỏ qua module có `requires`.

- [ ] **Step 1: Test thất bại** (node): `admin_module_requires_accounts_manage` (me không có → không thấy module admin; có → thấy 3 trang). Chạy `npm test` → FAIL.
- [ ] **Step 2: Sửa `permissions.js` + `modules.js`** → PASS; `dotnet run --project tests/AuthChecks -- permissions` vẫn PASS.
- [ ] **Step 3: Trang quản trị**:
  - `AdminUsers`: tab "Chờ duyệt" (bảng: mã, họ tên, bộ phận, email, ngày đăng ký; nút Duyệt có chọn nhóm, Từ chối), tab "Tất cả" (lọc trạng thái; đổi nhóm, Khóa/Mở khóa, Đặt lại mật khẩu → hộp thoại hiện mật khẩu tạm một lần với nút sao chép, Đăng xuất mọi nơi), nút "Tạo tài khoản màn hình". Lỗi hiện `message` từ API.
  - `AdminGroups`: danh sách nhóm; form tên/mô tả + bảng tích theo module: mỗi trang 2 ô Xem/Sửa (tích Sửa tự tích Xem), 2 dòng quyền đặc biệt; nhóm Quản trị chỉ xem.
  - `AdminAudit`: bảng 200 dòng mới nhất; khối "Gọi lạ trên cổng máy" từ `machine-port-log`.
- [ ] **Step 4: Ẩn nút ghi**: trong từng component liệt kê, mọi nút/biểu mẫu dẫn tới POST/PUT/PATCH/DELETE chỉ hiện khi `useCan(<trang>).edit` (hoặc `hasSpecial(me,'machine.control')` với lệnh máy/gán/xóa máy). Không đổi logic khác.
- [ ] **Step 5: Build + lint** → OK; kiểm tra tay như Task 8 Step 6 với user nhóm "Chỉ xem": không thấy nút sửa, không thấy module Quản trị.
- [ ] **Step 6: Commit** `feat(auth-ui): module Quan tri, an nut sua theo quyen`.

### Task 10: PM-AI dùng khóa dịch vụ

**Files (repo `D:\1. Project\PM-AI`, nhánh mới `pms2-auth` tạo từ `zalo-bot`):**
- Modify: `pmai/config.py` (thêm `pms2_service_key` từ `PMAI_PMS2_SERVICE_KEY`, mặc định `""`), `pmai/quality/pms2.py` (`Pms2Client(base_url, timeout=20.0, client=None, service_key="")` gửi header `X-Service-Key` khi khác rỗng), 3 chỗ tạo `Pms2Client` (`etl/__main__.py`, `quality/compare.py`, `web/app.py`) truyền `settings.pms2_service_key`; `.env.example` nếu có; README (một dòng).
- Test: `tests/test_pms2.py` (hoặc file test hiện có của `Pms2Client`).

**Interfaces:**
- Consumes: khóa dịch vụ Task 4/7.
- Produces: PM-AI gọi `PMAI_PMS2_URL` (sẽ đổi sang `http://127.0.0.1:5100` lúc triển khai) kèm header.

- [ ] **Step 1: Test thất bại**: `test_client_sends_service_key` (httpx `MockTransport` ghi request → header `X-Service-Key: k`); `test_client_without_key_sends_no_header`; `test_settings_reads_service_key` (env `PMAI_PMS2_SERVICE_KEY`).
- [ ] **Step 2: Chạy** `uv run pytest tests/test_pms2.py -q` → FAIL.
- [ ] **Step 3: Sửa** theo Interfaces. Không log giá trị khóa.
- [ ] **Step 4: Chạy** test file → PASS; `uv run pytest -q` toàn bộ → PASS (398 + mới).
- [ ] **Step 5: Commit** (PM-AI) `feat: gui khoa dich vu khi goi PMSystem2`.

### Task 11: Hướng dẫn triển khai

**Files:**
- Create: `docs/deploy-auth.md`

- [ ] **Step 1: Viết hướng dẫn** (tiếng Việt), mỗi bước có lệnh chính xác và cách kiểm tra:
  1. Mở firewall TCP 5100 cho cả hai mạng (lệnh `New-NetFirewallRule`).
  2. Sinh khóa dịch vụ (ví dụ `[Convert]::ToBase64String((1..32 | % { Get-Random -Max 256 }) -as [byte[]])` — hoặc dùng `RandomNumberGenerator`), ghi vào `backend/appsettings.Local.json` (`Auth:ServiceKey`) và `PM-AI/.env` (`PMAI_PMS2_SERVICE_KEY`, `PMAI_PMS2_URL=http://127.0.0.1:5100`).
  3. Ghi lại số liệu trước triển khai: số bản ghi `pcb_results` 10 phút gần nhất, số máy `is_connected`.
  4. Triển khai backend (`deploy-backend.ps1`, `Ports:Mode=log`), chạy `create-admin`, tạo tài khoản màn hình cho các màn hình ở line.
  5. Triển khai frontend (`deploy-frontend.ps1`), khởi động lại `pmai-web`.
  6. Kiểm tra sau triển khai: số bản ghi/10 phút và số máy kết nối không giảm; dashboard cập nhật trực tiếp; LineMonitor đổi model được; PM-AI trả lời số liệu NTF; trang Nhật ký → "Gọi lạ trên cổng máy".
  7. Sau 1–2 tuần không còn dòng lạ (hoặc đã bổ sung `[MachineApi]`) và không còn API máy đến qua 10.7.12.61 → đổi `Ports:Mode` sang `enforce`, khởi động lại backend, kiểm tra lại mục 6.
  8. Quay lui: đặt lại bản build cũ (giữ bản `publish` trước đó) — mô tả cách sao lưu thư mục publish trước bước 4.
- [ ] **Step 2: Commit** `docs(auth): huong dan trien khai`.
- [ ] **Step 3: Báo anh và hỏi** có triển khai không (khởi động lại backend + frontend + pmai-web) — **không tự chạy**.
