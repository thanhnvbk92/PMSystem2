# Thiết kế: Đăng nhập, đăng ký có duyệt và phân quyền theo nhóm cho FCT System

**Ngày:** 2026-12-20
**Trạng thái:** Chờ duyệt bản cuối (đã qua soát độc lập; 3 câu hỏi mở đã được anh trả lời 2026-12-20)
**Phạm vi:** PMSystem2 (backend .NET 10 + frontend React). Chỉnh nhỏ ở PM-AI để không mất
quyền đọc số liệu. Backup_Log2, LineMonitor: **không sửa**.

---

## 1. Ý định & lý do

Web FCT System (:3000) và backend (:5000) hiện **không có đăng nhập**: ai trong mạng cũng xem được
mọi trang và gọi thẳng được các API nguy hiểm (xóa máy, gửi lệnh restart/update, sửa master data).
Anh (chủ hệ thống) muốn:

- mọi người dùng web phải **đăng nhập**, tài khoản do **PMSystem2 tự quản lý**;
- người dùng **tự đăng ký**, tài khoản chỉ dùng được **sau khi admin duyệt**;
- admin **phân quyền theo nhóm** (cách C): tạo nhóm, tích bảng quyền Xem/Sửa theo trang cho nhóm,
  mỗi người thuộc một nhóm;
- **~450 máy FCT (Backup_Log2) và LineMonitor vẫn đẩy dữ liệu như cũ, không cần đăng nhập, không
  phải cập nhật phần mềm**.

Đây là dự án 1 trong 2. Dự án 2 (sau) là module **PM-AI Trợ lý** (chat + cài đặt Zalo, viết bằng
React trong FCT System) chạy trên nền đăng nhập này — PM-AI sẽ nhận diện người dùng bằng chính
cookie đăng nhập FCT (xem §9).

## 2. Mục tiêu / Không làm / Thất bại nếu

**Mục tiêu**
- Đăng nhập bằng cookie phiên; đăng ký → chờ duyệt → admin duyệt kèm chọn nhóm / từ chối.
- Nhóm quyền do admin định nghĩa; quyền Xem/Sửa theo từng trang + 2 quyền đặc biệt.
- Backend **tự kiểm tra quyền** trên mọi API của người dùng; giao diện chỉ ẩn những gì không được dùng.
- Tách **2 cổng**: :5000 chỉ cho máy, cổng web mới (:5100) cho người dùng.
- Khóa tài khoản có hiệu lực trong vòng ≤ 30 giây.

**Không làm (lần này)**
- HTTPS, email (xác nhận / quên mật khẩu qua email), đăng nhập domain AD, 2FA.
- Giới hạn dữ liệu theo line (người A chỉ xem line 1) — quyền theo **trang**, không theo dữ liệu.
- Khóa riêng cho từng máy FCT (giai đoạn 2, ghi ở §10).
- Module PM-AI (dự án 2).

**Thất bại nếu (dù chạy "đúng")**
- Bất kỳ máy FCT / LineMonitor nào **ngừng đẩy được dữ liệu** hoặc mất kết nối nhận lệnh.
- Admin tự khóa mình / xóa nhóm admin và **không còn ai quản trị được**.
- Bot/AI của PM-AI mất số liệu NTF/RTY sau khi bật đăng nhập.
- Mật khẩu bị lưu dạng đọc được, hoặc lộ trong log.

## 3. Cách tiếp cận (đã chọn)

| Cách | Đánh đổi | Chọn |
|---|---|---|
| **1. Cookie phiên + bảng tài khoản tự viết gọn** (ASP.NET Core cookie authentication, băm mật khẩu bằng `PasswordHasher<T>` của Microsoft) | Kiểm tra lại DB định kỳ → khóa có hiệu lực ngay; cookie HttpOnly (JS không đọc được); SignalR dùng cookie sẵn; PM-AI dùng chung được cookie (cùng máy chủ) | ✅ |
| 2. JWT lưu ở trình duyệt | Khóa tài khoản không có hiệu lực tới khi token hết hạn; token JS đọc được; SignalR phải gắn token vào URL | ✗ |
| 3. ASP.NET Core Identity đầy đủ | ~7 bảng, nhiều tính năng không dùng (email, 2FA, external login); khó gắn với mô hình nhóm-quyền-theo-trang | ✗ |

