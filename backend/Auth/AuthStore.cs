using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace PMSystem2.Api.Auth;

/// <summary>Vi phạm quy tắc tài khoản; <see cref="Code"/> trả về client, Message bằng tiếng Việt.</summary>
public sealed class AuthRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public record AuthUser(
    long Id, string Username, string FullName, string? Department, string? Email,
    string Status, string Kind, int? GroupId, string? GroupName, bool GroupIsAdmin,
    bool MustChangePassword, string SecurityStamp, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt);

public record RegisterInput(string Username, string FullName, string? Department, string? Email, string Password);

public enum LoginStatus { Ok, BadCredentials, Pending, Rejected, Locked, TemporarilyLocked }

public record LoginResult(LoginStatus Status, AuthUser? User, DateTimeOffset? LockedUntil);

public record GroupInfo(int Id, string Name, string? Description, bool IsAdmin, int MemberCount,
    IReadOnlyDictionary<string, PermLevel> Grants);

public record AuditEntry(long Id, DateTimeOffset At, string? ActorName, string Action, string? Target, string? Note);

public record Actor(long Id, string Username);

/// <summary>
/// Đọc/ghi tài khoản, nhóm, nhật ký trong schema <c>auth</c> (Npgsql, SQL tường minh).
/// Thao tác đổi trạng thái chạy trong transaction và ghi audit cùng transaction.
/// Không bao giờ ghi mật khẩu / mật khẩu tạm vào DB dạng đọc được hay vào audit.
/// </summary>
public sealed class AuthStore(NpgsqlDataSource ds, TimeProvider clock)
{
    public const int MinPasswordLength = 8;
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan TemporaryLock = TimeSpan.FromMinutes(15);

    private const string TempAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";

    private readonly PasswordHasher<AuthUser> _hasher = new();
    private long _groupsVersion;

    /// <summary>Tăng mỗi khi nhóm/quyền nhóm đổi — cache quyền dùng để biết phải làm mới.</summary>
    public long GroupsVersion => Interlocked.Read(ref _groupsVersion);
    public event Action<int>? GroupChanged;

    private const string UserSelect = """
        SELECT u.id, u.username, u.full_name, u.department, u.email, u.status, u.kind, u.group_id,
               g.name, COALESCE(g.is_admin, FALSE), u.must_change_password, u.security_stamp,
               u.created_at, u.last_login_at
        FROM auth.users u LEFT JOIN auth.groups g ON g.id = u.group_id
        """;

    // ---------- Đăng ký / đăng nhập / mật khẩu ----------

