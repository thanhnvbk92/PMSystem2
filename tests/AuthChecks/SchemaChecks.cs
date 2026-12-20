using PMSystem2.Api.Auth;

namespace AuthChecks;

public static class SchemaChecks
{
    public static async Task RunAsync(Check c)
    {
        var ds = await TestDb.FreshAsync();

        await c.Run("schema_creates_tables", async () =>
        {
            foreach (var t in new[] { "auth.users", "auth.groups", "auth.group_permissions", "auth.audit" })
            {
                var name = await TestDb.ScalarAsync<string>(ds, $"SELECT to_regclass('{t}')::text");
                c.True(name != null, $"schema_creates_tables: {t}");
            }
        });

        await c.Run("schema_is_idempotent", async () =>
        {
            await AuthSchema.EnsureAsync(ds);
            var n = await TestDb.ScalarAsync<long>(ds, "SELECT count(*) FROM auth.groups");
            c.Equal(2L, n, "schema_is_idempotent: 2 groups after second EnsureAsync");
        });

        await c.Run("default_groups_seeded", async () =>
        {
            var adminIsAdmin = await TestDb.ScalarAsync<bool>(ds, "SELECT is_admin FROM auth.groups WHERE name = 'Quản trị'");
            c.True(adminIsAdmin, "default_groups_seeded: 'Quản trị' is_admin");
            var viewIsAdmin = await TestDb.ScalarAsync<bool?>(ds, "SELECT is_admin FROM auth.groups WHERE name = 'Chỉ xem'");
            c.Equal<bool?>(false, viewIsAdmin, "default_groups_seeded: 'Chỉ xem' not admin");

            var perms = await ViewOnlyPermissionsAsync(ds);
            c.True(perms.All(p => p.Level == "view"), "default_groups_seeded: 'Chỉ xem' only view");
            var expected = Permissions.Pages.Select(p => p.Key).OrderBy(k => k).ToList();
            var actual = perms.Select(p => p.Key).OrderBy(k => k).ToList();
            c.True(expected.Count > 0 && expected.SequenceEqual(actual),
                "default_groups_seeded: 'Chỉ xem' = view on every page");
        });

        await c.Run("no_public_objects", async () =>
        {
            var n = await TestDb.ScalarAsync<long>(ds,
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'");
            c.Equal(0L, n, "no_public_objects");
        });
    }

    public static async Task<List<(string Key, string Level)>> ViewOnlyPermissionsAsync(Npgsql.NpgsqlDataSource ds)
    {
        var list = new List<(string, string)>();
        await using var cmd = ds.CreateCommand(
            "SELECT p.permission, p.level FROM auth.group_permissions p JOIN auth.groups g ON g.id = p.group_id WHERE g.name = 'Chỉ xem'");
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add((r.GetString(0), r.GetString(1)));
        return list;
    }
}
