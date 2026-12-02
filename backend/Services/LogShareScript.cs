namespace PMSystem2.Api.Services;

/// <summary>
/// Builds the PowerShell that shares the parent folder of each log folder of an FCT PC, read only,
/// for everyone without a password (Guest access). Sent to the PC through the existing "system.cmd"
/// command (run as administrator), so Backup_Log2 needs no update.
///
/// The command is plain, readable PowerShell on a single line (no base64, no compression, no "iex"):
/// that encoded/compressed pattern is a classic malware indicator and the PCs' antivirus blocked the
/// process ("Access is denied" starting cmd.exe). Only standard tools are used (net / icacls / secedit).
/// It is PowerShell 2 compatible (one PC still runs Windows 7) and finds every account / group by SID,
/// so it works on any Windows language. It never puts a double quote in the script (it would end the
/// cmd argument): a double quote needed inside a file is built with [char]34.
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

    /// <summary>"cmd /c" command line: a readable one-line PowerShell -Command (no encoding).</summary>
    public static string CommandLine(IReadOnlyCollection<string> folders)
    {
        // The script uses only single-quoted strings and no '%', so inside the cmd double quotes
        // every character ( & | < > ( ) ... ) is literal; cmd passes the whole script to PowerShell.
        return "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + Script(folders) + "\"";
    }

    /// <summary>The share script as one physical line (statements separated by "; ").</summary>
    public static string Script(IReadOnlyCollection<string> folders)
    {
        static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
        var list = string.Join(",", folders.Select(Quote));

        // Guest account (SID ...-501) enabled, then removed from "Deny access from the network".
        var guestBlock = Join(
            "if ($g.Disabled) { & net user $g.Name /active:yes | Out-Null; Say ('OK Guest enabled: ' + $g.Name) } else { Say ('OK Guest already enabled: ' + $g.Name) }",
            "$inf = Join-Path $env:TEMP 'fct_share.inf'",
            "$db = Join-Path $env:TEMP 'fct_share.sdb'",
            "& secedit /export /cfg $inf /areas USER_RIGHTS | Out-Null",
            "$deny = Get-Content $inf | Where-Object { $_ -match '^SeDenyNetworkLogonRight' } | Select-Object -First 1",
            "if ($deny) { " + Join(
                "$all = @((($deny -split '=',2)[1]).Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })",
                "$kept = @($all | Where-Object { $_ -ne ('*' + $g.SID) -and $_ -ne $g.Name })",
                "if ($kept.Count -ne $all.Count) { " + Join(
                    "$cfg = @('[Unicode]','Unicode=yes','[Version]',('signature=' + $q + '$CHICAGO$' + $q),'Revision=1','[Privilege Rights]',('SeDenyNetworkLogonRight = ' + [string]::Join(',', $kept)))",
                    "Set-Content -Path $inf -Value $cfg -Encoding Unicode",
                    "& secedit /configure /db $db /cfg $inf /areas USER_RIGHTS | Out-Null",
                    "Say 'OK Guest allowed from the network'")
                + " } else { Say 'OK Guest not denied from the network' }")
            + " }",
            "Remove-Item $inf, $db -ErrorAction SilentlyContinue");

        // One share per folder, read only for Everyone; keep an existing share, skip a name clash.
        var shareBlock = Join(
            "if (-not (Test-Path -LiteralPath $p)) { Say ('SKIP ' + $p + ' : folder not found'); continue }",
            "$name = Split-Path $p -Leaf",
            "$byName = $existing | Where-Object { $_.Name -eq $name } | Select-Object -First 1",
            "$byPath = $existing | Where-Object { $_.Path -eq $p } | Select-Object -First 1",
            "if ($byName -and $byName.Path -ne $p) { Say ('SKIP ' + $p + ' : share name ' + $name + ' already used for ' + $byName.Path); continue }",
            "if ($byPath) { Say ('OK ' + $p + ' already shared as ' + $byPath.Name + ' (permissions kept)'); $name = $byPath.Name } else { " + Join(
                "& net share ($name + '=' + $p) ('/GRANT:' + $everyone + ',READ') | Out-Null",
                "if ($LASTEXITCODE -ne 0) { Say ('FAIL ' + $p + ' : net share exit code ' + $LASTEXITCODE); continue }",
                "Say ('OK share created: ' + $name)")
            + " }",
            "& icacls $p /grant ('*S-1-1-0:(OI)(CI)RX') /C | Out-Null",
            "Say ('SHARED ' + $name + '|' + $p)");

        var body = Join(
            "$q = [char]34",
            "$ErrorActionPreference = 'Continue'",
            "$folders = @(" + list + ")",
            "function Say($t) { Write-Output $t }",
            "try { " + Join(
                "$everyone = (New-Object System.Security.Principal.SecurityIdentifier 'S-1-1-0').Translate([System.Security.Principal.NTAccount]).Value",
                "$g = Get-WmiObject Win32_UserAccount -Filter 'LocalAccount=True' | Where-Object { $_.SID -match '-501$' } | Select-Object -First 1",
                "if ($g) { " + guestBlock + " } else { Say 'FAIL no local Guest account: access without a password is not possible' }",
                "& netsh advfirewall firewall set rule group=@FirewallAPI.dll,-28502 new enable=Yes | Out-Null",
                "Say 'OK firewall File and Printer Sharing enabled'",
                "$existing = @(Get-WmiObject Win32_Share)",
                "foreach ($p in $folders) { " + shareBlock + " }")
            + " } catch { Say ('FAIL ' + $_.Exception.Message) }");

        return body;
    }

    private static string Join(params string[] statements) => string.Join("; ", statements);
}
