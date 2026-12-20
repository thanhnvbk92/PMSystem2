namespace AuthChecks;

/// <summary>Bộ đếm check kiểu console (giống PinMaintenanceChecks).</summary>
public sealed class Check
{
    public int Failures { get; private set; }

    public void True(bool cond, string name)
    {
        if (cond) Console.WriteLine($"ok   : {name}");
        else { Console.WriteLine($"FAIL : {name}"); Failures++; }
    }

    public void Equal<T>(T expected, T actual, string name)
    {
        var ok = EqualityComparer<T>.Default.Equals(expected, actual);
        if (ok) Console.WriteLine($"ok   : {name}");
        else { Console.WriteLine($"FAIL : {name} (expected <{expected}>, actual <{actual}>)"); Failures++; }
    }

    /// <summary>Chạy một check; ngoại lệ không mong đợi tính là FAIL.</summary>
    public async Task Run(string name, Func<Task> body)
    {
        try { await body(); }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL : {name} threw {ex.GetType().Name}: {ex.Message}");
            Failures++;
        }
    }

    /// <summary>Mong đợi body ném ngoại lệ T; trả về ngoại lệ (hoặc null nếu không ném).</summary>
    public async Task<T?> Throws<T>(Func<Task> body, string name) where T : Exception
    {
        try { await body(); }
        catch (T ex) { Console.WriteLine($"ok   : {name}"); return ex; }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL : {name} threw {ex.GetType().Name}: {ex.Message}");
            Failures++;
            return null;
        }
        Console.WriteLine($"FAIL : {name} (did not throw {typeof(T).Name})");
        Failures++;
        return null;
    }
}
