namespace PMSystem2.Api.Auth;

/// <summary>
/// Endpoint mà máy FCT (Backup_Log2) / LineMonitor gọi trên cổng máy (:5000), không cần đăng nhập.
/// Trên cổng web nó vẫn theo quy tắc quyền như mọi endpoint khác.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class MachineApiAttribute : Attribute;

/// <summary>Cổng web: cần mức <see cref="Level"/> trên ít nhất một trong <see cref="Keys"/>.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RequirePermissionAttribute(PermLevel level, params string[] keys) : Attribute
{
    public PermLevel Level { get; } = level;
    public string[] Keys { get; } = keys;
}

/// <summary>Cổng web: chỉ cần đăng nhập và có ít nhất một quyền Xem (dữ liệu dùng chung nhiều trang).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RequireLoginAttribute : Attribute;

/// <summary>Cổng web: không cần đăng nhập (đăng nhập, đăng ký, đăng xuất, me, danh sách quyền).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class PublicApiAttribute : Attribute;
