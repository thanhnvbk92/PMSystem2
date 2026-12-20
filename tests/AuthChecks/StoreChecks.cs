using Npgsql;
using PMSystem2.Api.Auth;

namespace AuthChecks;

/// <summary>Bối cảnh một check của AuthStore: DB mới + đồng hồ giả + admin đầu tiên.</summary>
public sealed class StoreFixture
{
    public required NpgsqlDataSource Ds { get; init; }
    public required ManualClock Clock { get; init; }
    public required AuthStore Store { get; init; }
    public required Actor Admin { get; init; }
    public required int AdminGroupId { get; init; }
    public required int ViewGroupId { get; init; }

    public const string Pw = "password-123";

    public static async Task<StoreFixture> CreateAsync()
    {
        var ds = await TestDb.FreshAsync();
        var clock = new ManualClock();
        var store = new AuthStore(ds, clock);
        var admin = await store.CreateAdminAsync("admin", "Quản trị viên", Pw);
        return new StoreFixture
        {
            Ds = ds, Clock = clock, Store = store,
            Admin = new Actor(admin.Id, admin.Username),
            AdminGroupId = (await TestDb.ScalarAsync<int>(ds, $"SELECT id FROM auth.groups WHERE name = '{AuthSchema.AdminGroupName}'")),
            ViewGroupId = (await TestDb.ScalarAsync<int>(ds, $"SELECT id FROM auth.groups WHERE name = '{AuthSchema.ViewOnlyGroupName}'")),
        };
    }

    public Task<AuthUser> RegisterAsync(string username, string? pw = null) =>
        Store.RegisterAsync(new RegisterInput(username, "Người " + username, "PM", null, pw ?? Pw));

    public async Task<AuthUser> ActiveAsync(string username, int? groupId = null)
    {
        var u = await RegisterAsync(username);
        await Store.ApproveAsync(Admin, u.Id, groupId ?? ViewGroupId);
        return (await Store.GetUserAsync(u.Id))!;
    }

    public async Task<int> GroupAsync(string name, params (string, PermLevel)[] grants) =>
        (await Store.CreateGroupAsync(Admin, name, null, grants.ToDictionary(g => g.Item1, g => g.Item2))).Id;
}

public static class StoreChecks
{
    static async Task<string?> Code(Check c, Func<Task> body, string name, string expected)
    {
        var ex = await c.Throws<AuthRuleException>(body, name);
        if (ex != null) c.Equal(expected, ex.Code, name + " code");
        return ex?.Code;
    }

    public static async Task RunAsync(Check c)
    {
        await c.Run("register", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var u = await f.RegisterAsync("ABC");
            c.True(u.Status == "pending" && u.Kind == "person" && u.GroupId == null, "register_creates_pending");
            await Code(c, () => f.RegisterAsync("abc"), "register_duplicate_case_insensitive", "username_taken");
            await Code(c, () => f.RegisterAsync("short", "1234567"), "register_weak_password", "weak_password");
            await Code(c, () => f.Store.RegisterAsync(new RegisterInput("  ", "x", null, null, StoreFixture.Pw)),
                "register_missing_username", "missing_field");
            var hash = await TestDb.ScalarAsync<string>(f.Ds, "SELECT password_hash FROM auth.users WHERE username = 'ABC'");
            c.True(!string.IsNullOrEmpty(hash) && !hash!.Contains(StoreFixture.Pw), "password_not_stored_plain");
        });