    public async Task<AuthUser> RegisterAsync(RegisterInput input)
    {
        var username = Required(input.Username, "mã nhân viên");
        var fullName = Required(input.FullName, "họ tên");
        CheckPassword(input.Password);
        var hash = _hasher.HashPassword(null!, input.Password);

        await using var conn = await ds.OpenConnectionAsync();
        try
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO auth.users (username, full_name, department, email, password_hash, status, kind, security_stamp, created_at)
                VALUES (@u, @f, @d, @e, @h, 'pending', 'person', @s, @now) RETURNING id
                """, conn);
            cmd.Parameters.AddWithValue("u", username);
            cmd.Parameters.AddWithValue("f", fullName);
            cmd.Parameters.AddWithValue("d", (object?)Optional(input.Department) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("e", (object?)Optional(input.Email) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("h", hash);
            cmd.Parameters.AddWithValue("s", NewStamp());
            cmd.Parameters.AddWithValue("now", Now);
            var id = (long)(await cmd.ExecuteScalarAsync())!;
            return (await ReadUserAsync(conn, null, id))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw UsernameTaken();
        }
    }

    public async Task<LoginResult> LoginAsync(string username, string password)
    {
        username = (username ?? "").Trim();
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long id; string hash, status, kind; int failed; DateTimeOffset? lockedUntil; string realName;
        await using (var cmd = new NpgsqlCommand("""
            SELECT id, password_hash, status, kind, failed_logins, locked_until, username
            FROM auth.users WHERE lower(username) = lower(@u) FOR UPDATE
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("u", username);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync())
            {
                await r.DisposeAsync();
                await AuditAsync(conn, tx, null, "login_failed", Truncate(username, 200), "không có tài khoản");
                await tx.CommitAsync();
                return new LoginResult(LoginStatus.BadCredentials, null, null);
            }
            id = r.GetInt64(0); hash = r.GetString(1); status = r.GetString(2); kind = r.GetString(3);
            failed = r.GetInt32(4);
            lockedUntil = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5);
            realName = r.GetString(6);
        }

        var now = Now;
        var isPerson = kind == "person";
        if (isPerson && lockedUntil > now)
        {
            await tx.CommitAsync();
            return new LoginResult(LoginStatus.TemporarilyLocked, null, lockedUntil);
        }

        var verify = _hasher.VerifyHashedPassword(null!, hash, password ?? "");
        if (verify == PasswordVerificationResult.Failed)
        {
            if (isPerson)
            {
                failed++;
                DateTimeOffset? newLock = null;
                if (failed >= MaxFailedLogins) { newLock = now + TemporaryLock; failed = 0; }
                await ExecAsync(conn, tx, "UPDATE auth.users SET failed_logins = @f, locked_until = @l WHERE id = @id",
                    ("f", failed), ("l", (object?)newLock ?? DBNull.Value), ("id", id));
            }
            await AuditAsync(conn, tx, null, "login_failed", "user:" + realName, null);
            await tx.CommitAsync();
            return new LoginResult(LoginStatus.BadCredentials, null, null);
        }

        if (verify == PasswordVerificationResult.SuccessRehashNeeded)
            await ExecAsync(conn, tx, "UPDATE auth.users SET password_hash = @h WHERE id = @id",
                ("h", _hasher.HashPassword(null!, password!)), ("id", id));

        var result = status switch
        {
            "pending" => LoginStatus.Pending,
            "rejected" => LoginStatus.Rejected,
            "locked" => LoginStatus.Locked,
            _ => LoginStatus.Ok,
        };
        if (result == LoginStatus.Ok)
            await ExecAsync(conn, tx,
                "UPDATE auth.users SET failed_logins = 0, locked_until = NULL, last_login_at = @now WHERE id = @id",
                ("now", now), ("id", id));
        else
            await ExecAsync(conn, tx, "UPDATE auth.users SET failed_logins = 0, locked_until = NULL WHERE id = @id", ("id", id));

        var user = result == LoginStatus.Ok ? await ReadUserAsync(conn, tx, id) : null;
        await tx.CommitAsync();
        return new LoginResult(result, user, null);
    }

    public async Task ChangePasswordAsync(long userId, string oldPassword, string newPassword)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var hash = await ScalarAsync<string>(conn, tx, "SELECT password_hash FROM auth.users WHERE id = @id FOR UPDATE", ("id", userId))
            ?? throw NotFound();
        if (_hasher.VerifyHashedPassword(null!, hash, oldPassword ?? "") == PasswordVerificationResult.Failed)
            throw new AuthRuleException("bad_password", "Mật khẩu cũ không đúng");
        CheckPassword(newPassword);
        await ExecAsync(conn, tx, """
            UPDATE auth.users SET password_hash = @h, must_change_password = FALSE, security_stamp = @s
            WHERE id = @id
            """, ("h", _hasher.HashPassword(null!, newPassword)), ("s", NewStamp()), ("id", userId));
        var u = await ReadUserAsync(conn, tx, userId);
        await AuditAsync(conn, tx, new Actor(userId, u!.Username), "change_password", "user:" + u.Username, null);
        await tx.CommitAsync();
    }

    // ---------- Đọc ----------

    public async Task<AuthUser?> GetUserAsync(long id)
    {
        await using var conn = await ds.OpenConnectionAsync();
        return await ReadUserAsync(conn, null, id);
    }

    /// <summary>Loại tài khoản (person/screen) theo tên đăng nhập; null nếu không có.</summary>
    public async Task<string?> FindKindAsync(string username)
    {
        await using var conn = await ds.OpenConnectionAsync();
        return await ScalarAsync<string>(conn, null, "SELECT kind FROM auth.users WHERE lower(username) = lower(@u)",
            ("u", (username ?? "").Trim()));
    }

    public async Task<IReadOnlyList<AuthUser>> ListUsersAsync(string? status)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            UserSelect + " WHERE (@st::text IS NULL OR u.status = @st) ORDER BY u.created_at DESC, u.id DESC", conn);
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)Optional(status) ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<AuthUser>();
        while (await r.ReadAsync()) list.Add(MapUser(r));
        return list;
    }

    /// <summary>Quyền hiệu lực của user (đọc DB). User không active hoặc chưa có nhóm → không quyền.</summary>
    public async Task<PermissionSet> GetPermissionsAsync(AuthUser user)
    {
        if (user.Status != "active" || user.GroupId is not int gid) return PermissionSet.None;
        var (isAdmin, grants) = await GetGroupGrantsAsync(gid);
        return PermissionSet.Create(isAdmin, user.Kind, grants.Select(g => (g.Key, g.Value)));
    }

    public async Task<(bool IsAdmin, IReadOnlyDictionary<string, PermLevel> Grants)> GetGroupGrantsAsync(int groupId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        var isAdmin = await ScalarAsync<bool?>(conn, null, "SELECT is_admin FROM auth.groups WHERE id = @g", ("g", groupId));
        var grants = await ReadGrantsAsync(conn, null, groupId);
        return (isAdmin ?? false, grants);
    }

    // ---------- Quản trị người dùng ----------

    public async Task ApproveAsync(Actor actor, long userId, int groupId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardAdminTargetAsync(conn, tx, actor, groupId: groupId);
        var u = await LockUserAsync(conn, tx, userId);
        if (u.Status is not ("pending" or "rejected")) throw BadState();
        var groupName = await GroupNameAsync(conn, tx, groupId);
        await ExecAsync(conn, tx, """
            UPDATE auth.users SET status = 'active', group_id = @g, approved_by = @a, approved_at = @now,
                   security_stamp = @s, failed_logins = 0, locked_until = NULL
            WHERE id = @id
            """, ("g", groupId), ("a", actor.Id), ("now", Now), ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "approve", "user:" + u.Username, "nhóm: " + groupName);
        await tx.CommitAsync();
    }

    public async Task RejectAsync(Actor actor, long userId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardLastAdminAsync(conn, tx, userId);
        var u = await LockUserAsync(conn, tx, userId);
        if (u.Status != "pending") throw BadState();
        await ExecAsync(conn, tx, "UPDATE auth.users SET status = 'rejected', security_stamp = @s WHERE id = @id",
            ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "reject", "user:" + u.Username, null);
        await tx.CommitAsync();
    }

    public async Task LockAsync(Actor actor, long userId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardAdminTargetAsync(conn, tx, actor, userId: userId);
        await GuardLastAdminAsync(conn, tx, userId);
        var u = await LockUserAsync(conn, tx, userId);
        if (u.Status is not ("active" or "pending")) throw BadState();
        await ExecAsync(conn, tx, "UPDATE auth.users SET status = 'locked', security_stamp = @s WHERE id = @id",
            ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "lock", "user:" + u.Username, null);
        await tx.CommitAsync();
    }

    public async Task UnlockAsync(Actor actor, long userId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardAdminTargetAsync(conn, tx, actor, userId: userId);
        var u = await LockUserAsync(conn, tx, userId);
        if (u.Status != "locked") throw BadState();
        var newStatus = u.GroupId == null ? "pending" : "active";
        await ExecAsync(conn, tx, """
            UPDATE auth.users SET status = @st, failed_logins = 0, locked_until = NULL, security_stamp = @s WHERE id = @id
            """, ("st", newStatus), ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "unlock", "user:" + u.Username, null);
        await tx.CommitAsync();
    }

    public async Task SetGroupAsync(Actor actor, long userId, int groupId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var groupIsAdmin = await ScalarAsync<bool?>(conn, tx, "SELECT is_admin FROM auth.groups WHERE id = @g", ("g", groupId))
            ?? throw NotFound();
        await GuardAdminTargetAsync(conn, tx, actor, userId: userId, groupId: groupId);
        if (!groupIsAdmin) await GuardLastAdminAsync(conn, tx, userId);
        var u = await LockUserAsync(conn, tx, userId);
        if (u.Status == "pending" || u.Status == "rejected") throw BadState();
        var groupName = await GroupNameAsync(conn, tx, groupId);
        await ExecAsync(conn, tx, "UPDATE auth.users SET group_id = @g, security_stamp = @s WHERE id = @id",
            ("g", groupId), ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "set_group", "user:" + u.Username, $"{u.GroupName} → {groupName}");
        await tx.CommitAsync();
    }

    /// <summary>Sinh mật khẩu tạm (trả về một lần), buộc đổi khi đăng nhập, hủy mọi phiên.</summary>
    public async Task<string> ResetPasswordAsync(Actor actor, long userId)
    {
        var temp = RandomNumberGenerator.GetString(TempAlphabet, 10);
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardAdminTargetAsync(conn, tx, actor, userId: userId);
        var u = await LockUserAsync(conn, tx, userId);
        await ExecAsync(conn, tx, """
            UPDATE auth.users SET password_hash = @h, must_change_password = TRUE, security_stamp = @s,
                   failed_logins = 0, locked_until = NULL
            WHERE id = @id
            """, ("h", _hasher.HashPassword(null!, temp)), ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "reset_password", "user:" + u.Username, null);
        await tx.CommitAsync();
        return temp;
    }

    public async Task RevokeSessionsAsync(Actor actor, long userId)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardAdminTargetAsync(conn, tx, actor, userId: userId);
        var u = await LockUserAsync(conn, tx, userId);
        await ExecAsync(conn, tx, "UPDATE auth.users SET security_stamp = @s WHERE id = @id", ("s", NewStamp()), ("id", userId));
        await AuditAsync(conn, tx, actor, "revoke_sessions", "user:" + u.Username, null);
        await tx.CommitAsync();
    }

    public async Task<AuthUser> CreateScreenAsync(Actor actor, string username, string fullName, int groupId, string password)
    {
        username = Required(username, "mã tài khoản");
        fullName = Required(fullName, "tên màn hình");
        CheckPassword(password);
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await GuardAdminTargetAsync(conn, tx, actor, groupId: groupId);
        var groupName = await GroupNameAsync(conn, tx, groupId);
        long id;
        try
        {
            id = await InsertActiveAsync(conn, tx, username, fullName, password, "screen", groupId, actor.Id);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { throw UsernameTaken(); }
        await AuditAsync(conn, tx, actor, "screen_create", "user:" + username, "nhóm: " + groupName);
        var u = await ReadUserAsync(conn, tx, id);
        await tx.CommitAsync();
        return u!;
    }

    /// <summary>Lệnh CLI create-admin: tạo tài khoản active trong nhóm Quản trị (tạo nhóm nếu chưa có).</summary>
    public async Task<AuthUser> CreateAdminAsync(string username, string fullName, string password)
    {
        username = Required(username, "mã nhân viên");
        fullName = Required(fullName, "họ tên");
        CheckPassword(password);
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecAsync(conn, tx,
            "INSERT INTO auth.groups (name, description, is_admin) VALUES (@n, 'Toàn quyền, quản trị tài khoản', TRUE) ON CONFLICT (name) DO NOTHING",
            ("n", AuthSchema.AdminGroupName));
        var gid = (await ScalarAsync<int?>(conn, tx,
            "SELECT id FROM auth.groups WHERE is_admin ORDER BY (name = @n) DESC, id LIMIT 1", ("n", AuthSchema.AdminGroupName)))!.Value;
        long id;
        try
        {
            id = await InsertActiveAsync(conn, tx, username, fullName, password, "person", gid, null);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { throw UsernameTaken(); }
        await AuditAsync(conn, tx, null, "create_admin", "user:" + username, "lệnh create-admin trên máy chủ");
        var u = await ReadUserAsync(conn, tx, id);
        await tx.CommitAsync();
        return u!;
    }

    // ---------- Nhóm ----------

    public async Task<IReadOnlyList<GroupInfo>> ListGroupsAsync()
    {
        await using var conn = await ds.OpenConnectionAsync();
        var rows = new List<(int Id, string Name, string? Desc, bool IsAdmin, int Members)>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT g.id, g.name, g.description, g.is_admin,
                   (SELECT count(*) FROM auth.users u WHERE u.group_id = g.id)::int
            FROM auth.groups g ORDER BY g.is_admin DESC, g.name
            """, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
                rows.Add((r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3), r.GetInt32(4)));

        var all = new Dictionary<int, Dictionary<string, PermLevel>>();
        await using (var cmd = new NpgsqlCommand("SELECT group_id, permission, level FROM auth.group_permissions", conn))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                if (!all.TryGetValue(r.GetInt32(0), out var m)) all[r.GetInt32(0)] = m = new();
                m[r.GetString(1)] = ParseLevel(r.GetString(2));
            }

        return rows.Select(x => new GroupInfo(x.Id, x.Name, x.Desc, x.IsAdmin, x.Members,
            all.TryGetValue(x.Id, out var g) ? g : new Dictionary<string, PermLevel>())).ToList();
    }

    public async Task<GroupInfo> CreateGroupAsync(Actor actor, string name, string? description,
        IReadOnlyDictionary<string, PermLevel> grants)
    {
        name = Required(name, "tên nhóm");
        CheckGrants(grants);
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecAsync(conn, tx, "LOCK TABLE auth.groups IN SHARE ROW EXCLUSIVE MODE");
        await CheckGroupNameFreeAsync(conn, tx, name, null);
        var id = (await ScalarAsync<int?>(conn, tx,
            "INSERT INTO auth.groups (name, description, is_admin) VALUES (@n, @d, FALSE) RETURNING id",
            ("n", name), ("d", (object?)Optional(description) ?? DBNull.Value)))!.Value;
        await WriteGrantsAsync(conn, tx, id, grants);
        await AuditAsync(conn, tx, actor, "group_create", "group:" + name, Summary(grants));
        await tx.CommitAsync();
        BumpGroups(id);
        return (await ListGroupsAsync()).Single(g => g.Id == id);
    }

    public async Task UpdateGroupAsync(Actor actor, int id, string name, string? description,
        IReadOnlyDictionary<string, PermLevel> grants)
    {
        name = Required(name, "tên nhóm");
        CheckGrants(grants);
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ExecAsync(conn, tx, "LOCK TABLE auth.groups IN SHARE ROW EXCLUSIVE MODE");
        var isAdmin = await ScalarAsync<bool?>(conn, tx, "SELECT is_admin FROM auth.groups WHERE id = @g", ("g", id))
            ?? throw NotFound();
        if (isAdmin) throw AdminGroup();
        await CheckGroupNameFreeAsync(conn, tx, name, id);
        await ExecAsync(conn, tx, "UPDATE auth.groups SET name = @n, description = @d WHERE id = @g",
            ("n", name), ("d", (object?)Optional(description) ?? DBNull.Value), ("g", id));
        await ExecAsync(conn, tx, "DELETE FROM auth.group_permissions WHERE group_id = @g", ("g", id));
        await WriteGrantsAsync(conn, tx, id, grants);
        await AuditAsync(conn, tx, actor, "group_update", "group:" + name, Summary(grants));
        await tx.CommitAsync();
        BumpGroups(id);
    }

    public async Task DeleteGroupAsync(Actor actor, int id)
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        string name; bool isAdmin;
        await using (var cmd = new NpgsqlCommand("SELECT name, is_admin FROM auth.groups WHERE id = @g FOR UPDATE", conn, tx))
        {
            cmd.Parameters.AddWithValue("g", id);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) throw NotFound();
            name = r.GetString(0); isAdmin = r.GetBoolean(1);
        }
        if (isAdmin) throw AdminGroup();
        var members = await ScalarAsync<long?>(conn, tx, "SELECT count(*) FROM auth.users WHERE group_id = @g", ("g", id));
        if (members > 0) throw new AuthRuleException("group_in_use", "Nhóm còn người dùng, hãy chuyển họ sang nhóm khác trước");
        await ExecAsync(conn, tx, "DELETE FROM auth.groups WHERE id = @g", ("g", id));
        await AuditAsync(conn, tx, actor, "group_delete", "group:" + name, null);
        await tx.CommitAsync();
        BumpGroups(id);
    }

    // ---------- Nhật ký ----------

    public async Task<IReadOnlyList<AuditEntry>> ListAuditAsync(int limit)
    {
        limit = Math.Clamp(limit, 1, 1000);
        await using var conn = await ds.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT id, at, actor_name, action, target, note FROM auth.audit ORDER BY at DESC, id DESC LIMIT @n", conn);
        cmd.Parameters.AddWithValue("n", limit);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<AuditEntry>();
        while (await r.ReadAsync())
            list.Add(new AuditEntry(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1),
                r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
        return list;
    }

    // ---------- Nội bộ ----------

    private DateTimeOffset Now => clock.GetUtcNow();

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    private void BumpGroups(int groupId)
    {
        Interlocked.Increment(ref _groupsVersion);
        GroupChanged?.Invoke(groupId);
    }

    /// <summary>
    /// Khóa các dòng admin đang active (tài khoản người) rồi từ chối nếu <paramref name="userId"/> là admin
    /// active cuối cùng. Gọi trước khi khóa dòng mục tiêu để thứ tự khóa luôn giống nhau.
    /// </summary>
    private static async Task GuardAdminTargetAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Actor actor,
        long? userId = null, int? groupId = null)
    {
        // Quyền accounts.manage không phải quyền admin: chỉ admin (tài khoản người, đang hoạt động, nhóm Quản trị)
        // mới được đụng tới tài khoản trong nhóm Quản trị hoặc đưa ai đó vào nhóm Quản trị.
        var touchesAdmin = false;
        if (userId != null)
            touchesAdmin |= await ScalarAsync<bool?>(conn, tx, """
                SELECT g.is_admin FROM auth.users u JOIN auth.groups g ON g.id = u.group_id WHERE u.id = @u
                """, ("u", userId.Value)) ?? false;
        if (groupId != null)
            touchesAdmin |= await ScalarAsync<bool?>(conn, tx, "SELECT is_admin FROM auth.groups WHERE id = @g",
                ("g", groupId.Value)) ?? false;
        if (!touchesAdmin) return;
        var actorIsAdmin = await ScalarAsync<bool?>(conn, tx, """
            SELECT g.is_admin FROM auth.users u JOIN auth.groups g ON g.id = u.group_id
            WHERE u.id = @a AND u.kind = 'person' AND u.status = 'active'
            """, ("a", actor.Id)) ?? false;
        if (!actorIsAdmin)
            throw new AuthRuleException("admin_only", "Chỉ quản trị viên mới được thao tác với tài khoản hoặc nhóm Quản trị");
    }

    private static async Task GuardLastAdminAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long userId)
    {
        var ids = new List<long>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT u.id FROM auth.users u JOIN auth.groups g ON g.id = u.group_id
            WHERE g.is_admin AND u.status = 'active' AND u.kind = 'person'
            ORDER BY u.id FOR UPDATE OF u
            """, conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) ids.Add(r.GetInt64(0));
        if (ids.Contains(userId) && ids.Count <= 1)
            throw new AuthRuleException("last_admin", "Không thể thực hiện: đây là quản trị viên cuối cùng đang hoạt động");
    }

    private async Task<long> InsertActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string username,
        string fullName, string password, string kind, int groupId, long? approvedBy)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO auth.users (username, full_name, password_hash, status, kind, group_id, security_stamp,
                                    created_at, approved_by, approved_at)
            VALUES (@u, @f, @h, 'active', @k, @g, @s, @now, @a, @now) RETURNING id
            """, conn, tx);
        cmd.Parameters.AddWithValue("u", username);
        cmd.Parameters.AddWithValue("f", fullName);
        cmd.Parameters.AddWithValue("h", _hasher.HashPassword(null!, password));
        cmd.Parameters.AddWithValue("k", kind);
        cmd.Parameters.AddWithValue("g", groupId);
        cmd.Parameters.AddWithValue("s", NewStamp());
        cmd.Parameters.AddWithValue("now", Now);
        cmd.Parameters.AddWithValue("a", (object?)approvedBy ?? DBNull.Value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<AuthUser> LockUserAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id)
    {
        await ExecAsync(conn, tx, "SELECT 1 FROM auth.users WHERE id = @id FOR UPDATE", ("id", id));
        return await ReadUserAsync(conn, tx, id) ?? throw NotFound();
    }

    private static async Task<AuthUser?> ReadUserAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, long id)
    {
        await using var cmd = new NpgsqlCommand(UserSelect + " WHERE u.id = @id", conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? MapUser(r) : null;
    }

    private static AuthUser MapUser(NpgsqlDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2),
        r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
        r.GetString(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetInt32(7),
        r.IsDBNull(8) ? null : r.GetString(8), r.GetBoolean(9), r.GetBoolean(10), r.GetString(11),
        r.GetFieldValue<DateTimeOffset>(12), r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13));

    private static async Task<string> GroupNameAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int groupId) =>
        await ScalarAsync<string>(conn, tx, "SELECT name FROM auth.groups WHERE id = @g", ("g", groupId)) ?? throw NotFound();

    private static async Task<IReadOnlyDictionary<string, PermLevel>> ReadGrantsAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, int groupId)
    {
        var map = new Dictionary<string, PermLevel>();
        await using var cmd = new NpgsqlCommand("SELECT permission, level FROM auth.group_permissions WHERE group_id = @g", conn, tx);
        cmd.Parameters.AddWithValue("g", groupId);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) map[r.GetString(0)] = ParseLevel(r.GetString(1));
        return map;
    }

    private static async Task WriteGrantsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int groupId,
        IReadOnlyDictionary<string, PermLevel> grants)
    {
        foreach (var (key, level) in grants)
            await ExecAsync(conn, tx,
                "INSERT INTO auth.group_permissions (group_id, permission, level) VALUES (@g, @p, @l)",
                ("g", groupId), ("p", key), ("l", level == PermLevel.Edit ? "edit" : "view"));
    }

    private static async Task CheckGroupNameFreeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string name, int? exceptId)
    {
        await using var cmd = new NpgsqlCommand("SELECT id, name FROM auth.groups", conn, tx);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            if (r.GetInt32(0) != exceptId && string.Equals(r.GetString(1), name, StringComparison.CurrentCultureIgnoreCase))
                throw new AuthRuleException("group_name_taken", "Tên nhóm đã tồn tại");
    }

    private static void CheckGrants(IReadOnlyDictionary<string, PermLevel> grants)
    {
        var bad = grants.Keys.Where(k => !Permissions.IsKnown(k)).ToList();
        if (bad.Count > 0) throw new AuthRuleException("unknown_permission", "Quyền không tồn tại: " + string.Join(", ", bad));
        if (grants.Values.Any(v => v is not (PermLevel.View or PermLevel.Edit)))
            throw new AuthRuleException("unknown_permission", "Mức quyền không hợp lệ");
    }

    private static string Summary(IReadOnlyDictionary<string, PermLevel> grants) =>
        Truncate(string.Join(", ", grants.OrderBy(g => g.Key).Select(g => $"{g.Key}:{(g.Value == PermLevel.Edit ? "sửa" : "xem")}")), 1000)!;

    private static PermLevel ParseLevel(string s) => s == "edit" ? PermLevel.Edit : PermLevel.View;

    private static async Task AuditAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Actor? actor,
        string action, string? target, string? note) =>
        await ExecAsync(conn, tx, """
            INSERT INTO auth.audit (actor_id, actor_name, action, target, note) VALUES (@ai, @an, @ac, @t, @n)
            """,
            ("ai", (object?)actor?.Id ?? DBNull.Value), ("an", (object?)actor?.Username ?? DBNull.Value),
            ("ac", action), ("t", (object?)Truncate(target, 200) ?? DBNull.Value), ("n", (object?)Truncate(note, 1000) ?? DBNull.Value));

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params (string, object)[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<T?> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params (string, object)[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var v2 = await cmd.ExecuteScalarAsync();
        return v2 is null or DBNull ? default : (T)v2;
    }

    private static string Required(string? s, string what)
    {
        var t = (s ?? "").Trim();
        if (t.Length == 0) throw new AuthRuleException("missing_field", "Thiếu " + what);
        return t;
    }

    private static string? Optional(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void CheckPassword(string? pw)
    {
        if ((pw ?? "").Length < MinPasswordLength)
            throw new AuthRuleException("weak_password", $"Mật khẩu phải có ít nhất {MinPasswordLength} ký tự");
    }

    private static string? Truncate(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];

    private static AuthRuleException NotFound() => new("not_found", "Không tìm thấy");
    private static AuthRuleException BadState() => new("bad_state", "Tài khoản không ở trạng thái phù hợp");
    private static AuthRuleException AdminGroup() => new("admin_group", "Không sửa/xóa được nhóm Quản trị");
    private static AuthRuleException UsernameTaken() => new("username_taken", "Mã nhân viên đã được đăng ký");
}