Nguồn tài khoản đã chọn: **bảng riêng của PMSystem2** (không dùng Open WebUI, không dùng AD).
Phân quyền đã chọn: **cách C — nhóm quyền do admin tự định nghĩa**.

## 4. Mạng & cổng

Thực tế mạng: máy FCT ở dải **10.224.x** (gọi `http://10.224.189.245:5000`); máy văn phòng ở dải
**10.7.x**; một số máy ở 10.224 cũng cần vào web. Máy chủ có cả 2 IP (10.224.189.245, 10.7.12.61).

| Cổng | Nghe trên | Phục vụ | Bảo vệ |
|---|---|---|---|
| **:5000 — API máy** | 10.224.189.245 + 127.0.0.1 (chế độ *enforce*) | Chỉ các endpoint đánh dấu `[MachineApi]`, hub `/hubs/command`, file cập nhật client (static) | Không đăng nhập (như cũ) |
| **:5100 — API web** | 0.0.0.0 (cả 2 mạng) | Mọi API người dùng, `/api/auth/*`, hub `/hubs/production` | Bắt đăng nhập + quyền |
| :3000 — giao diện | như cũ | build React | trang đăng nhập |

Một tiến trình backend nghe 2 cổng (Kestrel `ListenAnyIP`/`Listen`); một middleware xác định cổng
của request và áp chính sách. Cùng một route (vd `GET /api/master/channels/resolve`) có thể có mặt ở
cả 2 cổng: trên :5000 là API máy (không đăng nhập), trên :5100 là API người dùng (cần quyền).

### 4.1 Danh sách API máy (`[MachineApi]`) — tìm từ mã Backup_Log2

Builder phải **đối chiếu lại toàn bộ** mã Backup_Log2 (mọi worktree đang dùng) và LineMonitor trước khi chốt.
Danh sách đã thấy:

- `POST api/production/submit`, `submit_batch`, `existing`
- `POST api/master/channels/heartbeat` (cả `api/v1/...`)
- `GET api/master/channels/trace/{mac}`, `GET channels/resolve`, `GET channels/machine-options`
- `PATCH api/master/channels/{id}/station`, `POST api/master/channels` (client tự đăng ký kênh)
- `GET api/v1/master/stations`, `GET api/v1/master/models` (LinkerKosanjaViewModel)
- `GET api/v1/machines/time`, `GET api/machines/standard-version`
- `POST api/v1/commands/status`
- `GET api/v1/disk-cleanup/config`, `POST api/v1/disk-cleanup/reports`
- `POST api/v1/commands/share-log-folders` *(cần kiểm tra: máy gọi hay web gọi)*
- hub `/hubs/command`
- (Bản cập nhật client tải qua FTP/server cấu hình, không qua `wwwroot` — không liên quan.)

(`api/machines/heartbeat`, `api/pcbs/trace/search` của TraceService gọi máy chủ :8000 — không thuộc PMSystem2.)

**LineMonitor** (`PmApiClient.cs`, `LOG_API_URL = http://10.224.189.245:5000`) gọi:
- `GET api/v1/master/lines|stations|channels|models` → `[MachineApi]` (chỉ đọc).
- hub `/hubs/production` → hub này phục vụ **cả 2 cổng**: trên :5000 không đăng nhập (chỉ nhận
  phát sóng số liệu), trên :5100 cần đăng nhập.
- `POST api/v1/commands/send` với lệnh `model.change` → xem §4.3.

### 4.3 Lệnh gửi máy trên cổng máy

