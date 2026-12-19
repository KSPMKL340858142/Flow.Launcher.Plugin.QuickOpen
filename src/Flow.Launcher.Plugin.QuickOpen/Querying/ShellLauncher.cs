using System.Diagnostics;
using System.IO;

namespace Flow.Launcher.Plugin.QuickOpen.Querying;

public static class ShellLauncher
{
    public static bool TryOpen(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var normalizedTarget = target.Trim().Trim('"');
        if (normalizedTarget.Length == 0)
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = normalizedTarget,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            return false;
        }
    }
}
