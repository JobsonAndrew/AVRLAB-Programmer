namespace AvrProgrammer.Core.Models;

/// <summary>
/// Проверенные вручную профили популярных AVR. Значения fuse-байтов по умолчанию
/// взяты из avrdude.conf 8.3, расшифровка битов — из avrintel.c (ATDF Microchip).
/// </summary>
public static class BuiltInMcuProfiles
{
    // Lazy: статические таблицы битов объявлены ниже и должны быть инициализированы раньше профилей.
    private static readonly Lazy<IReadOnlyList<McuProfile>> AllLazy = new(CreateAll);

    public static IReadOnlyList<McuProfile> All => AllLazy.Value;

    private static IReadOnlyList<McuProfile> CreateAll() =>
    [
        CreateAtmega328P(),
        CreateAtmega328PB(),
        CreateAtmega2560(),
        CreateAtmega1284P(),
        CreateAtmega32U4(),
        CreateAtmega8(),
        CreateAtmega16(),
        CreateAtmega32(),
        CreateAttiny85(),
        CreateAttiny84(),
        CreateAttiny2313A(),
        CreateAttiny4313(),
        CreateAttiny13A()
    ];

    // ----------------------------------------------------------------- helpers

    private static FuseBitProfile B(int bit, string name, string description) =>
        new(bit, name, description);

    private static FuseBitProfile Reserved(int bit) =>
        new(bit, "—", "Зарезервированный бит. Должен оставаться равным 1.", IsReserved: true);

    private static IEnumerable<FuseBitProfile> Field(int highBit, int lowBit, string prefix, string description)
    {
        for (var bit = highBit; bit >= lowBit; bit--)
            yield return new FuseBitProfile(bit, $"{prefix}{bit}", description);
    }

    private static IReadOnlyList<FuseBitProfile> CompleteBits(IEnumerable<FuseBitProfile> bits)
    {
        var map = new Dictionary<int, FuseBitProfile>();
        foreach (var bit in bits)
        {
            if (bit.Bit is < 0 or > 7)
                throw new ArgumentOutOfRangeException(nameof(bits), $"Недопустимый номер бита: {bit.Bit}");
            if (!map.TryAdd(bit.Bit, bit))
                throw new ArgumentException($"Бит {bit.Bit} описан дважды.", nameof(bits));
        }

        for (var bit = 0; bit < 8; bit++)
            map.TryAdd(bit, Reserved(bit));

        return map.Values.OrderByDescending(b => b.Bit).ToArray();
    }

    private static FuseByteProfile Fuse(
        string key, string title, string description, byte defaultValue, IReadOnlyList<FuseBitProfile> bits) =>
        new()
        {
            Key = key,
            Title = title,
            Description = description,
            DefaultValue = defaultValue,
            Bits = CompleteBits(bits)
        };