`POST api/v1/commands/send` trên **:5000** chỉ chấp nhận loại lệnh **`model.change`** (LineMonitor
đổi model); mọi loại lệnh khác (restart, update…) trên :5000 → 403. Trên :5100 lệnh gửi máy cần
quyền `machine.control`. Như vậy LineMonitor không phải sửa, còn lệnh nguy hiểm không gọi được
khi không đăng nhập. *(Anh đã chọn cách này, 2026-12-20. Đánh đổi chấp nhận: người ở máy trong
dải 10.224 gọi được lệnh đổi model không cần đăng nhập.)*

### 4.2 Chuyển đổi an toàn: chế độ `log` → `enforce`

Cấu hình `MachinePort:Mode`:
- **`log`** (mặc định khi triển khai): :5000 vẫn nghe 0.0.0.0 và **vẫn trả lời mọi API như hôm nay**,
  nhưng mỗi lần một endpoint *không* phải `[MachineApi]` được gọi trên :5000 thì ghi 1 dòng log
  (endpoint, IP gọi; gộp/đếm để không ngập log). Web và PM-AI đã chuyển sang :5100.
- **`enforce`**: :5000 chỉ nghe 10.224.189.245 + 127.0.0.1 và trả **404** cho endpoint không phải
  `[MachineApi]`.
- Chạy `log` 1–2 tuần; khi log không còn dòng nào (hoặc đã bổ sung các endpoint bị sót vào
  `[MachineApi]`) thì anh chuyển `enforce` bằng cách sửa cấu hình + khởi động lại backend.
- Chế độ `log` cũng ghi **địa chỉ máy chủ mà máy gọi tới** (IP cục bộ nhận kết nối: 10.224.189.245,
  10.7.12.61 hay 127.0.0.1) cho mọi request trên :5000, kể cả API máy — vì `LogApiUrl` của
  Backup_Log2 sửa được từng máy; nếu có máy gọi qua 10.7.12.61 thì `enforce` sẽ cắt nó. Chỉ chuyển
  `enforce` khi không còn API máy nào đến qua 10.7.12.61 (hoặc đã sửa các máy đó).

## 5. Tài khoản

### 5.1 Dữ liệu (schema mới `auth` trong DB pmsystem2)

Tạo bảng theo **đúng cách backend đang làm**: câu lệnh `CREATE SCHEMA/TABLE IF NOT EXISTS` chạy lúc
khởi động trong `Program.cs` (backend dùng `EnsureCreated()` + SQL thô, **không có lịch sử
migration** — không được gọi `Migrate()`). Đọc/ghi bằng Npgsql với SQL tường minh (lớp `AuthStore`),
không qua `AppDbContext` — *lựa chọn của builder khi triển khai: các bảng auth nhỏ, SQL dễ kiểm tra.*

- `auth.users`: id, `username` (mã nhân viên, duy nhất, không phân biệt hoa thường), `full_name`,
  `department`, `email` (tùy chọn), `password_hash`, `status` (`pending` | `active` | `rejected` | `locked`),
  `group_id` (null khi chưa duyệt), `must_change_password`, `security_stamp`, `failed_logins`,
  `locked_until`, `created_at`, `approved_by`, `approved_at`, `last_login_at`.
- `auth.groups`: id, `name` (duy nhất), `description`, `is_admin` (nhóm hệ thống "Quản trị").
- `auth.group_permissions`: `group_id`, `permission`, `level` (`view` | `edit`).
- `auth.audit`: id, thời điểm, người làm, hành động, đối tượng, ghi chú — ghi mọi thao tác quản trị
  tài khoản/nhóm và đăng nhập thất bại.

Không đụng bất kỳ bảng nào ở schema `public`.

### 5.2 Luồng

- **Đăng ký** (trang đăng nhập, tab "Đăng ký"): mã nhân viên, họ tên, bộ phận, email (tùy chọn),
  mật khẩu (≥ 8 ký tự) → `pending`, thông báo "Đã gửi, chờ admin duyệt". Trùng mã → báo lỗi.
