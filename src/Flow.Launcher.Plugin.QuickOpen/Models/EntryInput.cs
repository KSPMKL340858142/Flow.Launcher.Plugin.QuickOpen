using System.IO;
using System.Text.RegularExpressions;

namespace Flow.Launcher.Plugin.QuickOpen.Models;

public static partial class EntryInput
{
    public static List<string> ParseAliases(string? text, string fallbackName)
    {
        var aliases = string.IsNullOrWhiteSpace(text)
            ? []
            : AliasSeparator().Split(text).Select(part => part.Trim()).Where(part => part.Length > 0).ToList();

        if (aliases.Count == 0 && !string.IsNullOrWhiteSpace(fallbackName))
        {
            aliases.Add(fallbackName.Trim());
        }

        return aliases;
    }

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
            Target = trimmed,
            Aliases = [name]
        };
    }

    [GeneratedRegex(@"[\s,，]+")]
    private static partial Regex AliasSeparator();
}
