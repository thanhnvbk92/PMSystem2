using Npgsql;
using PMSystem2.Api.Auth;

namespace AuthChecks;

/// <summary>DB test tạm trên cluster 127.0.0.1:5441 (dựng bằng test-pg.ps1).</summary>
public static class TestDb
{
    public const string Server = "Host=127.0.0.1;Port=5441;Username=postgres";
    public const string DbName = "pms2_auth_test";
    public static string ConnectionString => $"{Server};Database={DbName}";

    private static NpgsqlDataSource? _last;

    /// <summary>Tạo lại DB trống rồi chạy AuthSchema.EnsureAsync.</summary>
    public static async Task<NpgsqlDataSource> FreshAsync()
    {
        if (_last != null) { await _last.DisposeAsync(); _last = null; }
        await RecreateAsync(DbName);
        var ds = NpgsqlDataSource.Create(ConnectionString);
        await AuthSchema.EnsureAsync(ds);
        _last = ds;
        return ds;
    }

    public static async Task RecreateAsync(string db)
    {
        await using var admin = new NpgsqlConnection($"{Server};Database=postgres;Pooling=false");
        await admin.OpenAsync();
        await using (var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE)", admin))
            await drop.ExecuteNonQueryAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{db}\"", admin))
            await create.ExecuteNonQueryAsync();
    }

    public static async Task<T?> ScalarAsync<T>(NpgsqlDataSource ds, string sql)
    {
        await using var cmd = ds.CreateCommand(sql);
        var v = await cmd.ExecuteScalarAsync();
        if (v is null or DBNull) return default;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(v, target);
    }
}
