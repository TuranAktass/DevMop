using DevMop.Application.Contracts;
using DevMop.Platform.Windows;

namespace DevMop.LockProbe;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["nuget", "locals", "all", "--list"])
        {
            if (File.Exists("stall-probe"))
            {
                await File.WriteAllTextAsync("probe.pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await Task.Delay(Timeout.Infinite);
            }
            Console.WriteLine("probe arguments matched");
            return 0;
        }
        if (args is not [var directory]) return 2;
        var result = await new WindowsOperationLock(directory).AcquireAsync();
        if (!result.IsSuccess) return result.Error!.Code == ApplicationErrorCode.Conflict ? 6 : 1;
        await using var lease = result.Value!;
        return 0;
    }
}
