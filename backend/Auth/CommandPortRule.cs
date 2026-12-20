namespace PMSystem2.Api.Auth;

/// <summary>
/// Quy tắc cho POST commands/send:
/// - cổng máy (:5000, không đăng nhập): chỉ <c>model.change</c> (LineMonitor đổi model);
/// - cổng web: <c>disk.cleanup.*</c> cần Sửa trang Dọn ổ cứng (hoặc machine.control); lệnh khác cần machine.control.
/// </summary>
public static class CommandPortRule
{
    public const string ModelChange = "model.change";

    public static (bool Allowed, string? Code, string? Message) Check(bool isMachinePort, string command, PermissionSet perms)
    {
        command = (command ?? "").Trim();
        if (isMachinePort)
            return string.Equals(command, ModelChange, StringComparison.OrdinalIgnoreCase)
                ? (true, null, null)
                : (false, "machine_port_command", "Lệnh này chỉ gửi được từ web khi đã đăng nhập");

        if (perms.Has(Permissions.MachineControl, PermLevel.Edit)) return (true, null, null);
        if (command.StartsWith("disk.cleanup.", StringComparison.OrdinalIgnoreCase)
            && perms.Has("pc-disk-cleanup", PermLevel.Edit))
            return (true, null, null);
        return (false, "forbidden", "Bạn không có quyền điều khiển máy");
    }
}
