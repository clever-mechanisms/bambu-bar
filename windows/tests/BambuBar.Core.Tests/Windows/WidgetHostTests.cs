using System.ComponentModel;
using System.Diagnostics;
using BambuBar.Widgets;

namespace BambuBar.Core.Tests.Windows;

public class WidgetHostTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExitedHelperRestartsOnlyWhileWantedAndLaunchFailureIsContained(bool quit)
    {
        var root = Directory.CreateTempSubdirectory("BambuWidgetTest-").FullName;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warning = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(root, "Rainmeter"));
        File.WriteAllText(Path.Combine(root, "Rainmeter", "Rainmeter.exe"), "");
        using var host = new WidgetHost(root, root)
        {
            StartProcess = _ =>
            {
                if (Interlocked.Increment(ref attempts) > 1) throw new Win32Exception("test: helper is blocked");
                var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "whoami.exe"))
                    { UseShellExecute = false, CreateNoWindow = true });
                started.SetResult();
                return process;
            },
            Warn = message => warning.TrySetResult(message),
        };
        try
        {
            host.Add(WidgetHost.Size.Small, null, 0, 0);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (quit)
            {
                host.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                Assert.Equal(1, Volatile.Read(ref attempts));
            }
            else
            {
                Assert.Contains("helper is blocked", await warning.Task.WaitAsync(TimeSpan.FromSeconds(8), token));
                Assert.Equal(2, Volatile.Read(ref attempts));
            }
        }
        finally
        {
            host.Dispose();
            Directory.Delete(root, true);
        }
    }
}
