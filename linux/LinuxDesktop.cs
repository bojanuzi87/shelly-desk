using System.ComponentModel;
using System.Diagnostics;

namespace ShellyDesk;

internal static class LinuxDesktop
{
    internal static async Task<bool> NotifyAsync(string title, string message, bool warning, CancellationToken token)
    {
        var start = new ProcessStartInfo("/usr/bin/notify-send") { UseShellExecute = false };
        foreach (var argument in new[] { "--app-name=Shelly Desk", warning ? "--urgency=critical" : "--urgency=normal", "--", title, message })
            start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException) { return false; }
    }
}
