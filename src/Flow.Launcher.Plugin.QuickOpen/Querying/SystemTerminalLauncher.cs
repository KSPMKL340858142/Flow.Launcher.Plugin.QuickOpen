using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Microsoft.Win32;

namespace Flow.Launcher.Plugin.QuickOpen.Querying;

public enum SystemTerminalKind
{
    Cmd,
    Shell
}

internal sealed record EnvironmentEntry(string Name, string Value, bool IsExpandable);

public sealed record SystemTerminalDefinition(
    SystemTerminalKind Kind,
    string Name,
    string Target,
    string SubtitleKey,
    string Icon);

internal static class SystemTerminalLauncher
{
    internal const string CmdEntryId = "__system_cmd__";
    internal const string ShellEntryId = "__system_shell__";
    internal const string CmdEntryName = "cmd";
    internal const string ShellEntryName = "shell";
    internal const string CmdSubtitleKey = "flowlauncher_plugin_quickopen_system_terminal_cmd_subtitle";
    internal const string ShellSubtitleKey = "flowlauncher_plugin_quickopen_system_terminal_shell_subtitle";

    // CreateProcessW limits the whole environment block (key=value\0 per entry + final \0) to 32,767 characters;
    // keep a conservative margin so a block accepted here can never be rejected by the OS.
    internal const int MaxTotalEnvironmentChars = 30_000;
    internal const int MaxEnvironmentValueChars = 30_000;

    // Preferred builtin entry ids; QueryService falls back to "<id>#1", "<id>#2"... when a user entry owns one.
    internal static readonly HashSet<string> ReservedEntryIds = new(StringComparer.Ordinal) { CmdEntryId, ShellEntryId };

    private const string MachineEnvironmentSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string UserEnvironmentSubKey = "Environment";
    private const string PathVariableName = "Path";
    private const string UserProfileVariableName = "USERPROFILE";
    private const string HomeDriveVariableName = "HOMEDRIVE";
    private const string HomePathVariableName = "HOMEPATH";

    internal static SystemTerminalKind? KindForEntryId(string? entryId) => entryId switch
    {
        CmdEntryId => SystemTerminalKind.Cmd,
        ShellEntryId => SystemTerminalKind.Shell,
        _ => null
    };

