using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PMSystem2.Api.Auth;

namespace AuthChecks;

public static class StartupChecks
{
    public static async Task RunAsync(Check c)
    {
        var log = AuthStartup.PortBindings(new PortOptions { Mode = "log" });
        c.True(log.SequenceEqual([("0.0.0.0", 5000), ("0.0.0.0", 5100)]), "ports_log_mode");
        var enforce = AuthStartup.PortBindings(new PortOptions { Mode = "enforce" });
        c.True(enforce.SequenceEqual([("10.224.189.245", 5000), ("127.0.0.1", 5000), ("0.0.0.0", 5100)]), "ports_enforce_mode");
        var custom = AuthStartup.PortBindings(new PortOptions { Mode = "log", MachinePort = 5900, WebPort = 5910 });
        c.True(custom.SequenceEqual([("0.0.0.0", 5900), ("0.0.0.0", 5910)]), "ports_from_config");

        await c.Run("cookie_keys_survive_restart", async () =>
        {
            // Khóa ký cookie phải nằm ở thư mục cố định: khởi động lại / chép lại publish không được
            // đăng xuất mọi người (tài khoản màn hình giữ đăng nhập 365 ngày).
            await TestDb.FreshAsync();
            var dir = Path.Combine(Path.GetTempPath(), "pms2-keys-" + Guid.NewGuid().ToString("N"));
            IDataProtector Protector()
            {
                var b = WebApplication.CreateBuilder();
                b.WebHost.UseTestServer();
                b.Logging.ClearProviders();
                b.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:KeysPath"] = dir });
                b.AddPms2Auth(TestDb.ConnectionString);
                return b.Build().Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("cookie-test");
            }
            try
            {
                var token = Protector().Protect("hello");
                c.True(Directory.Exists(dir) && Directory.GetFiles(dir, "*.xml").Length > 0, "cookie_keys_written_to_KeysPath");
                string? back = null;
                try { back = Protector().Unprotect(token); } catch { }
                c.Equal("hello", back, "cookie_from_first_run_readable_after_restart");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });

        await c.Run("cors_origins_from_config", async () =>
        {
            await TestDb.FreshAsync();
            var b = WebApplication.CreateBuilder();
            b.WebHost.UseTestServer();
            b.Logging.ClearProviders();
            b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:AllowedOrigins:0"] = "http://10.224.189.245:3000",
            });
            b.AddPms2Auth(TestDb.ConnectionString);
            var app = b.Build();
            app.UsePms2Auth();
            app.MapGet("/pub", () => "ok").WithMetadata(new PublicApiAttribute());
            await app.StartAsync();
            try
            {
                var http = app.GetTestClient();
                async Task<HttpResponseMessage> Preflight(string origin)
                {
                    var req = new HttpRequestMessage(HttpMethod.Options, "/pub");
                    req.Headers.Add("Origin", origin);
                    req.Headers.Add("Access-Control-Request-Method", "POST");
                    req.Headers.Add("Access-Control-Request-Headers", "x-pms2,content-type");
                    return await http.SendAsync(req);
                }
                var ok = await Preflight("http://10.224.189.245:3000");
                c.True(ok.Headers.TryGetValues("Access-Control-Allow-Origin", out var o) && o.Single() == "http://10.224.189.245:3000"
                       && ok.Headers.TryGetValues("Access-Control-Allow-Credentials", out var cr) && cr.Single() == "true",
                    "cors_origins_from_config: allowed origin with credentials");
                var bad = await Preflight("http://evil.example");
                c.True(!bad.Headers.Contains("Access-Control-Allow-Origin"), "cors_origins_from_config: unknown origin refused");
            }
            finally
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
        });

        await c.Run("create_admin_cli", async () =>
        {
            await TestDb.FreshAsync();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = TestDb.ConnectionString,
            }).Build();
            string[] args = ["create-admin", "--username", "a1", "--full-name", "Quản trị A", "--password-stdin"];
            var out1 = new StringWriter();
            var code1 = await AdminCli.RunAsync(args, config, new StringReader("cli-password-1\n"), out1);
            var ds = Npgsql.NpgsqlDataSource.Create(TestDb.ConnectionString);
            var admin = await TestDb.ScalarAsync<bool>(ds,
                "SELECT g.is_admin AND u.status = 'active' FROM auth.users u JOIN auth.groups g ON g.id = u.group_id WHERE u.username = 'a1'");
            c.True(code1 == 0 && admin, "create_admin_cli: exit 0, admin active");
            c.True(!out1.ToString().Contains("cli-password-1"), "create_admin_cli: password never printed");
            var out2 = new StringWriter();
            var code2 = await AdminCli.RunAsync(args, config, new StringReader("cli-password-1\n"), out2);
            c.True(code2 != 0 && out2.ToString().Contains("đã được đăng ký"), "create_admin_cli: second run refused");
            var out3 = new StringWriter();
            var code3 = await AdminCli.RunAsync(["create-admin", "--username", "a2", "--full-name", "B", "--password-stdin"], config,
                new StringReader("short\n"), out3);
            c.True(code3 != 0 && out3.ToString().Contains("ít nhất 8"), "create_admin_cli: weak password refused");
            await ds.DisposeAsync();
        });
    }
}
