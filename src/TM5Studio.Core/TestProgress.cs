using System.Globalization;
using System.Text.RegularExpressions;

namespace Studio;

// TM5 displays a position in the cycle, including 0 during initialization.
public sealed record TestProgress(int? Cycle, int? Step, int? Total, int? Errors, int? Seconds)
{
    public string Position => Step.HasValue && Total.HasValue ? $"{Step} / {Total}" : "—";
    public string Remaining => Seconds is int s ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : "—";

    public static TestProgress Parse(string cycle, string step, string errors, string time)
    {
        static int? Number(string value) =>
            int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

        var parts = step.Split('/');
        int? current = null, total = null, seconds = null;
        if (parts.Length == 2 && Number(parts[0]) is int index && Number(parts[1]) is int count && count is > 0 and <= 32)
        {
            if (index <= count) { current = index; total = count; }
        }
        if (Regex.IsMatch(time, @"^[0-9]{1,5}:[0-5][0-9]:[0-5][0-9]$"))
        {
            var hms = time.Split(':');
            seconds = Number(hms[0]) * 3600 + Number(hms[1]) * 60 + Number(hms[2]);
        }
        var c = Number(cycle);
        return new(c > 0 ? c : null, current, total, Number(errors), seconds);
    }
}
