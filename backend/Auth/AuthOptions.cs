namespace PMSystem2.Api.Auth;

/// <summary>Cấu hình section <c>Ports</c>.</summary>
public sealed class PortOptions
{
    public int MachinePort { get; set; } = 5000;
    public int WebPort { get; set; } = 5100;
    /// <summary><c>log</c>: cổng máy trả lời mọi API như cũ và ghi lại; <c>enforce</c>: chỉ API máy.</summary>
    public string Mode { get; set; } = "log";
    /// <summary>Địa chỉ cổng máy nghe khi <c>enforce</c>.</summary>
    public string[] MachineBind { get; set; } = ["10.224.189.245", "127.0.0.1"];

    public bool IsEnforce => string.Equals(Mode, "enforce", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Cấu hình section <c>Auth</c>.</summary>
public sealed class AuthOptions
{
    public string[] AllowedOrigins { get; set; } = [];
    /// <summary>Khóa dịch vụ (PM-AI). Chỉ đặt trong appsettings.Local.json. Trống = tắt.</summary>
    public string? ServiceKey { get; set; }
    public string[] ServiceViewPermissions { get; set; } = [];
    /// <summary>Thư mục khóa ký cookie (cố định qua các lần khởi động / triển khai). Trống = %ProgramData%\PMSystem2\keys.</summary>
    public string? KeysPath { get; set; }
}
