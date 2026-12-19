using System.Text;
using AvrProgrammer.Core.Avrdude;

namespace AvrProgrammer.Core.Tests;

internal static class HexTestHelper
{
    public static string Record(byte type, ushort address, params byte[] data)
    {
        var sum = data.Length + (address >> 8) + (address & 0xFF) + type;
        var sb = new StringBuilder();
        sb.Append(':');
        sb.Append(data.Length.ToString("X2"));
        sb.Append(address.ToString("X4"));
        sb.Append(type.ToString("X2"));
        foreach (var b in data)
        {
            sb.Append(b.ToString("X2"));
            sum += b;
        }

        sb.Append(((byte)(-(sum & 0xFF))).ToString("X2"));
        return sb.ToString();
    }

    public static string DataRecord(ushort address, params byte[] data) => Record(0, address, data);

    public const string EofRecord = ":00000001FF";
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AvrProgrammerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name, string content)
    {
        var path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Временный каталог не критичен для результата теста.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class InvocationAssertions
{
    public static IReadOnlyList<string> MemorySpecs(AvrdudeInvocation invocation)
    {
        var result = new List<string>();
        for (var i = 0; i < invocation.Arguments.Count; i++)
        {
            if (invocation.Arguments[i] == "-U" && i + 1 < invocation.Arguments.Count)
                result.Add(invocation.Arguments[i + 1]);
        }

        return result;
    }

    public static string ArgumentAfter(AvrdudeInvocation invocation, string option)
    {
        var index = invocation.Arguments.ToList().IndexOf(option);
        if (index < 0 || index + 1 >= invocation.Arguments.Count)
            throw new InvalidOperationException($"В аргументах нет пары {option} <value>.");
        return invocation.Arguments[index + 1];
    }

    public static bool HasFlag(AvrdudeInvocation invocation, string flag) =>
        invocation.Arguments.Contains(flag);

    public static string QuoteForAssert(string value) => value.Replace("\\", "\\\\");
}
