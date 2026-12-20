using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using PMSystem2.Api.Auth;
using PMSystem2.Api.Controllers;

namespace AuthChecks;

/// <summary>Mọi action của backend phải khai báo quyền; route máy trong bản kiểm kê phải là [MachineApi].</summary>
public static class CoverageChecks
{
    public sealed record ActionInfo(string Name, string Method, string Template, bool MachineApi, object? Rule);

    static readonly Type[] RuleTypes = [typeof(RequirePermissionAttribute), typeof(RequireLoginAttribute), typeof(PublicApiAttribute)];

    public static List<ActionInfo> Actions()
    {
        var list = new List<ActionInfo>();
        var controllers = typeof(AuthController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract);
        foreach (var ctl in controllers)
        {
            var routes = ctl.GetCustomAttributes<RouteAttribute>(true).Select(r => r.Template).DefaultIfEmpty("").ToList();
            var ctlRule = ctl.GetCustomAttributes(true).LastOrDefault(a => RuleTypes.Contains(a.GetType()));
            var ctlMachine = ctl.IsDefined(typeof(MachineApiAttribute), true);
            foreach (var m in ctl.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var https = m.GetCustomAttributes<HttpMethodAttribute>(true).ToList();
                if (https.Count == 0) continue;
                var rule = m.GetCustomAttributes(true).LastOrDefault(a => RuleTypes.Contains(a.GetType())) ?? ctlRule;
                var machine = ctlMachine || m.IsDefined(typeof(MachineApiAttribute), true);
                foreach (var h in https)
                foreach (var verb in h.HttpMethods)
                foreach (var r in routes)
                    list.Add(new ActionInfo($"{ctl.Name}.{m.Name}", verb, Normalize(r + "/" + (h.Template ?? "")), machine, rule));
            }
        }
        return list;
    }

    public static string Normalize(string template) =>
        Regex.Replace(template.Trim('/').ToLowerInvariant(), @"\{[^}]*\}", "{}").TrimEnd('/');

    public static List<(string Method, string Route)> InventoryRows()
    {
        var path = Path.Combine(PermissionChecks.RepoRoot(), "docs", "superpowers", "specs", "2026-12-20-machine-api-inventory.md");
        return File.ReadAllLines(path)
            .Select(l => Regex.Match(l, @"^\|\s*(GET|POST|PUT|PATCH|DELETE)\s*\|\s*([^|\s]+)\s*\|"))
            .Where(m => m.Success)
            .Select(m => (m.Groups[1].Value, Normalize(m.Groups[2].Value)))
            .Distinct().ToList();
    }

