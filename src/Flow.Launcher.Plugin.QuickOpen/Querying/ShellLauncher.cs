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

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
