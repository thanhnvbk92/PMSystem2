using PMSystem2.Api.Services;

int failures = 0;
void Assert(bool cond, string name)
{
    if (cond) { Console.WriteLine($"ok   : {name}"); }
    else { Console.WriteLine($"FAIL : {name}"); failures++; }
}

// used=null (chưa reset) -> Unknown, không chia 0
Assert(PinMaintenanceMath.Evaluate(20000, null, 500, 10)
    is { State: PinState.Unknown, Remaining: null, DaysToDue: null },
    "chua reset -> Unknown");

// remaining>0, rate>0, còn xa -> Ok (30 ngày)
Assert(PinMaintenanceMath.Evaluate(20000, 5000, 500, 10)
    is { State: PinState.Ok, Remaining: 15000 },
    "con xa -> Ok, remaining 15000");

// remaining>0, rate>0, <=10 ngày -> Warn (8 ngày)
Assert(PinMaintenanceMath.Evaluate(20000, 16000, 500, 10)
    is { State: PinState.Warn, Remaining: 4000 },
    "<=10 ngay -> Warn, remaining 4000");

// remaining<=0 -> Overdue kể cả rate=0
Assert(PinMaintenanceMath.Evaluate(20000, 21000, 0, 10)
    is { State: PinState.Overdue, Remaining: -1000 },
    "het han -> Overdue");

// remaining>0 nhưng rate=0 -> Unknown, DaysToDue null
Assert(PinMaintenanceMath.Evaluate(20000, 5000, 0, 10)
    is { State: PinState.Unknown, DaysToDue: null },
    "rate=0 -> Unknown, khong du bao");

// remaining>0 nhưng rate=null -> Unknown, DaysToDue null
Assert(PinMaintenanceMath.Evaluate(20000, 5000, null, 10)
    is { State: PinState.Unknown, DaysToDue: null },
    "rate=null -> Unknown, khong du bao");

if (failures > 0) { Console.WriteLine($"\n{failures} CHECK(S) FAILED"); Environment.Exit(1); }
Console.WriteLine("\nALL CHECKS PASSED");
