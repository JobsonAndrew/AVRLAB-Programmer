using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.Core.Tests;

public sealed class AvrdudeCommandTests
{
    [Fact]
    public void CreateInvocation_BuildsExpectedArgumentsInOrder()
    {
        var target = new AvrdudeTarget
        {
            ExecutablePath = @"C:\tools\avrdude\avrdude.exe",
            ConfigPath = @"C:\tools\avrdude\avrdude.conf",
            PartId = "m328p",
            Programmer = "usbasp",
            Port = "COM7",
            BaudRate = 115200,
            BitClockMicroseconds = 0.5,
            Verbosity = 1,
            Timeout = TimeSpan.FromSeconds(12)
        };

        var invocation = target.CreateInvocation(
            [
                AvrdudeOperation.Write("flash", @"C:\fw\app.hex", "i"),
                new AvrdudeOperation("lfuse", AvrdudeOperationKind.Write, "0x62", "m")
            ],
            erase: true,
            disableAutoVerify: true,
            disableAutoErase: true);

        Assert.Equal(
            [
                "-C", @"C:\tools\avrdude\avrdude.conf",
                "-p", "m328p",
                "-c", "usbasp",
                "-P", "COM7",
                "-b", "115200",
                "-B", "0.5",
                "-e", "-D", "-V",
                "-v",
                "-U", @"flash:w:C:\fw\app.hex:i",
                "-U", "lfuse:w:0x62:m"
            ],
            invocation.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(12), invocation.Timeout);
        Assert.Equal(@"C:\tools\avrdude\avrdude.exe", invocation.ExecutablePath);
    }

    [Fact]
    public void CreateInvocation_UsesInvariantCultureForNumbers()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
            var target = new AvrdudeTarget
            {
                ExecutablePath = "avrdude.exe",
                BitClockMicroseconds = 1.25,
                BaudRate = 57600
            };

            var invocation = target.CreateInvocation([AvrdudeOperation.Verify("flash", "app.hex")]);

            Assert.Equal("1.25", InvocationAssertions.ArgumentAfter(invocation, "-B"));
            Assert.Equal("57600", InvocationAssertions.ArgumentAfter(invocation, "-b"));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void CreateInvocation_OmitsOptionalOptions()
    {
        var target = new AvrdudeTarget
        {
            ExecutablePath = "avrdude.exe",
            ConfigPath = null,
            PartId = "t85",
            Programmer = "usbasp",
            Port = "  ",
            BaudRate = null,
            BitClockMicroseconds = null,
            Verbosity = 0
        };

        var invocation = target.CreateInvocation([AvrdudeOperation.Verify("flash", "app.hex")], disableAutoVerify: false);

        Assert.DoesNotContain("-P", invocation.Arguments);
        Assert.DoesNotContain("-b", invocation.Arguments);
        Assert.DoesNotContain("-B", invocation.Arguments);
        Assert.DoesNotContain("-e", invocation.Arguments);
        Assert.DoesNotContain("-D", invocation.Arguments);
        Assert.DoesNotContain("-V", invocation.Arguments);
        Assert.DoesNotContain("-v", invocation.Arguments);
        Assert.DoesNotContain("-C", invocation.Arguments);
        Assert.Equal(["flash:v:app.hex:i"], InvocationAssertions.MemorySpecs(invocation));
    }

    [Fact]
    public void ResolveConfigPath_UsesConfNextToExecutable()
    {
        using var temp = new TempDirectory();
        var exe = temp.File("avrdude.exe", string.Empty);
        var conf = temp.File("avrdude.conf", "# config");
        var target = new AvrdudeTarget { ExecutablePath = exe };

        var invocation = target.CreateInvocation([AvrdudeOperation.Read("flash", "out.hex")]);

        Assert.Equal(conf, target.ResolveConfigPath());
        Assert.Equal(conf, InvocationAssertions.ArgumentAfter(invocation, "-C"));
    }

    [Fact]
    public void ResolveConfigPath_PrefersExplicitExistingPath()
    {
        using var temp = new TempDirectory();
        var explicitConf = temp.File("custom.conf", "# custom");
        var target = new AvrdudeTarget { ConfigPath = explicitConf, ExecutablePath = "avrdude.exe" };

        Assert.Equal(explicitConf, target.ResolveConfigPath());
    }

    [Fact]
    public void CreateInvocation_RejectsInvalidOperation()
    {
        var target = new AvrdudeTarget { ExecutablePath = "avrdude.exe" };

        Assert.Throws<InvalidOperationException>(() =>
            target.CreateInvocation([new AvrdudeOperation("flash", AvrdudeOperationKind.Read, "x.hex", "z")]));
        Assert.Throws<InvalidOperationException>(() =>
            target.CreateInvocation([new AvrdudeOperation("", AvrdudeOperationKind.Read, "x.hex", "i")]));
        Assert.Throws<InvalidOperationException>(() =>
            target.CreateInvocation([new AvrdudeOperation("flash", AvrdudeOperationKind.Read, "", "i")]));
    }