- **Đăng nhập** `pending` → "Tài khoản đang chờ duyệt"; `rejected` → "Đăng ký bị từ chối";
  `locked` → "Tài khoản đã bị khóa". Sai mật khẩu 5 lần liên tiếp → tạm khóa đăng nhập 15 phút
  cho tài khoản đó.
- **Duyệt**: admin chọn nhóm → `active`. **Từ chối**: → `rejected` (người đó có thể được admin
  duyệt lại sau; mã nhân viên vẫn giữ).
- **Khóa / mở khóa**, **đổi nhóm**: admin làm trong trang quản trị; đổi `security_stamp` → phiên
  đang mở của người đó mất hiệu lực trong ≤ 30 giây.
- **Đặt lại mật khẩu**: admin bấm → hệ thống sinh mật khẩu tạm, **hiện một lần** cho admin, đặt
  `must_change_password`; người dùng đăng nhập bằng mật khẩu tạm thì bị buộc đổi mật khẩu trước khi
  dùng tiếp.
- **Đổi mật khẩu**: người dùng tự đổi (nhập mật khẩu cũ).
- **Admin đầu tiên**: tạo bằng lệnh chạy trên máy chủ (vd `dotnet PMSystem2.Api.dll create-admin`,
  hỏi mã nhân viên + mật khẩu ở console), không tạo được qua web. Lệnh tạo nhóm "Quản trị" nếu chưa có.
- **Bảo vệ mất quyền quản trị**: không cho khóa / đổi nhóm / từ chối **admin cuối cùng đang active**;
  không xóa được nhóm "Quản trị"; không xóa nhóm còn người.

- **Tài khoản màn hình theo dõi** (màn hình treo ở line, PC chỉ để xem dashboard — anh xác nhận có):
  - Chỉ **admin tạo** trong trang quản trị (không qua đăng ký), loại `screen`, gán nhóm như người dùng
    nhưng **chỉ dùng mức Xem** — backend bỏ qua mọi quyền Sửa và quyền đặc biệt của tài khoản `screen`.
  - Phiên **không hết hạn theo thời gian không dùng** (cookie bền 1 năm, tự gia hạn); không bị tạm khóa
    vì sai mật khẩu (tránh người ngoài làm treo màn hình) — thay vào đó giới hạn tốc độ thử theo IP.
  - Admin khóa / đổi mật khẩu / "đăng xuất mọi nơi" bất cứ lúc nào (đổi `security_stamp`).
  - Thêm cột `kind` (`person` | `screen`) vào `auth.users`.

### 5.3 Phiên đăng nhập

- Cookie `pms2_auth`: HttpOnly, SameSite=Lax, (không Secure vì chạy http nội bộ), hết hạn 12 giờ
  trượt (dùng là gia hạn).
- Mỗi request: nếu lần kiểm tra trước của phiên đã quá 30 giây thì đọc lại user từ DB
  (status + security_stamp + nhóm/quyền); không khớp → đăng xuất. Cache quyền theo nhóm trong bộ nhớ,
  làm mới khi admin sửa nhóm.
- CORS cho :5100: chỉ các origin trong cấu hình (mặc định `http://10.224.189.245:3000`,
  `http://10.7.12.61:3000`, `http://localhost:3000`), `AllowCredentials`. Danh sách nằm trong
  `appsettings` để thêm tên miền nếu sau này người dùng vào bằng tên thay vì IP.
- **File tĩnh & tải về**: ảnh `uploads` (cải tiến), `GET reports/{fileName}`, `export-csv` chuyển
  sang :5100 và cần đăng nhập + quyền Xem của trang tương ứng (chứa số liệu sản xuất). Trình duyệt
  gửi kèm cookie cho `<img>` và link tải vì cùng máy chủ (same-site). Frontend đổi các link này sang :5100.
- Chống CSRF: request không phải GET trên :5100 phải có header `X-PMS2: 1` (frontend gắn sẵn;
  trang lạ không gửi được header này mà không qua CORS).

