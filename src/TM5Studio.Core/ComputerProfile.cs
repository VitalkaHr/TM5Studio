using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;

namespace Studio;

// Only a project-specific hash is used as the local alias file name.
public sealed class ComputerProfile(string dataDirectory, string identity)
{
    readonly string key = Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes("TM5Studio/Computer/" + identity.Trim().ToUpperInvariant())));
    string PathName => Path.Combine(dataDirectory, "Computers", key + ".txt");
    public string DefaultName => $"ПК {key[..6].ToUpperInvariant()}";

    public static ComputerProfile Local(string dataDirectory)
    {
        string? identity = null;
        try
        {
            identity = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return new(dataDirectory, string.IsNullOrWhiteSpace(identity) ? Environment.MachineName : identity);
    }

    public static bool Valid(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 48 &&
        !name.Any(char.IsControl);

    public string Read()
    {
        try
        {
            var file = new FileInfo(PathName);
            if (file.Exists && file.Length <= 256)
            {
                var name = File.ReadAllText(file.FullName).Trim();
                if (Valid(name)) return name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return DefaultName;
    }

    public void Save(string name)
    {
        name = name.Trim();
        if (!Valid(name)) throw new ArgumentException("Введите имя от 1 до 48 символов.");
        var path = PathName;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, name);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
