using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Studio;

internal sealed record RamTimings(double CL, int RCD, int RP, int RAS)
{
    internal bool Valid => CL is > 0 and <= 256 && RCD is > 0 and <= 256
        && RP is > 0 and <= 256 && RAS is > 0 and <= 1024;
    public override string ToString() => $"{CL:G}-{RCD}-{RP}-{RAS}";

    internal static RamTimings? Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 8 * 1024 * 1024) return null;
        using var reader = new StreamReader(file);
        return Parse(ReadLines(reader));
    }

    static IEnumerable<string> ReadLines(StreamReader reader)
    {
        while (reader.ReadLine() is string line) yield return line;
    }

    internal static RamTimings? Parse(IEnumerable<string> lines)
    {
        bool report = false, chipset = false;
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line == "CPU-Z TXT Report") report = true;
            if (!chipset)
            {
                chipset = report && line == "Chipset";
                continue;
            }
            if (line.StartsWith("Memory SPD") || line.StartsWith("DIMM") ||
                line.StartsWith("JEDEC") || line.StartsWith("XMP")) break;
            var match = Regex.Match(line, @"\((CL|tRCD|tRP|tRAS)\)\s+(\d{1,4}(?:[.,]\d)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && !values.TryAdd(match.Groups[1].Value, match.Groups[2].Value)) return null;
        }
        if (!double.TryParse(values.GetValueOrDefault("CL")?.Replace(',', '.'), CultureInfo.InvariantCulture, out var cl)
            || !int.TryParse(values.GetValueOrDefault("tRCD"), out var rcd)
            || !int.TryParse(values.GetValueOrDefault("tRP"), out var rp)
            || !int.TryParse(values.GetValueOrDefault("tRAS"), out var ras)) return null;
        var result = new RamTimings(cl, rcd, rp, ras);
        return result.Valid ? result : null;
    }
}

internal static class SweepReport
{
    internal static void Export(SweepResult result, string path)
    {
        if (!result.Valid) throw new InvalidDataException("Неполная серия.");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(tmp, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("Начало;Потоки скорости;Повторы;Привязка задержки;L1 КиБ;L2 КиБ;L3 КиБ;Источник таймингов;CL;tRCD;tRP;tRAS;Буфер КиБ;Задержка нс;Чтение МиБ/с;Запись МиБ/с;Копирование МиБ/с;Разброс >20% задержка;Чтение >20%;Запись >20%;Копирование >20%;Цель мс;Мин. медиана мс;Фон ЦП %;Оценка");
                var t = result.Timings;
                foreach (var p in result.Points)
                {
                    string Flag(int bit) => (p.Noise & bit) != 0 ? "да" : "нет";
                    writer.WriteLine(string.Join(";", result.Started.ToString("O"), result.Threads, result.Repeats,
                        result.Pinned ? "да" : "нет", result.L1, result.L2, result.L3, t == null ? "" : "CPU-Z TXT",
                        t?.CL, t?.RCD, t?.RP, t?.RAS, p.KiB, p.Ns.ToString("F3"), p.Read.ToString("F2"),
                        p.Write.ToString("F2"), p.Copy.ToString("F2"), Flag(1), Flag(2), Flag(4), Flag(8),
                        p.Diagnostics == null ? "" : p.Diagnostics.Adaptive ? SweepDiagnostics.TargetMs.ToString() : "0",
                        p.Diagnostics?.ShortestMs.ToString("F3"), p.Diagnostics?.BackgroundPermille / 10.0,
                        p.Diagnostics == null ? "" : p.Quality(result.Pinned)));
                }
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }
}
