# Dựng cluster PostgreSQL tạm cho AuthChecks (cổng 5441, chỉ 127.0.0.1, trust).
# Không đụng cluster pmsystem2 thật. Dữ liệu ở tests/AuthChecks/.pgtest (gitignore).
$ErrorActionPreference = 'Stop'
$bin  = 'C:\Program Files\PostgreSQL\18\bin'
$root = Join-Path $PSScriptRoot '.pgtest'
$data = Join-Path $root 'data'
$log  = Join-Path $root 'pg.log'

if (-not (Test-Path (Join-Path $data 'PG_VERSION'))) {
    New-Item -ItemType Directory -Force $root | Out-Null
    & "$bin\initdb.exe" -D $data -U postgres -A trust -E UTF8 --locale=C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "initdb failed" }
}

& "$bin\pg_ctl.exe" status -D $data | Out-Null
if ($LASTEXITCODE -ne 0) {
    & "$bin\pg_ctl.exe" start -w -D $data -l $log -o "-p 5441 -c listen_addresses=127.0.0.1"
    if ($LASTEXITCODE -ne 0) { throw "pg_ctl start failed (xem $log)" }
}
& "$bin\pg_ctl.exe" status -D $data
