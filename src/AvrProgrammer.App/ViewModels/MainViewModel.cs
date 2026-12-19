using System.IO;
using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.App.ViewModels;

public sealed record NavigationItem(string Key, string Title, string Glyph, string Subtitle);

public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsStore _settingsStore;
    private readonly LogService _log;
    private bool _isDarkTheme;
    private NavigationItem _selectedNav;
    private object _currentPage;
    private string _pageTitle;
    private string _pageSubtitle;

    public MainViewModel(
        AppSettings settings,
        SettingsStore settingsStore,
        LogService log,
        IAvrdudeRunner runner,
        IDialogService dialogs)
    {
        _settingsStore = settingsStore;
        _log = log;

        State = new ProgrammerState(settings);

        var deviceService = new AvrdudeDeviceService(runner);
        var automationService = new AutomationService(runner);

        Target = new TargetViewModel(State, deviceService, log);
        Fuses = new FusesViewModel(State, automationService, deviceService, log, dialogs);
        Flash = new FlashViewModel(State, automationService, runner, log, dialogs);
        Automation = new AutomationViewModel(State, automationService, log, dialogs, settings, Navigate, SaveState,
            Fuses.SyncPresetSelectionWithTargets);
        Dashboard = new DashboardViewModel(State, log, Automation, Navigate);
        Settings = new SettingsViewModel(State, settingsStore, log, dialogs);
        Logs = new LogViewModel(log, dialogs);

        NavItems =
        [
            new NavigationItem("dashboard", "Обзор", "\uE80F", "Состояние подключения, быстрые действия и сводка сессии"),
            new NavigationItem("flash", "Прошивка", "\uE896", "Запись, чтение и проверка flash и EEPROM через AVRDUDE"),
            new NavigationItem("fuses", "Фьюзы и защита", "\uE83D", "Fuse-биты, защита памяти и пресеты тактирования"),
            new NavigationItem("automation", "Автоматизация", "\uE945", "Полный цикл прошивки, проверки и закрытия чипа"),
            new NavigationItem("log", "Журнал", "\uE7C3", "Команды AVRDUDE и подробный вывод операций"),
            new NavigationItem("settings", "Настройки", "\uE713", "Пути к AVRDUDE, таймауты и параметры интерфейса")
        ];

        _isDarkTheme = ThemeService.Current == ThemeService.Dark;
        if (ThemeService.Current != ThemeService.Normalize(settings.Theme))
        {
            // App.OnStartup уже применил тему из настроек; это защита от рассинхронизации.
            ThemeService.Apply(settings.Theme);
            _isDarkTheme = ThemeService.Current == ThemeService.Dark;
        }

        _selectedNav = NavItems[0];
        _pageTitle = _selectedNav.Title;
        _pageSubtitle = _selectedNav.Subtitle;
        _currentPage = Dashboard;

        NavigateCommand = new RelayCommand<string>(key =>
        {
            if (!string.IsNullOrWhiteSpace(key))
                Navigate(key);
        });
        ToggleThemeCommand = new RelayCommand(ToggleTheme);

        State.Status.PropertyChanged += (_, _) => OnPropertyChanged(nameof(StatusBarText));
        State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProgrammerState.IsBusy) or nameof(ProgrammerState.BusyMessage))
                OnPropertyChanged(nameof(StatusBarText));
        };
    }

    public ProgrammerState State { get; }

    public TargetViewModel Target { get; }
    public FlashViewModel Flash { get; }
    public FusesViewModel Fuses { get; }
    public AutomationViewModel Automation { get; }
    public DashboardViewModel Dashboard { get; }
    public SettingsViewModel Settings { get; }
    public LogViewModel Logs { get; }

    public IReadOnlyList<NavigationItem> NavItems { get; }
    public RelayCommand<string> NavigateCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }

    public NavigationItem SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (value is null || !SetProperty(ref _selectedNav, value))
                return;

            ApplyNavigation(value);
        }
    }

    public object CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public string PageTitle
    {
        get => _pageTitle;
        private set => SetProperty(ref _pageTitle, value);
    }

    public string PageSubtitle
    {
        get => _pageSubtitle;
        private set => SetProperty(ref _pageSubtitle, value);
    }

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        private set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                OnPropertyChanged(nameof(ThemeGlyph));
                OnPropertyChanged(nameof(ThemeToolTip));
            }
        }
    }

    public string ThemeGlyph => IsDarkTheme ? "\uE706" : "\uE708";

    public string ThemeToolTip => IsDarkTheme ? "Переключить на светлую тему" : "Переключить на тёмную тему";

    public string StatusBarText =>
        State.IsBusy && !string.IsNullOrWhiteSpace(State.BusyMessage)
            ? State.BusyMessage
            : State.Status.HasText
                ? State.Status.Text
                : "Готово к работе";

    public void Navigate(string key)
    {
        var item = NavItems.FirstOrDefault(n => string.Equals(n.Key, key, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return;

        if (!ReferenceEquals(item, SelectedNav))
            SelectedNav = item;
        else
            ApplyNavigation(item);
    }

    private void ApplyNavigation(NavigationItem item)
    {
        CurrentPage = item.Key switch
        {
            "flash" => Flash,
            "fuses" => Fuses,
            "automation" => Automation,
            "log" => Logs,
            "settings" => Settings,
            _ => Dashboard
        };

        PageTitle = item.Title;
        PageSubtitle = item.Subtitle;
    }

    private void ToggleTheme()
    {
        var next = IsDarkTheme ? ThemeService.Light : ThemeService.Dark;
        ThemeService.Apply(next);
        IsDarkTheme = ThemeService.Current == ThemeService.Dark;
        SaveState();
    }

    /// <summary>Собирает актуальное состояние в AppSettings и сохраняет на диск.</summary>
    public void SaveState()
    {
        try
        {
            var settings = new AppSettings
            {
                Theme = IsDarkTheme ? ThemeService.Dark : ThemeService.Light,
                McuId = State.SelectedMcu.Id,
                ProgrammerId = State.SelectedProgrammer.Id,
                Port = State.Port,
                Baud = State.SelectedBaud,
                BitClock = State.BitClockText,
                AvrdudePath = State.AvrdudePath,
                ConfigPath = State.ConfigPath,
                Verbosity = State.Verbosity,
                TimeoutSeconds = State.TimeoutSeconds,
                FlashFile = State.FlashFile,
                EepromFile = State.EepromFile,
                LowFuseHex = State.LowTargetHex,
                HighFuseHex = State.HighTargetHex,
                ExtFuseHex = State.ExtTargetHex,
                LockTargetHex = State.LockTargetHex,
                WriteFlash = State.WriteFlash,
                VerifyFlash = State.VerifyFlash,
                WriteEeprom = State.WriteEeprom,
                VerifyEeprom = State.VerifyEeprom,
                WriteFuses = State.WriteFuses,
                VerifyFuses = State.VerifyFuses,
                WriteLock = State.WriteLock,
                SerialEnabled = State.SerialEnabled,
                SerialAddress = State.SerialAddress,
                SerialLength = State.SerialLength,
                SerialOrderIndex = State.SerialOrderIndex,
                SerialStart = State.SerialStart,
                SerialStep = State.SerialStep,
                SerialCount = State.SerialCount,
                SerialOutputDirectory = State.SerialOutputDirectory,
                BatchSerialValue = Automation.CurrentSerialValue,
                BatchDevicesDone = Automation.DevicesDoneInBatch
            };

            _settingsStore.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log.Append($"Не удалось сохранить настройки: {ex.Message}", LogLevel.Warning);
        }
    }
}
