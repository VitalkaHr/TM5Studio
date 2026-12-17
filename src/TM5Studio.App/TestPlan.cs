using System.IO;
using System.Text.Json;

namespace Studio;

internal sealed record TestPlan(int Mask, int FadeSeconds = 10, int Seed = 1)
{
    internal const int Classic = 11;
    internal static readonly TestPlan Default = new((1 << Classic) - 1);
    internal static int FullMask => (1 << MemCoreProgress.Plan.Length) - 1;
    internal bool Valid => Mask > 0 && Mask <= FullMask && FadeSeconds is 10 or 60 or 300 && Seed > 0;
    internal bool Has(int k) => (Mask & (1 << k)) != 0;
    internal int[] Ids => Enumerable.Range(0, MemCoreProgress.Plan.Length).Where(Has).ToArray();
    internal int Steps => Ids.Sum(i => MemCoreProgress.Plan[i].Phases.Length);
    internal string Arguments => $"--plan {Mask} {FadeSeconds} {Seed}";
    internal string Summary => $"{Ids.Length} из {MemCoreProgress.Plan.Length}" +
        (Has(12) ? $" · Bit Fade 2 × {FadeSeconds} с" : "") + (Has(15) ? " · от 2 потоков" : "");

    static TestPlan Select(params int[] ids) => new(ids.Sum(i => 1 << i));
    internal static TestPlan Preset(int index) => index switch
    {
        4 => Select(5, 8, 14, 16, 17),
        5 => Select(3, 4, 6, 7, 9, 11, 13, 14, 17),
        6 => Select(12) with { FadeSeconds = 60 },
        7 => Select(13, 14, 15, 16),
        _ => Default
    };
}

internal sealed record SavedPlan(string Name, TestPlan Plan)
{
    internal static List<SavedPlan> Load(string folder)
    {
        List<SavedPlan> result = [];
        string file = Path.Combine(folder, "plans.json");
        if (!File.Exists(file)) return result;
        if (new FileInfo(file).Length > 128 * 1024) throw new InvalidDataException();
        foreach (var item in JsonSerializer.Deserialize<SavedPlan[]>(File.ReadAllText(file)) ?? throw new InvalidDataException())
        {
            if (item is not { Name.Length: > 0 and <= 40, Plan.Valid: true } || result.Count >= 100)
                throw new InvalidDataException();
            result.Add(item);
        }
        return result;
    }

    internal void Save(string folder)
    {
        var list = Load(folder);
        if (!Plan.Valid || string.IsNullOrWhiteSpace(Name) || Name.Length > 40 || list.Count >= 100 ||
            list.Any(p => string.Equals(Name, p.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Укажите новое имя. Доступно до 100 наборов.");
        list.Add(this);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "plans.json");
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list));
        File.Move(tmp, path, true);
    }
}
