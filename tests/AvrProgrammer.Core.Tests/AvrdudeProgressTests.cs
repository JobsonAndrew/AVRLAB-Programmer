using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Hex;

namespace AvrProgrammer.Core.Tests;

public sealed class AvrdudeProgressTests
{
    [Fact]
    public void Parser_ReportsPercentAsHashesArrive()
    {
        var events = new List<AvrdudeProgress>();
        var parser = new AvrdudeProgressParser(events.Add, "Запись flash");

        parser.Feed("Writ");
        Assert.Empty(events);

        parser.Feed("ing | ");
        var first = Assert.Single(events);
        Assert.Equal("Запись flash", first.Title);
        Assert.Equal(0, first.Percent);
        Assert.False(first.IsEstimated);

        parser.Feed("#####");
        Assert.Contains(events, e => e.Percent == 10);

        parser.Feed("#####");
        Assert.Contains(events, e => e.Percent == 20);

        parser.Feed(new string('#', 40));
        Assert.Equal(100, events[^1].Percent);
        Assert.All(events, e =>
        {
            Assert.Equal("Запись flash", e.Title);
            Assert.False(e.IsEstimated);
        });
    }

    [Fact]
    public void Parser_FallsBackToHeader_AndIgnoresRegularOutput()
    {
        var events = new List<AvrdudeProgress>();
        var parser = new AvrdudeProgressParser(events.Add);

        parser.Feed("Reading 60 bytes for flash from input file test.hex\r\n");
        Assert.Empty(events);

        parser.Feed("Writing | ##");
        Assert.Equal("Writing", events[^1].Title);
        Assert.Equal(4, events[^1].Percent);
    }

    [Fact]
    public void Estimator_UsesFlashSizeAndInterfaceSpeed()
    {
        var slowRead = AvrdudeProgressEstimator.Estimate(
            new AvrdudeTarget { FlashSizeBytes = 32 * 1024, BitClockMicroseconds = 8 },
            [AvrdudeOperation.Read("flash", "dump.hex")]);
        var fastRead = AvrdudeProgressEstimator.Estimate(
            new AvrdudeTarget { FlashSizeBytes = 32 * 1024, BitClockMicroseconds = 1 },
            [AvrdudeOperation.Read("flash", "dump.hex")]);

        Assert.NotNull(slowRead);
        Assert.NotNull(fastRead);
        Assert.InRange(slowRead.Value.TotalSeconds, 9.0, 10.0);
        Assert.InRange(fastRead.Value.TotalSeconds, 1.5, 2.5);
        Assert.True(fastRead < slowRead);
    }

    [Fact]
    public void Estimator_ReturnsNullForFuseOperations()
    {
        var estimate = AvrdudeProgressEstimator.Estimate(
            new AvrdudeTarget { FlashSizeBytes = 32 * 1024, BitClockMicroseconds = 8 },
            [AvrdudeOperation.Read("lfuse", "lfuse.txt", "h")]);

        Assert.Null(estimate);
    }

    [Fact]
    public async Task Runner_SimulatesTimerProgressWhenNoRealMarksArrive()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var ping = Path.Combine(Environment.SystemDirectory, "ping.exe");
        if (!File.Exists(ping))
            return;

        var invocation = new AvrdudeInvocation
        {
            ExecutablePath = ping,
            Arguments = ["-n", "2", "127.0.0.1"],
            CommandLine = "ping -n 2 127.0.0.1",
            Timeout = TimeSpan.FromSeconds(5),
            EstimatedProgressDuration = TimeSpan.FromSeconds(1),
            ProgressTitle = "Тест прогресса"
        };

        var events = new List<AvrdudeProgress>();
        var gate = new object();
        var result = await new AvrdudeRunner().RunAsync(
            invocation,
            onProgress: progress =>
            {
                lock (gate)
                    events.Add(progress);
            });

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(events, p => p.IsEstimated && p.Percent > 0);
        Assert.Contains(events, p => p.IsEstimated && p.Percent == 100);
        Assert.All(events.Where(p => p.IsEstimated), p => Assert.Equal("Тест прогресса", p.Title));
    }

    [Fact]
    public void Invocation_AttachesProgressEstimateFromFirmwareFile()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "firmware.hex");
        IntelHexFile.FromBytes(0, new byte[4096]).Save(path);

        var target = new AvrdudeTarget
        {
            ExecutablePath = "avrdude.exe",
            FlashSizeBytes = 32 * 1024,
            BitClockMicroseconds = 8
        };

        var write = target.CreateInvocation(
            [AvrdudeOperation.Write("flash", path, "i")],
            disableAutoVerify: true,
            progressTitle: "Запись flash");
        var read = target.CreateInvocation([AvrdudeOperation.Read("flash", "dump.hex")]);

        Assert.NotNull(write.EstimatedProgressDuration);
        Assert.NotNull(read.EstimatedProgressDuration);
        Assert.Equal("Запись flash", write.ProgressTitle);
        Assert.InRange(write.EstimatedProgressDuration.Value.TotalSeconds, 1.0, 2.0);
        Assert.True(write.EstimatedProgressDuration < read.EstimatedProgressDuration);
        Assert.Null(target.CreateInvocation(
            [AvrdudeOperation.Read("lfuse", "lfuse.txt", "h")]).EstimatedProgressDuration);
    }
}
