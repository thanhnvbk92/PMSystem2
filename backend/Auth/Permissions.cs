namespace PMSystem2.Api.Auth;

/// <summary>Mức quyền: Sửa bao gồm Xem.</summary>
public enum PermLevel { View = 1, Edit = 2 }

/// <summary>Một quyền: trang (khóa = id trang trong frontend/src/modules.js) hoặc quyền đặc biệt.</summary>
public record PermissionDef(string Key, string Label, string Module, bool Special);

/// <summary>
/// Danh sách quyền — một chỗ duy nhất trong backend. Khóa trang phải trùng id trang trong
/// frontend/src/modules.js (AuthChecks: pages_match_modules_js).
/// </summary>
public static class Permissions
{
    public const string MachineControl = "machine.control";
    public const string AccountsManage = "accounts.manage";

    public static readonly IReadOnlyList<PermissionDef> Pages =
    [
        new("dashboard", "Tổng Quan (Dashboard)", "fct", false),
        new("analytics", "Phân Tích Dữ Liệu", "fct", false),
        new("pcb-search", "Tra Cứu PCB", "fct", false),
        new("cpk", "Theo Dõi CPK", "fct", false),
        new("txpower", "Phân Tán TxPower", "fct", false),
        new("improvements", "Cải Tiến Giảm Lỗi", "fct", false),
        new("invalid-results", "Dữ Liệu Không Hợp Lệ", "fct", false),
        new("pin-maintenance", "Bảo Trì Pin Jig", "fct", false),

        new("pc-overview", "Tổng Quan PC", "pc", false),
        new("pc-list", "Danh Sách PC", "pc", false),
        new("pc-disk-cleanup", "Dọn Ổ Cứng", "pc", false),
        new("command", "Điều Khiển Máy", "pc", false),

        new("master/lines", "Production Lines", "master", false),
        new("master/stations", "Stations", "master", false),
        new("master/channels", "Channels", "master", false),
        new("master/buyers", "Buyers", "master", false),
        new("master/model-groups", "Model Groups", "master", false),
        new("master/models", "Models", "master", false),
        new("master/job-model-mapping", "Job → Model", "master", false),
        new("master/station-types", "Station Types", "master", false),
        new("master/device-types", "Device Types", "master", false),
        new("master/devices", "Devices", "master", false),
        new("pin-maintenance-config", "Cấu Hình Pin / BOM", "master", false),

        new("pmai/chat", "Trợ Lý AI", "pmai", false),
        new("pmai/zalo", "Cài Đặt Zalo", "pmai", false),
    ];

    public static readonly IReadOnlyList<PermissionDef> All =
    [
        .. Pages,
        new(MachineControl, "Điều khiển máy: gửi lệnh, gán, xóa máy", "special", true),
        new(AccountsManage, "Quản trị tài khoản", "special", true),
    ];

    private static readonly Dictionary<string, PermissionDef> ByKey = All.ToDictionary(p => p.Key);

    public static bool IsKnown(string key) => ByKey.ContainsKey(key);
    public static bool IsSpecial(string key) => ByKey.TryGetValue(key, out var d) && d.Special;
}

/// <summary>
/// Quyền hiệu lực của một phiên. Admin: mọi quyền. Tài khoản <c>screen</c>: chỉ mức Xem, không quyền
/// đặc biệt (kể cả khi nhóm là admin hoặc có quyền Sửa).
/// </summary>
public sealed class PermissionSet
{
    public bool IsAdmin { get; }
    public IReadOnlyDictionary<string, PermLevel> Grants { get; }

    public static readonly PermissionSet None = new(false, new Dictionary<string, PermLevel>());

    private PermissionSet(bool isAdmin, IReadOnlyDictionary<string, PermLevel> grants)
    {
        IsAdmin = isAdmin;
        Grants = grants;
    }

    public static PermissionSet Create(bool isAdmin, string kind, IEnumerable<(string Key, PermLevel Level)> grants)
    {
        var isScreen = kind == "screen";
        if (isAdmin && !isScreen)
            return new PermissionSet(true, Permissions.All.ToDictionary(p => p.Key, _ => PermLevel.Edit));

        var map = new Dictionary<string, PermLevel>();
        IEnumerable<(string Key, PermLevel Level)> source = isAdmin
            ? Permissions.Pages.Select(p => (p.Key, PermLevel.View)) // nhóm admin + màn hình → xem mọi trang
            : grants;
        foreach (var (key, level) in source)
        {
            if (!Permissions.IsKnown(key)) continue;
            if (isScreen && Permissions.IsSpecial(key)) continue;
            var l = isScreen ? PermLevel.View : level;
            if (!map.TryGetValue(key, out var cur) || l > cur) map[key] = l;
        }
        return new PermissionSet(false, map);
    }

    public bool Has(string key, PermLevel level) =>
        IsAdmin || (Grants.TryGetValue(key, out var g) && g >= level);

    public bool HasAny(PermLevel level, params string[] keys) => keys.Any(k => Has(k, level));

    public bool HasAnyView => IsAdmin || Grants.Count > 0;
}
