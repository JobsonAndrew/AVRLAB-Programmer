using System.Windows;

namespace AvrProgrammer.App.Services;

public static class ThemeService
{
    public const string Dark = "Dark";
    public const string Light = "Light";

    public static string Current { get; private set; } = Dark;

    public static string Normalize(string? theme) =>
        string.Equals(theme, Light, StringComparison.OrdinalIgnoreCase) ? Light : Dark;

    public static void Apply(string? theme)
    {
        var normalized = Normalize(theme);
        var app = Application.Current;
        if (app is null)
        {
            Current = normalized;
            return;
        }

        var dictionary = new ResourceDictionary
        {
            Source = new Uri($"Themes/{normalized}.xaml", UriKind.Relative)
        };

        var merged = app.Resources.MergedDictionaries;
        var existingIndex = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString ?? string.Empty;
            if (source.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
            merged[existingIndex] = dictionary;
        else
            merged.Insert(0, dictionary);

        Current = normalized;
    }
}