## 6. Phân quyền

### 6.1 Danh sách quyền

- **Theo trang**: một quyền cho mỗi trang trong `frontend/src/modules.js` (id trang làm khóa, vd
  `dashboard`, `cpk`, `pin-maintenance`, `pc-list`, `master/channels`, `pin-maintenance-config`…),
  mỗi quyền có 2 mức **Xem** và **Sửa** (Sửa bao gồm Xem).
- **Đặc biệt**:
  - `machine.control` — gửi lệnh tới máy (restart, update, đổi model), xóa máy, gán máy
    (`CommandController`, `MachinesController` assign/delete, chia sẻ log).
  - `accounts.manage` — trang quản trị tài khoản / nhóm / nhật ký.
- Danh sách quyền khai báo **một chỗ trong backend** và trả về cho frontend; dự án 2 thêm quyền
  `pmai.*` vào cùng danh sách.
- Nhóm `is_admin` có mọi quyền, không sửa được bảng quyền.

### 6.2 Gắn quyền vào API

- Mỗi action/controller trên :5100 khai báo quyền nó cần, vd `[RequirePermission("cpk", Level.View)]`;
  GET thường cần Xem, POST/PUT/DELETE thường cần Sửa của trang tương ứng.
- **Mặc định từ chối**: endpoint trên :5100 không khai báo quyền → chỉ admin gọi được.
- **Một bài kiểm tra tự động** liệt kê mọi endpoint của ứng dụng và **fail** nếu có endpoint không
  có `[RequirePermission]`, không phải `[MachineApi]` và không nằm trong danh sách công khai
  (`/api/auth/login`, `register`, `logout`, `me`).
- Không đăng nhập → 401; không đủ quyền → 403 (JSON có thông báo tiếng Việt).
- Hub `/hubs/production` trên :5100: cần đăng nhập (bất kỳ quyền Xem nào).

### 6.3 Khóa dịch vụ cho PM-AI

PM-AI đang gọi `http://127.0.0.1:5000` để lấy số liệu NTF/RTY. Sau thay đổi:
- PM-AI gọi **:5100** với header `X-Service-Key: <khóa>`; khóa lưu ở `appsettings.Local.json`
  (PMSystem2, không commit) và `.env` (PM-AI, không commit).
- Khóa dịch vụ tương ứng một danh tính "PM-AI" có **quyền Xem** trên một danh sách trang cấu hình
  (mặc định: các trang FCT Analysis); **không bao giờ có quyền Sửa** hay quyền đặc biệt.
- Chỉ chấp nhận khóa dịch vụ khi request đến từ 127.0.0.1 (pmai-web chạy trực tiếp trên máy chủ
  dưới dạng Windows service, không chạy Docker).
- Phía PM-AI: đổi `PMAI_PMS2_URL` sang `http://127.0.0.1:5100` và thêm header — chỉnh nhỏ, làm
  cùng đợt triển khai.

## 7. Giao diện (frontend :3000)

- **Trang đăng nhập** (khi chưa có phiên): tab Đăng nhập / Đăng ký; thông báo trạng thái theo §5.2.
  Trang buộc đổi mật khẩu khi `must_change_password`.
- **Header**: tên người dùng, nhóm, menu "Đổi mật khẩu", "Đăng xuất".
- **Menu/ô module**: chỉ hiện trang có quyền Xem; module không còn trang nào thì ẩn ô.
  Vào thẳng `#trang` không có quyền → màn "Không có quyền truy cập".
- **Nút sửa/xóa/thêm** trong trang: ẩn hoặc vô hiệu khi chỉ có quyền Xem (backend vẫn chặn).
- **Module mới "Quản trị"** (cần `accounts.manage`):
  - *Tài khoản*: tab "Chờ duyệt" (duyệt + chọn nhóm / từ chối), "Tất cả" (lọc theo trạng thái,
    đổi nhóm, khóa/mở, đặt lại mật khẩu).
  - *Nhóm quyền*: tạo/sửa/xóa nhóm, bảng tích Xem/Sửa theo trang + 2 quyền đặc biệt.
  - *Nhật ký*: xem `auth.audit`.
