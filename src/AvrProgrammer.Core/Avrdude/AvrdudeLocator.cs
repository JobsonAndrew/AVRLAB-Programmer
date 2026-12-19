using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AvrProgrammer.Core.Avrdude;

/// <summary>Поиск avrdude.exe и avrdude.conf: явный путь, встроенный каталог tools\avrdude, затем PATH.</summary>
public static class AvrdudeLocator
{
    public static string? FindExecutable(string baseDirectory, string? preferredPath = null, string? pathEnvironment = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            var preferred = TryNormalizeFile(preferredPath);
            if (preferred is not null)
                return preferred;
        }

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            var baseFull = TryGetFullPath(baseDirectory);
            if (baseFull is not null)
            {
                foreach (var candidate in new[]
                         {
                             Path.Combine(baseFull, "tools", "avrdude", "avrdude.exe"),
                             Path.Combine(baseFull, "tools", "avrdude", "avrdude"),
                             Path.Combine(baseFull, "avrdude.exe")
                         })
                {
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
        }

        var searchPath = pathEnvironment ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var names = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new[] { "avrdude.exe", "avrdude" }
            : new[] { "avrdude" };

        foreach (var directory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), name);
                    if (File.Exists(candidate))
                        return Path.GetFullPath(candidate);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    // Некорректная запись в PATH — пропускаем.
                }
            }
        }

        return null;
    }

    public static string? FindConfig(string? executablePath, string? preferredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            var preferred = TryNormalizeFile(preferredPath);
            if (preferred is not null)
                return preferred;
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            try
            {
                var directory = Path.GetDirectoryName(executablePath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    var candidate = Path.Combine(directory, "avrdude.conf");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            catch (ArgumentException)
            {
                // Игнорируем.
            }
        }

        return null;
    }

    public static string? GetVersion(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return null;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            var version = info.ProductVersion ?? info.FileVersion;
            if (string.IsNullOrWhiteSpace(version))
                return null;

            var space = version.IndexOf(' ');
            if (space > 0)
                version = version[..space];

            return Version.TryParse(version, out var parsed) && parsed.Revision == 0
                ? parsed.Build <= 0 ? $"{parsed.Major}.{parsed.Minor}" : $"{parsed.Major}.{parsed.Minor}.{parsed.Build}"
                : version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? TryNormalizeFile(string path)
    {
        try
        {
            var trimmed = path.Trim().Trim('"');
            if (trimmed.Length == 0)
                return null;
            var full = Path.GetFullPath(trimmed);
            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? TryGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
