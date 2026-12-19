using System.IO;
using System.Windows;
using System.Windows.Threading;
using AvrProgrammer.App.ViewModels;
using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Models;

namespace AvrProgrammer.App.Services;

/// <summary>
/// Наполняет интерфейс демонстрационными данными для скриншотов: создаёт HEX-файлы,
/// читает signature/fuse через dryrun и выполняет одну автоматическую запись flash с серийным номером.
/// </summary>
public static class DemoService
{
    public static async Task PrepareAsync(MainViewModel viewModel, string outputDirectory)
    {
        var work = Path.Combine(outputDirectory, "demo");
        Directory.CreateDirectory(work);

        var state = viewModel.State;
        state.SelectedMcu = McuDatabase.Default.GetRequired("m328p");
        state.SelectedProgrammer = state.Programmers.First(p => p.Id == "dryrun");
        state.Port = string.Empty;
        state.SelectedBaud = "115200";

        var flashData = Enumerable.Repeat((byte)0x11, 0x200).ToArray();
        // Правдоподобное начало программы: RJMP +0x34, NOP.
        flashData[0] = 0x0C;
        flashData[1] = 0x94;
        flashData[2] = 0x34;
        flashData[3] = 0x00;
        flashData[0x10] = 0xFF;
        Array.Fill(flashData, (byte)0x00, 0x20, 4);

        var flashPath = Path.Combine(work, "firmware.hex");
        IntelHexFile.FromBytes(0, flashData).Save(flashPath);
        var eepromPath = Path.Combine(work, "eeprom.hex");
        IntelHexFile.FromBytes(0, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray()).Save(eepromPath);

        state.FlashFile = flashPath;
        state.EepromFile = eepromPath;
        await WaitAsync();

        await CommandWait.ExecuteAsync(viewModel.Target.TestConnectionCommand, state);
        await CommandWait.ExecuteAsync(viewModel.Fuses.ReadFusesCommand, state);

        var unoPreset = viewModel.Fuses.Presets.FirstOrDefault(p => p.Name.StartsWith("Arduino Uno", StringComparison.Ordinal));
        if (unoPreset is not null)
        {
            viewModel.Fuses.SelectedPreset = unoPreset;
            viewModel.Fuses.ApplyPresetCommand.Execute(null);
        }

        var fullLock = viewModel.Fuses.LockPresets.FirstOrDefault(p => p.Level == LockProtectionLevel.ReadProtected);
        if (fullLock is not null)
            viewModel.Fuses.ApplyLockPresetCommand.Execute(fullLock);

        state.SerialEnabled = true;
        state.SerialAddress = "0x20";
        state.SerialLength = 4;
        state.SerialOrderIndex = 0;
        state.SerialStep = "1";
        state.SerialCount = 10;
        state.SerialStart = "1";
        state.SerialOutputDirectory = Path.Combine(work, "generated");

        // Для dryrun выполняем только запись flash: состояние между отдельными запусками AVRDUDE не сохраняется.
        state.WriteFlash = true;
        state.VerifyFlash = false;
        state.WriteEeprom = false;
        state.VerifyEeprom = false;
        state.WriteFuses = false;
        state.VerifyFuses = false;
        state.WriteLock = false;

        await WaitAsync();
        await CommandWait.ExecuteAsync(viewModel.Automation.RunCommand, state);
        await WaitAsync();
    }

    private static async Task WaitAsync()
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Task.Delay(150);
    }
}
