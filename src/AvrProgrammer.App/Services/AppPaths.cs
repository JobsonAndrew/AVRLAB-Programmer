using System.IO;
using System.Reflection;

namespace AvrProgrammer.App.Services;

public static class AppPaths
{
    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVRLAB Programmer");

    public static string SettingsFile => Path.Combine(AppDataDirectory, "settings.json");

    /// <summary>Каталог настроек прежнего названия продукта; используется только для однократной миграции.</summary>
    public static string LegacyAppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AvrProgrammer");

    public static string LegacySettingsFile => Path.Combine(LegacyAppDataDirectory, "settings.json");

    public static string BundledAvrdudeDirectory => Path.Combine(AppContext.BaseDirectory, "tools", "avrdude");

    public static string BundledAvrdudeExecutable => Path.Combine(BundledAvrdudeDirectory, "avrdude.exe");

    public static string BundledAvrdudeConfig => Path.Combine(BundledAvrdudeDirectory, "avrdude.conf");

    public static string DefaultSerialOutputDirectory
    {
        get
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return string.IsNullOrWhiteSpace(documents)
                ? Path.Combine(AppDataDirectory, "SerialHEX")
                : Path.Combine(documents, "AVRLAB Programmer", "Serial HEX");
        }
    }

    public static string AppVersion
    {
        get
        {
            var assembly = Assembly.GetExecutingAssembly();
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational.IndexOf('+');
                return plus > 0 ? informational[..plus] : informational;
            }

            return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        }
    }
}
