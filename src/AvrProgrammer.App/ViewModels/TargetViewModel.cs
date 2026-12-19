using AvrProgrammer.App.Services;
using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.App.ViewModels;

public sealed class TargetViewModel : PageViewModelBase
{
    private readonly AvrdudeDeviceService _deviceService;
    private readonly LogService _log;

    public TargetViewModel(ProgrammerState state, AvrdudeDeviceService deviceService, LogService log)
        : base(state)
    {
        _deviceService = deviceService;
        _log = log;
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, () => State.IsNotBusy, OnCommandError);
    }

    public AsyncRelayCommand TestConnectionCommand { get; }

    protected override void RaiseCommandStates() => TestConnectionCommand.RaiseCanExecuteChanged();

    private async Task TestConnectionAsync()
    {
        if (!State.TryCreateTarget(out var target, out var error) || target is null)
        {
            State.Status.Set(StatusKind.Error, error);
            _log.Append(error, LogLevel.Error);
            return;
        }

        State.BeginBusy("Проверка связи с микроконтроллером…");
        State.Status.Set(StatusKind.Info, "Проверка связи…");
        _log.Append($"Проверка связи: {State.SelectedMcu.DisplayName} через {State.SelectedProgrammer.DisplayName}.", LogLevel.Info);

        try
        {
            var result = await _deviceService.ReadSignatureAsync(
                target,
                line => _log.AppendOutput(line),
                commandLine => _log.AppendCommand(commandLine));

            if (!result.Succeeded)
            {
                var message = result.Error ?? "Не удалось прочитать signature.";
                State.Status.Set(result.Cancelled ? StatusKind.Warning : StatusKind.Error, message);
                _log.Append(message, result.Cancelled ? LogLevel.Warning : LogLevel.Error);
                return;
            }

            var actualHex = FormatBytes(result.Signature);
            var expected = ParseSignature(State.SelectedMcu.Signature);

            if (expected.Length == result.Signature.Length && expected.SequenceEqual(result.Signature))
            {
                var message = $"Связь установлена: {State.SelectedMcu.DisplayName}, signature {actualHex}.";
                State.Status.Set(StatusKind.Success, message);
                _log.Append(message, LogLevel.Success);
            }
            else
            {
                var expectedHex = FormatBytes(expected);
                var message =
                    $"Связь есть, но signature {actualHex} не совпадает с {expectedHex} для {State.SelectedMcu.DisplayName}. " +
                    "Проверьте выбранный микроконтроллер.";
                State.Status.Set(StatusKind.Warning, message);
                _log.Append(message, LogLevel.Warning);
            }
        }
        catch (Exception ex)
        {
            var message = $"Ошибка проверки связи: {ex.Message}";
            State.Status.Set(StatusKind.Error, message);
            _log.Append(message, LogLevel.Error);
        }
        finally
        {
            State.EndBusy();
        }
    }

    private void OnCommandError(Exception ex)
    {
        var message = $"Ошибка проверки связи: {ex.Message}";
        State.EndBusy();
        State.Status.Set(StatusKind.Error, message);
        _log.Append(message, LogLevel.Error);
    }

    private static string FormatBytes(IEnumerable<byte> bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));

    private static byte[] ParseSignature(string signature)
    {
        if (string.IsNullOrWhiteSpace(signature))
            return [];
        try
        {
            return Convert.FromHexString(signature.Replace(" ", string.Empty));
        }
        catch (FormatException)
        {
            return [];
        }
    }
}
