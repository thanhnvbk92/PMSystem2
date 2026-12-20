using System.Text.RegularExpressions;
using PMSystem2.Api.Auth;

namespace AuthChecks;

public static class PermissionChecks
{
    static (string, PermLevel) G(string k, PermLevel l) => (k, l);

    public static Task RunAsync(Check c)
    {
        var edit = PermissionSet.Create(false, "person", [G("cpk", PermLevel.Edit)]);
        c.True(edit.Has("cpk", PermLevel.View), "edit_implies_view");

        var view = PermissionSet.Create(false, "person", [G("cpk", PermLevel.View)]);
        c.True(!view.Has("cpk", PermLevel.Edit), "view_not_edit");

        var admin = PermissionSet.Create(true, "person", []);
        c.True(admin.IsAdmin && admin.Has(Permissions.MachineControl, PermLevel.Edit), "admin_has_everything");

        var screen = PermissionSet.Create(false, "screen",
            [G("cpk", PermLevel.Edit), G(Permissions.MachineControl, PermLevel.Edit), G(Permissions.AccountsManage, PermLevel.Edit)]);
        c.True(screen.Has("cpk", PermLevel.View), "screen_drops_edit_and_special: keeps view");
        c.True(!screen.Has("cpk", PermLevel.Edit), "screen_drops_edit_and_special: no edit");
        c.True(!screen.Has(Permissions.MachineControl, PermLevel.View), "screen_drops_edit_and_special: no machine.control");
        c.True(!screen.Has(Permissions.AccountsManage, PermLevel.View), "screen_drops_edit_and_special: no accounts.manage");

        var screenAdmin = PermissionSet.Create(true, "screen", []);
        c.True(!screenAdmin.IsAdmin, "screen_admin_group_still_view_only: not admin");
        c.True(screenAdmin.Has("cpk", PermLevel.View), "screen_admin_group_still_view_only: view cpk");
        c.True(!screenAdmin.Has("cpk", PermLevel.Edit), "screen_admin_group_still_view_only: no edit");
        c.True(!screenAdmin.Has(Permissions.AccountsManage, PermLevel.View), "screen_admin_group_still_view_only: no special");

        var unknown = PermissionSet.Create(false, "person", [G("nope.page", PermLevel.Edit)]);
        c.True(!unknown.Grants.ContainsKey("nope.page") && !unknown.HasAnyView, "unknown_keys_ignored");

        var any = PermissionSet.Create(false, "person", [G("analytics", PermLevel.View)]);
        c.True(any.HasAny(PermLevel.View, "dashboard", "analytics"), "has_any: true");
        c.True(!any.HasAny(PermLevel.Edit, "dashboard", "analytics"), "has_any: edit false");
        c.True(!PermissionSet.None.HasAnyView, "none_has_nothing");

        c.True(Permissions.IsKnown("pmai/chat") && Permissions.IsKnown("pmai/zalo")
            && !Permissions.IsSpecial("pmai/chat"), "pmai_pages_declared");

        var fromJs = ModulesJsPageIds();
        var pages = Permissions.Pages.Select(p => p.Key).ToHashSet();
        var missing = fromJs.Except(pages).ToList();
        var extra = pages.Except(fromJs).ToList();
        c.True(fromJs.Count > 0 && missing.Count == 0 && extra.Count == 0,
            $"pages_match_modules_js (thiếu trong Permissions: [{string.Join(",", missing)}], thừa: [{string.Join(",", extra)}])");
        c.True(Permissions.All.Count(p => p.Special) == 2 && Permissions.IsKnown(Permissions.MachineControl), "specials_declared");
        return Task.CompletedTask;
    }

    /// <summary>Id trang trong frontend/src/modules.js (bỏ module có thuộc tính requires).</summary>
    public static HashSet<string> ModulesJsPageIds()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "frontend", "src", "modules.js"));
        // Cắt theo từng module (mỗi module bắt đầu bằng "  {\n    id: '...'" ở mức 2 khoảng trắng).
        var modules = Regex.Split(text, @"\n  \{\s*\n\s*id: '").Skip(1);
        var ids = new HashSet<string>();
        foreach (var m in modules)
        {
            var body = Regex.Split(m, @"\n  \},?\s*\n")[0];
            if (Regex.IsMatch(body, @"\n\s*requires:")) continue;
            foreach (Match x in Regex.Matches(body, @"\{ id: '([^']+)', label:"))
                ids.Add(x.Groups[1].Value);
        }
        return ids;
    }

    public static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "frontend", "src"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Không tìm thấy thư mục gốc repo");
    }
}
