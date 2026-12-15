using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace Studio;

public record Reading(string Id, string Device, string Name, string Unit, double Value);
public static class Sensors
{
    public static bool PawnPresent()
    {
        try { using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"); return key != null; }
        catch (UnauthorizedAccessException) { return false; }
    }
    public static string Pipe(Guid id) => "TM5Studio.Sensors." + id.ToString("N");
    public static int Run(string[] args)
    {
        if (args.Length != 2 || !Guid.TryParseExact(args[1], "N", out var id)) return 1;
        try
        {
            using var pipe = new NamedPipeClientStream(".", Pipe(id), PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(5000);
            using var output = new StreamWriter(pipe) { AutoFlush = true };
            var pc = new Computer { IsCpuEnabled = true, IsMemoryEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsStorageEnabled = true };
            try
            {
                pc.Open();
                while (pipe.IsConnected)
                {
                    List<Reading> rows = [];
                    foreach (var hw in pc.Hardware) Collect(hw, rows);
                    output.WriteLine(JsonSerializer.Serialize(rows));
                    Thread.Sleep(1000);
                }
            }
            finally { pc.Close(); }
            return 0;
        }
        catch (IOException) { return 0; }
        catch (Exception) { return 2; }
    }
    static void Collect(IHardware hw, List<Reading> rows)
    {
        try
        {
            hw.Update();
            foreach (var s in hw.Sensors)
            {
                if (s.Value is not float v || !float.IsFinite(v)) continue;
                string unit = s.SensorType switch
                {
                    SensorType.Temperature when !s.Name.Contains("Distance to", StringComparison.OrdinalIgnoreCase) && v is > 0 and < 150 => "°C",
                    SensorType.Fan when v > 0 => "RPM",
                    SensorType.Clock when v > 0 => "МГц",
                    SensorType.Power when v > 0 => "Вт",
                    SensorType.Voltage when v > 0 => "В",
                    _ => ""
                };
                if (unit != "") rows.Add(new(s.Identifier.ToString(), hw.Name, s.Name, unit, v));
            }
        }
        catch (Exception) {/* Keep other sensor groups available if one provider fails. */}
        foreach (var child in hw.SubHardware) Collect(child, rows);
    }
}
