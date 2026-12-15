using System.Runtime.InteropServices;

namespace Studio;

public record MemoryModule(string Slot, string Capacity, string Type, string Speed, string Maker, string Part);

public record Hardware(string Processor, string Cores, string Board, string Bios, string Slots, MemoryModule[] Modules)
{
    const string Unknown = "Нет данных";
    public string Model { get; init; } = Unknown;
    public string Windows { get; init; } = Unknown;
    public string BiosDate { get; init; } = "—";
    public string Installed { get; init; } = Unknown;
    public int? TotalSlots { get; init; }
    public string SlotSummary => TotalSlots is int n && n >= Modules.Length && Modules.Length > 0
        ? $"Занято {Modules.Length} из {n}   ·   Свободно {n - Modules.Length}"
        : Modules.Length > 0 ? $"Модулей: {Modules.Length}   ·   Свободно: —" : Unknown;
    public IEnumerable<MemoryModule> FirstModules => Modules.Take(3);
    public string MemoryType => Summary(Modules.Select(m => m.Type));
    public string MemorySpeed => Summary(Modules.Select(m => m.Speed));
    static string Summary(IEnumerable<string> values) =>
        string.Join(" / ", values.Distinct()) is { Length: > 0 } text ? text : Unknown;
    public static string FirmwareDate(string? value) => value is { Length: >= 8 } &&
        DateTime.TryParseExact(value[..8], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date) ? date.ToString("dd.MM.yyyy") : "—";

    public static string Kind(int code) => code switch
    {
        20 => "DDR",
        21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => "—"
    };
    public static Hardware Empty(string message) => new(message, Unknown, Unknown, Unknown, Unknown, []);
    public static Hardware Load()
    {
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            dynamic service = locator.ConnectServer(".", @"root\cimv2");
            List<Dictionary<string, string>> Query(string name, params string[] fields)
            {
                var result = new List<Dictionary<string, string>>();
                try
                {
                    foreach (dynamic row in service.ExecQuery($"SELECT {string.Join(",", fields)} FROM {name}"))
                    {
                        var values = new Dictionary<string, string>();
                        foreach (var field in fields)
                        {
                            object? raw = row.Properties_.Item(field).Value;
                            var value = raw?.ToString()?.Trim() ?? "";
                            values[field] = value.ToLowerInvariant() is "" or "unknown" or "system manufacturer" or "system product name" or "default string" or "to be filled by o.e.m." ? "—" : value;
                        }
                        result.Add(values);
                    }
                }
                catch (COMException) { /* A missing WMI class must not hide other devices. */ }
                return result;
            }
            var cpus = Query("Win32_Processor", "Name", "NumberOfCores", "NumberOfLogicalProcessors");
            var boards = Query("Win32_BaseBoard", "Manufacturer", "Product");
            var bios = Query("Win32_BIOS", "SMBIOSBIOSVersion", "ReleaseDate");
            var system = Query("Win32_ComputerSystem", "Manufacturer", "Model").FirstOrDefault();
            var os = Query("Win32_OperatingSystem", "Caption", "BuildNumber", "OSArchitecture").FirstOrDefault();
            static string Join(params string?[] fields)
            {
                var text = string.Join(" ", fields.Where(s => !string.IsNullOrWhiteSpace(s) && s != "—"));
                return text.Length == 0 ? Unknown : text;
            }
            var arrays = Query("Win32_PhysicalMemoryArray", "MemoryDevices", "Use").Where(a => a["Use"] == "3").ToArray();
            var ram = Query("Win32_PhysicalMemory", "DeviceLocator", "Capacity", "SMBIOSMemoryType", "ConfiguredClockSpeed", "Manufacturer", "PartNumber");
            int Number(string s) => int.TryParse(s, out var n) ? n : 0;
            string Sum(string key) => cpus.Count > 0 && cpus.All(c => Number(c[key]) > 0) ? cpus.Sum(c => Number(c[key])).ToString() : "—";
            var modules = ram.Select(m => new MemoryModule(m["DeviceLocator"],
                long.TryParse(m["Capacity"], out var bytes) && bytes > 0 ? $"{bytes / 1073741824d:0.##} ГБ" : "—",
                Kind(Number(m["SMBIOSMemoryType"])), Number(m["ConfiguredClockSpeed"]) is > 0 and < 65535 ? m["ConfiguredClockSpeed"] + " МТ/с" : "—",
                m["Manufacturer"], m["PartNumber"])).ToArray();
            var capacities = ram.Select(m => ulong.TryParse(m["Capacity"], out var size) ? size / 1073741824d : 0).ToArray();
            int slots = arrays.All(a => Number(a["MemoryDevices"]) is > 0 and < 65535) ? arrays.Sum(a => Number(a["MemoryDevices"])) : 0;
            return new(cpus.Count == 0 ? Unknown : string.Join(" · ", cpus.Select(c => c["Name"])),
                $"Ядер: {Sum("NumberOfCores")}     Потоков: {Sum("NumberOfLogicalProcessors")}",
                boards.Count == 0 ? Unknown : Join(boards[0]["Manufacturer"], boards[0]["Product"]),
                bios.FirstOrDefault()?["SMBIOSBIOSVersion"] ?? Unknown,
                modules.Length == 0 ? Unknown : slots >= modules.Length ? $"{modules.Length} из {slots}" : $"{modules.Length} модулей", modules)
            {
                Model = Join(system?["Manufacturer"], system?["Model"]),
                Windows = Join(os?["Caption"], os?["OSArchitecture"], os?["BuildNumber"] is string build && build != "—" ? $"· {build}" : null),
                BiosDate = FirmwareDate(bios.FirstOrDefault()?["ReleaseDate"]),
                TotalSlots = modules.Length > 0 && slots >= modules.Length ? slots : null,
                Installed = capacities.Length > 0 && capacities.All(n => n > 0) ? $"{capacities.Sum():0.##} ГБ" : Unknown
            };
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException)
        { return Empty("Сведения WMI недоступны"); }
    }
}
