using System.IO;
using System.Windows;
using System.Windows.Threading;
using AvrProgrammer.App.Services;
using AvrProgrammer.App.ViewModels;
using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.App;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private LogService? _log;
    private string? _headlessDirectory;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var screenshotDirectory = GetArgument(e.Args, "--screenshot");
        var selfTestDirectory = GetArgument(e.Args, "--selftest");
        var themesOption = GetArgument(e.Args, "--themes");
        var demoMode = e.Args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
        var headlessDirectory = !string.IsNullOrWhiteSpace(selfTestDirectory)
            ? selfTestDirectory
            : screenshotDirectory;
        var isSelfTest = !string.IsNullOrWhiteSpace(selfTestDirectory);

        SettingsStore settingsStore;
        AppSettings settings;

        if (!string.IsNullOrWhiteSpace(headlessDirectory))
        {
            _headlessDirectory = Path.GetFullPath(headlessDirectory);
            Directory.CreateDirectory(_headlessDirectory);
            settingsStore = new SettingsStore(Path.Combine(_headlessDirectory,
                isSelfTest ? $"selftest-settings-{Guid.NewGuid():N}.json" : "screenshot-settings.json"));
            settings = isSelfTest || demoMode ? new AppSettings() : settingsStore.Load();
            settings.Theme = ThemeService.Dark;
        }
        else
        {
            settingsStore = new SettingsStore();
            settings = settingsStore.Load();
        }

        ThemeService.Apply(settings.Theme);

        _log = new LogService(Dispatcher);
        IDialogService dialogs = isSelfTest ? new SelfTestDialogService() : new DialogService();
        var runner = new AvrdudeRunner();

        var mainViewModel = new MainViewModel(settings, settingsStore, _log, runner, dialogs);
        _mainViewModel = mainViewModel;

        var window = new MainWindow { DataContext = mainViewModel };
        MainWindow = window;

        if (_headlessDirectory is not null)
        {
            // В служебных режимах код возврата должен управляться явно, а не закрытием окна.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Width = 1440;
            window.Height = 920;
            if (TryParseSize(GetArgument(e.Args, "--size"), out var requestedWidth, out var requestedHeight))
            {
                window.Width = Math.Max(window.MinWidth, requestedWidth);
                window.Height = Math.Max(window.MinHeight, requestedHeight);
            }

            window.Left = 0;
            window.Top = 0;
            window.ShowInTaskbar = false;
            window.Show();

            if (isSelfTest)
                _ = RunSelfTestAndExitAsync(window, mainViewModel, _headlessDirectory, dialogs);
            else
                _ = RunScreenshotsAndExitAsync(window, mainViewModel, _headlessDirectory, themesOption, demoMode);

            return;
        }

        window.Closing += (_, _) => mainViewModel.SaveState();
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.SaveState();
        base.OnExit(e);
    }

    private async Task RunScreenshotsAndExitAsync(
        MainWindow window, MainViewModel viewModel, string outputDirectory, string? themesOption, bool demoMode)
    {
        try
        {
            if (demoMode)
                await DemoService.PrepareAsync(viewModel, outputDirectory);

            await ScreenshotService.RunAsync(window, viewModel, outputDirectory, themesOption);
            window.Close();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            TryWriteHeadlessError(Path.Combine(outputDirectory, "screenshot-error.txt"), ex);
            Shutdown(1);
        }
    }

    private async Task RunSelfTestAndExitAsync(
        MainWindow window, MainViewModel viewModel, string outputDirectory, IDialogService dialogs)
    {
        var exitCode = 1;
        try
        {
            exitCode = await SelfTestService.RunAsync(viewModel, outputDirectory, dialogs);
        }
        catch (Exception ex)
        {
            TryWriteHeadlessError(Path.Combine(outputDirectory, "selftest-error.txt"), ex);
            exitCode = 2;
        }

        window.Close();
        Shutdown(exitCode);
    }

    private static void TryWriteHeadlessError(string path, Exception exception)
    {
        try
        {
            File.WriteAllText(path, exception.ToString());
        }
        catch
        {
            // Нечего делать, если даже файл ошибки не записать.
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_headlessDirectory is not null)
        {
            try
            {
                File.AppendAllText(Path.Combine(_headlessDirectory, "headless-error.txt"), e.Exception + "\n\n");
            }
            catch
            {
                // Игнорируем.
            }

            e.Handled = true;
            Shutdown(2);
            return;
        }

        try
        {
            _log?.Append($"Непредвиденная ошибка: {e.Exception.Message}", LogLevel.Error);
        }
        catch
        {
            // Журнал мог быть ещё не создан.
        }

        MessageBox.Show(
            $"Произошла непредвиденная ошибка:\n\n{e.Exception.Message}\n\nПриложение попробует продолжить работу.",
            "AVRLAB Programmer",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static bool TryParseSize(string? text, out double width, out double height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.ToLowerInvariant().Split('x', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2 &&
               double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out width) &&
               double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out height) &&
               width > 0 && height > 0;
    }

    private static string? GetArgument(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length ? args[i + 1] : string.Empty;

            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..];
        }

        return null;
    }
}
