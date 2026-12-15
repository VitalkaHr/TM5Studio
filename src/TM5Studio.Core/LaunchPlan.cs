using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Studio;

public sealed record MemoryState(int Total, int Available, int CommitFree)
{
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx([In, Out] ulong[] data);

    public static MemoryState? Read()
    {
        ulong[] data = [64, 0, 0, 0, 0, 0, 0, 0];
        if (!GlobalMemoryStatusEx(data) || data[1] == 0) return null;
        static int MiB(ulong bytes) => (int)Math.Min(bytes >> 20, int.MaxValue);
        return new(MiB(data[1]), MiB(data[2]), MiB(data[4]));
    }
}

public sealed record TestOptions(int Target = 0, int Threads = 0, int Limit = 0, bool Native = false);
public sealed record LaunchPlan(int Target, int Reserve, int Threads, string? Error, string? Warning)
{
    public const int WindowMb = 1152; // Default window observed in 0.13.1 with Capable=10.
    const int CommitMargin = 512;
    public const int Refused = 6;
    public string Description => (Target == 0 ? "Объём выбирает TM5" : $"Цель ≈ {Target} МиБ") +
        (Threads == 0 ? "  ·  потоки авто" : $"  ·  потоков {Threads}");
    public string Arguments => $"Cores={Threads}" + (Reserve < 0 ? "" : $" Reserved Memory for Windows (Mb)={Reserve}");

    public static LaunchPlan Calculate(MemoryState? state, TestOptions options, int processors, bool virtualAlloc)
    {
        LaunchPlan Fail(string message) => new(0, -1, 0, message, null);
        if (state == null) return Fail("Не удалось получить сведения о доступной памяти Windows.");
        if (options.Threads < 0 || options.Threads > Math.Min(64, processors))
            return Fail($"Количество потоков от 1 до {Math.Min(64, processors)} или пустое поле.");
        if (options.Limit != 0 && options.Limit is < 1 or >= 150) return Fail("Укажите порог от 1 до 149 °C.");
        if (options.Target < 0 || options.Native && options.Target != 0) return Fail("Проверьте объём памяти.");
        int reserve = options.Native ? 512 : Math.Clamp(Math.Min(state.Total / 10, state.Available / 3), 512, 2048);
        int physical = state.Available - reserve;
        int commit = state.CommitFree - CommitMargin;
        int budget = Math.Min(physical, commit);
        int min = Math.Max(256, options.Threads * 16);
        if (budget < min || virtualAlloc && budget < WindowMb && options.Threads == 1)
            return Fail("Риск 59942. " + (commit <= physical ? "Недостаточно запаса выделяемой памяти Windows. Проверьте файл подкачки." :
                "Мало доступной ОЗУ. Закройте лишние программы или повторите позже."));
        string? warning = commit < physical ? "Объём ограничен запасом выделяемой памяти Windows. Возможна ошибка 59942." : null;
        if (options.Native)
            return new(0, -1, options.Threads, null, commit < physical ?
                "Запас выделяемой памяти Windows ниже доступной ОЗУ. TM5 выбирает объём самостоятельно. Риск 59942." : null);
        if (virtualAlloc && options.Threads > 0) budget = Math.Min(budget, options.Threads * WindowMb);
        // Leave room for short-lived allocations while the UAC prompt and helper start.
        int automatic = Math.Max(min, budget - 128) / 16 * 16;
        if (virtualAlloc && options.Threads == 1) automatic = WindowMb;
        int target = options.Target == 0 ? automatic : options.Target;
        if (target < min || target > budget)
            return Fail($"Укажите от {min} до {budget} МиБ. " +
                (target > commit ? "Риск 59942. Недостаточно запаса выделяемой памяти Windows." :
                target > physical ? "Недостаточно свободной ОЗУ с учётом резерва." : "Проверьте число потоков и режим VirtualAlloc."));
        if (state.Available - target > 999999) return Fail("Резерв превышает предел TM5. Выберите другой объём.");
        if (virtualAlloc && target < WindowMb)
            warning = (warning == null ? "" : warning + " ") + "При малой цели TM5 может выделить 1152 МиБ. Риск 59942.";
        return new(target, state.Available - target, options.Threads, null, warning);
    }
}

public enum GuardStop { None, Overheat, SensorLost }

public sealed partial record RunSetup(int Target, int Threads, int Limit, int? Actual = null, GuardStop Reason = GuardStop.None)
{
    public string ReasonText => Reason switch
    {
        GuardStop.Overheat => $"Порог CPU {Limit} °C достигнут",
        GuardStop.SensorLost => "Потерян датчик CPU",
        _ => ""
    };

    public static GuardStop Check(int limit, double? cpu, double ageSeconds)
    {
        if (limit == 0) return GuardStop.None;
        if (ageSeconds > 5 || cpu is not (> 0 and < 150)) return GuardStop.SensorLost;
        return cpu >= limit ? GuardStop.Overheat : GuardStop.None;
    }

    [GeneratedRegex(@"(?i)(?:Testing|Тестируется)\s+([0-9]+)\s+MB\s+x\s+([0-9]+)")]
    private static partial Regex Allocation();

    public static int? ActualMiB(string lines)
    {
        var m = Allocation().Match(lines);
        return m.Success && int.TryParse(m.Groups[1].Value, out int size) && int.TryParse(m.Groups[2].Value, out int threads)
            && (long)size * threads is > 0 and <= int.MaxValue ? size * threads : null;
    }
}