        await c.Run("login_states", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await f.RegisterAsync("p1");
            c.Equal(LoginStatus.Pending, (await f.Store.LoginAsync("p1", StoreFixture.Pw)).Status, "login_pending");
            var r = await f.RegisterAsync("r1");
            await f.Store.RejectAsync(f.Admin, r.Id);
            c.Equal(LoginStatus.Rejected, (await f.Store.LoginAsync("r1", StoreFixture.Pw)).Status, "login_rejected");
            var l = await f.ActiveAsync("l1");
            await f.Store.LockAsync(f.Admin, l.Id);
            c.Equal(LoginStatus.Locked, (await f.Store.LoginAsync("l1", StoreFixture.Pw)).Status, "login_locked");
            var a = await f.ActiveAsync("a1");
            c.Equal(LoginStatus.BadCredentials, (await f.Store.LoginAsync("a1", "wrong-password")).Status, "login_wrong_password");
            c.Equal(LoginStatus.BadCredentials, (await f.Store.LoginAsync("nobody", StoreFixture.Pw)).Status, "login_unknown_user");
            var pending = await f.Store.LoginAsync("p1", "wrong-password");
            c.Equal(LoginStatus.BadCredentials, pending.Status, "login_wrong_password_hides_status");

            f.Clock.Advance(TimeSpan.FromMinutes(1));
            var ok = await f.Store.LoginAsync("A1", StoreFixture.Pw);
            var after = await f.Store.GetUserAsync(a.Id);
            var fails = await TestDb.ScalarAsync<int>(f.Ds, $"SELECT failed_logins FROM auth.users WHERE id = {a.Id}");
            c.True(ok.Status == LoginStatus.Ok && after!.LastLoginAt == f.Clock.GetUtcNow() && fails == 0,
                "login_ok_updates_last_login_and_resets_failures");
        });

        await c.Run("temporary_lock", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await f.ActiveAsync("t1");
            for (var i = 0; i < 5; i++) await f.Store.LoginAsync("t1", "wrong-password");
            var r = await f.Store.LoginAsync("t1", StoreFixture.Pw);
            c.True(r.Status == LoginStatus.TemporarilyLocked && r.LockedUntil == f.Clock.GetUtcNow().AddMinutes(15),
                "five_failures_lock_15_minutes");
            f.Clock.Advance(TimeSpan.FromMinutes(15));
            c.Equal(LoginStatus.Ok, (await f.Store.LoginAsync("t1", StoreFixture.Pw)).Status, "lock_expires_after_15_minutes");

            await f.Store.CreateScreenAsync(f.Admin, "scr1", "Màn hình line 1", f.ViewGroupId, StoreFixture.Pw);
            for (var i = 0; i < 10; i++) await f.Store.LoginAsync("scr1", "wrong-password");
            c.Equal(LoginStatus.Ok, (await f.Store.LoginAsync("scr1", StoreFixture.Pw)).Status, "screen_never_temporarily_locked");
        });

        await c.Run("approve_reject", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var u = await f.RegisterAsync("u1");
            await f.Store.ApproveAsync(f.Admin, u.Id, f.ViewGroupId);
            var a = await f.Store.GetUserAsync(u.Id);
            c.True(a!.Status == "active" && a.GroupId == f.ViewGroupId, "approve_sets_group_and_active");
            await Code(c, () => f.Store.ApproveAsync(f.Admin, u.Id, f.ViewGroupId), "approve_non_pending_bad_state", "bad_state");
            var r = await f.RegisterAsync("u2");
            await f.Store.RejectAsync(f.Admin, r.Id);
            c.Equal("rejected", (await f.Store.GetUserAsync(r.Id))!.Status, "reject_pending");
            await f.Store.ApproveAsync(f.Admin, r.Id, f.ViewGroupId);
            c.Equal("active", (await f.Store.GetUserAsync(r.Id))!.Status, "rejected_can_be_approved_later");
            await Code(c, () => f.Store.ApproveAsync(f.Admin, 999999, f.ViewGroupId), "approve_unknown_user", "not_found");
            var u3 = await f.RegisterAsync("u3");
            await Code(c, () => f.Store.ApproveAsync(f.Admin, u3.Id, 999999), "approve_unknown_group", "not_found");
        });

        await c.Run("stamps", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var u = await f.ActiveAsync("s1");
            await f.Store.LockAsync(f.Admin, u.Id);
            var locked = await f.Store.GetUserAsync(u.Id);
            c.True(locked!.SecurityStamp != u.SecurityStamp && locked.Status == "locked", "lock_changes_stamp");
            await f.Store.UnlockAsync(f.Admin, u.Id);
            var unlocked = await f.Store.GetUserAsync(u.Id);
            c.Equal("active", unlocked!.Status, "unlock_reactivates");

            var g = await f.GroupAsync("Kỹ thuật", ("cpk", PermLevel.Edit));
            await f.Store.SetGroupAsync(f.Admin, u.Id, g);
            var moved = await f.Store.GetUserAsync(u.Id);
            c.True(moved!.SecurityStamp != unlocked.SecurityStamp && moved.GroupId == g, "set_group_changes_stamp");

            var temp = await f.Store.ResetPasswordAsync(f.Admin, u.Id);
            var reset = await f.Store.GetUserAsync(u.Id);
            c.True(temp.Length == 10 && !temp.Any(ch => "0O1lI".Contains(ch)), "reset_password_temp_format");
            c.True(reset!.SecurityStamp != moved.SecurityStamp && reset.MustChangePassword, "reset_password_changes_stamp_and_must_change");
            c.Equal(LoginStatus.Ok, (await f.Store.LoginAsync("s1", temp)).Status, "login_with_temp_password");

            await Code(c, () => f.Store.ChangePasswordAsync(u.Id, "not-the-temp", "new-password-1"), "change_password_wrong_old", "bad_password");
            await Code(c, () => f.Store.ChangePasswordAsync(u.Id, temp, "short"), "change_password_weak", "weak_password");
            await f.Store.ChangePasswordAsync(u.Id, temp, "new-password-1");
            var changed = await f.Store.GetUserAsync(u.Id);
            c.True(!changed!.MustChangePassword && changed.SecurityStamp != reset.SecurityStamp, "change_password_clears_must_change");
            c.Equal(LoginStatus.Ok, (await f.Store.LoginAsync("s1", "new-password-1")).Status, "login_with_new_password");

            await f.Store.RevokeSessionsAsync(f.Admin, u.Id);
            c.True((await f.Store.GetUserAsync(u.Id))!.SecurityStamp != changed.SecurityStamp, "revoke_changes_stamp");
        });

        await c.Run("last_admin", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await Code(c, () => f.Store.LockAsync(f.Admin, f.Admin.Id), "cannot_lock_last_admin", "last_admin");
            await Code(c, () => f.Store.RejectAsync(f.Admin, f.Admin.Id), "cannot_reject_last_admin", "last_admin");
            await Code(c, () => f.Store.SetGroupAsync(f.Admin, f.Admin.Id, f.ViewGroupId), "cannot_move_last_admin_to_normal_group", "last_admin");
            await Code(c, () => f.Store.DeleteGroupAsync(f.Admin, f.AdminGroupId), "cannot_delete_admin_group", "admin_group");
            await Code(c, () => f.Store.UpdateGroupAsync(f.Admin, f.AdminGroupId, "X", null, new Dictionary<string, PermLevel>()),
                "cannot_update_admin_group", "admin_group");

            // tài khoản màn hình trong nhóm admin không được tính là admin
            await f.Store.CreateScreenAsync(f.Admin, "scr", "Màn hình", f.AdminGroupId, StoreFixture.Pw);
            await Code(c, () => f.Store.LockAsync(f.Admin, f.Admin.Id), "screen_in_admin_group_not_counted", "last_admin");

            var second = await f.ActiveAsync("admin2", f.AdminGroupId);
            await f.Store.LockAsync(f.Admin, second.Id);
            c.Equal("locked", (await f.Store.GetUserAsync(second.Id))!.Status, "second_admin_can_be_locked");
            await f.Store.UnlockAsync(f.Admin, second.Id);
            await f.Store.SetGroupAsync(f.Admin, f.Admin.Id, f.ViewGroupId);
            c.Equal(f.ViewGroupId, (await f.Store.GetUserAsync(f.Admin.Id))!.GroupId, "admin_can_leave_when_another_admin_exists");
        });

        await c.Run("account_manager_cannot_touch_admins", async () =>
        {
            // Người có accounts.manage nhưng không ở nhóm Quản trị không được tự nâng quyền hay chiếm tài khoản admin.
            var f = await StoreFixture.CreateAsync();
            var mgrGroup = await f.GroupAsync("Trưởng ca", (Permissions.AccountsManage, PermLevel.Edit));
            var mgrUser = await f.ActiveAsync("lead", mgrGroup);
            var mgr = new Actor(mgrUser.Id, mgrUser.Username);
            var pending = await f.RegisterAsync("newbie");

            await Code(c, () => f.Store.SetGroupAsync(mgr, mgr.Id, f.AdminGroupId), "cannot_move_self_into_admin", "admin_only");
            await Code(c, () => f.Store.ApproveAsync(mgr, pending.Id, f.AdminGroupId), "cannot_approve_into_admin", "admin_only");
            await Code(c, () => f.Store.ResetPasswordAsync(mgr, f.Admin.Id), "cannot_reset_admin_password", "admin_only");
            await Code(c, () => f.Store.LockAsync(mgr, f.Admin.Id), "cannot_lock_admin", "admin_only");
            await Code(c, () => f.Store.RevokeSessionsAsync(mgr, f.Admin.Id), "cannot_revoke_admin", "admin_only");
            await Code(c, () => f.Store.SetGroupAsync(mgr, f.Admin.Id, f.ViewGroupId), "cannot_demote_admin", "admin_only");
            await Code(c, () => f.Store.CreateScreenAsync(mgr, "scr2", "Màn hình", f.AdminGroupId, StoreFixture.Pw),
                "cannot_create_screen_in_admin_group", "admin_only");

            // Việc thường vẫn làm được.
            await f.Store.ApproveAsync(mgr, pending.Id, f.ViewGroupId);
            c.Equal("active", (await f.Store.GetUserAsync(pending.Id))!.Status, "manager_can_approve_normal");
            await f.Store.ResetPasswordAsync(mgr, pending.Id);
            // Admin thật vẫn làm được với admin.
            var admin2 = await f.ActiveAsync("admin2", f.AdminGroupId);
            await f.Store.ResetPasswordAsync(f.Admin, admin2.Id);
            c.True(true, "admin_can_reset_admin");
        });

        await c.Run("groups", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var g = await f.GroupAsync("Kỹ thuật", ("cpk", PermLevel.Edit));
            await f.ActiveAsync("m1", g);
            await Code(c, () => f.Store.DeleteGroupAsync(f.Admin, g), "delete_group_in_use", "group_in_use");
            await Code(c, () => f.GroupAsync("Lạ", ("khong.ton.tai", PermLevel.View)), "group_unknown_permission", "unknown_permission");
            await Code(c, () => f.GroupAsync("kỹ thuật"), "group_name_taken", "group_name_taken");

            var v0 = f.Store.GroupsVersion;
            await f.Store.UpdateGroupAsync(f.Admin, g, "Kỹ thuật", "mô tả",
                new Dictionary<string, PermLevel> { ["analytics"] = PermLevel.View });
            var info = (await f.Store.ListGroupsAsync()).Single(x => x.Id == g);
            c.True(info.Grants.Count == 1 && info.Grants["analytics"] == PermLevel.View && info.MemberCount == 1,
                "group_update_changes_permissions");
            c.True(f.Store.GroupsVersion > v0, "group_update_bumps_version");

            var u = (await f.Store.ListUsersAsync("active")).Single(x => x.Username == "m1");
            var perms = await f.Store.GetPermissionsAsync(u);
            c.True(perms.Has("analytics", PermLevel.View) && !perms.Has("cpk", PermLevel.View), "permissions_follow_group");
            var empty = await f.GroupAsync("Trống");
            await f.Store.DeleteGroupAsync(f.Admin, empty);
            c.True((await f.Store.ListGroupsAsync()).All(x => x.Id != empty), "delete_empty_group");
            var pend = await f.RegisterAsync("pend");
            c.True(!(await f.Store.GetPermissionsAsync(pend)).HasAnyView, "pending_user_has_no_permissions");
        });

        await c.Run("screen_and_admin_cli", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var s = await f.Store.CreateScreenAsync(f.Admin, "scr9", "Màn hình 9", f.ViewGroupId, StoreFixture.Pw);
            c.True(s.Kind == "screen" && s.Status == "active" && s.GroupId == f.ViewGroupId, "screen_account_created_active_kind_screen");
            var admin = await f.Store.GetUserAsync(f.Admin.Id);
            c.True(admin!.Status == "active" && admin.GroupIsAdmin && admin.Kind == "person", "create_admin_cli_path");
            await Code(c, () => f.Store.CreateAdminAsync("ADMIN", "x", StoreFixture.Pw), "create_admin_twice", "username_taken");
        });

        await c.Run("audit", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var u = await f.RegisterAsync("au1");
            await f.Store.ApproveAsync(f.Admin, u.Id, f.ViewGroupId);
            await f.Store.LockAsync(f.Admin, u.Id);
            await f.Store.UnlockAsync(f.Admin, u.Id);
            var temp = await f.Store.ResetPasswordAsync(f.Admin, u.Id);
            var g = await f.GroupAsync("G1");
            await f.Store.UpdateGroupAsync(f.Admin, g, "G1", null, new Dictionary<string, PermLevel> { ["cpk"] = PermLevel.View });
            await f.Store.LoginAsync("au1", "wrong-password");
            var log = await f.Store.ListAuditAsync(200);
            foreach (var action in new[] { "approve", "lock", "unlock", "reset_password", "group_create", "group_update", "login_failed" })
                c.True(log.Any(e => e.Action == action), $"audit_records_actions: {action}");
            c.True(log.Where(e => e.Action is not ("login_failed" or "create_admin")).All(e => e.ActorName == "admin"),
                "audit_records_actor (trừ login_failed và create_admin chạy từ CLI)");
            c.True(log.All(e => (e.Note ?? "").Contains(temp) == false && (e.Target ?? "").Contains(temp) == false),
                "audit_never_contains_temp_password");
        });
    }
}
