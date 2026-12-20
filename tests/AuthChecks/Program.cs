using AuthChecks;

// dotnet run --project tests/AuthChecks -- [nhóm ...]   (không đối số = tất cả)
// Cần cluster test: powershell -File tests/AuthChecks/test-pg.ps1
Console.OutputEncoding = System.Text.Encoding.UTF8;
// Giống backend/Program.cs: kiểm thử chạy cùng chế độ timestamp của Npgsql như môi trường thật.
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
var groups = new (string Name, Func<Check, Task> Run)[]
{
    ("schema", SchemaChecks.RunAsync),
    ("permissions", PermissionChecks.RunAsync),
    ("store", StoreChecks.RunAsync),
    ("access", AccessChecks.RunAsync),
    ("api", ApiChecks.RunAsync),
    ("coverage", CoverageChecks.RunAsync),
    ("startup", StartupChecks.RunAsync),
};

var wanted = args.Length == 0 ? groups.Select(g => g.Name).ToHashSet() : args.ToHashSet();
var unknown = wanted.Except(groups.Select(g => g.Name)).ToList();
if (unknown.Count > 0) { Console.WriteLine($"Nhóm check không tồn tại: {string.Join(", ", unknown)}"); return 1; }

var c = new Check();
foreach (var g in groups.Where(g => wanted.Contains(g.Name)))
{
    Console.WriteLine($"== {g.Name} ==");
    await c.Run($"[{g.Name}]", () => g.Run(c));
}

if (c.Failures > 0) { Console.WriteLine($"\n{c.Failures} CHECK(S) FAILED"); return 1; }
Console.WriteLine("\nALL CHECKS PASSED");
return 0;
