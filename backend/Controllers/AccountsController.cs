using Microsoft.AspNetCore.Mvc;
using PMSystem2.Api.Auth;

namespace PMSystem2.Api.Controllers;

public record UserDto(long Id, string Username, string FullName, string? Department, string? Email, string Status,
    string Kind, int? GroupId, string? GroupName, bool MustChangePassword, DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt)
{
    public static UserDto From(AuthUser u) => new(u.Id, u.Username, u.FullName, u.Department, u.Email, u.Status,
        u.Kind, u.GroupId, u.GroupName, u.MustChangePassword, u.CreatedAt, u.LastLoginAt);
}

public record GroupDto(int Id, string Name, string? Description, bool IsAdmin, int MemberCount,
    IReadOnlyDictionary<string, string> Grants)
{
    public static GroupDto From(GroupInfo g) => new(g.Id, g.Name, g.Description, g.IsAdmin, g.MemberCount,
        g.Grants.ToDictionary(x => x.Key, x => x.Value == PermLevel.Edit ? "edit" : "view"));
}

public record GroupIdRequest(int GroupId);
public record GroupRequest(string Name, string? Description, Dictionary<string, string>? Grants);
public record ScreenRequest(string Username, string FullName, int GroupId, string Password);

/// <summary>Quản trị tài khoản, nhóm quyền, nhật ký. Cần quyền đặc biệt accounts.manage.</summary>
[ApiController]
[Route("api/accounts")]
[RequirePermission(PermLevel.Edit, Permissions.AccountsManage)]
[AuthRuleExceptionFilter]
public class AccountsController(AuthStore store, MachinePortLog portLog) : ControllerBase
{
    private Actor Me => AuthHttp.Actor(HttpContext) ?? throw new AuthRuleException("not_logged_in", "Bạn cần đăng nhập");

    [HttpGet("users")]
    public async Task<IActionResult> Users([FromQuery] string? status) =>
        Ok((await store.ListUsersAsync(status)).Select(UserDto.From));

    [HttpPost("users/{id:long}/approve")]
    public async Task<IActionResult> Approve(long id, [FromBody] GroupIdRequest req)
    {
        await store.ApproveAsync(Me, id, req.GroupId);
        return NoContent();
    }

    [HttpPost("users/{id:long}/reject")]
    public async Task<IActionResult> Reject(long id)
    {
        await store.RejectAsync(Me, id);
        return NoContent();
    }

    [HttpPost("users/{id:long}/lock")]
    public async Task<IActionResult> Lock(long id)
    {
        await store.LockAsync(Me, id);
        return NoContent();
    }

    [HttpPost("users/{id:long}/unlock")]
    public async Task<IActionResult> Unlock(long id)
    {
        await store.UnlockAsync(Me, id);
        return NoContent();
    }

    [HttpPost("users/{id:long}/group")]
    public async Task<IActionResult> SetGroup(long id, [FromBody] GroupIdRequest req)
    {
        await store.SetGroupAsync(Me, id, req.GroupId);
        return NoContent();
    }

    /// <summary>Mật khẩu tạm chỉ trả về một lần trong response này; không ghi log.</summary>
    [HttpPost("users/{id:long}/reset-password")]
    public async Task<IActionResult> ResetPassword(long id) =>
        Ok(new { temporaryPassword = await store.ResetPasswordAsync(Me, id) });

    [HttpPost("users/{id:long}/revoke")]
    public async Task<IActionResult> Revoke(long id)
    {
        await store.RevokeSessionsAsync(Me, id);
        return NoContent();
    }

    [HttpPost("screens")]
    public async Task<IActionResult> CreateScreen([FromBody] ScreenRequest req) =>
        Ok(UserDto.From(await store.CreateScreenAsync(Me, req.Username, req.FullName, req.GroupId, req.Password)));

    [HttpGet("groups")]
    public async Task<IActionResult> Groups() => Ok((await store.ListGroupsAsync()).Select(GroupDto.From));

    [HttpPost("groups")]
    public async Task<IActionResult> CreateGroup([FromBody] GroupRequest req) =>
        Ok(GroupDto.From(await store.CreateGroupAsync(Me, req.Name, req.Description, ParseGrants(req.Grants))));

    [HttpPut("groups/{id:int}")]
    public async Task<IActionResult> UpdateGroup(int id, [FromBody] GroupRequest req)
    {
        await store.UpdateGroupAsync(Me, id, req.Name, req.Description, ParseGrants(req.Grants));
        return NoContent();
    }

    [HttpDelete("groups/{id:int}")]
    public async Task<IActionResult> DeleteGroup(int id)
    {
        await store.DeleteGroupAsync(Me, id);
        return NoContent();
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit([FromQuery] int limit = 200) => Ok(await store.ListAuditAsync(limit));

    [HttpGet("machine-port-log")]
    public IActionResult MachinePortLog() => Ok(portLog.Snapshot());

    private static Dictionary<string, PermLevel> ParseGrants(Dictionary<string, string>? grants) =>
        (grants ?? new()).ToDictionary(g => g.Key, g => g.Value switch
        {
            "view" => PermLevel.View,
            "edit" => PermLevel.Edit,
            _ => throw new AuthRuleException("unknown_permission", $"Mức quyền không hợp lệ: {g.Value}"),
        });
}
