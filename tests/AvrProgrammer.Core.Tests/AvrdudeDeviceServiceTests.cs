using AvrProgrammer.Core.Avrdude;
using AvrProgrammer.Core.Models;

namespace AvrProgrammer.Core.Tests;

public sealed class AvrdudeDeviceServiceTests
{
    [Fact]
    public async Task ReadSignature_ParsesFileBeforeTemporaryDirectoryIsDeleted()
    {
        var runner = new FileWritingRunner(new Dictionary<string, string>
        {
            ["signature"] = "0x1e,0x95,0x0f\n"
        });
        var service = new AvrdudeDeviceService(runner);

        var result = await service.ReadSignatureAsync(TestTarget());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new byte[] { 0x1E, 0x95, 0x0F }, result.Signature);
        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal(["signature:r:x:h"], InvocationAssertions.MemorySpecs(invocation).Select(RemovePath).ToArray());
        Assert.NotEmpty(runner.WrittenFiles);
        Assert.All(runner.WrittenFiles, path => Assert.False(File.Exists(path), $"Временный файл не удалён: {path}"));
    }

    [Fact]
    public async Task ReadFuses_ParsesAllFuseAndLockBytes()
    {
        var runner = new FileWritingRunner(new Dictionary<string, string>
        {
            ["lfuse"] = "0x62\n",
            ["hfuse"] = "0xd9\n",
            ["efuse"] = "0xFF\n",
            ["lock"] = "0xff\n"
        });
        var service = new AvrdudeDeviceService(runner);
        var mcu = McuDatabase.Default.GetRequired("m328p");

        var result = await service.ReadFusesAsync(TestTarget(), mcu);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(0x62, result.Values["lfuse"]);
        Assert.Equal(0xD9, result.Values["hfuse"]);
        Assert.Equal(0xFF, result.Values["efuse"]);
        Assert.Equal(0xFF, result.Values["lock"]);
        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal(["lfuse:r:x:h", "hfuse:r:x:h", "efuse:r:x:h", "lock:r:x:h"],
            InvocationAssertions.MemorySpecs(invocation).Select(RemovePath).ToArray());
        Assert.All(runner.WrittenFiles, path => Assert.False(File.Exists(path), $"Временный файл не удалён: {path}"));
    }

    [Fact]
    public async Task ReadFuses_ReportsAvrdudeFailure()
    {
        var runner = new FileWritingRunner(new Dictionary<string, string>(), failWith: "avrdude: initialization failed, rc=-1\n");
        var service = new AvrdudeDeviceService(runner);

        var result = await service.ReadFusesAsync(TestTarget(), McuDatabase.Default.GetRequired("m328p"));

        Assert.False(result.Succeeded);
        Assert.Contains("initialization failed", result.Error);
        Assert.Empty(result.Values);
    }

    [Fact]
    public async Task ReadSignature_ReportsMissingOutput()
    {
        var runner = new FileWritingRunner(new Dictionary<string, string>());
        var service = new AvrdudeDeviceService(runner);

        var result = await service.ReadSignatureAsync(TestTarget());

        Assert.False(result.Succeeded);
        Assert.Contains("AVRDUDE не вернул значение signature", result.Error);
    }

    private static AvrdudeTarget TestTarget() => new()
    {
        ExecutablePath = @"C:\fake\avrdude.exe",
        PartId = "m328p",
        Programmer = "usbasp"
    };

    private static string RemovePath(string spec)
    {
        var marker = spec.IndexOf(":r:", StringComparison.Ordinal);
        return marker < 0 ? spec : spec[..(marker + 3)] + "x" + spec[^2..];
    }

    private sealed class FileWritingRunner : IAvrdudeRunner
    {
        private readonly IReadOnlyDictionary<string, string> _values;
        private readonly string? _failWith;

        public FileWritingRunner(IReadOnlyDictionary<string, string> values, string? failWith = null)
        {
            _values = values;
            _failWith = failWith;
        }

        public List<AvrdudeInvocation> Invocations { get; } = [];
        public List<string> WrittenFiles { get; } = [];

        public Task<AvrdudeResult> RunAsync(
            AvrdudeInvocation invocation, Action<string>? onOutput = null, CancellationToken cancellationToken = default,
            Action<AvrdudeProgress>? onProgress = null)
        {
            Invocations.Add(invocation);

            if (_failWith is not null)
            {
                return Task.FromResult(new AvrdudeResult
                {
                    Succeeded = false,
                    ExitCode = 1,
                    CommandLine = invocation.CommandLine,
                    Output = _failWith,
                    Error = "AVRDUDE завершился с кодом 1."
                });
            }

            foreach (var spec in InvocationAssertions.MemorySpecs(invocation))
            {
                foreach (var pair in _values)
                {
                    var prefix = pair.Key + ":r:";
                    if (!spec.StartsWith(prefix, StringComparison.Ordinal) || !spec.EndsWith(":h", StringComparison.Ordinal))
                        continue;

                    var path = spec[prefix.Length..^2];
                    File.WriteAllText(path, pair.Value);
                    WrittenFiles.Add(path);
                }
            }

            return Task.FromResult(new AvrdudeResult
            {
                Succeeded = true,
                ExitCode = 0,
                CommandLine = invocation.CommandLine,
                Output = "avrdude: ok"
            });
        }
    }
}
