using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PMSystem2.Api.Auth;

namespace PMSystem2.Api.Controllers;

public record LoginRequest(string Username, string Password);
public record ChangePasswordRequest(string OldPassword, string NewPassword);

public record MeDto(long Id, string Username, string FullName, string Kind, string? GroupName, bool IsAdmin,
    bool MustChangePassword, IReadOnlyDictionary<string, string> Permissions);

/// <summary>Đăng nhập, đăng ký, đăng xuất, thông tin phiên. Chỉ trên cổng web (:5100).</summary>
[ApiController]
[Route("api/auth")]
[AuthRuleExceptionFilter]
public class AuthController(AuthStore store, PermissionCache cache, LoginRateLimiter limiter, TimeProvider clock)
    : ControllerBase
{
    [HttpPost("login")]
    [PublicApi]
    public async Task<IActionResult> Login([FromBody] LoginRequest req)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "?";
        // Tài khoản màn hình: không khóa tạm theo tài khoản mà giới hạn số lần sai theo IP.
        var kind = await store.FindKindAsync(req.Username ?? "");
        if (kind == "screen" && limiter.IsLimited(ip))
            return Error(429, "rate_limited", "Thử đăng nhập quá nhiều lần, vui lòng chờ vài phút");

        var r = await store.LoginAsync(req.Username ?? "", req.Password ?? "");
        switch (r.Status)
        {
            case LoginStatus.Ok:
                await CookieSetup.SignInAsync(HttpContext, r.User!, clock.GetUtcNow());
                return Ok(await MeAsync(r.User!));
            case LoginStatus.BadCredentials:
                if (kind == "screen") limiter.TryAcquire(ip);
                return Error(401, "bad_credentials", "Sai mã nhân viên hoặc mật khẩu");
            case LoginStatus.Pending:
                return Error(403, "pending", "Tài khoản đang chờ quản trị viên duyệt");
            case LoginStatus.Rejected:
                return Error(403, "rejected", "Đăng ký đã bị từ chối, liên hệ quản trị viên");
            case LoginStatus.Locked:
                return Error(403, "locked", "Tài khoản đã bị khóa");
            default:
                var until = r.LockedUntil!.Value;
                return StatusCode(429, new
                {
                    code = "temporarily_locked",
                    message = $"Sai mật khẩu nhiều lần, thử lại sau {until.ToLocalTime():HH:mm}",
                    lockedUntil = until,
                });
        }
    }

    [HttpPost("register")]
    [PublicApi]
    public async Task<IActionResult> Register([FromBody] RegisterInput input)
    {
        await store.RegisterAsync(input);
        return StatusCode(201, new { message = "Đã gửi đăng ký, chờ quản trị viên duyệt" });
    }

    [HttpPost("logout")]
    [PublicApi]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieSetup.Scheme);
        return NoContent();
    }

    /// <summary>Thông tin phiên hiện tại (PublicApi + tự kiểm tra: dùng được cả khi phải đổi mật khẩu).</summary>
    [HttpGet("me")]
    [PublicApi]
    public async Task<IActionResult> Me()
    {
        var actor = AuthHttp.Actor(HttpContext);
        var u = actor == null ? null : await store.GetUserAsync(actor.Id);
        if (u == null || u.Status != "active")
            return Error(401, "not_logged_in", "Bạn cần đăng nhập");
        return Ok(await MeAsync(u));
    }

    [HttpPost("change-password")]
    [RequireLogin]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest req)
    {
        var actor = AuthHttp.Actor(HttpContext);
        if (actor == null) return Error(401, "not_logged_in", "Bạn cần đăng nhập");
        await store.ChangePasswordAsync(actor.Id, req.OldPassword ?? "", req.NewPassword ?? "");
        var u = await store.GetUserAsync(actor.Id);
        await CookieSetup.SignInAsync(HttpContext, u!, clock.GetUtcNow()); // mã bảo mật đổi → cấp cookie mới
        return NoContent();
    }

    [HttpGet("permissions")]
    [PublicApi]
    public IActionResult PermissionList() => Ok(Permissions.All);

    private async Task<MeDto> MeAsync(AuthUser u)
    {
        var perms = await cache.GetAsync(u.GroupId, u.Kind);
        return new MeDto(u.Id, u.Username, u.FullName, u.Kind, u.GroupName, perms.IsAdmin, u.MustChangePassword,
            perms.Grants.ToDictionary(g => g.Key, g => g.Value == PermLevel.Edit ? "edit" : "view"));
    }

    private ObjectResult Error(int status, string code, string message) => StatusCode(status, new { code, message });
}

/// <summary>AuthRuleException → {code, message} với 404 / 403 (admin_only) / 409 / 400.</summary>
public sealed class AuthRuleExceptionFilterAttribute : ExceptionFilterAttribute
{
    private static readonly HashSet<string> Conflicts =
        ["username_taken", "group_name_taken", "last_admin", "group_in_use", "admin_group"];

    public override void OnException(ExceptionContext ctx)
    {
        if (ctx.Exception is not AuthRuleException e) return;
        var status = e.Code == "not_found" ? 404 : e.Code == "admin_only" ? 403 : Conflicts.Contains(e.Code) ? 409 : 400;
        ctx.Result = new ObjectResult(new { code = e.Code, message = e.Message }) { StatusCode = status };
        ctx.ExceptionHandled = true;
    }
}
