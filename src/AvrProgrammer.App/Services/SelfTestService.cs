using System.IO;
using System.Text;
using System.Text.Json;
using AvrProgrammer.App.ViewModels;
using AvrProgrammer.Core.Automation;
using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Hex;
using AvrProgrammer.Core.Models;

namespace AvrProgrammer.App.Services;

/// <summary>
/// Служебный режим --selftest: проверяет команды ViewModel на реальном avrdude.exe
/// с программатором dryrun. Реальное железо не требуется.
/// </summary>
public static class SelfTestService
{
    public static async Task<int> RunAsync(MainViewModel viewModel, string outputDirectory, IDialogService? dialogs = null)
    {
        Directory.CreateDirectory(outputDirectory);
        var work = Path.Combine(outputDirectory, "work");
        Directory.CreateDirectory(work);

        var report = new StringBuilder();
        var failures = 0;
        var state = viewModel.State;
        var scriptedDialogs = dialogs as SelfTestDialogService;

        void Check(string name, bool ok, string? details = null)
        {
            if (!ok)
                failures++;
            report.AppendLine($"[{(ok ? "PASS" : "FAIL")}] {name}");
            if (!string.IsNullOrWhiteSpace(details))
                report.AppendLine($"       {details}");
        }

        try
        {
            state.SelectedMcu = McuDatabase.Default.GetRequired("m328p");
            state.SelectedProgrammer = state.Programmers.First(p => p.Id == "dryrun");
            state.Port = string.Empty;
            state.SelectedBaud = "115200";

            // --- Частота ISP: «Авто» для Atmel-ICE = 8 мкс, выбор 125 кГц = тот же период ---
            var originalProgrammer = state.SelectedProgrammer;
            var originalBitClock = state.BitClockText;
            state.SelectedProgrammer = state.Programmers.First(p => p.Id == "atmelice_isp");
            state.BitClockText = string.Empty;
            var autoTargetOk = state.TryCreateTarget(out var iceAutoTarget, out var iceAutoError) &&
                                iceAutoTarget?.BitClockMicroseconds == 8;
            var autoOptionOk = state.SelectedBitClock.IsAuto && autoTargetOk;

            var option125 = state.BitClockOptions.FirstOrDefault(o => o.Label == "125 кГц");
            if (option125 is not null)
                state.SelectedBitClock = option125;
            var freqTargetOk = state.TryCreateTarget(out var ice125Target, out var ice125Error) &&
                               ice125Target?.BitClockMicroseconds == 8;
            var selectedFrequencyOk = option125 is not null &&
                                      ReferenceEquals(state.SelectedBitClock, option125) &&
                                      state.BitClockText == "8" && freqTargetOk;

            state.BitClockText = "1.5";
            var customOption = state.SelectedBitClock;
            var customOptionOk = customOption.IsCustom && customOption.PeriodText == "1.5";

            state.BitClockText = originalBitClock;
            state.SelectedProgrammer = originalProgrammer;
            Check("Частота ISP: «Авто» → 8 мкс, 125 кГц → 8 мкс, нестандартный период поддержан",
                autoOptionOk && selectedFrequencyOk && customOptionOk,
                $"auto={autoOptionOk}, 125={selectedFrequencyOk}, custom={customOptionOk}, " +
                $"labels={customOption.Label}/{state.BitClockOptions.Count}, autoError={iceAutoError}, 125Error={ice125Error}");

            // --- Автотаймаут: на 125 кГц flash получает запас, fuse остаётся на базовом таймауте ---
            state.SelectedProgrammer = state.Programmers.First(p => p.Id == "atmelice_isp");
            state.BitClockText = "8";
            var timeoutTargetOk = state.TryCreateTarget(out var timeoutTarget, out var timeoutError);
            var flashTimeout = timeoutTarget?.CreateInvocation([AvrdudeOperation.Read("flash", "dump.hex")]).Timeout;
            var fuseTimeout = timeoutTarget?.CreateInvocation([AvrdudeOperation.Read("lfuse", "lfuse.txt", "h")]).Timeout;
            state.BitClockText = originalBitClock;
            state.SelectedProgrammer = originalProgrammer;
            Check("Таймаут: flash на 125 кГц — 37 с, fuse — базовые 30 с",
                timeoutTargetOk && flashTimeout == TimeSpan.FromSeconds(37) && fuseTimeout == TimeSpan.FromSeconds(30),
                timeoutTargetOk
                    ? $"flash={flashTimeout?.TotalSeconds:0.#} с, fuse={fuseTimeout?.TotalSeconds:0.#} с, base={timeoutTarget?.Timeout.TotalSeconds:0.#} с"
                    : timeoutError);

            // --- Проверка связи ---
            var started = await CommandWait.ExecuteAsync(viewModel.Target.TestConnectionCommand, state);
            Check("Проверка связи (dryrun): signature совпадает",
                started && state.Status.Kind == StatusKind.Success && state.Status.Text.Contains("signature 1E 95 0F", StringComparison.Ordinal),
                $"{state.Status.Kind}: {state.Status.Text}");

            // --- Чтение fuse/lock ---
            started = await CommandWait.ExecuteAsync(viewModel.Fuses.ReadFusesCommand, state);
            Check("Чтение fuse/lock из МК (dryrun)",
                started && state.Status.Kind == StatusKind.Success && state.LowReadHex == "0x62" && state.LockReadHex == "0xFF",
                $"{state.Status.Kind}: {state.Status.Text}; lfuse={state.LowReadHex}, lock={state.LockReadHex}");

            // --- Пресеты и карточки fuse ---
            var unoPreset = viewModel.Fuses.Presets.FirstOrDefault(p => p.Name.StartsWith("Arduino Uno", StringComparison.Ordinal));
            if (unoPreset is not null)
            {
                viewModel.Fuses.SelectedPreset = unoPreset;
                viewModel.Fuses.ApplyPresetCommand.Execute(null);
                var lowCard = viewModel.Fuses.FuseCards.First(c => c.Key == "lfuse");
                var highCard = viewModel.Fuses.FuseCards.First(c => c.Key == "hfuse");
                var extCard = viewModel.Fuses.FuseCards.First(c => c.Key == "efuse");
                Check("Пресет Arduino Uno применяется к State и карточкам",
                    state.LowTargetHex == "0xFF" && state.HighTargetHex == "0xDE" && state.ExtTargetHex == "0xFD" &&
                    lowCard.TargetHex == "0xFF" && highCard.TargetHex == "0xDE" && extCard.TargetHex == "0xFD",
                    $"state: {state.LowTargetHex}/{state.HighTargetHex}/{state.ExtTargetHex}; cards: {lowCard.TargetHex}/{highCard.TargetHex}/{extCard.TargetHex}");
            }
            else
            {
                Check("Пресет Arduino Uno присутствует", false);
            }

            var lfuseCard = viewModel.Fuses.FuseCards.First(c => c.Key == "lfuse");
            lfuseCard.TargetHex = "0xE2";
            Check("Hex-поле карточки обновляет State",
                lfuseCard.TargetValue == 0xE2 && state.LowTargetHex == "0xE2",
                $"card={lfuseCard.TargetHex}, state={state.LowTargetHex}");

            lfuseCard.TargetHex = "zz";
            Check("Некорректный hex отклоняется без порчи целевого значения",
                lfuseCard.HasError && lfuseCard.TargetValue == 0xE2 && state.LowTargetHex == "0xE2",
                $"error={lfuseCard.ErrorText}, target=0x{lfuseCard.TargetValue:X2}");

            var invalidBlocked = !state.TryGetFuseTargets(out _, out var invalidError) &&
                                 invalidError.Contains("некорректное", StringComparison.Ordinal);
            lfuseCard.TargetHex = "0xE2";
            var validAgain = state.TryGetFuseTargets(out _, out _);
            Check("Некорректный hex блокирует операции с fuse до исправления", invalidBlocked && validAgain, invalidError);

            var bit7 = lfuseCard.Bits.Single(b => b.Bit == 7);
            var oldBit = bit7.IsProgrammed;
            bit7.IsProgrammed = !oldBit;
            Check("Переключатель fuse-бита меняет байт (инверсная логика)",
                lfuseCard.TargetValue == 0x62 && state.LowTargetHex == "0x62" && lfuseCard.Bits.Single(b => b.Bit == 7).RawValueText == "0",
                $"target=0x{lfuseCard.TargetValue:X2}, raw7={lfuseCard.Bits.Single(b => b.Bit == 7).RawValueText}");

            var fullLock = viewModel.Fuses.LockPresets.Single(p => p.Level == LockProtectionLevel.ReadProtected);
            viewModel.Fuses.ApplyLockPresetCommand.Execute(fullLock);
            Check("Пресет lock «Полная защита» обновляет карточку",
                viewModel.Fuses.LockCard is not null && viewModel.Fuses.LockCard.TargetHex == "0xFC" && state.LockTargetHex == "0xFC" &&
                viewModel.Fuses.LockCard.LockLevel == LockProtectionLevel.ReadProtected,
                $"target={state.LockTargetHex}, level={viewModel.Fuses.LockCard?.LockLevel}");

            var bootLock = viewModel.Fuses.BootLockPresets.FirstOrDefault(p => p.Value == 0xCF);
            if (bootLock is not null)
                viewModel.Fuses.ApplyLockPresetCommand.Execute(bootLock);
            Check("Пресет Boot lock «запрет чтения и записи»: 0xCF и частичная защита",
                bootLock is not null && state.LockTargetHex == "0xCF" &&
                viewModel.Fuses.LockCard is not null &&
                viewModel.Fuses.LockCard.TargetHex == "0xCF" &&
                viewModel.Fuses.LockCard.LockLevel == LockProtectionLevel.PartialProtected &&
                viewModel.Fuses.LockCard.LockStateText.Contains("Boot", StringComparison.Ordinal),
                $"preset={bootLock?.Hex}, target={state.LockTargetHex}, level={viewModel.Fuses.LockCard?.LockLevel}, state={viewModel.Fuses.LockCard?.LockStateText}");

            viewModel.Fuses.ResetTargetsCommand.Execute(null);
            Check("Сброс fuse/lock к значениям по умолчанию",
                state.LowTargetHex == "0x62" && state.HighTargetHex == "0xD9" && state.ExtTargetHex == "0xFF" && state.LockTargetHex == "0xFF",
                $"{state.LowTargetHex}/{state.HighTargetHex}/{state.ExtTargetHex}/{state.LockTargetHex}");

            // --- Смена микроконтроллера: карточки fuse должны перестроиться ---
            state.SelectedMcu = McuDatabase.Default.GetRequired("m8");
            await WaitForBindingsAsync();
            Check("Смена МК на ATmega8: 2 fuse-байта, значения по умолчанию",
                viewModel.Fuses.FuseCards.Count == 2 &&
                viewModel.Fuses.FuseCards.All(c => c.Key != "efuse") &&
                state.LowTargetHex == "0xE1" && state.HighTargetHex == "0xD9" &&
                viewModel.Fuses.LockCard?.TargetHex == "0xFF" &&
                viewModel.Fuses.FuseCards.First(c => c.Key == "lfuse").TargetHex == "0xE1",
                $"cards={viewModel.Fuses.FuseCards.Count}, lfuse={state.LowTargetHex}, hfuse={state.HighTargetHex}, lockCard={viewModel.Fuses.LockCard?.TargetHex}");

            state.SelectedMcu = McuDatabase.Default.GetRequired("m328pb");
            await WaitForBindingsAsync();
            var pbExtCard = viewModel.Fuses.FuseCards.FirstOrDefault(c => c.Key == "efuse");
            Check("Смена МК на ATmega328PB: 3 fuse-байта, CFD в efuse, значение 0xF7",
                viewModel.Fuses.FuseCards.Count == 3 &&
                state.SelectedMcu.Id == "m328pb" &&
                state.SelectedMcu.Signature == "1E9516" &&
                state.LowTargetHex == "0x62" && state.HighTargetHex == "0xD9" && state.ExtTargetHex == "0xF7" &&
                state.LockTargetHex == "0xFF" &&
                pbExtCard is not null && pbExtCard.TargetHex == "0xF7" &&
                pbExtCard.Bits.Any(b => b.Bit == 3 && b.Name == "CFD" && !b.IsReserved),
                $"cards={viewModel.Fuses.FuseCards.Count}, lfuse={state.LowTargetHex}, hfuse={state.HighTargetHex}, efuse={state.ExtTargetHex}, " +
                $"cfd={pbExtCard?.Bits.FirstOrDefault(b => b.Bit == 3)?.Name}");

            state.SelectedMcu = McuDatabase.Default.GetRequired("m1284p");
            await WaitForBindingsAsync();
            Check("Смена МК на ATmega1284P: 3 fuse-байта, 0x62/0x99/0xFF, 128 КБ flash",
                viewModel.Fuses.FuseCards.Count == 3 &&
                state.SelectedMcu.Id == "m1284p" &&
                state.SelectedMcu.Signature == "1E9705" &&
                state.SelectedMcu.FlashSize == 128 * 1024 &&
                state.SelectedMcu.EepromSize == 4096 &&
                state.LowTargetHex == "0x62" && state.HighTargetHex == "0x99" && state.ExtTargetHex == "0xFF" &&
                state.LockTargetHex == "0xFF" &&
                viewModel.Fuses.LockCard is not null,
                $"signature={state.SelectedMcu.Signature}, flash={state.SelectedMcu.FlashSize}, eeprom={state.SelectedMcu.EepromSize}, " +
                $"lfuse={state.LowTargetHex}, hfuse={state.HighTargetHex}, efuse={state.ExtTargetHex}");

            state.SelectedMcu = McuDatabase.Default.GetRequired("t2313a");
            await WaitForBindingsAsync();
            Check("Смена МК на ATtiny2313A: 3 fuse-байта, 0x62/0xDF/0xFF, 2 КБ flash",
                viewModel.Fuses.FuseCards.Count == 3 &&
                state.SelectedMcu.Id == "t2313a" &&
                state.SelectedMcu.Signature == "1E910A" &&
                state.SelectedMcu.FlashSize == 2 * 1024 &&
                state.SelectedMcu.EepromSize == 128 &&
                state.LowTargetHex == "0x62" && state.HighTargetHex == "0xDF" && state.ExtTargetHex == "0xFF" &&
                state.LockTargetHex == "0xFF" &&
                viewModel.Fuses.LockCard is not null &&
                viewModel.Fuses.LockPresets.Count == 3 &&
                viewModel.Fuses.BootLockPresets.Count == 0,
                $"signature={state.SelectedMcu.Signature}, flash={state.SelectedMcu.FlashSize}, eeprom={state.SelectedMcu.EepromSize}, " +
                $"lfuse={state.LowTargetHex}, hfuse={state.HighTargetHex}, efuse={state.ExtTargetHex}");

            state.SelectedMcu = McuDatabase.Default.GetRequired("t4313");
            await WaitForBindingsAsync();
            Check("Смена МК на ATtiny4313: 3 fuse-байта, 0x62/0xDF/0xFF, 4 КБ flash",
                viewModel.Fuses.FuseCards.Count == 3 &&
                state.SelectedMcu.Id == "t4313" &&
                state.SelectedMcu.Signature == "1E920D" &&
                state.SelectedMcu.FlashSize == 4 * 1024 &&
                state.SelectedMcu.EepromSize == 256 &&
                state.LowTargetHex == "0x62" && state.HighTargetHex == "0xDF" && state.ExtTargetHex == "0xFF" &&
                state.LockTargetHex == "0xFF" &&
                viewModel.Fuses.LockCard is not null &&
                viewModel.Fuses.LockPresets.Count == 3 &&
                viewModel.Fuses.BootLockPresets.Count == 0,
                $"signature={state.SelectedMcu.Signature}, flash={state.SelectedMcu.FlashSize}, eeprom={state.SelectedMcu.EepromSize}, " +
                $"lfuse={state.LowTargetHex}, hfuse={state.HighTargetHex}, efuse={state.ExtTargetHex}");

            state.SelectedMcu = McuDatabase.Default.GetRequired("m328p");
            await WaitForBindingsAsync();
            Check("Возврат к ATmega328P: 3 fuse-байта, значения по умолчанию",
                viewModel.Fuses.FuseCards.Count == 3 &&
                state.LowTargetHex == "0x62" && state.HighTargetHex == "0xD9" && state.ExtTargetHex == "0xFF" &&
                viewModel.Fuses.FuseCards.First(c => c.Key == "efuse").TargetHex == "0xFF",
                $"cards={viewModel.Fuses.FuseCards.Count}, lfuse={state.LowTargetHex}, hfuse={state.HighTargetHex}, efuse={state.ExtTargetHex}");

            var displayCards = viewModel.Fuses.DisplayCards;
            Check("Карточки fuse и lock выстроены подряд: Extended fuse → Lock bits",
                displayCards.Count == 4 &&
                displayCards[2].Key == "efuse" &&
                ReferenceEquals(displayCards[3], viewModel.Fuses.LockCard),
                string.Join(", ", displayCards.Select(c => c.Key)));

            // --- Файл прошивки и валидация HEX ---
            var flashData = Enumerable.Repeat((byte)0x11, 0x100).ToArray();
            flashData[0x10] = 0xFF;
            Array.Fill(flashData, (byte)0x00, 0x20, 4);
            var baseFlash = IntelHexFile.FromBytes(0, flashData);
            var flashPath = Path.Combine(work, "firmware.hex");
            baseFlash.Save(flashPath);

            var eepromPath = Path.Combine(work, "eeprom.hex");
            IntelHexFile.FromBytes(0, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray()).Save(eepromPath);
            state.EepromFile = eepromPath;

            var invalidPath = Path.Combine(work, "broken.hex");
            File.WriteAllText(invalidPath, "not an intel hex");
            state.FlashFile = invalidPath;
            var invalidDetected = viewModel.Flash.FlashFileKind == FileInfoKind.Error;
            state.FlashFile = flashPath;
            var validDetected = viewModel.Flash.FlashFileKind == FileInfoKind.Valid;
            Check("FlashView валидирует HEX и показывает ошибки", invalidDetected && validDetected,
                $"invalid={viewModel.Flash.FlashFileSummary}");

            // --- Автоматизация с серийными номерами ---
            state.SerialEnabled = true;
            state.SerialAddress = "0x20";
            state.SerialLength = 4;
            state.SerialOrderIndex = 0;
            state.SerialStep = "2";
            state.SerialCount = 3;
            state.SerialStart = "5";
            state.SerialOutputDirectory = Path.Combine(work, "generated");

            state.WriteFlash = true;
            state.VerifyFlash = false;
            state.WriteEeprom = false;
            state.VerifyEeprom = false;
            state.WriteFuses = false;
            state.VerifyFuses = false;
            state.WriteLock = false;

            await WaitForBindingsAsync();

            Check("Старт партии: текущий номер 5, выполнено 0",
                viewModel.Automation.CurrentSerialValue == 5 && viewModel.Automation.DevicesDoneInBatch == 0,
                $"serial={viewModel.Automation.CurrentSerialValue}, done={viewModel.Automation.DevicesDoneInBatch}");

            var expectedSerials = new ulong[] { 5, 7, 9 };
            for (var i = 0; i < expectedSerials.Length; i++)
            {
                var serial = expectedSerials[i];
                started = await CommandWait.ExecuteAsync(viewModel.Automation.RunCommand, state);
                var expectedFile = Path.Combine(state.SerialOutputDirectory, $"firmware_sn_{serial:X8}.hex");
                var stepOk = viewModel.Automation.Steps.Count == 1 && viewModel.Automation.Steps[0].State == AutomationStepState.Succeeded;
                var fileExists = File.Exists(expectedFile);
                byte[] serialBytes = fileExists ? IntelHexFile.Load(expectedFile).GetBytes(0x20, 4) : [];
                Check($"Автоматизация #{i + 1}: запись flash, серийник {serial:X8}",
                    started && state.Status.Kind == StatusKind.Success && stepOk && fileExists &&
                    serialBytes.SequenceEqual(new byte[] { (byte)serial, 0, 0, 0 }) &&
                    viewModel.Automation.CurrentSerialValue == serial + 2 &&
                    viewModel.Automation.DevicesDoneInBatch == i + 1,
                    $"{state.Status.Kind}: {state.Status.Text}; steps={string.Join(',', viewModel.Automation.Steps.Select(s => $"{s.Title}:{s.State}"))}; bytes={SerialNumberBytes(serialBytes)}; next={viewModel.Automation.CurrentSerialValue}");
            }

            Check("Партия завершена, следующий запуск начнёт новую",
                state.Status.Kind == StatusKind.Success &&
                viewModel.Automation.SerialProgressText.Contains("Партия завершена", StringComparison.Ordinal),
                viewModel.Automation.SerialProgressText);

            Check("Журнал и последние события обновляются",
                viewModel.Logs.Log.TotalEntries > 10 &&
                viewModel.Logs.CopyCommand.CanExecute(null) &&
                viewModel.Logs.SaveCommand.CanExecute(null) &&
                viewModel.Dashboard.HasRecentLog &&
                viewModel.Dashboard.RecentLogText.Contains("Автоматизация завершена успешно", StringComparison.Ordinal),
                $"entries={viewModel.Logs.Log.TotalEntries}, recent={viewModel.Dashboard.RecentLogText.Replace(Environment.NewLine, " | ")}");

            Check("Исходный HEX не изменён", File.ReadAllBytes(flashPath).Length > 0 && baseFlash.GetBytes(0x20, 4).All(b => b == 0),
                $"base bytes: {SerialNumberBytes(baseFlash.GetBytes(0x20, 4))}");

            // --- Профиль автоматизации: сохранение и загрузка ---
            var profileDirectory = Path.Combine(work, "profiles");
            Directory.CreateDirectory(profileDirectory);
            var profilePath = Path.Combine(profileDirectory, "job.json");

            var uno = viewModel.Fuses.Presets.FirstOrDefault(p => p.Name.StartsWith("Arduino Uno", StringComparison.Ordinal));
            if (uno is not null)
            {
                viewModel.Fuses.SelectedPreset = uno;
                viewModel.Fuses.ApplyPresetCommand.Execute(null);
            }
            else
            {
                Check("Пресет Arduino Uno присутствует для профиля", false);
            }

            var fullProtection = viewModel.Fuses.LockPresets.First(p => p.Level == LockProtectionLevel.ReadProtected);
            viewModel.Fuses.ApplyLockPresetCommand.Execute(fullProtection);
            state.WriteFlash = true;
            state.VerifyFlash = true;
            state.WriteEeprom = true;
            state.VerifyEeprom = false;
            state.WriteFuses = true;
            state.VerifyFuses = true;
            state.WriteLock = true;

            var savedProfile = false;
            if (scriptedDialogs is not null)
            {
                scriptedDialogs.SaveFilePaths.Enqueue(profilePath);
                viewModel.Automation.SaveProfileCommand.Execute(null);
                savedProfile = File.Exists(profilePath) && state.Status.Kind == StatusKind.Success;
            }
            else
            {
                savedProfile = viewModel.Automation.SaveProfile(profilePath);
            }

            Check("Сохранение профиля автоматизации в JSON (команда + диалог)",
                savedProfile && File.Exists(profilePath) && state.Status.Kind == StatusKind.Success &&
                viewModel.Automation.ProfileDisplayText.Contains("job.json", StringComparison.Ordinal),
                $"{state.Status.Kind}: {state.Status.Text}");

            var savedJson = File.ReadAllText(profilePath);
            using (var profileDocument = JsonDocument.Parse(savedJson))
            {
                var root = profileDocument.RootElement;
                Check("Профиль содержит схему, версию, операции и серийные номера",
                    root.GetProperty("schema").GetString() == AutomationProfileFormat.Schema &&
                    root.GetProperty("version").GetInt32() == AutomationProfileFormat.Version &&
                    root.GetProperty("operations").GetProperty("writeLock").GetBoolean() &&
                    root.GetProperty("operations").GetProperty("verifyFlash").GetBoolean() &&
                    root.GetProperty("serial").GetProperty("enabled").GetBoolean() &&
                    root.GetProperty("serial").GetProperty("length").GetInt32() == 4 &&
                    root.GetProperty("serial").GetProperty("order").GetString() == "LittleEndian",
                    savedJson.Length > 400 ? "JSON содержит ожидаемые поля" : savedJson);
                Check("Пути к HEX и папке сохраняются относительно профиля",
                    root.GetProperty("flashFile").GetString() == Path.GetRelativePath(profileDirectory, flashPath) &&
                    root.GetProperty("eepromFile").GetString() == Path.GetRelativePath(profileDirectory, state.EepromFile) &&
                    root.GetProperty("serial").GetProperty("outputDirectory").GetString() ==
                    Path.GetRelativePath(profileDirectory, state.SerialOutputDirectory),
                    $"flash={root.GetProperty("flashFile").GetString()}, eeprom={root.GetProperty("eepromFile").GetString()}, out={root.GetProperty("serial").GetProperty("outputDirectory").GetString()}");
            }

            // Меняем состояние, чтобы убедиться, что загрузка действительно восстанавливает профиль.
            var expectedEepromPath = state.EepromFile;
            var expectedOutputDirectory = state.SerialOutputDirectory;
            state.SelectedMcu = McuDatabase.Default.GetRequired("m8");
            state.FlashFile = string.Empty;
            state.EepromFile = string.Empty;
            state.SerialEnabled = false;
            state.SerialAddress = "0x40";
            state.SerialLength = 2;
            state.SerialStart = "99";
            state.SerialStep = "1";
            state.SerialCount = 1;
            state.WriteFlash = false;
            state.VerifyFlash = false;
            state.WriteEeprom = false;
            state.VerifyEeprom = false;
            state.WriteFuses = false;
            state.VerifyFuses = false;
            state.WriteLock = false;
            await WaitForBindingsAsync();

            var loadedProfile = false;
            if (scriptedDialogs is not null)
            {
                scriptedDialogs.ConfirmResult = false;
                scriptedDialogs.OpenFilePaths.Enqueue(profilePath);
                viewModel.Automation.LoadProfileCommand.Execute(null);
                var cancelKeptState = state.SelectedMcu.Id == "m8" && state.FlashFile.Length == 0 &&
                                      viewModel.Automation.CurrentSerialValue == 99;
                Check("Отмена подтверждения не загружает профиль",
                    cancelKeptState,
                    $"mcu={state.SelectedMcu.Id}, flash='{state.FlashFile}', serial={viewModel.Automation.CurrentSerialValue}");

                scriptedDialogs.ConfirmResult = true;
                scriptedDialogs.OpenFilePaths.Enqueue(profilePath);
                viewModel.Automation.LoadProfileCommand.Execute(null);
                loadedProfile = state.SelectedMcu.Id == "m328p" && state.Status.Kind == StatusKind.Success &&
                                state.FlashFile == flashPath;
            }
            else
            {
                loadedProfile = viewModel.Automation.LoadProfile(profilePath);
            }

            Check("Загрузка профиля восстанавливает цель, файлы, fuse/lock и операции",
                loadedProfile && state.Status.Kind == StatusKind.Success &&
                state.SelectedMcu.Id == "m328p" &&
                state.SelectedProgrammer.Id == "dryrun" &&
                state.FlashFile == flashPath &&
                state.EepromFile == expectedEepromPath &&
                state.LowTargetHex == "0xFF" && state.HighTargetHex == "0xDE" && state.ExtTargetHex == "0xFD" &&
                state.LockTargetHex == "0xFC" &&
                viewModel.Fuses.FuseCards.First(c => c.Key == "lfuse").TargetHex == "0xFF" &&
                viewModel.Fuses.LockCard?.TargetHex == "0xFC" &&
                state.WriteFlash && state.VerifyFlash && state.WriteEeprom && !state.VerifyEeprom &&
                state.WriteFuses && state.VerifyFuses && state.WriteLock,
                $"{state.Status.Kind}: {state.Status.Text}; mcu={state.SelectedMcu.Id}, flash={state.FlashFile}, fuses={state.LowTargetHex}/{state.HighTargetHex}/{state.ExtTargetHex}/{state.LockTargetHex}");

            Check("Загрузка профиля восстанавливает серийные номера и сбрасывает прогресс партии",
                state.SerialEnabled && state.SerialAddress == "0x20" && state.SerialLength == 4 &&
                state.SerialOrderIndex == 0 && state.SerialStart == "5" && state.SerialStep == "2" && state.SerialCount == 3 &&
                state.SerialOutputDirectory == expectedOutputDirectory &&
                viewModel.Automation.CurrentSerialValue == 5 && viewModel.Automation.DevicesDoneInBatch == 0 &&
                viewModel.Automation.Steps.Count == 0,
                $"serial={viewModel.Automation.CurrentSerialValue}, done={viewModel.Automation.DevicesDoneInBatch}, steps={viewModel.Automation.Steps.Count}, out={state.SerialOutputDirectory}");

            Check("После загрузки профиля выбран соответствующий пресет fuse",
                viewModel.Fuses.SelectedPreset?.Name.StartsWith("Arduino Uno", StringComparison.Ordinal) == true,
                viewModel.Fuses.SelectedPreset?.Name ?? "<нет>");

            var badProfilePath = Path.Combine(profileDirectory, "broken.json");
            File.WriteAllText(badProfilePath, "{\"schema\":\"avrprogrammer.automation\",\"version\":1}");
            var flashBeforeBadProfile = state.FlashFile;
            var mcuBeforeBadProfile = state.SelectedMcu.Id;
            var loadedBroken = viewModel.Automation.LoadProfile(badProfilePath);
            Check("Некорректный профиль отклоняется без изменения состояния",
                !loadedBroken && state.Status.Kind == StatusKind.Error &&
                state.FlashFile == flashBeforeBadProfile && state.SelectedMcu.Id == mcuBeforeBadProfile,
                $"{state.Status.Kind}: {state.Status.Text}");

            // Возвращаем простой набор операций для проверки обработки ошибки verify.
            state.WriteFlash = true;
            state.VerifyFlash = true;
            state.WriteEeprom = false;
            state.VerifyEeprom = false;
            state.WriteFuses = false;
            state.VerifyFuses = false;
            state.WriteLock = false;

            // --- Ошибка проверки: серийный номер не должен увеличиваться ---
            state.VerifyFlash = true;
            var serialBeforeFailure = viewModel.Automation.CurrentSerialValue;
            started = await CommandWait.ExecuteAsync(viewModel.Automation.RunCommand, state);
            var failedStep = viewModel.Automation.Steps.FirstOrDefault(s => s.State == AutomationStepState.Failed);
            Check("Ошибка verify останавливает цикл и не увеличивает серийный номер",
                started && state.Status.Kind == StatusKind.Error && failedStep is not null &&
                viewModel.Automation.CurrentSerialValue == serialBeforeFailure &&
                state.SessionFailures == 1,
                $"{state.Status.Kind}: {state.Status.Text}; serial before={serialBeforeFailure}, after={viewModel.Automation.CurrentSerialValue}; steps={string.Join(',', viewModel.Automation.Steps.Select(s => $"{s.Title}:{s.State}"))}");

            // --- Ошибка валидации до запуска AVRDUDE ---
            state.VerifyFlash = false;
            var goodFlashPath = state.FlashFile;
            state.FlashFile = Path.Combine(work, "missing.hex");
            started = await CommandWait.ExecuteAsync(viewModel.Automation.RunCommand, state);
            Check("Отсутствующий HEX отклоняется до запуска AVRDUDE",
                started && state.Status.Kind == StatusKind.Error && state.Status.Text.Contains("не найден", StringComparison.OrdinalIgnoreCase),
                $"{state.Status.Kind}: {state.Status.Text}");
            state.FlashFile = goodFlashPath;

            // --- Настройки ---
            viewModel.Settings.CheckCommand.Execute(null);
            Check("Настройки: AVRDUDE и конфигурация найдены",
                viewModel.Settings.EngineStatusOk,
                viewModel.Settings.EngineStatusText);

            Check("Счётчики сессии", state.SessionDevicesProgrammed == 3 && state.SessionFailures == 1,
                $"programmed={state.SessionDevicesProgrammed}, failures={state.SessionFailures}");

            viewModel.Logs.Log.Clear();
            Check("Очистка журнала",
                viewModel.Logs.Log.TotalEntries == 0 &&
                viewModel.Logs.Log.LogText.Length == 0 &&
                !viewModel.Logs.CopyCommand.CanExecute(null),
                $"entries={viewModel.Logs.Log.TotalEntries}");

            state.Status.Set(StatusKind.Info, "Проверка индикатора прогресса");
            state.Status.SetProgress(42, isEstimated: true);
            var progressText = state.Status.ProgressText;
            var progressOk = state.Status.ProgressVisible &&
                             Math.Abs(state.Status.ProgressValue - 42) < 0.01 &&
                             state.Status.ProgressIsEstimated &&
                             progressText.Contains("оценка", StringComparison.Ordinal);
            state.Status.ClearProgress();
            Check("Индикатор прогресса: 42%, признак оценки и сброс",
                progressOk && !state.Status.ProgressVisible,
                $"text={progressText}, visibleAfter={state.Status.ProgressVisible}");
            state.Status.Clear();
        }
        catch (Exception ex)
        {
            failures++;
            report.AppendLine("[FAIL] Непредвиденное исключение self-test");
            report.AppendLine(ex.ToString());
        }
        finally
        {
            report.Insert(0, $"AVRLAB Programmer self-test: {(failures == 0 ? "PASS" : "FAIL")} (failures={failures}){Environment.NewLine}" +
                             $"AVRDUDE: {AvrdudeLocator.GetVersion(viewModel.State.AvrdudePath) ?? "unknown"}{Environment.NewLine}" +
                             $"Date: {DateTime.Now:O}{Environment.NewLine}{Environment.NewLine}");
            File.WriteAllText(Path.Combine(outputDirectory, "selftest-report.txt"), report.ToString(), new UTF8Encoding(false));
        }

        return failures == 0 ? 0 : 1;
    }

    private static string SerialNumberBytes(byte[] bytes) => string.Join(' ', bytes.Select(b => b.ToString("X2")));

    private static async Task WaitForBindingsAsync()
    {
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => { },
            System.Windows.Threading.DispatcherPriority.ContextIdle);
        await Task.Delay(150);
    }

}