    private static FusePreset Preset(string name, string description, params (string Key, byte Value)[] values) =>
        new()
        {
            Name = name,
            Description = description,
            Values = values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase)
        };

    private static LockProfile Lock(
        IReadOnlyList<FuseBitProfile> bits, string description, bool includeBootPresets = false)
    {
        var presets = new List<LockPreset>
        {
            new(
                "Защита снята", 0xFF,
                "LB2=1, LB1=1. Программирование, чтение и изменение fuse-битов разрешены.",
                LockProtectionLevel.Unlocked),
            new(
                "Запрет записи", 0xFE,
                "LB2=1, LB1=0. Чтение разрешено, дальнейшая запись flash/EEPROM и изменение fuse/lock запрещены.",
                LockProtectionLevel.WriteProtected),
            new(
                "Полная защита", 0xFC,
                "LB2=0, LB1=0. Чтение и запись памяти запрещены. Снять защиту можно только стиранием чипа.",
                LockProtectionLevel.ReadProtected)
        };

        if (includeBootPresets)
            presets.AddRange(CreateBootLockPresets());

        return new LockProfile
        {
            Key = AvrMemory.Lock,
            Title = "Lock bits",
            Description = description,
            DefaultValue = 0xFF,
            Bits = CompleteBits(bits),
            Presets = presets
        };
    }

    private static IEnumerable<LockPreset> CreateBootLockPresets() =>
    [
        new(
            "Boot: запрет записи", 0xEF,
            "BLB1 mode 2 (BLB12=1, BLB11=0): SPM не может записывать загрузочный сектор; чтение загрузочного сектора из приложения разрешено.",
            LockProtectionLevel.PartialProtected),
        new(
            "Boot: запрет чтения и записи", 0xCF,
            "BLB1 mode 3 (BLB12=0, BLB11=0): SPM не может записывать загрузочный сектор; LPM из приложения не может читать загрузочный сектор.",
            LockProtectionLevel.PartialProtected),
        new(
            "App: запрет записи", 0xFB,
            "BLB0 mode 2 (BLB02=1, BLB01=0): SPM не может записывать секцию приложения; чтение секции приложения из загрузчика разрешено.",
            LockProtectionLevel.PartialProtected),
        new(
            "App: запрет чтения и записи", 0xF3,
            "BLB0 mode 3 (BLB02=0, BLB01=0): SPM не может записывать секцию приложения; LPM из загрузчика не может читать секцию приложения.",
            LockProtectionLevel.PartialProtected),
        new(
            "Boot+App: запрет записи", 0xEB,
            "BLB1 и BLB0 mode 2: SPM не может записывать ни загрузочный сектор, ни секцию приложения; чтение разрешено.",
            LockProtectionLevel.PartialProtected),
        new(
            "Boot+App: запрет чтения и записи", 0xC3,
            "BLB1 и BLB0 mode 3: SPM-запись и LPM-чтение между загрузчиком и приложением запрещены для обеих секций.",
            LockProtectionLevel.PartialProtected)
    ];

    private static readonly string[] StandardLowBitTexts =
    [
        "Делитель системной частоты на 8. 0 — делитель включён, 1 — выключен.",
        "Вывод тактовой частоты на вывод CKOUT. 0 — вывод включён, 1 — выключен.",
        "Стартовое время SUT1 (совместно с SUT0 и CKSEL).",
        "Стартовое время SUT0 (совместно с SUT1 и CKSEL).",
        "Выбор источника тактирования CKSEL3.",
        "Выбор источника тактирования CKSEL2.",
        "Выбор источника тактирования CKSEL1.",
        "Выбор источника тактирования CKSEL0."
    ];

    /// <summary>Стандартный low fuse: CKDIV8, CKOUT, SUT1:0, CKSEL3:0.</summary>
    private static FuseByteProfile StandardLowFuse(byte value) => Fuse(
        AvrMemory.Low, "Low fuse",
        "Тактирование, стартовое время и делитель частоты. Бит 0 = запрограммирован, 1 = не запрограммирован.",
        value,
        [
            B(7, "CKDIV8", StandardLowBitTexts[0]),
            B(6, "CKOUT", StandardLowBitTexts[1]),
            B(5, "SUT1", StandardLowBitTexts[2]),
            B(4, "SUT0", StandardLowBitTexts[3]),
            B(3, "CKSEL3", StandardLowBitTexts[4]),
            B(2, "CKSEL2", StandardLowBitTexts[5]),
            B(1, "CKSEL1", StandardLowBitTexts[6]),
            B(0, "CKSEL0", StandardLowBitTexts[7])
        ]);

    private static readonly FuseBitProfile[] CommonHighTail =
    [
        B(5, "SPIEN", "Последовательное программирование по SPI. 0 — разрешено; при прошивке по ISP бит должен оставаться 0."),
        B(4, "WDTON", "Сторожевой таймер всегда включён. 0 — включён и не отключается программой."),
        B(3, "EESAVE", "Сохранять EEPROM при стирании чипа. 0 — EEPROM сохраняется."),
        B(2, "BOOTSZ1", "Размер загрузочного сектора BOOTSZ1 (совместно с BOOTSZ0)."),
        B(1, "BOOTSZ0", "Размер загрузочного сектора BOOTSZ0 (совместно с BOOTSZ1)."),
        B(0, "BOOTRST", "Вектор сброса указывает на загрузочный сектор. 0 — включено.")
    ];

    private static FuseByteProfile MegaHighWithRstDwen(byte value) => Fuse(
        AvrMemory.High, "High fuse",
        "Сброс, отладка, SPIEN, сторожевой таймер и загрузочный сектор.",
        value,
        [
            B(7, "RSTDISBL", "Отключение внешнего вывода RESET. 0 — RESET становится обычным портом; ISP может стать недоступен."),
            B(6, "DWEN", "Включение debugWIRE. 0 — включён; вывод RESET используется для отладки."),
            .. CommonHighTail
        ]);

    private static FuseByteProfile MegaHighWithOcdJtag(byte value) => Fuse(
        AvrMemory.High, "High fuse",
        "Отладка, JTAG, SPIEN, сторожевой таймер и загрузочный сектор.",
        value,
        [
            B(7, "OCDEN", "On-Chip Debug включён. 0 — включён."),
            B(6, "JTAGEN", "Интерфейс JTAG включён. 0 — включён."),
            .. CommonHighTail
        ]);

    private static FuseByteProfile BodLowEfuse(byte value) => Fuse(
        AvrMemory.Extended, "Extended fuse",
        "Уровень срабатывания детектора пониженного питания (BOD).",
        value,
        [
            .. Field(2, 0, "BODLEVEL", "Уровень срабатывания BOD (BODLEVEL2:0).")
        ]);

    private static FuseByteProfile BodLowExtFuseWithCfd(byte value) => Fuse(
        AvrMemory.Extended, "Extended fuse",
        "Уровень срабатывания BOD и обнаружение отказа тактирования (CFD).",
        value,
        [
            B(3, "CFD", "Clock Failure Detection (CFD). 0 — обнаружение отказа тактирования выключено, 1 — включено. " +
                        "Работает только при тактировании от низкопотребляющего кварца или внешнего источника."),
            .. Field(2, 0, "BODLEVEL", "Уровень срабатывания BOD (BODLEVEL2:0).")
        ]);

    private static LockProfile LockWithBootBits() => Lock(
        [
            B(5, "BLB12", "Boot Lock Bit 1.2. Вместе с BLB11 задаёт защиту загрузочного сектора от SPM-записи и LPM-чтения."),
            B(4, "BLB11", "Boot Lock Bit 1.1. Вместе с BLB12 задаёт защиту загрузочного сектора от SPM-записи и LPM-чтения."),
            B(3, "BLB02", "Boot Lock Bit 0.2. Вместе с BLB01 задаёт защиту секции приложения от SPM-записи и LPM-чтения загрузчиком."),
            B(2, "BLB01", "Boot Lock Bit 0.1. Вместе с BLB02 задаёт защиту секции приложения от SPM-записи и LPM-чтения загрузчиком."),
            B(1, "LB2", "Memory Lock Bit 2. Вместе с LB1 задаёт режим защиты памяти от внешнего чтения и записи."),
            B(0, "LB1", "Memory Lock Bit 1. Вместе с LB2 задаёт режим защиты памяти от внешнего чтения и записи.")
        ],
        "Защита памяти от внешнего чтения/записи (LB) и секций от SPM/LPM (BLB). 0 = запрограммирован. Неиспользуемые биты читаются как 1.",
        includeBootPresets: true);

    private static LockProfile LockBasic() => Lock(
        [
            B(1, "LB2", "Memory Lock Bit 2. Вместе с LB1 задаёт режим защиты памяти."),
            B(0, "LB1", "Memory Lock Bit 1. Вместе с LB2 задаёт режим защиты памяти.")
        ],
        "Защита памяти. 0 = запрограммирован. Неиспользуемые биты читаются как 1.");

    private static FuseByteProfile TinyHighFuse(byte value) => Fuse(
        AvrMemory.High, "High fuse",
        "Сброс, отладка, SPIEN, сторожевой таймер, EEPROM и уровень BOD.",
        value,
        [
            B(7, "RSTDISBL", "Отключение внешнего вывода RESET. 0 — RESET становится обычным портом."),
            B(6, "DWEN", "Включение debugWIRE. 0 — включён."),
            B(5, "SPIEN", "Последовательное программирование по SPI. 0 — разрешено; при прошивке по ISP бит должен оставаться 0."),
            B(4, "WDTON", "Сторожевой таймер всегда включён. 0 — включён."),
            B(3, "EESAVE", "Сохранять EEPROM при стирании чипа. 0 — EEPROM сохраняется."),
            B(2, "BODLEVEL2", "Уровень срабатывания BOD (BODLEVEL2:0)."),
            B(1, "BODLEVEL1", "Уровень срабатывания BOD (BODLEVEL2:0)."),
            B(0, "BODLEVEL0", "Уровень срабатывания BOD (BODLEVEL2:0).")
        ]);

    private static FuseByteProfile Attiny2313HighFuse(byte value) => Fuse(
        AvrMemory.High, "High fuse",
        "DebugWIRE, сохранение EEPROM, SPIEN, сторожевой таймер, уровень BOD и сброс.",
        value,
        [
            B(7, "DWEN", "Включение debugWIRE. 0 — включён."),
            B(6, "EESAVE", "Сохранять EEPROM при стирании чипа. 0 — EEPROM сохраняется."),
            B(5, "SPIEN", "Последовательное программирование по SPI. 0 — разрешено; при прошивке по ISP бит должен оставаться 0."),
            B(4, "WDTON", "Сторожевой таймер всегда включён. 0 — включён."),
            B(3, "BODLEVEL2", "Уровень срабатывания BOD (BODLEVEL2:0)."),
            B(2, "BODLEVEL1", "Уровень срабатывания BOD (BODLEVEL2:0)."),
            B(1, "BODLEVEL0", "Уровень срабатывания BOD (BODLEVEL2:0)."),
            B(0, "RSTDISBL", "Отключение внешнего вывода RESET. 0 — RESET становится обычным портом.")
        ]);

    private static FuseByteProfile SelfProgrammingEfuse() => Fuse(
        AvrMemory.Extended, "Extended fuse",
        "Разрешение самопрограммирования. Остальные биты зарезервированы.",
        0xFF,
        [
            B(0, "SELFPRGEN", "Self-Programming Enable (SPM). 0 — самопрограммирование разрешено.")
        ]);

    // ------------------------------------------------------------- MCU profiles

    private static McuProfile CreateAtmega328P() => new()
    {
        Id = "m328p",
        DisplayName = "ATmega328P",
        Family = "ATmega",
        FlashSize = 32 * 1024,
        EepromSize = 1024,
        Signature = "1E950F",
        Description = "Самый популярный AVR для Arduino Uno/Nano и любительских плат. 32 КБ flash, 1 КБ EEPROM.",
        Fuses =
        [
            StandardLowFuse(0x62),
            MegaHighWithRstDwen(0xD9),
            BodLowEfuse(0xFF)
        ],
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("Arduino Uno / Nano", "16 МГц кварц, BOD 2.7 В, optiboot 512 байт (boards.txt Arduino AVR Boards).",
                ("lfuse", 0xFF), ("hfuse", 0xDE), ("efuse", 0xFD)),
            Preset("AVRDUDE по умолчанию", "Внутренний RC 8 МГц с делителем на 8 (1 МГц), максимальный загрузочный сектор.",
                ("lfuse", 0x62), ("hfuse", 0xD9), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAtmega328PB() => new()
    {
        Id = "m328pb",
        DisplayName = "ATmega328PB",
        Family = "ATmega",
        FlashSize = 32 * 1024,
        EepromSize = 1024,
        Signature = "1E9516",
        Description = "Расширенная версия ATmega328P: 32 КБ flash, 1 КБ EEPROM, два USART, два SPI, два TWI, " +
                      "контроллер касаний и программируемый PTC. Отдельный бит CFD в extended fuse.",
        Fuses =
        [
            StandardLowFuse(0x62),
            MegaHighWithRstDwen(0xD9),
            BodLowExtFuseWithCfd(0xF7)
        ],
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("16 МГц кварц, BOD 2.7 В", "Внешний кварц 16 МГц, BOD 2.7 В, загрузчик 512 байт. " +
                "Аналог типовых настроек Arduino Uno/Nano, но CFD выключен (efuse 0xF5); проверяйте схему платы.",
                ("lfuse", 0xFF), ("hfuse", 0xDE), ("efuse", 0xF5)),
            Preset("AVRDUDE по умолчанию", "Внутренний RC 8 МГц с делителем на 8 (1 МГц), BOD выключен, CFD выключено, максимальный загрузочный сектор.",
                ("lfuse", 0x62), ("hfuse", 0xD9), ("efuse", 0xF7))
        ]
    };

    private static McuProfile CreateAtmega2560() => new()
    {
        Id = "m2560",
        DisplayName = "ATmega2560",
        Family = "ATmega",
        FlashSize = 256 * 1024,
        EepromSize = 4096,
        Signature = "1E9801",
        Description = "Флагманский классический AVR с 256 КБ flash. Основа Arduino Mega 2560 и RAMPS.",
        Fuses =
        [
            StandardLowFuse(0x62),
            MegaHighWithOcdJtag(0x99),
            BodLowEfuse(0xFF)
        ],
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("Arduino Mega 2560", "16 МГц кварц, BOD 2.7 В, загрузчик 8 КБ (boards.txt Arduino AVR Boards).",
                ("lfuse", 0xFF), ("hfuse", 0xD8), ("efuse", 0xFD)),
            Preset("AVRDUDE по умолчанию", "Внутренний RC 8 МГц с делителем на 8, JTAG включён, максимальный загрузочный сектор.",
                ("lfuse", 0x62), ("hfuse", 0x99), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAtmega1284P() => new()
    {
        Id = "m1284p",
        DisplayName = "ATmega1284P",
        Family = "ATmega",
        FlashSize = 128 * 1024,
        EepromSize = 4096,
        Signature = "1E9705",
        Description = "AVR с 128 КБ flash, 4 КБ EEPROM, 16 КБ SRAM, двумя USART и JTAG. " +
                      "44-выводный корпус; популярен в проектах MightyCore.",
        Fuses =
        [
            StandardLowFuse(0x62),
            MegaHighWithOcdJtag(0x99),
            BodLowEfuse(0xFF)
        ],
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("MightyCore 16 МГц, BOD 2.7 В", "16 МГц кварц, BOD 2.7 В, загрузочный сектор 1024 байта, " +
                "BOOTRST включён (MightyCore/boards.txt).",
                ("lfuse", 0xFF), ("hfuse", 0xDE), ("efuse", 0xFD)),
            Preset("AVRDUDE по умолчанию", "Внутренний RC 8 МГц с делителем на 8 (1 МГц), JTAG включён, " +
                "максимальный загрузочный сектор, BOD выключен.",
                ("lfuse", 0x62), ("hfuse", 0x99), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAtmega32U4() => new()
    {
        Id = "m32u4",
        DisplayName = "ATmega32U4",
        Family = "ATmega",
        FlashSize = 32 * 1024,
        EepromSize = 1024,
        Signature = "1E9587",
        Description = "AVR со встроенным USB-контроллером. Используется в Arduino Leonardo, Micro, Pro Micro.",
        Fuses =
        [
            StandardLowFuse(0x52),
            MegaHighWithOcdJtag(0x99),
            Fuse(AvrMemory.Extended, "Extended fuse", "Аппаратный загрузчик (HWB) и уровень BOD.", 0xFB,
            [
                B(3, "HWBE", "Аппаратное включение загрузчика по выводу HWB. 0 — включено."),
                .. Field(2, 0, "BODLEVEL", "Уровень срабатывания BOD (BODLEVEL2:0).")
            ])
        ],
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("Arduino Leonardo / Micro", "16 МГц кварц, BOD 2.7 В, настройки boards.txt Arduino AVR Boards.",
                ("lfuse", 0xFF), ("hfuse", 0xD8), ("efuse", 0xCB)),
            Preset("AVRDUDE по умолчанию", "Значения из avrdude.conf 8.3: внутренний RC 8 МГц, JTAG и SPIEN включены.",
                ("lfuse", 0x52), ("hfuse", 0x99), ("efuse", 0xFB))
        ]
    };

    private static FuseByteProfile LegacyLowFuse(byte value) => Fuse(
        AvrMemory.Low, "Low fuse",
        "Детектор пониженного питания, стартовое время и выбор источника тактирования.",
        value,
        [
            B(7, "BODLEVEL", "Уровень срабатывания BOD (BODLEVEL)."),
            B(6, "BODEN", "Детектор пониженного питания включён. 0 — включён."),
            B(5, "SUT1", "Стартовое время SUT1 (совместно с SUT0 и CKSEL)."),
            B(4, "SUT0", "Стартовое время SUT0 (совместно с SUT1 и CKSEL)."),
            B(3, "CKSEL3", "Выбор источника тактирования CKSEL3."),
            B(2, "CKSEL2", "Выбор источника тактирования CKSEL2."),
            B(1, "CKSEL1", "Выбор источника тактирования CKSEL1."),
            B(0, "CKSEL0", "Выбор источника тактирования CKSEL0.")
        ]);

    private static FuseByteProfile LegacyHighWithWdt(byte value) => Fuse(
        AvrMemory.High, "High fuse",
        "Сброс, сторожевой таймер, SPIEN, CKOPT, EEPROM и загрузочный сектор.",
        value,
        [
            B(7, "RSTDISBL", "Отключение внешнего вывода RESET. 0 — RESET становится обычным портом."),
            B(6, "WDTON", "Сторожевой таймер всегда включён. 0 — включён."),
            B(5, "SPIEN", "Последовательное программирование по SPI. 0 — разрешено; при прошивке по ISP бит должен оставаться 0."),
            B(4, "CKOPT", "Полный размах тактового генератора. 0 — полный размах."),
            B(3, "EESAVE", "Сохранять EEPROM при стирании чипа. 0 — EEPROM сохраняется."),
            B(2, "BOOTSZ1", "Размер загрузочного сектора BOOTSZ1."),
            B(1, "BOOTSZ0", "Размер загрузочного сектора BOOTSZ0."),
            B(0, "BOOTRST", "Вектор сброса указывает на загрузочный сектор. 0 — включено.")
        ]);

    private static FuseByteProfile LegacyHighWithJtag(byte value) => Fuse(
        AvrMemory.High, "High fuse",
        "Отладка, JTAG, SPIEN, CKOPT, EEPROM и загрузочный сектор.",
        value,
        [
            B(7, "OCDEN", "On-Chip Debug включён. 0 — включён."),
            B(6, "JTAGEN", "Интерфейс JTAG включён. 0 — включён."),
            B(5, "SPIEN", "Последовательное программирование по SPI. 0 — разрешено; при прошивке по ISP бит должен оставаться 0."),
            B(4, "CKOPT", "Полный размах тактового генератора. 0 — полный размах."),
            B(3, "EESAVE", "Сохранять EEPROM при стирании чипа. 0 — EEPROM сохраняется."),
            B(2, "BOOTSZ1", "Размер загрузочного сектора BOOTSZ1."),
            B(1, "BOOTSZ0", "Размер загрузочного сектора BOOTSZ0."),
            B(0, "BOOTRST", "Вектор сброса указывает на загрузочный сектор. 0 — включено.")
        ]);

    private static IReadOnlyList<FuseByteProfile> LegacyFuses(byte low, byte high) =>
    [
        LegacyLowFuse(low),
        LegacyHighWithJtag(high)
    ];

    private static McuProfile CreateAtmega8() => new()
    {
        Id = "m8",
        DisplayName = "ATmega8",
        Family = "ATmega",
        FlashSize = 8 * 1024,
        EepromSize = 512,
        Signature = "1E9307",
        Description = "Классический AVR с 8 КБ flash. Отличается от ATmega328P раскладкой fuse-битов.",
        Fuses =
        [
            LegacyLowFuse(0xE1),
            LegacyHighWithWdt(0xD9)
        ],
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("AVRDUDE по умолчанию", "Значения по умолчанию из avrdude.conf 8.3.", ("lfuse", 0xE1), ("hfuse", 0xD9))
        ]
    };

    private static McuProfile CreateAtmega16() => new()
    {
        Id = "m16",
        DisplayName = "ATmega16",
        Family = "ATmega",
        FlashSize = 16 * 1024,
        EepromSize = 512,
        Signature = "1E9403",
        Description = "Классический AVR с 16 КБ flash, 512 байт EEPROM и интерфейсом JTAG.",
        Fuses = LegacyFuses(0xE1, 0x99),
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("AVRDUDE по умолчанию", "Значения по умолчанию из avrdude.conf 8.3.", ("lfuse", 0xE1), ("hfuse", 0x99))
        ]
    };

    private static McuProfile CreateAtmega32() => new()
    {
        Id = "m32",
        DisplayName = "ATmega32",
        Family = "ATmega",
        FlashSize = 32 * 1024,
        EepromSize = 1024,
        Signature = "1E9502",
        Description = "Классический AVR с 32 КБ flash, 1 КБ EEPROM и интерфейсом JTAG.",
        Fuses = LegacyFuses(0xE1, 0x99),
        Lock = LockWithBootBits(),
        FusePresets =
        [
            Preset("AVRDUDE по умолчанию", "Значения по умолчанию из avrdude.conf 8.3.", ("lfuse", 0xE1), ("hfuse", 0x99))
        ]
    };

    private static McuProfile CreateAttiny85() => new()
    {
        Id = "t85",
        DisplayName = "ATtiny85",
        Family = "ATtiny",
        FlashSize = 8 * 1024,
        EepromSize = 512,
        Signature = "1E930B",
        Description = "Малый 8-выводной AVR с 8 КБ flash. Часто используется в компактных устройствах.",
        Fuses =
        [
            StandardLowFuse(0x62),
            TinyHighFuse(0xDF),
            SelfProgrammingEfuse()
        ],
        Lock = LockBasic(),
        FusePresets =
        [
            Preset("Внутренний генератор 8 МГц", "CKSEL=0010, SUT=10, делитель на 8 отключён. Значение lfuse 0xE2.",
                ("lfuse", 0xE2), ("hfuse", 0xDF), ("efuse", 0xFF)),
            Preset("AVRDUDE по умолчанию (1 МГц)", "Внутренний RC 8 МГц с делителем на 8.",
                ("lfuse", 0x62), ("hfuse", 0xDF), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAttiny84() => new()
    {
        Id = "t84",
        DisplayName = "ATtiny84",
        Family = "ATtiny",
        FlashSize = 8 * 1024,
        EepromSize = 512,
        Signature = "1E930C",
        Description = "14-выводной AVR с 8 КБ flash и 512 байт EEPROM.",
        Fuses =
        [
            StandardLowFuse(0x62),
            TinyHighFuse(0xDF),
            SelfProgrammingEfuse()
        ],
        Lock = LockBasic(),
        FusePresets =
        [
            Preset("Внутренний генератор 8 МГц", "CKSEL=0010, SUT=10, делитель на 8 отключён. Значение lfuse 0xE2.",
                ("lfuse", 0xE2), ("hfuse", 0xDF), ("efuse", 0xFF)),
            Preset("AVRDUDE по умолчанию (1 МГц)", "Внутренний RC 8 МГц с делителем на 8.",
                ("lfuse", 0x62), ("hfuse", 0xDF), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAttiny2313A() => new()
    {
        Id = "t2313a",
        DisplayName = "ATtiny2313A",
        Family = "ATtiny",
        FlashSize = 2 * 1024,
        EepromSize = 128,
        Signature = "1E910A",
        Description = "20-выводной AVR с 2 КБ flash, 128 Б EEPROM и 128 Б SRAM. UART, таймеры, " +
                      "аналоговый компаратор; обновлённая версия ATtiny2313.",
        Fuses =
        [
            StandardLowFuse(0x62),
            Attiny2313HighFuse(0xDF),
            SelfProgrammingEfuse()
        ],
        Lock = LockBasic(),
        FusePresets =
        [
            Preset("Внутренний генератор 8 МГц", "CKSEL=0010, SUT=10, делитель на 8 отключён. Значение lfuse 0xE2.",
                ("lfuse", 0xE2), ("hfuse", 0xDF), ("efuse", 0xFF)),
            Preset("AVRDUDE по умолчанию (1 МГц)", "Внутренний RC 8 МГц с делителем на 8.",
                ("lfuse", 0x62), ("hfuse", 0xDF), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAttiny4313() => new()
    {
        Id = "t4313",
        DisplayName = "ATtiny4313",
        Family = "ATtiny",
        FlashSize = 4 * 1024,
        EepromSize = 256,
        Signature = "1E920D",
        Description = "20-выводной AVR с 4 КБ flash, 256 Б EEPROM и 256 Б SRAM. Расширенная версия " +
                      "ATtiny2313A с тем же набором периферии.",
        Fuses =
        [
            StandardLowFuse(0x62),
            Attiny2313HighFuse(0xDF),
            SelfProgrammingEfuse()
        ],
        Lock = LockBasic(),
        FusePresets =
        [
            Preset("Внутренний генератор 8 МГц", "CKSEL=0010, SUT=10, делитель на 8 отключён. Значение lfuse 0xE2.",
                ("lfuse", 0xE2), ("hfuse", 0xDF), ("efuse", 0xFF)),
            Preset("AVRDUDE по умолчанию (1 МГц)", "Внутренний RC 8 МГц с делителем на 8.",
                ("lfuse", 0x62), ("hfuse", 0xDF), ("efuse", 0xFF))
        ]
    };

    private static McuProfile CreateAttiny13A() => new()
    {
        Id = "t13a",
        DisplayName = "ATtiny13A",
        Family = "ATtiny",
        FlashSize = 1024,
        EepromSize = 64,
        Signature = "1E9007",
        Description = "Минимальный 8-выводной AVR: 1 КБ flash, 64 байта EEPROM. Собственная раскладка fuse-битов.",
        Fuses =
        [
            Fuse(AvrMemory.Low, "Low fuse", "SPIEN, EESAVE, WDTON, делитель частоты и выбор тактирования.", 0x6A,
            [
                B(7, "SPIEN", "Последовательное программирование по SPI. 0 — разрешено; при прошивке по ISP бит должен оставаться 0."),
                B(6, "EESAVE", "Сохранять EEPROM при стирании чипа. 0 — EEPROM сохраняется."),
                B(5, "WDTON", "Сторожевой таймер всегда включён. 0 — включён."),
                B(4, "CKDIV8", "Делитель системной частоты на 8. 0 — делитель включён, 1 — выключен."),
                .. Field(3, 0, "SUT_CKSEL", "Источник тактирования и стартовое время (SUT_CKSEL3:0).")
            ]),
            Fuse(AvrMemory.High, "High fuse", "Самопрограммирование, debugWIRE, BOD и сброс.", 0xFF,
            [
                B(4, "SELFPRGEN", "Self-Programming Enable (SPM). 0 — самопрограммирование разрешено."),
                B(3, "DWEN", "Включение debugWIRE. 0 — включён."),
                B(2, "BODLEVEL1", "Уровень срабатывания BOD (BODLEVEL1:0)."),
                B(1, "BODLEVEL0", "Уровень срабатывания BOD (BODLEVEL1:0)."),
                B(0, "RSTDISBL", "Отключение внешнего вывода RESET. 0 — RESET становится обычным портом.")
            ])
        ],
        Lock = LockBasic(),
        FusePresets =
        [
            Preset("Внутренний генератор 9.6 МГц", "Делитель на 8 отключён (CKDIV8=1), значение lfuse 0x7A.",
                ("lfuse", 0x7A), ("hfuse", 0xFF)),
            Preset("AVRDUDE по умолчанию (1.2 МГц)", "Внутренний RC 9.6 МГц с делителем на 8.",
                ("lfuse", 0x6A), ("hfuse", 0xFF))
        ]
    };
}
