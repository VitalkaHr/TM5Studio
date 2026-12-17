namespace Studio;

internal sealed class MemCoreProgress(int passes, bool continuous = false)
{
    internal sealed record Algorithm(string Name, params string[] Phases);
    internal static readonly Algorithm[] Plan =
    [
        new("Шахматный", "Запись", "Сверка"),
        new("Инверсия", "Запись", "Сверка"),
        new("По индексу", "Запись", "Сверка"),
        new("Бегущая единица", "Запись", "Сверка"),
        new("Бегущий ноль", "Запись", "Сверка"),
        new("Псевдослучайный", "Запись", "Сверка"),
        new("March C−", "Запись нулей", "↑ Сверка 0 → запись 1", "↑ Сверка 1 → запись 0",
            "↓ Сверка 0 → запись 1", "↓ Сверка 1 → запись 0", "Сверка нулей"),
        new("Moving Inversions", "Запись", "↑ Сверка и инверсия", "↓ Сверка и восстановление", "Сверка"),
        new("Block Move", "Запись по индексу", "Обмен блоков по 4 КиБ", "Сверка после обмена"),
        new("Полосы 64 Б", "Запись полос", "↑ Сверка и инверсия", "↓ Сверка и восстановление", "Сверка полос"),
        new("Шаг 4 КиБ", "Запись смещений", "Сверка по страницам")
    ];
    internal static readonly int StepsPerPass = Plan.Sum(x => x.Phases.Length);
    int completed, algorithm, phase, cycles;
    bool invalid;
    internal bool Complete => !continuous && !invalid && completed == StepsPerPass * passes;
    internal int CurrentPass => continuous ? cycles + 1 : Math.Min(passes, completed / StepsPerPass + 1);
    internal int CompletedPasses => cycles + completed / StepsPerPass;
    internal bool AtBoundary => completed % StepsPerPass == 0;
    internal string Description => Complete ? "Завершение проверки" :
        $"{Plan[algorithm].Name} · {Plan[algorithm].Phases[phase]}";

    internal bool ExpectedRead(int kind, int operation) =>
        !invalid && !Complete && kind == algorithm && operation == phase && phase > 0 &&
        !(kind == 8 && phase == 1);

    internal bool Accept(int pass, int kind, int operation, int percent)
    {
        if (invalid || Complete || pass != CurrentPass ||
            kind != algorithm || operation != phase ||
            percent != (completed + 1) * 100 / (StepsPerPass * passes))
        {
            invalid = true;
            return false;
        }
        var test = Plan[algorithm];
        ++completed;
        if (++phase == test.Phases.Length)
        {
            phase = 0;
            algorithm = (algorithm + 1) % Plan.Length;
        }
        if (continuous && completed == StepsPerPass)
        {
            ++cycles;
            completed = 0;
        }
        return true;
    }
}
