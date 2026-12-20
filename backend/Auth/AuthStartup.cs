using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace PMSystem2.Api.Auth;

/// <summary>Nguồn kết nối riêng cho schema auth (pool nhỏ, tách khỏi EF).</summary>
public sealed record AuthDataSource(NpgsqlDataSource Ds);

/// <summary>Nối đăng nhập/phân quyền vào backend: cổng, dịch vụ, CORS, pipeline.</summary>
public static class AuthStartup
{
    public const string CorsPolicy = "AllowFrontend";

    /// <summary>log: cả 2 cổng nghe 0.0.0.0. enforce: cổng máy chỉ nghe MachineBind, cổng web 0.0.0.0.</summary>
    public static IReadOnlyList<(string Address, int Port)> PortBindings(PortOptions p) =>
        p.IsEnforce
            ? [.. p.MachineBind.Select(a => (a, p.MachinePort)), ("0.0.0.0", p.WebPort)]
            : [("0.0.0.0", p.MachinePort), ("0.0.0.0", p.WebPort)];

    public static void ConfigurePorts(KestrelServerOptions o, PortOptions p)
    {
        foreach (var (address, port) in PortBindings(p))
        {
            if (address == "0.0.0.0") o.ListenAnyIP(port);
            else o.Listen(IPAddress.Parse(address), port);
        }
    }

    public static void AddPms2Auth(this WebApplicationBuilder b, string connectionString)
    {
        var ports = b.Configuration.GetSection("Ports");
        var auth = b.Configuration.GetSection("Auth");
        b.Services.Configure<PortOptions>(ports);
        b.Services.Configure<AuthOptions>(auth);

        var csb = new NpgsqlConnectionStringBuilder(connectionString)
        {
            MaxPoolSize = 5,
            MinPoolSize = 0,
            ApplicationName = "FCT-System-API-auth",
        };
        var ds = NpgsqlDataSource.Create(csb.ConnectionString);
        b.Services.AddSingleton(new AuthDataSource(ds));
        b.Services.TryAddSingleton(TimeProvider.System);
        b.Services.AddSingleton(sp => new AuthStore(ds, sp.GetRequiredService<TimeProvider>()));
        b.Services.AddPms2AccessCore();

        // Khóa ký cookie ở thư mục cố định, mã hóa DPAPI theo máy: khởi động lại hay chép lại thư mục publish
        // không đăng xuất mọi người (tài khoản màn hình giữ đăng nhập 365 ngày).
        var keysPath = auth["KeysPath"];
        if (string.IsNullOrWhiteSpace(keysPath))
            keysPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PMSystem2", "keys");
        var dp = b.Services.AddDataProtection()
            .SetApplicationName("PMSystem2")
            .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        if (OperatingSystem.IsWindows()) dp.ProtectKeysWithDpapi(protectToLocalMachine: true);

        var origins = auth.GetSection("AllowedOrigins").Get<string[]>() ?? [];
        b.Services.AddCors(o => o.AddPolicy(CorsPolicy, policy => policy
            .WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));
    }

    /// <summary>CORS → định tuyến → cookie → kiểm tra truy cập. Gọi trước swagger, file tĩnh và map endpoint.</summary>
    public static void UsePms2Auth(this WebApplication app)
    {
        app.UseCors(CorsPolicy);
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<AccessMiddleware>();
    }

    /// <summary>Tạo schema auth lúc khởi động; lỗi chỉ ghi log, không làm hỏng phần khởi động còn lại.</summary>
    public static async Task EnsureAuthSchemaAsync(this WebApplication app, ILogger logger)
    {
        try
        {
            await AuthSchema.EnsureAsync(app.Services.GetRequiredService<AuthDataSource>().Ds);
            logger.LogInformation("Schema auth sẵn sàng.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Không tạo được schema auth — đăng nhập sẽ lỗi cho tới khi sửa.");
        }
    }
}
