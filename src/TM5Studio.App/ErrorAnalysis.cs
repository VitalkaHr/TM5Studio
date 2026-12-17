using System.Globalization;
using System.Numerics;
using System.Text;

namespace Studio;

internal sealed record MemCoreEvent(string Line, int Buffer, int Cell, long Offset, int Algorithm,
    ulong Expected, ulong Actual, Observation? Sample);

internal sealed class ErrorAnalysis
{
    internal const int Cells = 64;
    internal readonly int[] Rising = new int[64], Falling = new int[64];
    internal readonly MemCoreEvent[] Events;
    internal readonly BufferAllocation[] Buffers;
    internal readonly int Single;
    internal readonly string Report;
    internal int Total(int bit) => Rising[bit] + Falling[bit];
    static string Degrees(double? value) => value is > 0 and < 150 ? $"{value:F1} °C" : "—";
    static string Time(long? ms) => ms is >= 0 and <= 922337203685477
        ? $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}" : "—";

    internal ErrorAnalysis(MemCoreEntry item)
    {
        Buffers = item.Buffers is { Length: > 0 and <= 20 } b &&
            b.Select((x, i) => x is { MiB: > 0 } && x.Pass == i + 1).All(ok => ok) ? b :
            item.Fault is { Valid: true } f ? [new(1, f.MiB, 0)] : [];
        var lines = item.Issues ?? [];
        var run = item.Diagnostic;
        var samples = run?.Events;
        var events = new List<MemCoreEvent>();
        for (int i = 0; i < Math.Min(lines.Length, MemCoreErrors.Maximum); ++i)
        {
            if (lines[i] is not { Length: <= 96 } line || line.Split(' ') is not
                ["mismatch", var pass, var kind, _, var expected, var actual, _, _] ||
                !int.TryParse(pass, out int p) || p < 1 || Buffers.Length == 0) continue;
            int buffer = Buffers.Length == 1 ? 1 : p;
            if (buffer > Buffers.Length) continue;
            int mib = Buffers[buffer - 1].MiB;
            if (BufferFault.Parse(line, p, mib) is not { } fault) continue;
            ulong a = ulong.Parse(expected, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            ulong bValue = ulong.Parse(actual, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            ulong mask = a ^ bValue;
            if (BitOperations.PopCount(mask) == 1) ++Single;
            for (int bit = 0; bit < 64; ++bit)
            {
                ulong flag = 1UL << bit;
                if ((mask & flag) != 0) ++((a & flag) == 0 ? Rising : Falling)[bit];
            }
            var sample = samples?.Length == lines.Length ? samples[i] : null;
            if (sample != null && (sample.Ms < 0 || sample.Ms - 1000 > item.ElapsedMs ||
                sample.Trials is < 0 or > 100 || sample.Hits < 0 || sample.Hits > sample.Trials)) sample = null;
            events.Add(new(line, buffer, (int)(fault.Offset / (mib * 1048576L / Cells)), fault.Offset,
                int.Parse(kind), a, bValue, sample));
        }
        Events = events.OrderBy(x => x.Sample?.Ms).ToArray();
        Report = Summarize(item, lines.Length);
    }

    string Summarize(MemCoreEntry item, int count)
    {
        var run = item.Diagnostic;
        var text = new StringBuilder();
        text.AppendLine(item.Title).AppendLine(item.Configuration)
            .AppendLine($"Длительность {Time(item.ElapsedMs)}   ·   Полных проходов {run?.Completed.ToString() ?? "—"}")
            .AppendLine($"Пик CPU {Degrees(run?.PeakCpu)}   ·   Пик RAM {Degrees(run?.PeakRam)}");
        if (Events.Length != count || (run != null && run.Events?.Length != count))
            text.AppendLine("Часть журнала повреждена. Анализ ограничен доступными записями.");
        if (Events.Length == 0)
            return text.AppendLine("Нет зарегистрированных несовпадений для анализа. Учитывайте статус и объём завершённой проверки.").ToString();
        var offsets = Events.GroupBy(x => (x.Buffer, x.Offset)).OrderByDescending(g => g.Count()).ToArray();
        var first = Events[0].Sample;
        int n = Events.Length;
        int trials = Events.Sum(e => e.Sample?.Trials ?? 0), hits = Events.Sum(e => e.Sample?.Hits ?? 0);
        text.AppendLine().AppendLine($"Ошибок {n}   ·   Уникальных смещений с учётом буфера {offsets.Length}")
            .AppendLine($"Первая ошибка {Time(first?.Ms)}   ·   CPU {Degrees(first?.Cpu)}   ·   RAM {Degrees(first?.Ram)}")
            .AppendLine($"Однобитных {Single}   ·   Многобитных {n - Single}");
        text.AppendLine(trials > 0 ? $"Повторная сверка — несовпадений {hits} из {trials} ({100.0 * hits / trials:F1} %)." :
            run?.Recheck == true ? "Повторная сверка не завершена." : "Нет повторных сверок.");
        if (trials > 0) text.AppendLine("Повторы проверяют запись и чтение того же слова, возможна работа через кэш.");
        text.AppendLine().AppendLine("Наблюдения");
        int peak = Enumerable.Range(0, 64).Max(Total);
        var leaders = Enumerable.Range(0, 64).Where(i => Total(i) == peak).ToArray();
        text.AppendLine(leaders.Length == 1
            ? $"Чаще всего менялся бит {leaders[0]}. Число изменений — {peak}."
            : $"Наибольшее число изменений ({peak}) в позициях {string.Join(", ", leaders)}.");
        if (n >= 2 && leaders.Length == 1 && peak == n)
            text.AppendLine("Один бит затронут во всех событиях. Возможна зависимость от линии данных.");
        if (offsets[0].Count() > 1)
            text.AppendLine($"Повторяется смещение 0x{offsets[0].Key.Offset:X} в буфере {offsets[0].Key.Buffer} — {offsets[0].Count()} раз. Проверьте этот участок повторно.");
        if (n >= 3 && Events.Select(x => (x.Buffer, x.Cell)).Distinct().Count() == n)
            text.AppendLine("Ошибки распределены по разным участкам. Проверьте стабильность подсистемы памяти на штатных настройках.");
        if (n >= 2 && Events.All(x => x.Algorithm == Events[0].Algorithm))
            text.AppendLine($"Все события в одном алгоритме — {MemCoreProgress.Plan[Events[0].Algorithm].Name}. Возможна чувствительность к шаблону. Учитывайте досрочную остановку.");
        if (first?.Ram > run?.InitialRam || first?.Cpu > run?.InitialCpu)
            text.AppendLine($"До первой ошибки наблюдался рост температуры. Начальные показания CPU {Degrees(run?.InitialCpu)}, RAM {Degrees(run?.InitialRam)}. Повторите тест после охлаждения для сравнения.");
        if (n == 1) text.AppendLine("Одиночного события недостаточно для установления закономерности.");
        return text.AppendLine().AppendLine("Обнаружены несовпадения. Повторите проверку на штатных настройках. Виртуальное смещение не определяет планку или физическую ячейку. Причина сбоя не установлена.").ToString();
    }

    internal string Timeline()
    {
        var text = new StringBuilder();
        long? previous = null;
        foreach (var e in Events)
        {
            var s = e.Sample;
            text.AppendLine($"{Time(s?.Ms)}   ·   Интервал {Time(s?.Ms - previous)}   ·   CPU {Degrees(s?.Cpu)}   ·   RAM {Degrees(s?.Ram)}");
            text.AppendLine($"Буфер {e.Buffer}   ·   " + MemCoreWindow.Finish(1, e.Line, false).Detail);
            if (s is { Trials: > 0 }) text.AppendLine($"Повторы с несовпадением {s.Hits} / {s.Trials} ({100.0 * s.Hits / s.Trials:F1} %)");
            text.AppendLine();
            previous = s?.Ms;
        }
        return text.Length == 0 ? "Нет событий." : text.ToString();
    }
}
