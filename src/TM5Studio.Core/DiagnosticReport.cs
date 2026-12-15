using System.Text;

namespace Studio;

public static class DiagnosticReport
{
    public static string Elapsed(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    static string Number(int? n) => n?.ToString() ?? "—";

    public static string Counts(ErrorTrace? trace)
    {
        if (trace == null) return "В этой версии подробности не записывались.";
        return $"Счётчик: {Number(trace.Counter)}   ·   Строк об ошибках: {trace.LogLines}   ·   Итог TM5: {Number(trace.Reported)}";
    }

    public static string Statistics(ErrorTrace trace, bool log)
    {
        var events = log ? trace.Journal : trace.Window;
        if (events.Length == 0) return "Нет подробных записей из этого источника.";
        var totals = log ? trace.JournalTotals : trace.WindowTotals;
        var groups = Enumerable.Range(0, totals.Length).Where(i => totals[i] > 0)
            .Select(i => $"{(i == ErrorTrace.Unknown ? "неизвестно" : "№" + i)} × {totals[i]}");
        bool partial = log ? events.Length < trace.LogLines : events.Sum(e => (long)e.Count) < trace.Counter;
        return (partial ? $"Первые {events.Length} записей подробно. Сводка за весь сеанс. " : "") +
            (log ? "Тесты по журналу • " : "Оценка по профилю • ") + string.Join("   ", groups);
    }

    public static string Line(ErrorEvent e, bool log)
    {
        string when = $"{Elapsed(e.Second)}.{TimeSpan.FromSeconds(e.Second).Milliseconds:000}";
        string algorithm = e.Algorithm is int n ? $"№{n}" : "—";
        return log
            ? $"{when}    TM5  {(e.LogSecond is int t ? Elapsed(t) : "—")}    Тест {algorithm}"
            : $"{when}    +{e.Count}    Цикл {Number(e.Cycle)}    Шаг {Number(e.Step)}    Тест {algorithm}";
    }

    public static string Build(RunRecord run, string result)
    {
        var text = new StringBuilder();
        text.AppendLine("TM5 Studio • Диагностика памяти");
        text.AppendLine($"Начало: {run.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine($"Длительность: {Elapsed(run.DurationSeconds)}");
        text.AppendLine($"Профиль: {run.Profile}");
        text.AppendLine($"Результат: {result}");
        if (run.Setup is { } setup)
        {
            text.AppendLine($"Цель, МиБ: {(setup.Target == 0 ? "TM5" : setup.Target)} · потоков: {(setup.Threads == 0 ? "авто" : setup.Threads)}");
            if (setup.Actual is int actual) text.AppendLine($"Объём по журналу TM5: {actual} МиБ");
            if (setup.Limit > 0) text.AppendLine($"Порог CPU: {setup.Limit} °C");
            if (setup.Reason != GuardStop.None) text.AppendLine($"Запрошена остановка: {setup.ReasonText}");
        }
        if (run.Result == Result.Interrupted) text.AppendLine("Данные до последнего автосохранения.");
        text.AppendLine(run.MaxCpuCelsius is double cpu ? $"Пик CPU: {cpu:F1} °C" : "Температура CPU недоступна.");
        text.AppendLine(run.MaxRamPercent is double ram ? $"Пик ОЗУ: {ram:F1} %" : "Занятость ОЗУ недоступна.");
        text.AppendLine(Counts(run.Diagnostics));
        if (run.Diagnostics is not { } trace) return text.ToString();
        text.AppendLine("Источники могут описывать одни и те же ошибки. Показания не суммируются.");
        text.AppendLine("Первый столбец — время обнаружения с начала сеанса Studio. Прочерк означает отсутствие данных.");
        foreach (bool log in new[] { false, true })
        {
            text.AppendLine();
            text.AppendLine(log ? "Журнал TM5" : "Счётчик окна TM5");
            if (!log) text.AppendLine("Цикл и шаг на момент опроса. +N — прирост счётчика. Номер теста оценён по стабильному шагу профиля.");
            text.AppendLine(Statistics(trace, log));
            foreach (var e in log ? trace.Journal : trace.Window) text.AppendLine(Line(e, log));
        }
        return text.ToString();
    }

    public static void Save(string path, RunRecord run, string result)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, Build(run, result), new UTF8Encoding(true));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
