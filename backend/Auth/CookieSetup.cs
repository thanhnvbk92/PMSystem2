using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace PMSystem2.Api.Auth;

/// <summary>Cookie <c>pms2_auth</c>, claims của phiên, kiểm tra lại phiên với DB mỗi 30 giây.</summary>
public static class CookieSetup
{
    public const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string CookieName = "pms2_auth";
    public static readonly TimeSpan PersonLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan ScreenLifetime = TimeSpan.FromDays(365);
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(30);

    public const string ClaimUserId = "uid", ClaimName = "name", ClaimKind = "kind", ClaimGroup = "gid",
        ClaimStamp = "stamp", ClaimChecked = "chk", ClaimMustChange = "mcp";

    public static void Configure(CookieAuthenticationOptions o)
    {
        o.Cookie.Name = CookieName;
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.None; // http nội bộ
        o.ExpireTimeSpan = PersonLifetime;
        o.SlidingExpiration = true;
        o.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = ValidateAsync,
            OnRedirectToLogin = ctx => AccessMiddleware.WriteErrorAsync(ctx.HttpContext, 401, "not_logged_in"),
            OnRedirectToAccessDenied = ctx => AccessMiddleware.WriteErrorAsync(ctx.HttpContext, 403, "forbidden"),
        };
    }

    public static ClaimsPrincipal CreatePrincipal(AuthUser u, DateTimeOffset checkedAt)
    {
        var id = new ClaimsIdentity(
        [
            new Claim(ClaimUserId, u.Id.ToString()),
            new Claim(ClaimName, u.Username),
            new Claim(ClaimKind, u.Kind),
            new Claim(ClaimGroup, u.GroupId?.ToString() ?? ""),
            new Claim(ClaimStamp, u.SecurityStamp),
            new Claim(ClaimChecked, checkedAt.ToUnixTimeSeconds().ToString()),
            new Claim(ClaimMustChange, u.MustChangePassword ? "1" : "0"),
        ], Scheme, ClaimName, null);
        return new ClaimsPrincipal(id);
    }

    /// <summary>Đăng nhập: người → cookie phiên, 12 giờ trượt; màn hình → cookie bền 365 ngày, trượt.</summary>
    public static Task SignInAsync(HttpContext ctx, AuthUser u, DateTimeOffset now)
    {
        var screen = u.Kind == "screen";
        var props = new AuthenticationProperties
        {
            IsPersistent = screen,
            IssuedUtc = now,
            ExpiresUtc = now + (screen ? ScreenLifetime : PersonLifetime),
            AllowRefresh = true,
        };
        return ctx.SignInAsync(Scheme, CreatePrincipal(u, now), props);
    }

    private static async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var p = ctx.Principal;
        var clock = ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow();
        if (p == null || !long.TryParse(p.FindFirstValue(ClaimUserId), out var uid)
            || !long.TryParse(p.FindFirstValue(ClaimChecked), out var chk))
        {
            await RejectAsync(ctx);
            return;
        }
        if (now - DateTimeOffset.FromUnixTimeSeconds(chk) <= RecheckAfter) return;

        var store = ctx.HttpContext.RequestServices.GetRequiredService<AuthStore>();
        var u = await store.GetUserAsync(uid);
        if (u == null || u.Status != "active" || u.SecurityStamp != p.FindFirstValue(ClaimStamp))
        {
            await RejectAsync(ctx);
            return;
        }
        ctx.ReplacePrincipal(CreatePrincipal(u, now));
        ctx.ShouldRenew = true;
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext ctx)
    {
        ctx.RejectPrincipal();
        await ctx.HttpContext.SignOutAsync(Scheme);
    }
}

/// <summary>Cache quyền theo nhóm: làm mới khi AuthStore báo nhóm đổi, hoặc sau 30 giây.</summary>
public sealed class PermissionCache(AuthStore store, TimeProvider clock)
{
    private sealed record Entry(long Version, DateTimeOffset At, bool IsAdmin, IReadOnlyDictionary<string, PermLevel> Grants);
    private readonly ConcurrentDictionary<int, Entry> _byGroup = new();

    public async Task<PermissionSet> GetAsync(int? groupId, string kind)
    {
        if (groupId is not int gid) return PermissionSet.None;
        var version = store.GroupsVersion;
        var now = clock.GetUtcNow();
        if (!_byGroup.TryGetValue(gid, out var e) || e.Version != version || now - e.At > CookieSetup.RecheckAfter)
        {
            var (isAdmin, grants) = await store.GetGroupGrantsAsync(gid);
            e = new Entry(version, now, isAdmin, grants);
            _byGroup[gid] = e;
        }
        return PermissionSet.Create(e.IsAdmin, kind, e.Grants.Select(g => (g.Key, g.Value)));
    }
}

public static class AuthHttp
{
    public const string ItemIsMachinePort = "pms2.machinePort";
    public const string ItemPermissions = "pms2.permissions";

    public static bool IsMachinePort(HttpContext ctx) => ctx.Items.TryGetValue(ItemIsMachinePort, out var v) && v is true;

    public static PermissionSet Permissions(HttpContext ctx) =>
        ctx.Items.TryGetValue(ItemPermissions, out var v) && v is PermissionSet p ? p : PermissionSet.None;

    /// <summary>Người đang đăng nhập (null nếu chưa đăng nhập hoặc là khóa dịch vụ).</summary>
    public static Actor? Actor(HttpContext ctx)
    {
        var u = ctx.User;
        if (u.Identity?.IsAuthenticated != true || u.Identity.AuthenticationType != CookieSetup.Scheme) return null;
        return long.TryParse(u.FindFirstValue(CookieSetup.ClaimUserId), out var id)
            ? new Actor(id, u.FindFirstValue(CookieSetup.ClaimName) ?? "")
            : null;
    }
}

public static class AuthServiceCollectionExtensions
{
    /// <summary>
    /// Dịch vụ dùng chung cho kiểm tra truy cập (backend và AuthChecks): cookie auth, cache quyền,
    /// log cổng máy, giới hạn đăng nhập. AuthStore, TimeProvider và options đăng ký ở nơi gọi.
    /// </summary>
    public static IServiceCollection AddPms2AccessCore(this IServiceCollection s)
    {
        s.AddSingleton<PermissionCache>();
        s.AddSingleton<MachinePortLog>();
        s.AddSingleton<LoginRateLimiter>();
        s.AddAuthentication(CookieSetup.Scheme).AddCookie(CookieSetup.Scheme, CookieSetup.Configure);
        s.AddOptions<CookieAuthenticationOptions>(CookieSetup.Scheme)
            .Configure<TimeProvider>((o, tp) => o.TimeProvider = tp);
        return s;
    }
}
