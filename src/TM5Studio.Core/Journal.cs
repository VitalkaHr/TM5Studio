namespace Studio;

using System.Text.RegularExpressions;

public enum Result { Waiting, Running, Passed, Stopped, Fault, Errors, Unknown, Completed, Interrupted }

public static class Journal
{
    public static Result Read(string log, bool exited, bool stopped = false, bool crash = false)
    {
        if (crash || Regex.IsMatch(log, @"(?i)an error \d+|ошибка \d+|ошибка в работе программы|failed to allocate"))
            return Result.Fault;
        if (Regex.IsMatch(log, @"(?i)error in test|ошибка в тесте|сбой в тесте|detected [1-9]\d* error"))
            return Result.Errors;
        if (stopped || Regex.IsMatch(log, @"(?i)testing stopped|тестирование (прервано|остановлено)"))
            return Result.Stopped;
        if (Regex.IsMatch(log, @"(?im)^\d+:\d\d:\d\d\s+Testing completed in [^\r\n]+, no errors\.\s*$"))
            return Result.Passed;
        if (Regex.IsMatch(log, @"(?im)^\d+:\d\d:\d\d\s+(Testing completed|Тестирование закончено)\.?\s*$"))
            return Result.Completed;
        if (exited) return Result.Unknown;
        return Regex.IsMatch(log, @"(?i)(testing|тестируется) \d+ MB x \d+") ? Result.Running : Result.Waiting;
    }
}
