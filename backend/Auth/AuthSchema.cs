using Npgsql;

namespace PMSystem2.Api.Auth;

/// <summary>
/// Schema <c>auth</c>: tạo bằng CREATE ... IF NOT EXISTS lúc khởi động (giống cách backend tạo bảng
/// khác). Không đụng schema public. Chạy lại nhiều lần không sao.
/// </summary>
public static class AuthSchema
{
    public const string AdminGroupName = "Quản trị";
    public const string ViewOnlyGroupName = "Chỉ xem";

    public const string Sql = """
        CREATE SCHEMA IF NOT EXISTS auth;

        CREATE TABLE IF NOT EXISTS auth.groups (
            id          SERIAL PRIMARY KEY,
            name        VARCHAR(100) NOT NULL UNIQUE,
            description VARCHAR(500),
            is_admin    BOOLEAN NOT NULL DEFAULT FALSE
        );

        CREATE TABLE IF NOT EXISTS auth.group_permissions (
            group_id   INT NOT NULL REFERENCES auth.groups(id) ON DELETE CASCADE,
            permission VARCHAR(100) NOT NULL,
            level      VARCHAR(10) NOT NULL CHECK (level IN ('view', 'edit')),
            PRIMARY KEY (group_id, permission)
        );

        CREATE TABLE IF NOT EXISTS auth.users (
            id                   BIGSERIAL PRIMARY KEY,
            username             VARCHAR(50) NOT NULL,
            full_name            VARCHAR(200) NOT NULL,
            department           VARCHAR(200),
            email                VARCHAR(200),
            password_hash        TEXT NOT NULL,
            status               VARCHAR(10) NOT NULL DEFAULT 'pending'
                                 CHECK (status IN ('pending', 'active', 'rejected', 'locked')),
            kind                 VARCHAR(10) NOT NULL DEFAULT 'person'
                                 CHECK (kind IN ('person', 'screen')),
            group_id             INT REFERENCES auth.groups(id) ON DELETE RESTRICT,
            must_change_password BOOLEAN NOT NULL DEFAULT FALSE,
            security_stamp       VARCHAR(64) NOT NULL,
            failed_logins        INT NOT NULL DEFAULT 0,
            locked_until         TIMESTAMPTZ,
            created_at           TIMESTAMPTZ NOT NULL DEFAULT now(),
            approved_by          BIGINT,
            approved_at          TIMESTAMPTZ,
            last_login_at        TIMESTAMPTZ
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ux_auth_users_username_lower ON auth.users (lower(username));

        CREATE TABLE IF NOT EXISTS auth.audit (
            id         BIGSERIAL PRIMARY KEY,
            at         TIMESTAMPTZ NOT NULL DEFAULT now(),
            actor_id   BIGINT,
            actor_name VARCHAR(50),
            action     VARCHAR(50) NOT NULL,
            target     VARCHAR(200),
            note       VARCHAR(1000)
        );
        CREATE INDEX IF NOT EXISTS ix_auth_audit_at ON auth.audit (at DESC);
        """;

    /// <summary>Quyền Xem mặc định của nhóm "Chỉ xem" (chỉ chèn khi nhóm vừa được tạo).</summary>
    internal static IEnumerable<string> ViewOnlyDefaults() => Permissions.Pages.Select(p => p.Key);

    public static async Task EnsureAsync(NpgsqlDataSource ds, CancellationToken ct = default)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(Sql, conn, tx))
            await cmd.ExecuteNonQueryAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO auth.groups (name, description, is_admin) VALUES (@n, @d, TRUE) ON CONFLICT (name) DO NOTHING",
            conn, tx))
        {
            cmd.Parameters.AddWithValue("n", AdminGroupName);
            cmd.Parameters.AddWithValue("d", "Toàn quyền, quản trị tài khoản");
            await cmd.ExecuteNonQueryAsync(ct);
        }

        int? viewOnlyId;
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO auth.groups (name, description, is_admin) VALUES (@n, @d, FALSE) ON CONFLICT (name) DO NOTHING RETURNING id",
            conn, tx))
        {
            cmd.Parameters.AddWithValue("n", ViewOnlyGroupName);
            cmd.Parameters.AddWithValue("d", "Xem mọi trang FCT Analysis, Giám sát PC, Master Data; không sửa");
            viewOnlyId = (int?)await cmd.ExecuteScalarAsync(ct);
        }

        if (viewOnlyId is int gid)
        {
            foreach (var key in ViewOnlyDefaults())
            {
                await using var cmd = new NpgsqlCommand(
                    "INSERT INTO auth.group_permissions (group_id, permission, level) VALUES (@g, @p, 'view') ON CONFLICT DO NOTHING",
                    conn, tx);
                cmd.Parameters.AddWithValue("g", gid);
                cmd.Parameters.AddWithValue("p", key);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }
}
