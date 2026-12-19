using System.IO;

namespace Flow.Launcher.Plugin.QuickOpen.Models;

public static class EntryInput
{
    public static Entry CreateFromPath(string path)
    {
        var trimmed = path.Trim();
        var isDirectory = Directory.Exists(trimmed);
        var name = Path.GetFileNameWithoutExtension(trimmed);
        if (isDirectory || string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileName(trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = trimmed;
        }

        return new Entry
        {
            Name = name,
            Target = trimmed
        };
    }
}
