# Triển khai đăng nhập & phân quyền cho FCT System

Tài liệu cho người vận hành máy chủ 10.224.189.245 / 10.7.12.61. Làm lần lượt từng bước; bước nào cũng có cách kiểm tra.
Chạy PowerShell **với quyền Administrator**.

Sau khi triển khai:

| Cổng | Dùng cho | Cần đăng nhập |
|------|----------|---------------|
| 5000 | Máy FCT (Backup_Log2), LineMonitor | Không (chỉ các API máy) |
| 5100 | Trang web :3000, PM-AI | Có (cookie `pms2_auth`) hoặc khóa dịch vụ (PM-AI) |

Ngày triển khai, người dùng web sẽ thấy trang đăng nhập: mỗi người tự **Đăng ký**, quản trị viên **duyệt** và chọn nhóm. Hãy báo trước cho mọi người.

---

## 0. Chuẩn bị mã nguồn

- PMSystem2: thư mục `D:\1. Project\PMSystem2` phải đang ở nhánh có tính năng đăng nhập (`auth-login`, hoặc `main` sau khi đã merge).
  `git -C "D:\1. Project\PMSystem2" branch --show-current`
- PM-AI: thư mục `D:\1. Project\PM-AI` ở nhánh `pms2-auth` (hoặc nhánh đã merge nó).
  `git -C "D:\1. Project\PM-AI" branch --show-current`

Hai script `deploy-backend.ps1` / `deploy-frontend.ps1` build từ **thư mục đang checkout**, nên kiểm tra nhánh trước.

## 1. Mở firewall cổng 5100

```powershell
New-NetFirewallRule -DisplayName "PMSystem2 Web API 5100" -Direction Inbound -Protocol TCP -LocalPort 5100 -Action Allow
```

Kiểm tra: `Get-NetFirewallRule -DisplayName "PMSystem2 Web API 5100" | Select DisplayName, Enabled` → `True`.

## 2. Sinh khóa dịch vụ cho PM-AI

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

Chép chuỗi in ra vào **hai** chỗ (không gửi qua chat/email, không commit):

1. `D:\1. Project\PMSystem2\backend\appsettings.Local.json` — thêm/sửa mục:
   ```json
   "Auth": { "ServiceKey": "<chuỗi vừa sinh>" }
   ```
2. `D:\1. Project\PM-AI\.env`:
   ```
   PMAI_PMS2_URL=http://127.0.0.1:5100
   PMAI_PMS2_SERVICE_KEY=<chuỗi vừa sinh>
   ```

Khóa chỉ dùng được từ chính máy chủ và chỉ cho lệnh GET. PM-AI phải gọi `127.0.0.1` — gọi bằng IP mạng LAN của chính máy chủ sẽ bị từ chối.

## 3. Ghi số liệu trước triển khai

```powershell
& "C:\Program Files\PostgreSQL\16\bin\psql.exe" -U postgres -d pmsystem2 -c "select count(*) as pcb_10_phut from pcb_results where inspect_time > localtimestamp - interval '10 minutes' and inspect_time < localtimestamp + interval '1 hour';" -c "select count(*) as may_ket_noi from machine_status where is_connected;"
```

Ghi lại hai con số (`pcb_10_phut`, `may_ket_noi`) để so ở bước 6.

## 4. Sao lưu rồi triển khai backend

Sao lưu bản đang chạy (để quay lui ở bước 8):

```powershell
$stamp = Get-Date -Format yyyyMMdd-HHmm
Copy-Item "D:\1. Project\PMSystem2\backend\publish" "D:\1. Project\PMSystem2\backend\publish-backup-$stamp" -Recurse
Copy-Item "D:\1. Project\PMSystem2\frontend\dist"   "D:\1. Project\PMSystem2\frontend\dist-backup-$stamp" -Recurse
```

Triển khai (chế độ `Ports:Mode = log` có sẵn trong `appsettings.json` — cổng 5000 vẫn mở cho mọi API, chỉ ghi lại các lời gọi lạ):

```powershell
powershell -ExecutionPolicy Bypass -File "D:\1. Project\PMSystem2\deploy-backend.ps1"
```

Khóa ký cookie được lưu ở `C:\ProgramData\PMSystem2\keys` (mã hóa theo máy). Đừng xóa thư mục này: xóa đi là mọi người, kể cả màn hình ở line, phải đăng nhập lại.

Script chỉ kiểm tra cổng 5000; kiểm tra thêm cổng 5100:

```powershell
Get-NetTCPConnection -LocalPort 5000,5100 -State Listen | Select LocalAddress, LocalPort
Invoke-WebRequest -UseBasicParsing http://127.0.0.1:5100/api/auth/me   # phải báo lỗi 401 (chưa đăng nhập) = đúng
```

