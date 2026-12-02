using System.Text;

namespace PMSystem2.Api.Services;

/// <summary>
/// Builds the PowerShell that shares the parent folder of each log folder of an FCT PC, read only,
/// for everyone without a password (Guest access). Sent to the PC through the existing "system.cmd"
/// command (run as administrator), so Backup_Log2 needs no update. PowerShell 2 compatible (one PC
/// still runs Windows 7); every account / group is found by SID, so it works on any Windows language.
/// </summary>
public static class LogShareScript
{
    /// <summary>
    /// Folders to share: the parent of each log folder ("C:\BMW_TELEMATICS\RESULT" -> "C:\BMW_TELEMATICS");
    /// the log folder itself when its parent is a drive root (a whole drive is never shared).
    /// </summary>
    public static List<string> FoldersToShare(string? logFolders)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(logFolders)) return result;
        foreach (var raw in logFolders.Split('|'))
        {
            var folder = raw.Trim().TrimEnd('\\', '/');
            if (folder.Length < 3 || folder[1] != ':') continue; // local paths only (C:\...)
            var parent = Path.GetDirectoryName(folder);
            var share = string.IsNullOrEmpty(parent) || parent.TrimEnd('\\').Length <= 2 ? folder : parent.TrimEnd('\\');
            if (share.TrimEnd('\\').Length <= 2) continue;
            if (!result.Any(f => string.Equals(f, share, StringComparison.OrdinalIgnoreCase))) result.Add(share);
        }
        return result;
    }

    /// <summary>
    /// "cmd /c" command line running the script: gzip + base64 (cmd accepts 8191 characters; a plain
    /// -EncodedCommand of the script is longer), unpacked and run by a short PowerShell 2 compatible line.
    /// </summary>
    public static string CommandLine(IReadOnlyCollection<string> folders)
    {
        using var packed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            var bytes = new UTF8Encoding(false).GetBytes(Script(folders));
            gzip.Write(bytes, 0, bytes.Length);
        }
        var payload = Convert.ToBase64String(packed.ToArray());
        return "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" +
               $"$m=New-Object IO.MemoryStream(,[Convert]::FromBase64String('{payload}'));" +
               "$z=New-Object IO.Compression.GZipStream($m,[IO.Compression.CompressionMode]::Decompress);" +
               "iex (New-Object IO.StreamReader($z)).ReadToEnd()\"";
    }

    public static string Script(IReadOnlyCollection<string> folders)
    {
        static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
        var list = string.Join(",", folders.Select(Quote));
        // Output lines: OK / SKIP / FAIL / SHARED <name>|<path>  (shown in the command console).
        return $$"""
$ErrorActionPreference = 'Continue'
$folders = @({{list}})
function Say($text) { Write-Output $text }
try {
  $everyone = (New-Object System.Security.Principal.SecurityIdentifier 'S-1-1-0').Translate([System.Security.Principal.NTAccount]).Value

  # 1. Guest account (SID ...-501, its name depends on the Windows language): enabled, no password.
  $guest = Get-WmiObject Win32_UserAccount -Filter 'LocalAccount=True' | Where-Object { $_.SID -match '-501$' } | Select-Object -First 1
  if ($guest) {
    if ($guest.Disabled) { & net user "$($guest.Name)" /active:yes | Out-Null; Say "OK Guest '$($guest.Name)' enabled" }
    else { Say "OK Guest '$($guest.Name)' already enabled" }

    # 2. Guest may log on from the network: remove it from 'Deny access to this computer from the network'.
    $inf = Join-Path $env:TEMP 'fct_share_rights.inf'
    $db = Join-Path $env:TEMP 'fct_share_rights.sdb'
    & secedit /export /cfg $inf /areas USER_RIGHTS | Out-Null
    $deny = Get-Content $inf | Where-Object { $_ -match '^SeDenyNetworkLogonRight\s*=' } | Select-Object -First 1
    if ($deny) {
      $all = @(($deny -split '=', 2)[1].Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
      $kept = @($all | Where-Object { $_ -ne ('*' + $guest.SID) -and $_ -ne $guest.Name })
      if ($kept.Count -ne $all.Count) {
        $cfg = @('[Unicode]', 'Unicode=yes', '[Version]', 'signature="$CHICAGO$"', 'Revision=1', '[Privilege Rights]',
                 ('SeDenyNetworkLogonRight = ' + [string]::Join(',', $kept)))
        Set-Content -Path $inf -Value $cfg -Encoding Unicode
        & secedit /configure /db $db /cfg $inf /areas USER_RIGHTS | Out-Null
        Say 'OK Guest allowed to connect from the network'
      } else { Say 'OK Guest not denied from the network' }
    }
    Remove-Item $inf, $db -ErrorAction SilentlyContinue
  } else { Say 'FAIL no local Guest account: access without password is not possible' }

  # 3. Firewall: File and Printer Sharing (rule group by resource id, any language).
  & netsh advfirewall firewall set rule group="@FirewallAPI.dll,-28502" new enable=Yes | Out-Null
  Say 'OK firewall File and Printer Sharing enabled'

  # 4. Shares (name = folder name), read only for Everyone; NTFS read for Everyone.
  $shares = @(Get-WmiObject Win32_Share)
  foreach ($path in $folders) {
    if (-not (Test-Path -LiteralPath $path)) { Say "SKIP $path : folder not found"; continue }
    $name = Split-Path $path -Leaf
    $byName = $shares | Where-Object { $_.Name -eq $name } | Select-Object -First 1
    $byPath = $shares | Where-Object { $_.Path -eq $path } | Select-Object -First 1
    if ($byName -and $byName.Path -ne $path) { Say "SKIP $path : share name '$name' already used for $($byName.Path)"; continue }
    if ($byPath) {
      Say "OK $path already shared as '$($byPath.Name)' (its permissions are kept)"
      $name = $byPath.Name
    } else {
      & net share "$name=$path" "/GRANT:$everyone,READ" | Out-Null
      if ($LASTEXITCODE -ne 0) { Say "FAIL $path : net share exit code $LASTEXITCODE"; continue }
      Say "OK share '$name' created (read only)"
    }
    & icacls $path /grant '*S-1-1-0:(OI)(CI)RX' /C | Out-Null
    Say "SHARED $name|$path"
  }
} catch {
  Say ('FAIL ' + $_.Exception.Message)
}
""";
    }
}