    public static async Task RunAsync(Check c)
    {
        var actions = Actions();
        c.True(actions.Count > 100, $"actions discovered ({actions.Count})");

        var missing = actions.Where(a => !a.MachineApi && a.Rule == null).Select(a => a.Name).Distinct().ToList();
        c.True(missing.Count == 0, "every_action_annotated" + (missing.Count > 0 ? ": thiếu " + string.Join(", ", missing) : ""));

        var rows = InventoryRows();
        c.True(rows.Count >= 20, $"inventory rows parsed ({rows.Count})");
        foreach (var (method, route) in rows)
        {
            var hits = actions.Where(a => a.Method == method && a.Template == route).ToList();
            c.True(hits.Count > 0 && hits.All(a => a.MachineApi), $"inventory_routes_are_machine_api: {method} {route}");
        }

        foreach (var (method, route) in new[]
        {
            ("POST", "api/v1/commands/send"), ("POST", "api/v1/commands/change-model"), ("POST", "api/v1/commands/restart"),
            ("POST", "api/v1/commands/update"), ("POST", "api/v1/machines/{}/assign"), ("DELETE", "api/v1/machines/{}"),
            ("POST", "api/v1/commands/share-log-folders"),
        })
        {
            var a = actions.Single(x => x.Method == method && x.Template == route);
            c.True(a.Rule is RequirePermissionAttribute rp && rp.Level == PermLevel.Edit && rp.Keys.Contains(Permissions.MachineControl),
                $"dangerous_actions_need_machine_control: {method} {route}");
        }

        var weakWrites = actions
            .Where(a => a.Method != "GET" && !a.Name.StartsWith("AuthController."))
            .Where(a => a.Rule is RequireLoginAttribute or PublicApiAttribute
                        || (a.Rule is RequirePermissionAttribute rp && rp.Level != PermLevel.Edit))
            .Select(a => a.Name).Distinct().ToList();
        c.True(weakWrites.Count == 0, "writes_need_edit" + (weakWrites.Count > 0 ? ": " + string.Join(", ", weakWrites) : ""));

        var unknownKeys = actions.Select(a => a.Rule).OfType<RequirePermissionAttribute>()
            .SelectMany(r => r.Keys).Where(k => !Permissions.IsKnown(k)).Distinct().ToList();
        c.True(unknownKeys.Count == 0, "permission_keys_known" + (unknownKeys.Count > 0 ? ": " + string.Join(", ", unknownKeys) : ""));

        // ---- quy tắc lệnh máy (hàm thuần) ----
        var none = PermissionSet.None;
        var cleanup = PermissionSet.Create(false, "person", [("pc-disk-cleanup", PermLevel.Edit)]);
        var control = PermissionSet.Create(false, "person", [(Permissions.MachineControl, PermLevel.Edit)]);
        c.True(CommandPortRule.Check(true, "model.change", none).Allowed, "command_rule: machine port model.change");
        c.True(CommandPortRule.Check(true, "MODEL.CHANGE", none).Allowed, "command_rule: machine port case-insensitive");
        c.Equal("machine_port_command", CommandPortRule.Check(true, "restart", control).Code, "command_rule: machine port restart refused");
        c.True(CommandPortRule.Check(false, "disk.cleanup.run", cleanup).Allowed, "command_rule: web cleanup with pc-disk-cleanup edit");
        c.Equal("forbidden", CommandPortRule.Check(false, "restart", cleanup).Code, "command_rule: web restart needs machine.control");
        c.True(CommandPortRule.Check(false, "restart", control).Allowed, "command_rule: web restart with machine.control");

        await c.Run("machine_port_only_model_change", async () =>
        {
            var f = await StoreFixture.CreateAsync();
            var g = await f.GroupAsync("Dọn ổ", ("pc-disk-cleanup", PermLevel.Edit));
            await f.ActiveAsync("cleaner", g);
            await using var app = await TestApp.CreateAsync(f,
                services: s => { s.AddSignalR(); s.AddControllers().AddApplicationPart(typeof(AuthController).Assembly); },
                map: a => a.MapControllers());
            var restart = await app.SendAsync(HttpMethod.Post, "/api/v1/commands/send", port: 5000, csrf: false,
                json: new { macAddress = "AA", command = "restart" });
            c.True(restart.StatusCode == HttpStatusCode.Forbidden && await TestApp.CodeOf(restart) == "machine_port_command",
                "machine_port_only_model_change: restart 403");
            var change = await app.SendAsync(HttpMethod.Post, "/api/v1/commands/send", port: 5000, csrf: false,
                json: new { macAddress = "AA", command = "model.change", data = new { model = "X" } });
            c.True(change.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict,
                $"machine_port_only_model_change: model.change passes ({change.StatusCode})");

            await app.SendAsync(HttpMethod.Post, "/api/auth/login", json: new { username = "cleaner", password = StoreFixture.Pw });
            var webRestart = await app.SendAsync(HttpMethod.Post, "/api/v1/commands/send", json: new { macAddress = "AA", command = "restart" });
            c.True(webRestart.StatusCode == HttpStatusCode.Forbidden, "web_cleanup_user_cannot_restart");
            var webCleanup = await app.SendAsync(HttpMethod.Post, "/api/v1/commands/send", json: new { macAddress = "AA", command = "disk.cleanup.run" });
            c.True(webCleanup.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict,
                $"web_cleanup_user_can_send_cleanup ({webCleanup.StatusCode})");
        });
    }
}
