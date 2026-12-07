namespace PMSystem2.Api.Services
{
    public enum PinState { Ok, Warn, Overdue, Unknown }

    public record PinStatusResult(long? Remaining, double? DaysToDue, PinState State);

    /// <summary>
    /// Pure evaluation of a wear item's state from its lifetime, usage since the last
    /// reset, and the recent insertion rate. No DB, no clock — fully testable.
    /// </summary>
    public static class PinMaintenanceMath
    {
        public static PinStatusResult Evaluate(long lifetime, long? used, double? ratePerDay, int warnDays)
        {
            // No reset / no bootstrap yet: nothing to measure against.
            if (used is null)
                return new PinStatusResult(null, null, PinState.Unknown);

            long remaining = lifetime - used.Value;

            // Worn out already: always overdue, regardless of rate.
            if (remaining <= 0)
                return new PinStatusResult(remaining, null, PinState.Overdue);

            // Still has life but we cannot predict when it runs out.
            if (ratePerDay is null || ratePerDay.Value <= 0)
                return new PinStatusResult(remaining, null, PinState.Unknown);

            double daysToDue = remaining / ratePerDay.Value;
            var state = daysToDue <= warnDays ? PinState.Warn : PinState.Ok;
            return new PinStatusResult(remaining, daysToDue, state);
        }
    }
}
