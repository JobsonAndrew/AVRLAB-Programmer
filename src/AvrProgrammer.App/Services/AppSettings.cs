namespace AvrProgrammer.App.Services;

/// <summary>Состояние приложения, которое сохраняется между запусками.</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";

    public string McuId { get; set; } = "m328p";
    public string ProgrammerId { get; set; } = "usbasp";
    public string Port { get; set; } = string.Empty;
    public string Baud { get; set; } = "115200";
    public string BitClock { get; set; } = string.Empty;
    public string AvrdudePath { get; set; } = string.Empty;
    public string ConfigPath { get; set; } = string.Empty;
    public int Verbosity { get; set; }
    public int TimeoutSeconds { get; set; } = 30;

    public string FlashFile { get; set; } = string.Empty;
    public string EepromFile { get; set; } = string.Empty;

    public string LowFuseHex { get; set; } = string.Empty;
    public string HighFuseHex { get; set; } = string.Empty;
    public string ExtFuseHex { get; set; } = string.Empty;
    public string LockTargetHex { get; set; } = string.Empty;

    public bool WriteFlash { get; set; } = true;
    public bool VerifyFlash { get; set; } = true;
    public bool WriteEeprom { get; set; }
    public bool VerifyEeprom { get; set; }
    public bool WriteFuses { get; set; } = true;
    public bool VerifyFuses { get; set; } = true;
    public bool WriteLock { get; set; }

    public bool SerialEnabled { get; set; }
    public string SerialAddress { get; set; } = "0x0100";
    public int SerialLength { get; set; } = 4;
    public int SerialOrderIndex { get; set; }
    public string SerialStart { get; set; } = "1";
    public string SerialStep { get; set; } = "1";
    public int SerialCount { get; set; } = 1;
    public string SerialOutputDirectory { get; set; } = string.Empty;

    /// <summary>Следующий серийный номер незавершённой/текущей партии.</summary>
    public ulong? BatchSerialValue { get; set; }

    /// <summary>Сколько устройств уже запрограммировано в текущей партии.</summary>
    public int BatchDevicesDone { get; set; }

    public void Normalize()
    {
        Theme = string.IsNullOrWhiteSpace(Theme) ? "Dark" : Theme;
        McuId = string.IsNullOrWhiteSpace(McuId) ? "m328p" : McuId;
        ProgrammerId = string.IsNullOrWhiteSpace(ProgrammerId) ? "usbasp" : ProgrammerId;
        Port ??= string.Empty;
        Baud = string.IsNullOrWhiteSpace(Baud) ? "115200" : Baud;
        BitClock ??= string.Empty;
        AvrdudePath ??= string.Empty;
        ConfigPath ??= string.Empty;
        Verbosity = Math.Clamp(Verbosity, 0, 2);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 1, 600);
        FlashFile ??= string.Empty;
        EepromFile ??= string.Empty;
        LowFuseHex ??= string.Empty;
        HighFuseHex ??= string.Empty;
        ExtFuseHex ??= string.Empty;
        LockTargetHex ??= string.Empty;
        SerialAddress = string.IsNullOrWhiteSpace(SerialAddress) ? "0x0100" : SerialAddress;
        SerialLength = Math.Clamp(SerialLength, 1, 8);
        SerialOrderIndex = Math.Clamp(SerialOrderIndex, 0, 1);
        SerialStart = string.IsNullOrWhiteSpace(SerialStart) ? "1" : SerialStart;
        SerialStep = string.IsNullOrWhiteSpace(SerialStep) ? "1" : SerialStep;
        SerialCount = Math.Max(1, SerialCount);
        SerialOutputDirectory ??= string.Empty;
        BatchDevicesDone = Math.Max(0, BatchDevicesDone);
    }
}
