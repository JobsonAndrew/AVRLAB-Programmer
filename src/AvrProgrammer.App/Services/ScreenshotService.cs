using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AvrProgrammer.App.ViewModels;

namespace AvrProgrammer.App.Services;

/// <summary>Служебный режим --screenshot: рендерит все страницы в PNG без захвата экрана.</summary>
public static class ScreenshotService
{
    private static readonly (string Key, string FileName)[] Pages =
    [
        ("dashboard", "dashboard"),
        ("flash", "flash"),
        ("fuses", "fuses"),
        ("automation", "automation"),
        ("log", "log"),
        ("settings", "settings")
    ];

    public static async Task RunAsync(Window window, MainViewModel viewModel, string outputDirectory, string? themesOption)
    {
        Directory.CreateDirectory(outputDirectory);

        var traceListener = new TextWriterTraceListener(Path.Combine(outputDirectory, "binding-errors.log"));
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(traceListener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

        try
        {
            var themes = ParseThemes(themesOption);
            await WaitForRenderAsync(700);

            foreach (var theme in themes)
            {
                var wantDark = !string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
                if (wantDark != viewModel.IsDarkTheme)
                {
                    viewModel.ToggleThemeCommand.Execute(null);
                    await WaitForRenderAsync(550);
                }

                foreach (var page in Pages)
                {
                    viewModel.Navigate(page.Key);
                    await WaitForRenderAsync(400);
                    Render(window, Path.Combine(outputDirectory, $"{page.FileName}-{theme}.png"));

                    var scrollViewer = FindPageScrollViewer(window);
                    if (scrollViewer is not { ScrollableHeight: > 4 })
                        continue;

                    scrollViewer.ScrollToEnd();
                    await WaitForRenderAsync(300);
                    Render(window, Path.Combine(outputDirectory, $"{page.FileName}-{theme}-bottom.png"));
                    scrollViewer.ScrollToHome();
                }
            }
        }
        finally
        {
            traceListener.Flush();
            traceListener.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(traceListener);
        }
    }

    private static IReadOnlyList<string> ParseThemes(string? themesOption)
    {
        if (string.IsNullOrWhiteSpace(themesOption) ||
            string.Equals(themesOption, "both", StringComparison.OrdinalIgnoreCase))
        {
            return ["dark", "light"];
        }

        return themesOption.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t is "dark" or "light")
            .Distinct()
            .ToArray();
    }

    private static async Task WaitForRenderAsync(int delayMilliseconds)
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(delayMilliseconds);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    private static ScrollViewer? FindPageScrollViewer(Window window)
    {
        if (window.FindName("PageContent") is not ContentControl pageContent)
            return null;

        return FindScrollViewer(pageContent);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scrollViewer &&
            !HasAncestor<TextBoxBase>(scrollViewer) &&
            !HasAncestor<ComboBox>(scrollViewer) &&
            !HasAncestor<ListBox>(scrollViewer))
        {
            return scrollViewer;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
                return found;
        }

        return null;
    }

    private static bool HasAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        var parent = VisualTreeHelper.GetParent(element);
        while (parent is not null)
        {
            if (parent is T)
                return true;
            parent = VisualTreeHelper.GetParent(parent);
        }

        return false;
    }

    private static void Render(Window window, string path)
    {
        if (window.Content is not FrameworkElement root)
            throw new InvalidOperationException("У окна нет корневого элемента для рендеринга.");

        root.UpdateLayout();
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Корневой элемент ещё не имеет размера.");

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
