using System.Collections.Concurrent;

namespace PMSystem2.Api.Auth;

public enum PortDecision { Continue, ContinueAndRecord, NotFound }

public static class PortPolicy
{
    /// <summary>
    /// Cổng web: luôn Continue (quyền kiểm tra sau). Cổng máy: API máy → Continue; API khác → log: chạy
    /// như cũ và ghi lại, enforce: 404.
    /// </summary>
    public static PortDecision Decide(bool isMachinePort, bool endpointIsMachineApi, bool isEnforce) =>
        !isMachinePort || endpointIsMachineApi ? PortDecision.Continue
        : isEnforce ? PortDecision.NotFound
        : PortDecision.ContinueAndRecord;
}

public sealed record MachinePortEntry(
    string Method, string Route, string LocalIp, bool IsMachineApi, long Count,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen, IReadOnlyList<string> RemoteIps);

/// <summary>
/// Gộp các request trên cổng máy theo (method, route, IP cục bộ, là API máy?) để biết endpoint nào bị
/// sót và máy nào gọi qua 10.7.12.61. Ghi log lần đầu gặp và tối đa 1 dòng/khóa/giờ.
/// </summary>
public sealed class MachinePortLog(TimeProvider clock, ILogger<MachinePortLog> logger)
{
    private const int MaxKeys = 2000;
    private const int MaxRemoteIps = 5;

    private sealed class Bucket
    {
        public long Count;
        public DateTimeOffset FirstSeen, LastSeen, LastLogged;
        public readonly List<string> Remotes = new();
    }

    private readonly ConcurrentDictionary<(string, string, string, bool), Bucket> _buckets = new();

    public void Record(string method, string route, string localIp, string remoteIp, bool isMachineApi)
    {
        var key = (method, route, localIp, isMachineApi);
        if (!_buckets.ContainsKey(key) && _buckets.Count >= MaxKeys) return;
        var now = clock.GetUtcNow();
        var b = _buckets.GetOrAdd(key, _ => new Bucket { FirstSeen = now });
        bool log;
        long count;
        lock (b)
        {
            b.Count++;
            b.LastSeen = now;
            if (!b.Remotes.Contains(remoteIp) && b.Remotes.Count < MaxRemoteIps) b.Remotes.Add(remoteIp);
            log = b.Count == 1 || now - b.LastLogged >= TimeSpan.FromHours(1);
            if (log) b.LastLogged = now;
            count = b.Count;
        }
        if (log)
            logger.LogInformation(
                "Cổng máy: {Method} {Route} qua {LocalIp} ({Kind}) — {Count} lần, ví dụ từ {Remote}",
                method, route, localIp, isMachineApi ? "API máy" : "KHÔNG phải API máy", count, remoteIp);
    }

    public IReadOnlyList<MachinePortEntry> Snapshot() =>
        _buckets.Select(kv =>
        {
            lock (kv.Value)
                return new MachinePortEntry(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Key.Item4,
                    kv.Value.Count, kv.Value.FirstSeen, kv.Value.LastSeen, kv.Value.Remotes.ToList());
        })
        .OrderBy(e => e.IsMachineApi).ThenByDescending(e => e.Count).ToList();
}