    internal static string PreferredEntryId(SystemTerminalKind kind) => kind switch
    {
        SystemTerminalKind.Cmd => CmdEntryId,
        SystemTerminalKind.Shell => ShellEntryId,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    internal static string SubtitleKeyForKind(SystemTerminalKind kind) => kind switch
    {
        SystemTerminalKind.Cmd => CmdSubtitleKey,
        SystemTerminalKind.Shell => ShellSubtitleKey,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    internal static string? GetSubtitleKey(string? entryId) => entryId switch
    {
        CmdEntryId => CmdSubtitleKey,
        ShellEntryId => ShellSubtitleKey,
        _ => null
    };

    internal static string ResolveSubtitle(Entry entry, Func<string?, string?> subtitleKeyLookup, Func<string, string> translate)
    {
        var subtitleKey = subtitleKeyLookup(entry.Id);
        return subtitleKey is null ? entry.Target : translate(subtitleKey);
    }

    internal static string ResolveCmdExecutable() => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    internal static string? ResolveShellExecutable(
        Func<string, bool>? fileExists = null,
        string? programFiles = null,
        string? systemRoot = null,
        Func<Environment.SpecialFolder, string?>? getFolderPath = null)
    {
        var exists = fileExists ?? File.Exists;
        var folderResolver = getFolderPath ?? (folder => Environment.GetFolderPath(folder));
        var programFilesRoot = FirstNonBlank(
            programFiles,
            folderResolver(Environment.SpecialFolder.ProgramFiles),
            Environment.GetEnvironmentVariable("ProgramFiles"));
        var windowsRoot = FirstNonBlank(
            systemRoot,
            folderResolver(Environment.SpecialFolder.Windows),
            Environment.GetEnvironmentVariable("SystemRoot"));

        if (programFilesRoot is not null)
        {
            var pwsh7 = Path.Combine(programFilesRoot, "PowerShell", "7", "pwsh.exe");
            if (exists(pwsh7))
            {
                return pwsh7;
            }

            var pwshPreview = Path.Combine(programFilesRoot, "PowerShell", "7-preview", "pwsh.exe");
            if (exists(pwshPreview))
            {
                return pwshPreview;
            }
        }

        if (windowsRoot is not null)
        {
            var windowsPowerShell = Path.Combine(windowsRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            if (exists(windowsPowerShell))
            {
                return windowsPowerShell;
            }
        }

        return null;
    }

    private static string? FirstNonBlank(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    internal static string? ResolveExecutable(SystemTerminalKind kind) => kind switch
    {
        SystemTerminalKind.Cmd => ResolveCmdExecutable(),
        SystemTerminalKind.Shell => ResolveShellExecutable(),
        _ => null
    };

    internal static IReadOnlyList<SystemTerminalDefinition> GetBuiltinDefinitions() => BuildBuiltinDefinitions();

    internal static IReadOnlyList<SystemTerminalDefinition> BuildBuiltinDefinitions(
        Func<string, bool>? fileExists = null,
        string? programFiles = null,
        string? systemRoot = null)
    {
        var definitions = new List<SystemTerminalDefinition>(2)
        {
            new(
                SystemTerminalKind.Cmd,
                CmdEntryName,
                ResolveCmdExecutable(),
                CmdSubtitleKey,
                string.Empty)
        };

        var shellExecutable = ResolveShellExecutable(fileExists, programFiles, systemRoot);
        if (!string.IsNullOrWhiteSpace(shellExecutable))
        {
            definitions.Add(new SystemTerminalDefinition(
                SystemTerminalKind.Shell,
                ShellEntryName,
                shellExecutable,
                ShellSubtitleKey,
                string.Empty));
        }

        return definitions;
    }

    internal static IReadOnlyList<Entry> GetBuiltinEntries() => BuildBuiltinEntries();

    internal static IReadOnlyList<Entry> BuildBuiltinEntries(
        Func<string, bool>? fileExists = null,
        string? programFiles = null,
        string? systemRoot = null)
        => BuildBuiltinDefinitions(fileExists, programFiles, systemRoot)
            .Select(definition => CreateEntry(definition, PreferredEntryId(definition.Kind)))
            .ToList();

    internal static Entry CreateEntry(SystemTerminalDefinition definition, string entryId) => new()
    {
        Id = entryId,
        Name = definition.Name,
        Target = definition.Target,
        Aliases = [],
        Icon = definition.Icon
    };

    internal static bool TryOpen(SystemTerminalKind kind) => TryOpen(kind, static info => Process.Start(info));

    internal static bool TryOpen(
        SystemTerminalKind kind,
        Func<ProcessStartInfo, Process?> startProcess,
        Func<SystemTerminalKind, string?>? resolveExecutable = null,
        IDictionary? baseEnvironment = null,
        Func<IEnumerable<EnvironmentEntry>?>? readMachine = null,
        Func<IEnumerable<EnvironmentEntry>?>? readUser = null)
    {
        try
        {
            var executable = (resolveExecutable ?? ResolveExecutable)(kind);
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            {
                return false;
            }

            var environment = BuildFreshEnvironment(
                baseEnvironment ?? Environment.GetEnvironmentVariables(),
                () => (readMachine ?? (() => ReadRegistryEnvironment(RegistryHive.LocalMachine, RegistryView.Registry64, MachineEnvironmentSubKey)))(),
                () => (readUser ?? (() => ReadRegistryEnvironment(RegistryHive.CurrentUser, RegistryView.Registry64, UserEnvironmentSubKey)))());

            var workingDirectory = ResolveWorkingDirectory(environment);

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = string.Empty,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            };

            startInfo.Environment.Clear();
            foreach (var pair in environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }

            using var process = startProcess(startInfo);
            return process is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static string ResolveWorkingDirectory(
        IReadOnlyDictionary<string, string> environment,
        Func<string>? userProfileFallback = null)
    {
        // Start Menu shortcuts ("Start in") use %HOMEDRIVE%%HOMEPATH%.
        if (environment.TryGetValue(HomeDriveVariableName, out var homeDrive) &&
            environment.TryGetValue(HomePathVariableName, out var homePath))
        {
            var drive = homeDrive?.Trim();
            var path = homePath?.Trim();
            if (!string.IsNullOrEmpty(drive) && !string.IsNullOrEmpty(path))
            {
                var homeDirectory = drive + path;
                if (!string.IsNullOrWhiteSpace(homeDirectory))
                {
                    return homeDirectory;
                }
            }
        }

        if (environment.TryGetValue(UserProfileVariableName, out var profile) && !string.IsNullOrWhiteSpace(profile))
        {
            return profile.Trim();
        }

        var fallback = userProfileFallback is not null
            ? userProfileFallback()
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(fallback) ? string.Empty : fallback;
    }

    internal static Dictionary<string, string> BuildFreshEnvironment(
        IDictionary baseEnvironment,
        Func<IEnumerable<EnvironmentEntry>?> readMachine,
        Func<IEnumerable<EnvironmentEntry>?> readUser)
        => BuildFreshEnvironment(
            baseEnvironment,
            (readMachine() ?? Enumerable.Empty<EnvironmentEntry>()).ToList(),
            (readUser() ?? Enumerable.Empty<EnvironmentEntry>()).ToList());

    internal static Dictionary<string, string> BuildFreshEnvironment(
        IDictionary baseEnvironment,
        IEnumerable<EnvironmentEntry> machineEntries,
        IEnumerable<EnvironmentEntry> userEntries)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var expandable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var machineList = NormalizeEntries(machineEntries);
        var userList = NormalizeEntries(userEntries);

        if (baseEnvironment is not null)
        {
            foreach (DictionaryEntry item in baseEnvironment)
            {
                var name = item.Key?.ToString();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                merged[name] = item.Value?.ToString() ?? string.Empty;
                expandable.Remove(name);
            }
        }

        var machinePath = FindEntry(machineList, PathVariableName);
        var userPath = FindEntry(userList, PathVariableName);

        foreach (var entry in machineList)
        {
            if (IsPathVariable(entry.Name))
            {
                continue;
            }

            merged[entry.Name] = entry.Value;
            if (entry.IsExpandable)
            {
                expandable.Add(entry.Name);
            }
            else
            {
                expandable.Remove(entry.Name);
            }
        }

        foreach (var entry in userList)
        {
            if (IsPathVariable(entry.Name))
            {
                continue;
            }

            merged[entry.Name] = entry.Value;
            if (entry.IsExpandable)
            {
                expandable.Add(entry.Name);
            }
            else
            {
                expandable.Remove(entry.Name);
            }
        }

        // Windows builds Path by concatenating machine Path followed by user Path (not overriding).
        var hasLayerPath = machinePath is not null || userPath is not null;
        var basePath = merged.TryGetValue(PathVariableName, out var currentPath) ? currentPath : null;
        var combinedPathRaw = hasLayerPath
            ? CombinePathParts(machinePath?.Value ?? string.Empty, userPath?.Value ?? string.Empty)
            : null;
        if (hasLayerPath && !string.IsNullOrEmpty(combinedPathRaw))
        {
            merged[PathVariableName] = combinedPathRaw!;
        }

        // Expansion source is the merged environment (including shell-folder variables such as ProgramFiles from the
        // current process environment). This intentionally differs slightly from CreateEnvironmentBlock, which keeps
        // e.g. %ProgramFiles% literal in PSModulePath; do not "fix" it without revisiting that trade-off.
        var snapshot = new Dictionary<string, string>(merged, StringComparer.OrdinalIgnoreCase);

        if (hasLayerPath)
        {
            var combinedPath = CombinePathParts(
                ExpandPathVariable(machinePath, snapshot),
                ExpandPathVariable(userPath, snapshot));
            if (combinedPath.Length > 0)
            {
                merged[PathVariableName] = combinedPath;
            }
            else if (basePath is not null)
            {
                merged[PathVariableName] = basePath;
            }
            else
            {
                merged.Remove(PathVariableName);
            }
        }

        foreach (var name in expandable)
        {
            if (snapshot.TryGetValue(name, out var raw))
            {
                merged[name] = ExpandVariables(raw, snapshot);
            }
        }

        EnsureEnvironmentWithinLimits(merged);
        return merged;
    }

    internal static IReadOnlyList<EnvironmentEntry> ReadRegistryEnvironment(RegistryHive hive, RegistryView view, string subKey)
    {
        var entries = new List<EnvironmentEntry>();
        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var key = baseKey.OpenSubKey(subKey, writable: false);
        if (key is null)
        {
            return entries;
        }

        foreach (var name in key.GetValueNames())
        {
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var kind = key.GetValueKind(name);
            if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            {
                continue;
            }

            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value)
            {
                continue;
            }

            entries.Add(new EnvironmentEntry(name, value, kind == RegistryValueKind.ExpandString));
        }

        return entries;
    }

    internal static string ExpandVariables(string? value, IReadOnlyDictionary<string, string> env)
        => ExpandVariables(value, env, MaxEnvironmentValueChars);

    internal static string ExpandVariables(string? value, IReadOnlyDictionary<string, string> env, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Length > maxLength)
        {
            throw new InvalidOperationException("Expanded environment variable value exceeds the size limit.");
        }

        if (value.IndexOf('%') < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        var index = 0;
        while (index < value.Length)
        {
            var current = value[index];
            if (current != '%')
            {
                builder.Append(current);
                EnsureWithinMaxLength(builder, maxLength);
                index++;
                continue;
            }

            var end = value.IndexOf('%', index + 1);
            if (end < 0)
            {
                builder.Append(value, index, value.Length - index);
                EnsureWithinMaxLength(builder, maxLength);
                break;
            }

            var name = value.Substring(index + 1, end - index - 1);
            if (name.Length == 0)
            {
                builder.Append('%');
                EnsureWithinMaxLength(builder, maxLength);
                index++;
                continue;
            }

            if (env.TryGetValue(name, out var replacement) && replacement is not null)
            {
                builder.Append(replacement);
            }
            else
            {
                builder.Append(value, index, end - index + 1);
            }

            EnsureWithinMaxLength(builder, maxLength);
            index = end + 1;
        }

        return builder.ToString();
    }

    private static void EnsureWithinMaxLength(StringBuilder builder, int maxLength)
    {
        if (builder.Length > maxLength)
        {
            throw new InvalidOperationException("Expanded environment variable value exceeds the size limit.");
        }
    }

    private static List<EnvironmentEntry> NormalizeEntries(IEnumerable<EnvironmentEntry>? entries)
    {
        var list = new List<EnvironmentEntry>();
        if (entries is null)
        {
            return list;
        }

        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            list.Add(entry with { Value = entry.Value ?? string.Empty });
        }

        return list;
    }

    private static EnvironmentEntry? FindEntry(List<EnvironmentEntry> entries, string name)
    {
        for (var index = entries.Count - 1; index >= 0; index--)
        {
            if (entries[index].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return entries[index];
            }
        }

        return null;
    }

    private static bool IsPathVariable(string name) => name.Equals(PathVariableName, StringComparison.OrdinalIgnoreCase);

    private static string ExpandPathVariable(EnvironmentEntry? entry, IReadOnlyDictionary<string, string> snapshot)
    {
        if (entry is null || string.IsNullOrEmpty(entry.Value))
        {
            return string.Empty;
        }

        return entry.IsExpandable ? ExpandVariables(entry.Value, snapshot) : entry.Value;
    }

    private static string CombinePathParts(string machinePart, string userPart)
    {
        if (string.IsNullOrEmpty(machinePart))
        {
            return FilterPathSegments(userPart);
        }

        if (string.IsNullOrEmpty(userPart))
        {
            return FilterPathSegments(machinePart);
        }

        return FilterPathSegments(machinePart + ";" + userPart);
    }

    private static string FilterPathSegments(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(path.Length);
        foreach (var segment in path.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(segment))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(';');
            }

            builder.Append(segment);
        }

        return builder.ToString();
    }

    private static void EnsureEnvironmentWithinLimits(Dictionary<string, string> environment)
    {
        // Win32 environment block layout: "key=value\0" per entry plus one final '\0'.
        long totalChars = 1;
        foreach (var pair in environment)
        {
            if (pair.Value.Length > MaxEnvironmentValueChars)
            {
                throw new InvalidOperationException("Environment variable value exceeds the size limit.");
            }

            totalChars += pair.Key.Length + pair.Value.Length + 2;
            if (totalChars > MaxTotalEnvironmentChars)
            {
                throw new InvalidOperationException("Environment block exceeds the size limit.");
            }
        }
    }
}
