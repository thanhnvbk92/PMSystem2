namespace AuthChecks;

/// <summary>Đồng hồ giả cho check: tiến thời gian bằng Advance.</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public ManualClock() : this(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero)) { }
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}
