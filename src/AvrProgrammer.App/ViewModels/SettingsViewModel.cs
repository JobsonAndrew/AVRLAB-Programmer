using System.Collections.ObjectModel;
using System.IO;
using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.App.ViewModels;

public sealed class SettingsViewModel : PageViewModelBase
{
    private readonly SettingsStore _settingsStore;
    private readonly LogService _log;
    private readonly IDialogService _dialogs;

    private bool _engineStatusOk;
    private string _engineStatusText = "Проверка AVRDUDE…";
    private string _engineVersionText = "AVRDUDE";

    public SettingsViewModel(ProgrammerState state, SettingsStore settingsStore, LogService log, IDialogService dialogs)
        : base(state)
    {
        _settingsStore = settingsStore;
        _log = log;
        _dialogs = dialogs;

        TimeoutOptions = new ObservableCollection<int> { 10, 15, 30, 60, 120, 300 };
        if (!TimeoutOptions.Contains(State.TimeoutSeconds))
            TimeoutOptions.Add(State.TimeoutSeconds);

        VerbosityOptions = ["Кратко", "Подробно (-v)", "Максимально (-v -v)"];

        BrowseAvrdudeCommand = new RelayCommand(BrowseAvrdude, () => State.IsNotBusy);
        BrowseConfigCommand = new RelayCommand(BrowseConfig, () => State.IsNotBusy);
        DetectCommand = new RelayCommand(DetectAvrdude, () => State.IsNotBusy);
        CheckCommand = new RelayCommand(CheckEngine, () => State.IsNotBusy);

        UpdateEngineInfo();
    }

    public ObservableCollection<int> TimeoutOptions { get; }
    public IReadOnlyList<string> VerbosityOptions { get; }

    public RelayCommand BrowseAvrdudeCommand { get; }
    public RelayCommand BrowseConfigCommand { get; }
    public RelayCommand DetectCommand { get; }
    public RelayCommand CheckCommand { get; }

    public string EngineVersionText
    {
        get => _engineVersionText;
        private set => SetProperty(ref _engineVersionText, value);
    }

    public bool EngineStatusOk
    {
        get => _engineStatusOk;
        private set => SetProperty(ref _engineStatusOk, value);
    }

    public string EngineStatusText
    {
        get => _engineStatusText;
        private set => SetProperty(ref _engineStatusText, value);
    }

    public string SettingsFileText => _settingsStore.SettingsFilePath;
    public string AppVersionText => $"AVRLAB Programmer {AppPaths.AppVersion}";
    public string AppFooterText => $"AVRLAB {AppPaths.AppVersion}";

    protected override void RaiseCommandStates()
    {
        BrowseAvrdudeCommand.RaiseCanExecuteChanged();
        BrowseConfigCommand.RaiseCanExecuteChanged();
        DetectCommand.RaiseCanExecuteChanged();
        CheckCommand.RaiseCanExecuteChanged();
    }

    protected override void OnStatePropertyChanged(string? propertyName)
    {
        if (propertyName is nameof(ProgrammerState.AvrdudePath) or nameof(ProgrammerState.ConfigPath))
            UpdateEngineInfo();
    }

    private void BrowseAvrdude()
    {
        var path = _dialogs.OpenFile(
            "Выберите avrdude.exe",
            "AVRDUDE (avrdude.exe)|avrdude.exe|Исполняемые файлы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            State.AvrdudePath);
        if (string.IsNullOrWhiteSpace(path))
            return;

        State.AvrdudePath = path;
        var config = AvrdudeLocator.FindConfig(path);
        if (!string.IsNullOrWhiteSpace(config))
            State.ConfigPath = config;

        _log.Append($"Указан AVRDUDE: {path}", LogLevel.Info);
        UpdateEngineInfo();
    }

    private void BrowseConfig()
    {
        var path = _dialogs.OpenFile(
            "Выберите avrdude.conf",
            "Конфигурация AVRDUDE (avrdude.conf)|avrdude.conf|Все файлы (*.*)|*.*",
            State.ConfigPath);
        if (string.IsNullOrWhiteSpace(path))
            return;

        State.ConfigPath = path;
        _log.Append($"Указана конфигурация AVRDUDE: {path}", LogLevel.Info);
        UpdateEngineInfo();
    }

    private void DetectAvrdude()
    {
        var executable = AvrdudeLocator.FindExecutable(AppContext.BaseDirectory);
        if (executable is null)
        {
            EngineStatusOk = false;
            EngineStatusText = "AVRDUDE не найден ни рядом с приложением, ни в PATH. Укажите avrdude.exe вручную.";
            State.Status.Set(StatusKind.Error, EngineStatusText);
            _log.Append(EngineStatusText, LogLevel.Error);
            return;
        }

        State.AvrdudePath = executable;
        State.ConfigPath = AvrdudeLocator.FindConfig(executable) ?? string.Empty;
        UpdateEngineInfo();
        _log.Append($"Найден AVRDUDE: {executable}", LogLevel.Info);
        CheckEngine();
    }

    private void CheckEngine()
    {
        UpdateEngineInfo();
        State.Status.Set(EngineStatusOk ? StatusKind.Success : StatusKind.Error, EngineStatusText);
        _log.Append(EngineStatusText, EngineStatusOk ? LogLevel.Success : LogLevel.Error);
    }

    private void UpdateEngineInfo()
    {
        var executableExists = !string.IsNullOrWhiteSpace(State.AvrdudePath) && File.Exists(State.AvrdudePath);
        var configExists = !string.IsNullOrWhiteSpace(State.ConfigPath) && File.Exists(State.ConfigPath);
        var version = AvrdudeLocator.GetVersion(State.AvrdudePath);

        EngineVersionText = version is null ? "AVRDUDE не найден" : $"AVRDUDE {version}";
        EngineStatusOk = executableExists && configExists;

        EngineStatusText = (executableExists, configExists) switch
        {
            (false, _) => "avrdude.exe не найден. Укажите путь к исполняемому файлу.",
            (true, false) => "avrdude.conf не найден. Укажите путь к конфигурации.",
            _ => $"AVRDUDE {version ?? "неизвестной версии"} и avrdude.conf найдены."
        };
    }
}
