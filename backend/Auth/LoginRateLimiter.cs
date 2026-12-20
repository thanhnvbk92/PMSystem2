using System.Collections.Concurrent;

namespace PMSystem2.Api.Auth;

/// <summary>Giới hạn số lần thử đăng nhập theo IP: 10 lần / 5 phút (thay cho khóa tạm tài khoản màn hình).</summary>
public sealed class LoginRateLimiter(TimeProvider clock)
{
    public const int Limit = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _hits = new();

    /// <summary>Tính một lần thử; false nếu IP đã hết lượt trong cửa sổ.</summary>
    public bool TryAcquire(string ip)
    {
        var now = clock.GetUtcNow();
        Sweep(now);
        var q = _hits.GetOrAdd(ip, _ => new Queue<DateTimeOffset>());
        lock (q)
        {
            Prune(q, now);
            if (q.Count >= Limit) return false;
            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>IP đã hết lượt chưa (không tính thêm lần thử).</summary>
    public bool IsLimited(string ip)
    {
        if (!_hits.TryGetValue(ip, out var q)) return false;
        lock (q)
        {
            Prune(q, clock.GetUtcNow());
            return q.Count >= Limit;
        }
    }

    private static void Prune(Queue<DateTimeOffset> q, DateTimeOffset now)
    {
        while (q.Count > 0 && now - q.Peek() > Window) q.Dequeue();
    }

    private void Sweep(DateTimeOffset now)
    {
        if (_hits.Count < 1000) return;
        foreach (var (ip, q) in _hits)
            lock (q)
            {
                Prune(q, now);
                if (q.Count == 0) _hits.TryRemove(ip, out _);
            }
    }
}