Tạo tài khoản quản trị đầu tiên (hỏi mật khẩu 2 lần, không hiện ra màn hình):

```powershell
cd "D:\1. Project\PMSystem2\backend\publish"
$env:ASPNETCORE_ENVIRONMENT = "Production"
.\PMSystem2.Api.exe create-admin --username <mã NV> --full-name "<Họ tên>"
```

Kết quả: `Đã tạo quản trị viên '<mã NV>' (nhóm Quản trị).` — mã thoát 0.

## 5. Triển khai frontend và PM-AI

Làm **ngay sau** bước 4: từ lúc backend mới chạy, web cũ trên :3000 không gửi được các lệnh máy (restart, update, dọn ổ cứng) cho tới khi frontend mới lên.

```powershell
powershell -ExecutionPolicy Bypass -File "D:\1. Project\PMSystem2\deploy-frontend.ps1"
Restart-Service pmai-web
```

Sau đó đăng nhập `http://10.224.189.245:3000` bằng tài khoản quản trị:

- **Quản Trị → Nhóm Quyền**: tạo các nhóm (ví dụ "PM", "QA", "Kỹ thuật line"), tích Xem/Sửa từng trang; quyền đặc biệt "Điều khiển máy" chỉ cho người được phép gửi lệnh.
- **Quản Trị → Người Dùng → Tạo tài khoản màn hình** cho từng màn hình theo dõi ở line (chỉ Xem, giữ đăng nhập 365 ngày). Đăng nhập tài khoản đó một lần trên màn hình.
- **Chờ duyệt**: duyệt các đăng ký, chọn nhóm.

## 6. Kiểm tra sau triển khai

1. Chạy lại câu lệnh ở bước 3 sau 10–15 phút: `pcb_10_phut` và `may_ket_noi` **không giảm** đáng kể so với trước.
2. Dashboard cập nhật trực tiếp (số Inspected / Live Metrics nhảy).
3. LineMonitor đổi model được trên một line.
4. PM-AI: hỏi một câu về NTF/Re-test (ví dụ "NTF tuần này line 1") → có số, không báo "PMSystem2 không phản hồi".
5. **Quản Trị → Nhật Ký → Gọi lạ trên cổng máy (5000)**: xem các dòng "Không phải API máy".
6. Một tài khoản nhóm "Chỉ xem": không thấy nút sửa, không thấy module Quản Trị.

Nếu mục 1 hoặc 3 hỏng → làm bước 8 (quay lui).

## 7. Chuyển sang chế độ chặn (sau 1–2 tuần)

Khi trang "Gọi lạ trên cổng máy" không còn dòng "Không phải API máy" (hoặc đã bổ sung `[MachineApi]` cho route đó) và không còn API máy đi tới IP 10.7.12.61:

1. Sửa `D:\1. Project\PMSystem2\backend\publish\appsettings.json`: `"Ports": { "Mode": "enforce", ... }` (sửa cả `backend\appsettings.json` để lần build sau giữ nguyên).
2. Khởi động lại backend:
   ```powershell
   Stop-ScheduledTask PMSystem2-Backend-Prod; Start-Sleep 2; Start-ScheduledTask PMSystem2-Backend-Prod
   ```
3. Làm lại toàn bộ bước 6. Ở chế độ này cổng 5000 chỉ nghe trên 10.224.189.245 và 127.0.0.1, và trả 404 cho mọi API không phải API máy.

## 8. Quay lui

```powershell
$bk = "<thư mục publish-backup-... đã tạo ở bước 4>"
Stop-ScheduledTask PMSystem2-Backend-Prod
Get-Process PMSystem2.Api -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item "D:\1. Project\PMSystem2\backend\publish" -Recurse -Force
Copy-Item $bk "D:\1. Project\PMSystem2\backend\publish" -Recurse
Start-ScheduledTask PMSystem2-Backend-Prod

$fk = "<thư mục dist-backup-... đã tạo ở bước 4>"
Remove-Item "D:\1. Project\PMSystem2\frontend\dist" -Recurse -Force
Copy-Item $fk "D:\1. Project\PMSystem2\frontend\dist" -Recurse   # vite preview tự phục vụ bản cũ, không cần khởi động lại
```

PM-AI: trong `.env` đặt lại `PMAI_PMS2_URL=http://127.0.0.1:5000`, rồi `Restart-Service pmai-web`.

Schema `auth` trong DB (tài khoản, nhóm, nhật ký) để nguyên — bản cũ không dùng tới nó, lần triển khai lại sẽ dùng tiếp.
