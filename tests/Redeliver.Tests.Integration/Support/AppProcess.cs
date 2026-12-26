using System.Diagnostics;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Runs the built app as its own process, for tests of what it does before it exits.</summary>
public static class AppProcess
{
    /// <summary>Returns the exit code and what the app wrote to its error output. Fails if it runs for 20 seconds.</summary>
    public static async Task<(int ExitCode, string Error)> RunAsync(
        string[] arguments, params (string Setting, string Value)[] settings)
    {
        var start = new ProcessStartInfo(
            "dotnet", [Path.Combine(AppContext.BaseDirectory, "Redeliver.dll"), .. arguments])
        {
            RedirectStandardError = true
        };
        foreach (var (setting, value) in settings)
        {
            start.Environment[setting] = value;
        }

        using var app = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var error = await app.StandardError.ReadToEndAsync(timeout.Token);
            await app.WaitForExitAsync(timeout.Token);
            return (app.ExitCode, error);
        }
        finally
        {
            app.Kill();
        }
    }
}
