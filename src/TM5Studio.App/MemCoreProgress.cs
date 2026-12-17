namespace Studio;

internal sealed class MemCoreProgress(int passes, bool continuous = false, TestPlan? selection = null)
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
        new("Шаг 4 КиБ", "Запись смещений", "Сверка по страницам"),
        new("Modulo-20", Enumerable.Range(0, 20).SelectMany(i => new[] { $"Запись · сдвиг {i}", $"Сверка · сдвиг {i}" }).ToArray()),
        new("Bit Fade", "Запись нулей", "Выдержка и сверка нулей", "Запись единиц", "Выдержка и сверка единиц"),
        new("Random Sequence", "Запись", "Сверка", "Запись инверсии", "Сверка инверсии"),
        new("Random Address", "Перемешанная запись", "Перемешанная сверка"),
        new("Cross Check", "Запись", "Сверка другим потоком"),
        new("Variable Block Size", "Запись", "Обмен блоков 8 Б – 4 КиБ", "Сверка"),
        new("Alternating Load", "Запись 1", "Сверка 1", "Пауза и запись 2", "Сверка 2", "Пауза и запись 3", "Сверка 3")
    ];
    internal static int StepsPerPass => TestPlan.Default.Steps;
    readonly int[] ids = (selection ?? TestPlan.Default).Ids;
    readonly int steps = (selection ?? TestPlan.Default).Steps;
    internal int Kind => ids[algorithm];
    internal int Phase => phase;
    internal static bool Reads(int kind, int operation) => kind switch
    {
        8 or 16 => operation == 2,
        11 or 12 or 13 or 17 => operation % 2 == 1,
        _ => operation > 0
    };
    int completed, algorithm, phase, cycles;
    bool invalid;
    internal bool Complete => !continuous && !invalid && completed == steps * passes;
    internal int CurrentPass => continuous ? cycles + 1 : Math.Min(passes, completed / steps + 1);
    internal int CompletedPasses => cycles + completed / steps;
    internal bool AtBoundary => completed % steps == 0;
    internal string Description => Complete ? "Завершение проверки" :
        $"{Plan[Kind].Name} · {Plan[Kind].Phases[phase]}";

    internal bool ExpectedRead(int kind, int operation) =>
        !invalid && !Complete && kind == Kind && operation == phase && Reads(kind, operation);

    internal bool Accept(int pass, int kind, int operation, int percent)
    {
        if (invalid || Complete || pass != CurrentPass ||
            kind != Kind || operation != phase ||
            percent != (completed + 1) * 100 / (steps * passes))
        {
            invalid = true;
            return false;
        }
        var test = Plan[Kind];
        ++completed;
        if (++phase == test.Phases.Length)
        {
            phase = 0;
            algorithm = (algorithm + 1) % ids.Length;
        }
        if (continuous && completed == steps)
        {
            ++cycles;
            completed = 0;
        }
        return true;
    }
}
