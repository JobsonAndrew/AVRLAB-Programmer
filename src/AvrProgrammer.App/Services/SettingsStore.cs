using System.IO;
using System.Text.Json;

namespace AvrProgrammer.App.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public SettingsStore(string? settingsFilePath = null)
    {
        SettingsFilePath = settingsFilePath ?? AppPaths.SettingsFile;
    }

    public string SettingsFilePath { get; }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                TryMigrateLegacySettings();
                if (!File.Exists(SettingsFilePath))
                    return new AppSettings();
            }

            var json = File.ReadAllText(SettingsFilePath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
            settings.Normalize();
            MigrateLegacySerialOutputDirectory(settings);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            TryBackupBrokenFile();
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings.Normalize();
        var directory = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        var tempPath = SettingsFilePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }

    /// <summary>Однократно переносит settings.json из каталога прежнего названия при первом запуске.</summary>
    private void TryMigrateLegacySettings()
    {
        try
        {
            if (!string.Equals(Path.GetFullPath(SettingsFilePath), Path.GetFullPath(AppPaths.SettingsFile),
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!File.Exists(AppPaths.LegacySettingsFile))
                return;

            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            File.Copy(AppPaths.LegacySettingsFile, SettingsFilePath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Миграция не критична: при неудаче приложение начнёт с настроек по умолчанию.
        }
    }

    private static void MigrateLegacySerialOutputDirectory(AppSettings settings)
    {
        var legacyDefault = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "AVR Programmer", "Serial HEX");
        if (!string.IsNullOrWhiteSpace(settings.SerialOutputDirectory) &&
            string.Equals(settings.SerialOutputDirectory, legacyDefault, StringComparison.OrdinalIgnoreCase))
        {
            settings.SerialOutputDirectory = AppPaths.DefaultSerialOutputDirectory;
        }
    }

    private void TryBackupBrokenFile()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return;

            var backup = SettingsFilePath + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(SettingsFilePath, backup, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Резервная копия не критична.
        }
    }
}