- API client (`services/api.js`, `signalr.js`): đổi sang `http://<host>:5100`, `withCredentials`,
  header `X-PMS2: 1`; nhận 401 → về trang đăng nhập; 403 → thông báo không có quyền.

## 8. Triển khai

1. Backend tự tạo schema `auth` lúc khởi động (`CREATE … IF NOT EXISTS`; chỉ thêm, không đụng `public`).
2. Chạy lệnh `create-admin` tạo tài khoản admin đầu tiên. Nhóm tạo sẵn: **"Quản trị"** và
   **"Chỉ xem"** (Xem mọi trang FCT Analysis + Giám sát PC + Master Data, không Sửa, không quyền
   đặc biệt) — dùng cho tài khoản màn hình và người mới duyệt khi chưa rõ quyền. Các nhóm khác anh tự
   tạo trên web. *(Anh chưa nêu nhóm nào khác — đây là lựa chọn của tôi.)*
   **Ngày bật**: anh đã chọn chấp nhận mọi người bị chặn một thời gian ngắn — không tạo sẵn tài khoản,
   không có giai đoạn web chạy không cần đăng nhập. Trước khi bật, anh tạo sẵn tài khoản màn hình cho
   các màn hình ở line để màn hình không bị đứng.
3. Triển khai backend với `MachinePort:Mode = log` (mở firewall cổng 5100) — **hỏi anh trước khi
   khởi động lại backend/frontend**.
4. Triển khai frontend (`deploy-frontend.ps1`), cập nhật cấu hình PM-AI (§6.3), khởi động lại pmai-web.
5. Theo dõi log :5000 1–2 tuần → chuyển `enforce`.

Kiểm tra sau triển khai: số bản ghi production/heartbeat mỗi phút không giảm so với trước; dashboard
SignalR vẫn cập nhật; PM-AI vẫn trả lời số liệu NTF.

## 9. Liên quan dự án 2 (PM-AI)

- Backend cung cấp `GET /api/auth/me` (trên :5100): trả `username`, `full_name`, nhóm, danh sách
  quyền. PM-AI (:8082, cùng máy chủ) nhận cookie `pms2_auth` từ trình duyệt (cookie không phân biệt
  cổng) và hỏi lại endpoint này qua 127.0.0.1 để biết người dùng là ai.
- Khóa tài khoản FCT ⇒ PM-AI cũng từ chối ⇒ dự án 2 sẽ tự bỏ liên kết Zalo của người bị khóa.
- Thiết kế chi tiết module PM-AI làm riêng ở dự án 2.

## 10. Rủi ro & việc sau

- **Mật khẩu đi qua mạng dạng http không mã hóa** (LAN nội bộ). HTTPS để sau.
- Người ngồi ở máy trong dải 10.224 vẫn gọi được API máy (:5000) không cần đăng nhập —
  **giai đoạn 2**: mỗi máy có khóa riêng, phát qua cơ chế cập nhật Backup_Log2, có thời gian chuyển tiếp.
- Bỏ sót endpoint máy trong `[MachineApi]` → được chế độ `log` phát hiện trước khi `enforce`.

## 11. Để builder tự quyết

- Tên lớp/thư mục, cách tổ chức middleware và attribute; cách viết lệnh `create-admin`.
- Giao diện cụ thể của các trang (theo phong cách Tailwind/lucide hiện có).
- Cách gộp log của chế độ `log`.
- Cách ánh xạ từng endpoint hiện có sang quyền trang (theo trang nào đang dùng nó; endpoint dùng
  chung nhiều trang thì cần Xem của **một trong** các trang đó).
- Bộ test: theo kiểu các dự án `tests/*Checks` hiện có (console checks) hoặc thêm xUnit — chọn một,
  ghi lý do.
