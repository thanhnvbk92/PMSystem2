using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using PMSystem2.Api.Auth;
using PMSystem2.Api.Controllers;

namespace AuthChecks;

/// <summary>Check qua TestServer với AuthController + AccountsController thật (cổng web).</summary>
public static class ApiChecks
{
    public static Task<TestApp> AppAsync(StoreFixture f) => TestApp.CreateAsync(f,
        services: s => s.AddControllers().AddApplicationPart(typeof(AuthController).Assembly),
        map: a => a.MapControllers());

    static Task<HttpResponseMessage> Login(TestApp app, string u, string pw = StoreFixture.Pw, string remote = "10.7.1.5") =>
        app.SendAsync(HttpMethod.Post, "/api/auth/login", remote: remote, json: new { username = u, password = pw });

    static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    public static async Task RunAsync(Check c)
    {
        await c.Run("register_approve_login", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await using var app = await AppAsync(f);
            var reg = await app.SendAsync(HttpMethod.Post, "/api/auth/register",
                json: new { username = "nv001", fullName = "Nguyễn Văn A", department = "PM", email = (string?)null, password = "abcdefgh" });
            c.Equal(HttpStatusCode.Created, reg.StatusCode, "register_201");
            var dup = await app.SendAsync(HttpMethod.Post, "/api/auth/register",
                json: new { username = "NV001", fullName = "B", password = "abcdefgh" });
            c.True(dup.StatusCode == HttpStatusCode.Conflict && await TestApp.CodeOf(dup) == "username_taken", "register_duplicate_409");
            var weak = await app.SendAsync(HttpMethod.Post, "/api/auth/register", json: new { username = "nv2", fullName = "B", password = "123" });
            c.True(weak.StatusCode == HttpStatusCode.BadRequest && await TestApp.CodeOf(weak) == "weak_password", "register_weak_400");

            var pend = await Login(app, "nv001", "abcdefgh");
            c.True(pend.StatusCode == HttpStatusCode.Forbidden && await TestApp.CodeOf(pend) == "pending", "register_then_login_pending");

            c.Equal(HttpStatusCode.OK, (await Login(app, "admin")).StatusCode, "admin login");
            var users = await Json(await app.GetAsync("/api/accounts/users?status=pending"));
            var id = users.EnumerateArray().Single(u => u.GetProperty("username").GetString() == "nv001").GetProperty("id").GetInt64();
            c.True(!users.EnumerateArray().First().TryGetProperty("securityStamp", out _), "users_list_hides_stamp");
            var g = await app.SendAsync(HttpMethod.Post, "/api/accounts/groups",
                json: new { name = "Kỹ thuật", description = "", grants = new Dictionary<string, string> { ["cpk"] = "edit", ["analytics"] = "view" } });
            c.Equal(HttpStatusCode.OK, g.StatusCode, "create_group");
            var gid = (await Json(g)).GetProperty("id").GetInt32();
            c.Equal(HttpStatusCode.NoContent, (await app.SendAsync(HttpMethod.Post, $"/api/accounts/users/{id}/approve", json: new { groupId = gid })).StatusCode,
                "approve_204");

            app.Logout();
            var ok = await Login(app, "nv001", "abcdefgh");
            c.Equal(HttpStatusCode.OK, ok.StatusCode, "approve_then_login_ok");
            var me = await Json(await app.GetAsync("/api/auth/me"));
            var perms = me.GetProperty("permissions");
            c.True(me.GetProperty("fullName").GetString() == "Nguyễn Văn A" && me.GetProperty("groupName").GetString() == "Kỹ thuật"
                   && perms.GetProperty("cpk").GetString() == "edit" && perms.GetProperty("analytics").GetString() == "view"
                   && !me.GetProperty("isAdmin").GetBoolean(), "approve_then_login_ok_me");

            var acc = await app.GetAsync("/api/accounts/users");
            c.True(acc.StatusCode == HttpStatusCode.Forbidden && await TestApp.CodeOf(acc) == "forbidden", "accounts_requires_accounts_manage");
            var defs = await Json(await app.GetAsync("/api/auth/permissions"));
            c.True(defs.GetArrayLength() == Permissions.All.Count, "permissions_list");

            c.Equal(HttpStatusCode.NoContent, (await app.SendAsync(HttpMethod.Post, "/api/auth/logout")).StatusCode, "logout_204");
            var after = await app.GetAsync("/api/auth/me");
            c.True(after.StatusCode == HttpStatusCode.Unauthorized && await TestApp.CodeOf(after) == "not_logged_in", "logout_clears_cookie");
        });

