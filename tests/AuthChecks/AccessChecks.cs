using System.Net;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PMSystem2.Api.Auth;

namespace AuthChecks;

public static class AccessChecks
{
    const int Machine = 5000;

    public static async Task RunAsync(Check c)
    {
        // ---- bảng quyết định thuần ----
        c.Equal(PortDecision.Continue, PortPolicy.Decide(false, false, false), "port_policy_table: web, api, log");
        c.Equal(PortDecision.Continue, PortPolicy.Decide(false, false, true), "port_policy_table: web, api, enforce");
        c.Equal(PortDecision.Continue, PortPolicy.Decide(false, true, true), "port_policy_table: web, machineApi, enforce");
        c.Equal(PortDecision.Continue, PortPolicy.Decide(true, true, false), "port_policy_table: machine, machineApi, log");
        c.Equal(PortDecision.Continue, PortPolicy.Decide(true, true, true), "port_policy_table: machine, machineApi, enforce");
        c.Equal(PortDecision.ContinueAndRecord, PortPolicy.Decide(true, false, false), "port_policy_table: machine, api, log");
        c.Equal(PortDecision.NotFound, PortPolicy.Decide(true, false, true), "port_policy_table: machine, api, enforce");

        await c.Run("machine_port", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await using var app = await TestApp.CreateAsync(f);
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/m", Machine)).StatusCode, "machine_port_anonymous_machine_api");
            var v = await app.SendAsync(HttpMethod.Get, "/v", Machine, local: "10.7.12.61");
            c.Equal(HttpStatusCode.OK, v.StatusCode, "log_mode_allows_and_records: 200");
            await app.SendAsync(HttpMethod.Get, "/m", Machine, local: "::ffff:10.224.189.245", remote: "::ffff:10.224.7.7");
            var snap = app.App.Services.GetRequiredService<MachinePortLog>().Snapshot();
            c.True(snap.Any(e => e.Route == "/m" && e.RemoteIps.Contains("10.224.7.7")), "log_mode_ipv4_mapped_addresses_shown_as_ipv4");
            c.True(snap.Any(e => e.Route == "/v" && e.LocalIp == "10.7.12.61" && !e.IsMachineApi && e.Count == 1),
                "log_mode_allows_and_records: entry with local IP");
            c.True(snap.Any(e => e.Route == "/m" && e.LocalIp == "10.224.189.245" && e.IsMachineApi),
                "log_mode_records_machine_api_local_ip");
            c.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Post, "/e", Machine, csrf: false)).StatusCode,
                "log_mode_machine_port_no_login_like_today");
        });

        await c.Run("enforce", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await using var app = await TestApp.CreateAsync(f, p => p.Mode = "enforce");
            c.Equal(HttpStatusCode.NotFound, (await app.GetAsync("/v", Machine)).StatusCode, "enforce_mode_404");
            c.Equal(HttpStatusCode.NotFound, (await app.GetAsync("/uploads/a.png", Machine)).StatusCode, "enforce_mode_uploads_404");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/m", Machine)).StatusCode, "enforce_mode_machine_api_ok");
            c.True(app.App.Services.GetRequiredService<MachinePortLog>().Snapshot().Count == 0, "enforce_mode_does_not_record");
        });

        await c.Run("web_login_and_permissions", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var viewG = await f.GroupAsync("Xem CPK", ("cpk", PermLevel.View));
            var editG = await f.GroupAsync("Sửa CPK", ("cpk", PermLevel.Edit));
            await f.ActiveAsync("viewer", viewG);
            await f.ActiveAsync("editor", editG);
            await using var app = await TestApp.CreateAsync(f);

            var anon = await app.GetAsync("/v");
            c.True(anon.StatusCode == HttpStatusCode.Unauthorized && await TestApp.CodeOf(anon) == "not_logged_in", "web_requires_login");
            c.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/m")).StatusCode, "web_port_machine_api_needs_login");

            c.Equal(HttpStatusCode.OK, await app.LoginAsync("viewer"), "login viewer");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/v")).StatusCode, "view_vs_edit: view ok");
            var e = await app.SendAsync(HttpMethod.Post, "/e");
            c.True(e.StatusCode == HttpStatusCode.Forbidden && await TestApp.CodeOf(e) == "forbidden", "view_vs_edit: edit forbidden");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/l")).StatusCode, "require_login_any_view_ok");
            c.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/n")).StatusCode, "no_attribute_admin_only: user 403");
            c.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/uploads/a.png")).StatusCode, "uploads_need_improvements_view");

            app.Logout();
            c.Equal(HttpStatusCode.OK, await app.LoginAsync("editor"), "login editor");
            var noCsrf = await app.SendAsync(HttpMethod.Post, "/e", csrf: false);
            c.True(noCsrf.StatusCode == HttpStatusCode.Forbidden && await TestApp.CodeOf(noCsrf) == "csrf", "csrf_header_required: missing");
            c.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Post, "/e")).StatusCode, "csrf_header_required: present");

            app.Logout();
            c.Equal(HttpStatusCode.OK, await app.LoginAsync("admin"), "login admin");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/n")).StatusCode, "no_attribute_admin_only: admin 200");
            c.Equal(HttpStatusCode.NotFound, (await app.GetAsync("/uploads/a.png")).StatusCode, "uploads_pass_through_for_allowed_user");
        });

        await c.Run("session_recheck", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var g = await f.GroupAsync("Xem CPK", ("cpk", PermLevel.View), ("analytics", PermLevel.View));
            var u = await f.ActiveAsync("u1", g);
            await using var app = await TestApp.CreateAsync(f);
            await app.LoginAsync("u1");
            await f.Store.LockAsync(f.Admin, u.Id);
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/v")).StatusCode, "locked_user: still ok within 30 s");
            f.Clock.Advance(TimeSpan.FromSeconds(31));
            c.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/v")).StatusCode, "locked_user_rejected_after_recheck");
            c.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/v")).StatusCode, "locked_user_stays_signed_out");

            await f.Store.UnlockAsync(f.Admin, u.Id);
            app.Logout();
            await app.LoginAsync("u1");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/v")).StatusCode, "relogin after unlock");
            await f.Store.ResetPasswordAsync(f.Admin, u.Id);
            f.Clock.Advance(TimeSpan.FromSeconds(31));
            c.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/v")).StatusCode, "reset_password_kills_session");
        });

        await c.Run("group_change_applies", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var g = await f.GroupAsync("Xem CPK", ("cpk", PermLevel.View), ("analytics", PermLevel.View));
            await f.ActiveAsync("u1", g);
            await using var app = await TestApp.CreateAsync(f);
            await app.LoginAsync("u1");
            c.Equal(HttpStatusCode.OK, (await app.GetAsync("/v")).StatusCode, "group_change_applies: before");
            await f.Store.UpdateGroupAsync(f.Admin, g, "Xem CPK", null, new Dictionary<string, PermLevel> { ["analytics"] = PermLevel.View });
            c.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/v")).StatusCode, "group_change_applies: immediately");
        });

        await c.Run("must_change_password", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var g = await f.GroupAsync("Xem CPK", ("cpk", PermLevel.View));
            var u = await f.ActiveAsync("u1", g);
            var temp = await f.Store.ResetPasswordAsync(f.Admin, u.Id);
            await using var app = await TestApp.CreateAsync(f, map: a => a.MapPost("/api/auth/change-password", () => "cp"));
            c.Equal(HttpStatusCode.OK, await app.LoginAsync("u1", temp), "login with temp");
            var r = await app.GetAsync("/v");
            c.True(r.StatusCode == HttpStatusCode.Forbidden && await TestApp.CodeOf(r) == "must_change_password",
                "must_change_password_blocks_other_routes");
            c.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Post, "/api/auth/change-password")).StatusCode,
                "must_change_password_allows_change_password");
        });

        await c.Run("service_key", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await using var app = await TestApp.CreateAsync(f, auth: a => { a.ServiceKey = "k-123"; a.ServiceViewPermissions = ["cpk"]; });
            var key = new Dictionary<string, string> { ["X-Service-Key"] = "k-123" };
            c.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Get, "/v", remote: "127.0.0.1", csrf: false, headers: key)).StatusCode,
                "service_key_loopback_get_ok");
            c.Equal(HttpStatusCode.Unauthorized, (await app.SendAsync(HttpMethod.Get, "/v", remote: "10.7.1.5", csrf: false, headers: key)).StatusCode,
                "service_key_remote_ip_rejected");
            c.Equal(HttpStatusCode.Forbidden, (await app.SendAsync(HttpMethod.Post, "/e", remote: "127.0.0.1", headers: key)).StatusCode,
                "service_key_cannot_post");
            c.Equal(HttpStatusCode.Forbidden, (await app.SendAsync(HttpMethod.Get, "/n", remote: "127.0.0.1", csrf: false, headers: key)).StatusCode,
                "service_key_only_listed_pages");
            c.Equal(HttpStatusCode.NotFound, (await app.SendAsync(HttpMethod.Get, "/swagger/v1/swagger.json", remote: "127.0.0.1", csrf: false, headers: key)).StatusCode,
                "service_key_can_read_swagger (PM-AI apiwatch; 404 = qua được lớp quyền)");
            // PM-AI gọi route chưa có (ntf-worst, jig-trend) và chờ 404 để tự tính thay; 403 làm hỏng đồng bộ cảnh báo.
            c.Equal(HttpStatusCode.NotFound, (await app.SendAsync(HttpMethod.Get, "/api/v1/production/dashboard/ntf-worst", remote: "127.0.0.1", csrf: false, headers: key)).StatusCode,
                "service_key_unknown_api_route_is_404");
            c.Equal(HttpStatusCode.Unauthorized, (await app.SendAsync(HttpMethod.Get, "/api/v1/production/dashboard/ntf-worst", csrf: false)).StatusCode,
                "anonymous_unknown_api_route_still_401");
            c.Equal(HttpStatusCode.Forbidden, (await app.SendAsync(HttpMethod.Get, "/uploads/a.png", remote: "127.0.0.1", csrf: false, headers: key)).StatusCode,
                "service_key_no_uploads_without_permission");
            c.Equal(HttpStatusCode.Unauthorized, (await app.SendAsync(HttpMethod.Get, "/v", remote: "127.0.0.1", csrf: false,
                headers: new Dictionary<string, string> { ["X-Service-Key"] = "wrong" })).StatusCode, "service_key_wrong_key");
        });

        await c.Run("service_key_unset", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await using var app = await TestApp.CreateAsync(f);
            c.Equal(HttpStatusCode.Unauthorized, (await app.SendAsync(HttpMethod.Get, "/v", remote: "127.0.0.1", csrf: false,
                headers: new Dictionary<string, string> { ["X-Service-Key"] = "" })).StatusCode, "service_key_empty_when_unconfigured");
        });

        await c.Run("cookies", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            await f.Store.CreateScreenAsync(f.Admin, "scr1", "Màn hình", f.ViewGroupId, StoreFixture.Pw);
            await using var app = await TestApp.CreateAsync(f);
            var r = await app.SendAsync(HttpMethod.Post, "/p", json: new TestApp.LoginBody("scr1", StoreFixture.Pw));
            var set = r.Headers.GetValues("Set-Cookie").Single(s => s.StartsWith("pms2_auth="));
            var exp = app.Cookies.GetCookies(new Uri("http://localhost/"))["pms2_auth"]!.Expires.ToUniversalTime();
            var days = (exp - f.Clock.GetUtcNow().UtcDateTime).TotalDays;
            c.True(set.Contains("expires=", StringComparison.OrdinalIgnoreCase) && days > 364 && days < 366,
                $"screen_session_persistent_365_days ({days:F1})");
            c.True(set.Contains("httponly", StringComparison.OrdinalIgnoreCase) && set.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase),
                "cookie_httponly_lax");

            app.Logout();
            var p = await app.SendAsync(HttpMethod.Post, "/p", json: new TestApp.LoginBody("admin", StoreFixture.Pw));
            var pset = p.Headers.GetValues("Set-Cookie").Single(s => s.StartsWith("pms2_auth="));
            c.True(!pset.Contains("expires=", StringComparison.OrdinalIgnoreCase), "person_session_cookie_no_expires");

            var o = new CookieAuthenticationOptions();
            CookieSetup.Configure(o);
            c.True(o.ExpireTimeSpan == TimeSpan.FromHours(12) && o.SlidingExpiration && o.Cookie.Name == "pms2_auth"
                   && o.Cookie.HttpOnly && o.Cookie.SameSite == SameSiteMode.Lax && o.Cookie.SecurePolicy == CookieSecurePolicy.None,
                "cookie_options_12h_sliding");
        });

        await c.Run("rate_limiter", () =>
        {
            var clock = new ManualClock();
            var l = new LoginRateLimiter(clock);
            var okTen = Enumerable.Range(0, 10).All(_ => l.TryAcquire("10.224.1.1"));
            c.True(okTen && !l.TryAcquire("10.224.1.1"), "rate_limiter_per_ip: 11th refused");
            c.True(l.TryAcquire("10.224.1.2"), "rate_limiter_per_ip: other ip ok");
            c.True(l.IsLimited("10.224.1.1") && !l.IsLimited("10.224.1.3"), "rate_limiter_is_limited");
            clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));
            c.True(l.TryAcquire("10.224.1.1"), "rate_limiter_window_slides");
            return Task.CompletedTask;
        });
    }
}
