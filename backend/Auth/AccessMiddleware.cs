using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace PMSystem2.Api.Auth;

/// <summary>
/// Kiểm tra truy cập cho mọi request (đặt sau UseRouting + UseAuthentication):
/// 1. cổng máy: chính sách log/enforce, không cần đăng nhập;
/// 2. cổng web: khóa dịch vụ (loopback, chỉ GET) → CSRF → [PublicApi] → đăng nhập → buộc đổi mật khẩu
///    → quyền theo metadata endpoint (mặc định: chỉ admin).
/// </summary>
public sealed class AccessMiddleware(
    RequestDelegate next,
    IOptionsMonitor<PortOptions> ports,
    IOptionsMonitor<AuthOptions> auth,
    MachinePortLog portLog,
    PermissionCache cache)
{
    public const string CsrfHeader = "X-PMS2";
    public const string ServiceKeyHeader = "X-Service-Key";

    private static readonly Dictionary<string, string> Messages = new()
    {
        ["not_logged_in"] = "Bạn cần đăng nhập",
        ["forbidden"] = "Bạn không có quyền thực hiện thao tác này",
        ["csrf"] = "Yêu cầu không hợp lệ (thiếu header X-PMS2)",
        ["must_change_password"] = "Bạn phải đổi mật khẩu trước khi tiếp tục",
        ["bad_service_key"] = "Khóa dịch vụ không hợp lệ",
        ["service_key_not_local"] = "Khóa dịch vụ chỉ dùng được từ chính máy chủ",
        ["service_key_read_only"] = "Khóa dịch vụ chỉ được đọc dữ liệu",
    };

    /// <summary>Đường dẫn tự phục vụ: dùng được khi đã đăng nhập, kể cả khi phải đổi mật khẩu.</summary>
    public static readonly string[] SelfService =["/api/auth/change-password", "/api/auth/logout", "/api/auth/me"];

    public async Task InvokeAsync(HttpContext ctx)
    {
        var endpoint = ctx.GetEndpoint();
        var meta = endpoint?.Metadata;
        var isMachineApi = meta?.GetMetadata<MachineApiAttribute>() != null;
        var p = ports.CurrentValue;

        // ---- 1. cổng máy ----
        if (ctx.Connection.LocalPort == p.MachinePort)
        {
            ctx.Items[AuthHttp.ItemIsMachinePort] = true;
            var decision = PortPolicy.Decide(true, isMachineApi, p.IsEnforce);
            if (decision == PortDecision.NotFound)
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            if (!p.IsEnforce)
                portLog.Record(ctx.Request.Method, RouteOf(ctx, endpoint),
                    Show(ctx.Connection.LocalIpAddress), Show(ctx.Connection.RemoteIpAddress), isMachineApi);
            await next(ctx);
            return;
        }

        // ---- 2. cổng web ----
        var method = ctx.Request.Method;
        var isRead = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

        if (ctx.Request.Headers.TryGetValue(ServiceKeyHeader, out var keyHeader))
        {
            var expected = auth.CurrentValue.ServiceKey;
            if (string.IsNullOrEmpty(expected) || !KeyEquals(keyHeader.ToString(), expected))
            {
                await WriteErrorAsync(ctx, 401, "bad_service_key");
                return;
            }
            if (!IsLoopback(ctx.Connection.RemoteIpAddress))
            {
                await WriteErrorAsync(ctx, 401, "service_key_not_local");
                return;
            }
            if (!isRead)
            {
                await WriteErrorAsync(ctx, 403, "service_key_read_only");
                return;
            }
            var service = PermissionSet.Create(false, "screen",
                auth.CurrentValue.ServiceViewPermissions.Select(k => (k, PermLevel.View)));
            ctx.Items[AuthHttp.ItemPermissions] = service;
            if (IsAllowed(ctx, meta, service, isService: true)) await next(ctx);
            else await WriteErrorAsync(ctx, 403, "forbidden");
            return;
        }

        if (!isRead && !HttpMethods.IsOptions(method) && ctx.Request.Headers[CsrfHeader] != "1")
        {
            await WriteErrorAsync(ctx, 403, "csrf");
            return;
        }

        if (RuleOf(meta) is PublicApiAttribute)
        {
            await next(ctx);
            return;
        }

        var user = ctx.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            await WriteErrorAsync(ctx, 401, "not_logged_in");
            return;
        }

        var isSelfService = SelfService.Any(a => ctx.Request.Path.Equals(a, StringComparison.OrdinalIgnoreCase));
        if (user.FindFirstValue(CookieSetup.ClaimMustChange) == "1" && !isSelfService)
        {
            await WriteErrorAsync(ctx, 403, "must_change_password");
            return;
        }

        var gid = int.TryParse(user.FindFirstValue(CookieSetup.ClaimGroup), out var g) ? g : (int?)null;
        var perms = await cache.GetAsync(gid, user.FindFirstValue(CookieSetup.ClaimKind) ?? "person");
        ctx.Items[AuthHttp.ItemPermissions] = perms;

        // Đường dẫn tự phục vụ: mọi người đã đăng nhập (kể cả nhóm chưa có quyền trang nào).
        if (isSelfService || IsAllowed(ctx, meta, perms, isService: false)) await next(ctx);
        else await WriteErrorAsync(ctx, 403, "forbidden");
    }

    /// <summary>Quy tắc cụ thể nhất (action thắng controller) trong 3 loại attribute quyền.</summary>
    public static object? RuleOf(EndpointMetadataCollection? meta) =>
        meta?.LastOrDefault(m => m is RequirePermissionAttribute or RequireLoginAttribute or PublicApiAttribute);

    private static bool IsAllowed(HttpContext ctx, EndpointMetadataCollection? meta, PermissionSet perms, bool isService)
    {
        if (meta == null)
        {
            // Không có endpoint: ảnh cải tiến cần Xem trang cải tiến; swagger: admin hoặc khóa dịch vụ
            // (PM-AI đọc swagger.json để phát hiện API mới); còn lại chỉ admin.
            if (ctx.Request.Path.StartsWithSegments("/uploads")) return perms.Has("improvements", PermLevel.View);
            if (ctx.Request.Path.StartsWithSegments("/swagger")) return perms.IsAdmin || isService;
            // Route /api không tồn tại không chứa dữ liệu: cho qua để routing trả 404 (PM-AI dựa vào 404 để tự tính thay).
            if (ctx.Request.Path.StartsWithSegments("/api")) return true;
            return perms.IsAdmin;
        }
        switch (RuleOf(meta))
        {
            case PublicApiAttribute:
                return true;
            case RequirePermissionAttribute rp:
                return perms.HasAny(rp.Level, rp.Keys);
            case RequireLoginAttribute:
                return perms.HasAnyView;
            default:
                return perms.IsAdmin;
        }
    }

    private static string RouteOf(HttpContext ctx, Endpoint? endpoint) =>
        endpoint is RouteEndpoint re && re.RoutePattern.RawText is { } raw
            ? "/" + raw.TrimStart('/')
            : ctx.Request.Path.Value ?? "/";

    /// <summary>IPv4 dạng IPv6 (::ffff:10.224.189.245, do nghe dual-stack) hiện thành IPv4 cho dễ đọc.</summary>
    private static string Show(IPAddress? ip) =>
        ip == null ? "?" : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();

    private static bool IsLoopback(IPAddress? ip) => ip != null && IPAddress.IsLoopback(ip);

    private static bool KeyEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    public static async Task WriteErrorAsync(HttpContext ctx, int status, string code, string? message = null)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(new { code, message = message ?? Messages.GetValueOrDefault(code, code) });
    }
}