        await c.Run("login_errors", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await f.ActiveAsync("u1");
            await f.Store.CreateScreenAsync(f.Admin, "scr1", "Màn hình", f.ViewGroupId, StoreFixture.Pw);
            await using var app = await AppAsync(f);
            var bad = await Login(app, "u1", "wrong-password");
            var body = await Json(bad);
            c.True(bad.StatusCode == HttpStatusCode.Unauthorized && body.GetProperty("code").GetString() == "bad_credentials"
                   && body.GetProperty("message").GetString() == "Sai mã nhân viên hoặc mật khẩu", "login_bad_credentials_401_message_vi");
            for (var i = 0; i < 4; i++) await Login(app, "u1", "wrong-password");
            var tl = await Login(app, "u1");
            var tlb = await Json(tl);
            c.True((int)tl.StatusCode == 429 && tlb.GetProperty("code").GetString() == "temporarily_locked"
                   && tlb.TryGetProperty("lockedUntil", out _), "login_temporarily_locked_429");

            for (var i = 0; i < 10; i++) await Login(app, "scr1", "wrong-password", remote: "10.224.5.5");
            var rl = await Login(app, "scr1", remote: "10.224.5.5");
            c.True((int)rl.StatusCode == 429 && await TestApp.CodeOf(rl) == "rate_limited", "screen_login_rate_limited_429");
            c.Equal(HttpStatusCode.OK, (await Login(app, "scr1", remote: "10.224.5.6")).StatusCode, "screen_login_other_ip_ok");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/api/auth/me")).StatusCode, "screen_me_after_login");
            app.Logout();
            c.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/api/auth/me")).StatusCode, "me_401_without_cookie");
        });

        await c.Run("reset_and_change_password", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var g = await f.GroupAsync("Xem CPK", ("cpk", PermLevel.View));
            var u = await f.ActiveAsync("u1", g);
            await using var app = await AppAsync(f);
            await Login(app, "admin");
            var reset = await app.SendAsync(HttpMethod.Post, $"/api/accounts/users/{u.Id}/reset-password");
            var temp = (await Json(reset)).GetProperty("temporaryPassword").GetString()!;
            c.True(reset.StatusCode == HttpStatusCode.OK && temp.Length == 10, "reset_password_returns_temp");
            app.Logout();

            c.Equal(HttpStatusCode.OK, (await Login(app, "u1", temp)).StatusCode, "login_with_temp");
            var me = await Json(await app.GetAsync("/api/auth/me"));
            c.True(me.GetProperty("mustChangePassword").GetBoolean(), "reset_forces_change: me flag");
            var blocked = await app.GetAsync("/api/accounts/users");
            c.True(await TestApp.CodeOf(blocked) == "must_change_password", "reset_forces_change: other routes blocked");
            var cp = await app.SendAsync(HttpMethod.Post, "/api/auth/change-password", json: new { oldPassword = temp, newPassword = "brand-new-pass" });
            c.Equal(HttpStatusCode.NoContent, cp.StatusCode, "change_password_204");
            var me2 = await Json(await app.GetAsync("/api/auth/me"));
            c.True(!me2.GetProperty("mustChangePassword").GetBoolean(), "change_password_reissues_cookie");
            f.Clock.Advance(TimeSpan.FromSeconds(31));
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/api/auth/me")).StatusCode, "session_survives_recheck_after_change");
            var wrong = await app.SendAsync(HttpMethod.Post, "/api/auth/change-password", json: new { oldPassword = "nope-nope", newPassword = "brand-new-pass2" });
            c.True(wrong.StatusCode == HttpStatusCode.BadRequest && await TestApp.CodeOf(wrong) == "bad_password", "change_password_wrong_old_400");
        });

        await c.Run("admin_rules", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await using var app = await AppAsync(f);
            await Login(app, "admin");
            var self = await app.SendAsync(HttpMethod.Post, $"/api/accounts/users/{f.Admin.Id}/lock");
            c.True(self.StatusCode == HttpStatusCode.Conflict && await TestApp.CodeOf(self) == "last_admin", "last_admin_409");
            var missing = await app.SendAsync(HttpMethod.Post, "/api/accounts/users/99999/lock");
            c.Equal(HttpStatusCode.NotFound, missing.StatusCode, "unknown_user_404");
            var badLevel = await app.SendAsync(HttpMethod.Post, "/api/accounts/groups",
                json: new { name = "X", grants = new Dictionary<string, string> { ["cpk"] = "owner" } });
            c.True(badLevel.StatusCode == HttpStatusCode.BadRequest && await TestApp.CodeOf(badLevel) == "unknown_permission", "bad_level_400");
            var scr = await app.SendAsync(HttpMethod.Post, "/api/accounts/screens",
                json: new { username = "scr-l1", fullName = "Màn hình line 1", groupId = f.ViewGroupId, password = "screen-pass-1" });
            c.Equal(HttpStatusCode.OK, scr.StatusCode, "create_screen");
            var groups = await Json(await app.GetAsync("/api/accounts/groups"));
            var view = groups.EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == f.ViewGroupId);
            c.True(view.GetProperty("grants").GetProperty("cpk").GetString() == "view" && view.GetProperty("memberCount").GetInt32() == 1,
                "groups_list_levels_as_strings");
            var audit = await Json(await app.GetAsync("/api/accounts/audit?limit=50"));
            c.True(audit.EnumerateArray().Any(a => a.GetProperty("action").GetString() == "screen_create"), "audit_endpoint");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/api/accounts/machine-port-log")).StatusCode, "machine_port_log_endpoint");
        });
    }
}
