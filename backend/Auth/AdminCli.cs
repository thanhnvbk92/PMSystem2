using Npgsql;

namespace PMSystem2.Api.Auth;

/// <summary>
/// Lệnh trên máy chủ: <c>PMSystem2.Api.exe create-admin [--username X] [--full-name "Y"] [--password-stdin]</c>.
/// Không có --password-stdin thì hỏi mật khẩu 2 lần, không hiện ký tự. Không bao giờ in mật khẩu.
/// </summary>
public static class AdminCli
{
    public static async Task<int> RunAsync(string[] args, IConfiguration config, TextReader? stdin = null, TextWriter? stdout = null)
    {
        var interactive = stdin == null;
        if (stdout == null) Console.OutputEncoding = System.Text.Encoding.UTF8;
        stdin ??= Console.In;
        stdout ??= Console.Out;

        string? Arg(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var connectionString = config.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            await stdout.WriteLineAsync("Chưa cấu hình ConnectionStrings:DefaultConnection.");
            return 2;
        }

        var username = Arg("--username");
        if (string.IsNullOrWhiteSpace(username))
        {
            await stdout.WriteAsync("Mã nhân viên: ");
            username = (await stdin.ReadLineAsync())?.Trim();
        }
        var fullName = Arg("--full-name");
        if (string.IsNullOrWhiteSpace(fullName))
        {
            await stdout.WriteAsync("Họ tên: ");
            fullName = (await stdin.ReadLineAsync())?.Trim();
        }

        string password;
        if (args.Contains("--password-stdin") || !interactive)
        {
            password = (await stdin.ReadLineAsync()) ?? "";
        }
        else
        {
            password = ReadHidden(stdout, "Mật khẩu: ");
            if (ReadHidden(stdout, "Nhập lại mật khẩu: ") != password)
            {
                await stdout.WriteLineAsync("Hai lần nhập mật khẩu không khớp.");
                return 1;
            }
        }

        await using var ds = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "FCT-System-API-create-admin",
            MaxPoolSize = 2,
        }.ConnectionString);
        try
        {
            await AuthSchema.EnsureAsync(ds);
            var user = await new AuthStore(ds, TimeProvider.System).CreateAdminAsync(username ?? "", fullName ?? "", password);
            await stdout.WriteLineAsync($"Đã tạo quản trị viên '{user.Username}' (nhóm {user.GroupName}).");
            return 0;
        }
        catch (AuthRuleException e)
        {
            await stdout.WriteLineAsync("Không tạo được: " + e.Message);
            return 1;
        }
    }

    private static string ReadHidden(TextWriter stdout, string prompt)
    {
        stdout.Write(prompt);
        var chars = new List<char>();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
            if (!char.IsControl(k.KeyChar)) chars.Add(k.KeyChar);
        }
        stdout.WriteLine();
        return new string(chars.ToArray());
    }
}