    [Fact]
    public void CreateInvocation_RejectsMissingTargetFields()
    {
        var noExe = new AvrdudeTarget { ExecutablePath = " " };
        var noPart = new AvrdudeTarget { ExecutablePath = "avrdude.exe", PartId = " " };
        var noProgrammer = new AvrdudeTarget { ExecutablePath = "avrdude.exe", Programmer = " " };
        var op = new[] { AvrdudeOperation.Read("flash", "x.hex") };

        Assert.Throws<InvalidOperationException>(() => noExe.CreateInvocation(op));
        Assert.Throws<InvalidOperationException>(() => noPart.CreateInvocation(op));
        Assert.Throws<InvalidOperationException>(() => noProgrammer.CreateInvocation(op));
    }

    [Fact]
    public void Verbosity_IsClampedToThree()
    {
        var target = new AvrdudeTarget { ExecutablePath = "avrdude.exe", Verbosity = 10 };

        var invocation = target.CreateInvocation([], verbosityOverride: 7);

        Assert.Equal(3, invocation.Arguments.Count(a => a == "-v"));
    }

    [Fact]
    public void CommandLineFormatter_QuotesArgumentsWithSpaces()
    {
        var formatted = CommandLineFormatter.Format(@"C:\Program Files\avrdude.exe",
            ["-C", @"C:\Program Files\avrdude.conf", "-p", "m328p"]);

        Assert.Equal("\"C:\\Program Files\\avrdude.exe\" -C \"C:\\Program Files\\avrdude.conf\" -p m328p", formatted);
    }

    [Theory]
    [InlineData("0x62", new byte[] { 0x62 })]
    [InlineData("0x62\n", new byte[] { 0x62 })]
    [InlineData("0x1E, 0x95, 0x0F\n", new byte[] { 0x1E, 0x95, 0x0F })]
    [InlineData("0x1e;0x95;0x0f", new byte[] { 0x1E, 0x95, 0x0F })]
    [InlineData("ff", new byte[] { 0xFF })]
    public void ValueParser_ParsesHexByteLists(string text, byte[] expected)
    {
        Assert.Equal(expected, AvrdudeValueParser.ParseHexByteList(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("hello")]
    [InlineData("0x1FF")]
    [InlineData("0x1E,0x95,0x0F")]
    public void ValueParser_RejectsInvalidSingleByte(string text)
    {
        Assert.Throws<FormatException>(() => AvrdudeValueParser.ParseSingleByte(text));
    }

    [Fact]
    public void Locator_FindsBundledLayoutAndFallsBackToPath()
    {
        using var temp = new TempDirectory();
        var bundled = Path.Combine(temp.Path, "tools", "avrdude", "avrdude.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(bundled)!);
        File.WriteAllText(bundled, string.Empty);

        Assert.Equal(bundled, AvrdudeLocator.FindExecutable(temp.Path, null, ""));

        using var temp2 = new TempDirectory();
        var onPathDir = Path.Combine(temp2.Path, "bin");
        Directory.CreateDirectory(onPathDir);
        var onPath = Path.Combine(onPathDir, OperatingSystem.IsWindows() ? "avrdude.exe" : "avrdude");
        File.WriteAllText(onPath, string.Empty);

        var found = AvrdudeLocator.FindExecutable(temp2.Path, null, onPathDir);
        Assert.NotNull(found);
        Assert.Equal(Path.GetFullPath(onPath), Path.GetFullPath(found!));
    }

    [Fact]
    public void Locator_FindsConfigNextToExecutableAndPreferred()
    {
        using var temp = new TempDirectory();
        var exe = temp.File("avrdude.exe", string.Empty);
        var conf = temp.File("avrdude.conf", "# conf");
        var preferred = temp.File("other.conf", "# other");

        Assert.Equal(conf, AvrdudeLocator.FindConfig(exe));
        Assert.Equal(preferred, AvrdudeLocator.FindConfig(exe, preferred));
        // Несуществующий предпочтительный путь игнорируется — берётся avrdude.conf рядом с exe.
        Assert.Equal(conf, AvrdudeLocator.FindConfig(exe, Path.Combine(temp.Path, "missing.conf")));
        Assert.Null(AvrdudeLocator.FindConfig(Path.Combine(temp.Path, "not-here", "avrdude.exe")));
    }
}
