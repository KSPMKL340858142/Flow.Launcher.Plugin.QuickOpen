using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Querying;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace QuickOpen.Tests;

public sealed class SystemTerminalTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "QuickOpenSystemTerminalTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static DefaultMatchEngine EngineFor(EntryStore store)
    {
        var engine = new DefaultMatchEngine();
        engine.LoadSettings(store.GetSettings());
        return engine;
    }

    private static string NewDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuickOpenSystemTerminalTests", Guid.NewGuid().ToString("N") + "-" + name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void BuildFreshEnvironment_merges_base_machine_user_with_user_override_for_regular_variables()
    {
        var baseEnv = new Hashtable
        {
            ["A"] = "base",
            ["B"] = "base",
            ["C"] = "base"
        };
        var machine = new[]
        {
            new EnvironmentEntry("B", "machine", false),
            new EnvironmentEntry("D", "machine", false),
            new EnvironmentEntry("e", "machine", false)
        };
        var user = new[]
        {
            new EnvironmentEntry("C", "user", false),
            new EnvironmentEntry("E", "user", false)
        };

        var env = SystemTerminalLauncher.BuildFreshEnvironment(baseEnv, machine, user);

        Assert.Equal("base", env["A"]);
        Assert.Equal("machine", env["B"]);
        Assert.Equal("user", env["C"]);
        Assert.Equal("machine", env["D"]);
        Assert.Equal("user", env["E"]);
        Assert.Single(env.Keys, key => key.Equals("E", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildFreshEnvironment_concatenates_machine_and_user_path_with_semicolon()
    {
        var machinePath = string.Join(";", Enumerable.Range(0, 20).Select(i => $@"C:\machine\dir{i}"));
        var userPath = string.Join(";", Enumerable.Range(0, 16).Select(i => $@"C:\user\dir{i}"));

        var env = SystemTerminalLauncher.BuildFreshEnvironment(
            new Hashtable { ["Path"] = @"C:\base\path" },
            [new EnvironmentEntry("Path", machinePath, true), new EnvironmentEntry("MachineOnly", "machine", false)],
            [new EnvironmentEntry("PATH", userPath, true), new EnvironmentEntry("UserOnly", "user", false)]);

        var combined = env["Path"];
        Assert.Equal(machinePath + ";" + userPath, combined);
        Assert.Equal(36, combined.Split(';').Length);
        Assert.Equal(20, combined.Split(';').Take(20).Count(segment => segment.StartsWith(@"C:\machine\", StringComparison.Ordinal)));
        Assert.Equal(16, combined.Split(';').Skip(20).Count(segment => segment.StartsWith(@"C:\user\", StringComparison.Ordinal)));
        Assert.Single(env.Keys, key => key.Equals("Path", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("machine", env["MachineOnly"]);
        Assert.Equal("user", env["UserOnly"]);
    }

    [Fact]
    public void BuildFreshEnvironment_path_falls_back_per_side_presence()
    {
        var baseEnv = new Hashtable { ["Path"] = @"C:\base\path" };

        var machineOnly = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Path", @"C:\machine", false)],
            []);
        Assert.Equal(@"C:\machine", machineOnly["Path"]);

        var userOnly = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [],
            [new EnvironmentEntry("path", @"C:\user", false)]);
        Assert.Equal(@"C:\user", userOnly["Path"]);

        var bothEmpty = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Path", string.Empty, true)],
            [new EnvironmentEntry("Path", string.Empty, true)]);
        Assert.Equal(@"C:\base\path", bothEmpty["Path"]);

        var neitherDefined = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Other", "1", false)],
            []);
        Assert.Equal(@"C:\base\path", neitherDefined["Path"]);

        var noBaseEither = SystemTerminalLauncher.BuildFreshEnvironment(
            new Hashtable(),
            [new EnvironmentEntry("Path", string.Empty, false)],
            [new EnvironmentEntry("Path", string.Empty, false)]);
        Assert.False(noBaseEither.ContainsKey("Path"));
    }

    [Fact]
    public void BuildFreshEnvironment_expands_only_expandable_values_single_pass()
    {
        var machine = new[]
        {
            new EnvironmentEntry("JAVA_HOME", @"C:\jdk", false),
            new EnvironmentEntry("BIN", @"%JAVA_HOME%\bin", true),
            new EnvironmentEntry("LITERAL", @"%JAVA_HOME%\literal", false),
            new EnvironmentEntry("UNDEFINED", @"%NO_SUCH_VAR%\x", true),
            new EnvironmentEntry("CHAINED", "%BIN%", true)
        };

        var env = SystemTerminalLauncher.BuildFreshEnvironment(new Hashtable(), machine, []);

        Assert.Equal(@"C:\jdk\bin", env["BIN"]);
        Assert.Equal(@"%JAVA_HOME%\literal", env["LITERAL"]);
        Assert.Equal(@"%NO_SUCH_VAR%\x", env["UNDEFINED"]);
        // Single pass: BIN's raw value is substituted, its own %JAVA_HOME% is not expanded again.
        Assert.Equal(@"%JAVA_HOME%\bin", env["CHAINED"]);
    }

    [Fact]
    public void BuildFreshEnvironment_path_parts_expand_according_to_each_source_kind()
    {
        var baseEnv = new Hashtable
        {
            ["SystemRoot"] = @"C:\Windows",
            ["USERPROFILE"] = @"C:\Users\demo"
        };

        var env = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Path", @"%SystemRoot%\system32;%SystemRoot%\bin", true)],
            [new EnvironmentEntry("Path", @"%USERPROFILE%\tools", true)]);

        Assert.Equal(@"C:\Windows\system32;C:\Windows\bin;C:\Users\demo\tools", env["Path"]);

        var regSzPath = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Path", @"%SystemRoot%\system32", false)],
            []);
        Assert.Equal(@"%SystemRoot%\system32", regSzPath["Path"]);
    }

    [Fact]
    public void ExpandVariables_is_single_pass_and_handles_boundaries()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = "1",
            ["B"] = "2"
        };

        Assert.Equal("12", SystemTerminalLauncher.ExpandVariables("%A%%B%", env));
        Assert.Equal("%B%", SystemTerminalLauncher.ExpandVariables("%A%", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = "%B%",
            ["B"] = "x"
        }));
        Assert.Equal("%%", SystemTerminalLauncher.ExpandVariables("%%", env));
        Assert.Equal("100%", SystemTerminalLauncher.ExpandVariables("100%", env));
        Assert.Equal("%", SystemTerminalLauncher.ExpandVariables("%", env));
        Assert.Equal("%UNKNOWN%", SystemTerminalLauncher.ExpandVariables("%UNKNOWN%", env));
        Assert.Equal("plain", SystemTerminalLauncher.ExpandVariables("plain", env));
        Assert.Equal("1", SystemTerminalLauncher.ExpandVariables("%a%", env));
        Assert.Equal(string.Empty, SystemTerminalLauncher.ExpandVariables(null, env));
    }

    [Fact]
    public void BuildFreshEnvironment_rejects_oversized_value_or_total()
    {
        var oversizedValue = new string('x', SystemTerminalLauncher.MaxEnvironmentValueChars + 1);
        Assert.Throws<InvalidOperationException>(() =>
            SystemTerminalLauncher.BuildFreshEnvironment(
                new Hashtable(),
                [new EnvironmentEntry("BIG", oversizedValue, false)],
                []));

        // Each value fits under the per-value limit, but the combined key+value total exceeds the block limit.
        var large = new string('x', 20_000);
        Assert.Throws<InvalidOperationException>(() =>
            SystemTerminalLauncher.BuildFreshEnvironment(
                new Hashtable(),
                [
                    new EnvironmentEntry("A1", large, false),
                    new EnvironmentEntry("A2", large, false)
                ],
                []));

        // Expansion growth that would exceed the per-value limit is stopped during expansion.
        Assert.Throws<InvalidOperationException>(() =>
            SystemTerminalLauncher.BuildFreshEnvironment(
                new Hashtable { ["BIG"] = new string('y', 20_000) },
                [new EnvironmentEntry("DOUBLE", "%BIG%%BIG%", true)],
                []));

        // Normal-scale real-world environment (~1500 chars Path plus a few variables) must not be rejected.
        var normal = SystemTerminalLauncher.BuildFreshEnvironment(
            new Hashtable { ["USERPROFILE"] = @"C:\Users\demo" },
            [
                new EnvironmentEntry("Path", new string('m', 1000), false),
                new EnvironmentEntry("ComSpec", @"C:\Windows\system32\cmd.exe", false)
            ],
            [
                new EnvironmentEntry("Path", new string('u', 500), false),
                new EnvironmentEntry("TEMP", @"C:\Users\demo\AppData\Local\Temp", false)
            ]);
        Assert.Equal(1501, normal["Path"].Length);
        Assert.Equal(@"C:\Users\demo", normal["USERPROFILE"]);
    }

    [Fact]
    public void ResolveShellExecutable_prefers_pwsh7_then_preview_then_windows_powershell()
    {
        const string programFiles = @"X:\Program Files";
        const string windowsRoot = @"X:\Windows";
        var pwsh7 = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        var pwshPreview = Path.Combine(programFiles, "PowerShell", "7-preview", "pwsh.exe");
        var windowsPowerShell = Path.Combine(windowsRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

        Assert.Equal(pwsh7, SystemTerminalLauncher.ResolveShellExecutable(
            path => path == pwsh7 || path == pwshPreview || path == windowsPowerShell,
            programFiles,
            windowsRoot));
        Assert.Equal(pwshPreview, SystemTerminalLauncher.ResolveShellExecutable(
            path => path == pwshPreview || path == windowsPowerShell,
            programFiles,
            windowsRoot));
        Assert.Equal(windowsPowerShell, SystemTerminalLauncher.ResolveShellExecutable(
            path => path == windowsPowerShell,
            programFiles,
            windowsRoot));
        Assert.Null(SystemTerminalLauncher.ResolveShellExecutable(_ => false, programFiles, windowsRoot));
    }

    [Fact]
    public void BuildBuiltinEntries_defines_cmd_and_conditionally_shell()
    {
        const string programFiles = @"X:\Program Files";
        const string windowsRoot = @"X:\Windows";
        var pwsh7 = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        var both = SystemTerminalLauncher.BuildBuiltinDefinitions(path => path == pwsh7, programFiles, windowsRoot);
        Assert.Equal(2, both.Count);

        var cmdDefinition = Assert.Single(both, definition => definition.Kind == SystemTerminalKind.Cmd);
        var cmd = SystemTerminalLauncher.CreateEntry(cmdDefinition, SystemTerminalLauncher.PreferredEntryId(cmdDefinition.Kind));
        Assert.Equal(SystemTerminalLauncher.CmdEntryId, cmd.Id);
        Assert.Equal("cmd", cmd.Name);
        Assert.Equal(cmdPath, cmd.Target);
        Assert.Equal(SystemTerminalLauncher.CmdSubtitleKey, cmdDefinition.SubtitleKey);
        Assert.Empty(cmd.Aliases);
        Assert.Equal(string.Empty, cmd.Icon);

        var shellDefinition = Assert.Single(both, definition => definition.Kind == SystemTerminalKind.Shell);
        var shell = SystemTerminalLauncher.CreateEntry(shellDefinition, SystemTerminalLauncher.PreferredEntryId(shellDefinition.Kind));
        Assert.Equal(SystemTerminalLauncher.ShellEntryId, shell.Id);
        Assert.Equal("shell", shell.Name);
        Assert.Equal(pwsh7, shell.Target);
        Assert.Equal(SystemTerminalLauncher.ShellSubtitleKey, shellDefinition.SubtitleKey);
        Assert.Empty(shell.Aliases);
        Assert.Equal(string.Empty, shell.Icon);

        var cmdOnly = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => false, programFiles, windowsRoot);
        var cmdOnlyDefinition = Assert.Single(cmdOnly);
        Assert.Equal(SystemTerminalKind.Cmd, cmdOnlyDefinition.Kind);
        Assert.Equal(
            SystemTerminalLauncher.CmdEntryId,
            SystemTerminalLauncher.CreateEntry(cmdOnlyDefinition, SystemTerminalLauncher.PreferredEntryId(cmdOnlyDefinition.Kind)).Id);
    }

    [Fact]
    public void Builtin_entries_appear_only_when_enabled_and_are_never_stored()
    {
        var store = new EntryStore(_tempDirectory);
        var engine = EngineFor(store);
        var service = new QueryService(store, engine, _ => true, _ => true);

        var (disabledMatches, disabledEntries) = service.SearchWithEntries("cmd");
        Assert.DoesNotContain(disabledMatches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);
        Assert.DoesNotContain(disabledEntries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.DoesNotContain(service.SearchWithEntries("shell").Entries, entry => entry.Id == SystemTerminalLauncher.ShellEntryId);

        store.SetSystemTerminalsEnabled(true);
        Assert.True(store.SystemTerminalsEnabled);

        var (cmdMatches, cmdEntries) = service.SearchWithEntries("cmd");
        Assert.Contains(cmdMatches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);
        var cmdEntry = Assert.Single(cmdEntries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.Equal("cmd", cmdEntry.Name);
        Assert.Empty(cmdEntry.Aliases);
        Assert.Contains(service.Search("cmd"), hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);

        var shellExecutable = SystemTerminalLauncher.ResolveShellExecutable();
        if (shellExecutable is not null)
        {
            var (shellMatches, shellEntries) = service.SearchWithEntries("shell");
            Assert.Contains(shellMatches, hit => hit.EntryId == SystemTerminalLauncher.ShellEntryId);
            var shellEntry = Assert.Single(shellEntries, entry => entry.Id == SystemTerminalLauncher.ShellEntryId);
            Assert.Equal("shell", shellEntry.Name);
            Assert.Empty(shellEntry.Aliases);
        }

        Assert.DoesNotContain(store.GetEntriesSnapshot(), entry =>
            entry.Id is SystemTerminalLauncher.CmdEntryId or SystemTerminalLauncher.ShellEntryId);
        var persisted = File.ReadAllText(store.DataFilePath);
        Assert.DoesNotContain(SystemTerminalLauncher.CmdEntryId, persisted);
        Assert.DoesNotContain(SystemTerminalLauncher.ShellEntryId, persisted);

        store.SetSystemTerminalsEnabled(false);
        Assert.DoesNotContain(service.SearchWithEntries("cmd").Matches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);
    }

    [Fact]
    public void Open_system_terminal_uses_injected_delegate_records_usage_and_falls_back()
    {
        var store = new EntryStore(_tempDirectory);
        var engine = EngineFor(store);
        store.SetSystemTerminalsEnabled(true);
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);

        var terminalCalls = new List<SystemTerminalKind>();
        var targetCalls = new List<string>();
        var service = new QueryService(
            store,
            engine,
            target =>
            {
                targetCalls.Add(target);
                return true;
            },
            kind =>
            {
                terminalCalls.Add(kind);
                return true;
            });

        Assert.True(service.Open(SystemTerminalLauncher.CmdEntryId, now));
        Assert.Equal([SystemTerminalKind.Cmd], terminalCalls);
        Assert.Empty(targetCalls);
        Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), SystemTerminalLauncher.CmdEntryId)!.Value, 6);
        var lastUsed = store.GetState()["entries"]![SystemTerminalLauncher.CmdEntryId]!["lastUsedUtc"]!.GetValue<DateTime>().ToUniversalTime();
        Assert.Equal(now, lastUsed);

        Assert.True(service.Open(SystemTerminalLauncher.ShellEntryId, now));
        Assert.Equal([SystemTerminalKind.Cmd, SystemTerminalKind.Shell], terminalCalls);
        Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), SystemTerminalLauncher.ShellEntryId)!.Value, 6);

        var normal = store.AddEntry(new Entry { Name = "Example", Target = "https://example.com/", Aliases = ["example"] });
        Assert.True(service.Open(normal.Id, now));
        Assert.Equal(["https://example.com/"], targetCalls);
        Assert.Equal(2, terminalCalls.Count);

        store.SetSystemTerminalsEnabled(false);
        Assert.False(service.Open(SystemTerminalLauncher.CmdEntryId, now));
        Assert.Equal(2, terminalCalls.Count);

        store.SetSystemTerminalsEnabled(true);
        var fallbackTargets = new List<string>();
        var fallbackService = new QueryService(
            store,
            engine,
            target =>
            {
                fallbackTargets.Add(target);
                return true;
            },
            _ => false);
        Assert.True(fallbackService.Open(SystemTerminalLauncher.CmdEntryId, now));
        Assert.Equal([SystemTerminalLauncher.ResolveCmdExecutable()], fallbackTargets);
        Assert.Equal(2, engine.GetUsageDisplay(store.GetState(), SystemTerminalLauncher.CmdEntryId)!.Value, 6);

        var failingService = new QueryService(store, engine, _ => false, _ => false);
        Assert.False(failingService.Open(SystemTerminalLauncher.CmdEntryId, now));
        Assert.Equal(2, engine.GetUsageDisplay(store.GetState(), SystemTerminalLauncher.CmdEntryId)!.Value, 6);
    }

    [Fact]
    public void System_terminals_setting_defaults_false_persists_at_top_level_and_raises_events()
    {
        var store = new EntryStore(_tempDirectory);
        Assert.False(store.SystemTerminalsEnabled);

        var changed = 0;
        var contentChanged = 0;
        store.Changed += (_, _) => changed++;
        store.ContentChanged += (_, _) => contentChanged++;

        store.SetSystemTerminalsEnabled(true);

        Assert.True(store.SystemTerminalsEnabled);
        Assert.Equal(1, changed);
        Assert.Equal(1, contentChanged);

        var root = JsonNode.Parse(File.ReadAllText(store.DataFilePath))!.AsObject();
        Assert.True(root["systemTerminals"]!.GetValue<bool>());

        var reloaded = new EntryStore(_tempDirectory);
        Assert.True(reloaded.SystemTerminalsEnabled);

        reloaded.SetSystemTerminalsEnabled(false);
        Assert.False(reloaded.SystemTerminalsEnabled);
        Assert.False(new EntryStore(_tempDirectory).SystemTerminalsEnabled);
    }

    [Fact]
    public void System_terminals_setting_missing_or_wrong_type_reads_as_false_without_notice()
    {
        var missingDir = NewDir("missing");
        File.WriteAllText(
            Path.Combine(missingDir, "quickopen.json"),
            """
            {
              "version": 2,
              "entries": [],
              "match": { "settings": {}, "state": {} }
            }
            """,
            new UTF8Encoding(false));
        var missingStore = new EntryStore(missingDir);
        Assert.False(missingStore.SystemTerminalsEnabled);
        Assert.Null(missingStore.LoadNotice);

        var wrongTypeDir = NewDir("wrong-type");
        File.WriteAllText(
            Path.Combine(wrongTypeDir, "quickopen.json"),
            """
            {
              "version": 2,
              "systemTerminals": "yes",
              "entries": [],
              "match": { "settings": {}, "state": {} }
            }
            """,
            new UTF8Encoding(false));
        var wrongTypeStore = new EntryStore(wrongTypeDir);
        Assert.False(wrongTypeStore.SystemTerminalsEnabled);
        Assert.Null(wrongTypeStore.LoadNotice);

        var trueDir = NewDir("true");
        File.WriteAllText(
            Path.Combine(trueDir, "quickopen.json"),
            """
            {
              "version": 2,
              "systemTerminals": true,
              "entries": [],
              "match": { "settings": {}, "state": {} }
            }
            """,
            new UTF8Encoding(false));
        var trueStore = new EntryStore(trueDir);
        Assert.True(trueStore.SystemTerminalsEnabled);
        Assert.Null(trueStore.LoadNotice);

        var legacyDir = NewDir("legacy");
        File.WriteAllText(
            Path.Combine(legacyDir, "quickopen.json"),
            """
            {
              "version": 1,
              "parameters": {},
              "entries": []
            }
            """,
            new UTF8Encoding(false));
        var legacyStore = new EntryStore(legacyDir);
        Assert.False(legacyStore.SystemTerminalsEnabled);
        Assert.Null(legacyStore.LoadNotice);
    }

    [Fact]
    public void System_terminals_setting_rolls_back_when_save_fails()
    {
        var store = new EntryStore(_tempDirectory);
        store.AddEntry(new Entry { Name = "Keep", Target = "t", Aliases = ["keep"] });
        var changed = 0;
        var contentChanged = 0;
        store.Changed += (_, _) => changed++;
        store.ContentChanged += (_, _) => contentChanged++;

        using (new FileStream(store.DataFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<Exception>(() => store.SetSystemTerminalsEnabled(true));
        }

        Assert.False(store.SystemTerminalsEnabled);
        Assert.Equal(0, changed);
        Assert.Equal(0, contentChanged);
    }

    [Fact]
    public void ResolveWorkingDirectory_prefers_merged_userprofile_then_fallback()
    {
        // Start Menu shortcut "Start in" is %HOMEDRIVE%%HOMEPATH%, which wins over USERPROFILE.
        var withHome = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOMEDRIVE"] = "D:",
            ["HOMEPATH"] = @"\Users\demo",
            ["USERPROFILE"] = @"C:\Users\other"
        };
        Assert.Equal(@"D:\Users\demo", SystemTerminalLauncher.ResolveWorkingDirectory(withHome, () => @"E:\fallback"));

        var missingHomePath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOMEDRIVE"] = "D:",
            ["USERPROFILE"] = @"C:\Users\demo"
        };
        Assert.Equal(@"C:\Users\demo", SystemTerminalLauncher.ResolveWorkingDirectory(missingHomePath, () => @"E:\fallback"));

        var missingHomeDrive = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOMEPATH"] = @"\Users\demo",
            ["USERPROFILE"] = "   "
        };
        Assert.Equal(@"E:\fallback", SystemTerminalLauncher.ResolveWorkingDirectory(missingHomeDrive, () => @"E:\fallback"));

        var blankHomeDrive = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOMEDRIVE"] = "   ",
            ["HOMEPATH"] = @"\Users\demo",
            ["USERPROFILE"] = @"C:\Users\demo"
        };
        Assert.Equal(@"C:\Users\demo", SystemTerminalLauncher.ResolveWorkingDirectory(blankHomeDrive, () => @"E:\fallback"));

        var blankHomePath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOMEDRIVE"] = "C:",
            ["HOMEPATH"] = "   ",
            ["USERPROFILE"] = @"C:\Users\demo"
        };
        Assert.Equal(@"C:\Users\demo", SystemTerminalLauncher.ResolveWorkingDirectory(blankHomePath, () => @"E:\fallback"));

        var withProfile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = @"C:\Users\demo"
        };
        Assert.Equal(@"C:\Users\demo", SystemTerminalLauncher.ResolveWorkingDirectory(withProfile, () => @"D:\fallback"));

        var withoutProfile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(@"D:\fallback", SystemTerminalLauncher.ResolveWorkingDirectory(withoutProfile, () => @"D:\fallback"));
        Assert.Equal(string.Empty, SystemTerminalLauncher.ResolveWorkingDirectory(withoutProfile, () => string.Empty));

        var blankProfile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = "   "
        };
        Assert.Equal(@"D:\fallback", SystemTerminalLauncher.ResolveWorkingDirectory(blankProfile, () => @"D:\fallback"));
    }

    [Fact]
    public void Subtitle_key_maps_only_builtin_entry_ids()
    {
        Assert.Equal(
            SystemTerminalLauncher.CmdSubtitleKey,
            SystemTerminalLauncher.SubtitleKeyForKind(SystemTerminalKind.Cmd));
        Assert.Equal(
            SystemTerminalLauncher.ShellSubtitleKey,
            SystemTerminalLauncher.SubtitleKeyForKind(SystemTerminalKind.Shell));
        Assert.Equal("flowlauncher_plugin_quickopen_system_terminal_cmd_subtitle", SystemTerminalLauncher.CmdSubtitleKey);
        Assert.Equal("flowlauncher_plugin_quickopen_system_terminal_shell_subtitle", SystemTerminalLauncher.ShellSubtitleKey);
        Assert.Throws<ArgumentOutOfRangeException>(() => SystemTerminalLauncher.SubtitleKeyForKind((SystemTerminalKind)99));
    }

    [Fact]
    public void BuildFreshEnvironment_filters_empty_path_segments_after_concatenation_and_expansion()
    {
        var baseEnv = new Hashtable { ["EMPTY"] = string.Empty };

        var raw = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Path", @"C:\m1;C:\m2;", false)],
            [new EnvironmentEntry("Path", @";C:\u1;;   ;C:\u2", false)]);
        Assert.Equal(@"C:\m1;C:\m2;C:\u1;C:\u2", raw["Path"]);
        Assert.DoesNotContain(raw["Path"].Split(';'), segment => string.IsNullOrWhiteSpace(segment));

        var expanded = SystemTerminalLauncher.BuildFreshEnvironment(
            baseEnv,
            [new EnvironmentEntry("Path", @"C:\m1;%EMPTY%;C:\m2", true)],
            [new EnvironmentEntry("Path", @"%EMPTY%;C:\u1;", true)]);
        Assert.Equal(@"C:\m1;C:\m2;C:\u1", expanded["Path"]);
        Assert.DoesNotContain(expanded["Path"].Split(';'), segment => string.IsNullOrWhiteSpace(segment));
    }

    [Fact]
    public void BuildFreshEnvironment_expands_shell_folder_references_in_expandable_values()
    {
        // Deliberate divergence from CreateEnvironmentBlock: shell-folder variables from the process
        // environment take part in expansion, so %ProgramFiles% in a PSModulePath-shaped value is expanded
        // (real Windows keeps %ProgramFiles% literal in PSModulePath). Pinned here so it is not "fixed" by accident.
        var env = SystemTerminalLauncher.BuildFreshEnvironment(
            new Hashtable
            {
                ["ProgramFiles"] = @"C:\Program Files",
                ["SystemRoot"] = @"C:\Windows"
            },
            [new EnvironmentEntry("PSModulePath", @"%ProgramFiles%\WindowsPowerShell\Modules;%SystemRoot%\system32\WindowsPowerShell\v1.0\Modules", true)],
            []);

        Assert.Equal(
            @"C:\Program Files\WindowsPowerShell\Modules;C:\Windows\system32\WindowsPowerShell\v1.0\Modules",
            env["PSModulePath"]);
    }

    [Fact]
    public void BuildFreshEnvironment_propagates_registry_read_failures()
    {
        var baseEnv = new Hashtable { ["A"] = "base" };
        Assert.Throws<UnauthorizedAccessException>(() =>
            SystemTerminalLauncher.BuildFreshEnvironment(
                baseEnv,
                () => throw new UnauthorizedAccessException("machine read failed"),
                () => [new EnvironmentEntry("USERONLY", "u", false)]));
        Assert.Throws<UnauthorizedAccessException>(() =>
            SystemTerminalLauncher.BuildFreshEnvironment(
                baseEnv,
                () => [new EnvironmentEntry("MACHINEONLY", "m", false)],
                () => throw new UnauthorizedAccessException("user read failed")));
    }

    [Fact]
    public void Reserved_cmd_id_in_user_data_is_preserved_and_user_entry_keeps_working()
    {
        var dir = NewDir("reserved-cmd");
        File.WriteAllText(
            Path.Combine(dir, "quickopen.json"),
            """
            {
              "version": 2,
              "systemTerminals": true,
              "entries": [
                {
                  "id": "__system_cmd__",
                  "name": "My Own Cmd",
                  "target": "C:\\Users\\Public\\my-tool.exe",
                  "aliases": ["mycmd"],
                  "icon": ""
                }
              ],
              "match": { "settings": {}, "state": { "entries": { "__system_cmd__": { "usageCount": 5 } } } }
            }
            """,
            new UTF8Encoding(false));
        var store = new EntryStore(dir);
        var userEntry = Assert.Single(store.GetEntriesSnapshot());
        Assert.Equal(SystemTerminalLauncher.CmdEntryId, userEntry.Id);
        Assert.Equal("My Own Cmd", userEntry.Name);
        Assert.Equal(@"C:\Users\Public\my-tool.exe", userEntry.Target);
        Assert.Null(store.LoadNotice);

        // The user's usage state stays under the user's own id.
        var engine = EngineFor(store);
        Assert.Equal(5, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);
        Assert.Single(store.GetState()["entries"]!.AsObject());

        var terminalCalls = new List<SystemTerminalKind>();
        var targetCalls = new List<string>();
        var definitions = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var service = new QueryService(
            store,
            engine,
            target =>
            {
                targetCalls.Add(target);
                return true;
            },
            kind =>
            {
                terminalCalls.Add(kind);
                return true;
            },
            definitions);

        var (matches, entries) = service.SearchWithEntries("cmd");
        var userResult = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        var builtinResult = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId + "#1");
        Assert.Equal("My Own Cmd", userResult.Name);
        Assert.Equal("cmd", builtinResult.Name);
        Assert.Equal(@"C:\Users\Public\my-tool.exe", userResult.Target);
        Assert.Equal(SystemTerminalLauncher.ResolveCmdExecutable(), builtinResult.Target);
        Assert.Empty(builtinResult.Aliases);
        Assert.NotEqual(userResult.Id, builtinResult.Id);
        Assert.Contains(matches, hit => hit.EntryId == userEntry.Id);
        Assert.Contains(matches, hit => hit.EntryId == builtinResult.Id);
        Assert.Equal(matches.Count, matches.Select(hit => hit.EntryId).Distinct(StringComparer.Ordinal).Count());

        Assert.Null(service.GetBuiltinSubtitleKey(userResult.Id));
        Assert.Equal(SystemTerminalLauncher.CmdSubtitleKey, service.GetBuiltinSubtitleKey(builtinResult.Id));
        Assert.Equal(
            userResult.Target,
            SystemTerminalLauncher.ResolveSubtitle(userResult, service.GetBuiltinSubtitleKey, key => "translated:" + key));
        Assert.Equal(
            "translated:" + SystemTerminalLauncher.CmdSubtitleKey,
            SystemTerminalLauncher.ResolveSubtitle(builtinResult, service.GetBuiltinSubtitleKey, key => "translated:" + key));

        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(service.Open(userEntry.Id, now));
        Assert.Equal([@"C:\Users\Public\my-tool.exe"], targetCalls);
        Assert.Empty(terminalCalls);
        Assert.Equal(6, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);
        Assert.Null(engine.GetUsageDisplay(store.GetState(), builtinResult.Id));

        Assert.True(service.Open(builtinResult.Id, now));
        Assert.Equal([SystemTerminalKind.Cmd], terminalCalls);
        Assert.Single(targetCalls);
        Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), builtinResult.Id)!.Value, 6);
        Assert.Equal(6, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);

        // Disabling the feature leaves the user's own entry fully functional.
        store.SetSystemTerminalsEnabled(false);
        var (disabledMatches, disabledEntries) = service.SearchWithEntries("mycmd");
        Assert.DoesNotContain(disabledEntries, entry => entry.Id.StartsWith(SystemTerminalLauncher.CmdEntryId + "#", StringComparison.Ordinal));
        Assert.Contains(disabledMatches, hit => hit.EntryId == userEntry.Id);
        Assert.True(service.Open(userEntry.Id, now));
        Assert.Equal([@"C:\Users\Public\my-tool.exe", @"C:\Users\Public\my-tool.exe"], targetCalls);
        Assert.Single(terminalCalls);
        Assert.Equal(7, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);
    }

    [Fact]
    public void AddEntry_keeps_reserved_ids_unchanged()
    {
        var store = new EntryStore(_tempDirectory);
        var added = store.AddEntry(new Entry { Id = SystemTerminalLauncher.CmdEntryId, Name = "x", Target = "t" });
        Assert.Equal(SystemTerminalLauncher.CmdEntryId, added.Id);
        var addedShell = store.AddEntry(new Entry { Id = SystemTerminalLauncher.ShellEntryId, Name = "y", Target = "t" });
        Assert.Equal(SystemTerminalLauncher.ShellEntryId, addedShell.Id);
        Assert.NotEqual(added.Id, addedShell.Id);
        Assert.Equal(2, store.GetEntriesSnapshot().Count);
    }

    [Fact]
    public void Reserved_shell_id_in_user_data_is_preserved_and_user_entry_keeps_working()
    {
        var dir = NewDir("reserved-shell");
        File.WriteAllText(
            Path.Combine(dir, "quickopen.json"),
            """
            {
              "version": 2,
              "systemTerminals": true,
              "entries": [
                {
                  "id": "__system_shell__",
                  "name": "My Own Shell",
                  "target": "C:\\Users\\Public\\my-shell.exe",
                  "aliases": ["myshell"],
                  "icon": ""
                }
              ],
              "match": { "settings": {}, "state": { "entries": { "__system_shell__": { "usageCount": 4 } } } }
            }
            """,
            new UTF8Encoding(false));
        var store = new EntryStore(dir);
        var userEntry = Assert.Single(store.GetEntriesSnapshot());
        Assert.Equal(SystemTerminalLauncher.ShellEntryId, userEntry.Id);

        var engine = EngineFor(store);
        Assert.Equal(4, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);

        var terminalCalls = new List<SystemTerminalKind>();
        var targetCalls = new List<string>();
        var definitions = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var service = new QueryService(
            store,
            engine,
            target =>
            {
                targetCalls.Add(target);
                return true;
            },
            kind =>
            {
                terminalCalls.Add(kind);
                return true;
            },
            definitions);

        var (matches, entries) = service.SearchWithEntries("shell");
        var userResult = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.ShellEntryId);
        var builtinResult = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.ShellEntryId + "#1");
        Assert.Equal("My Own Shell", userResult.Name);
        Assert.Equal("shell", builtinResult.Name);
        Assert.Contains(matches, hit => hit.EntryId == userEntry.Id);
        Assert.Contains(matches, hit => hit.EntryId == builtinResult.Id);
        Assert.Null(service.GetBuiltinSubtitleKey(userResult.Id));
        Assert.Equal(SystemTerminalLauncher.ShellSubtitleKey, service.GetBuiltinSubtitleKey(builtinResult.Id));
        Assert.Equal(
            userResult.Target,
            SystemTerminalLauncher.ResolveSubtitle(userResult, service.GetBuiltinSubtitleKey, key => "translated:" + key));

        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(service.Open(userEntry.Id, now));
        Assert.Equal([@"C:\Users\Public\my-shell.exe"], targetCalls);
        Assert.Empty(terminalCalls);
        Assert.Equal(5, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);

        Assert.True(service.Open(builtinResult.Id, now));
        Assert.Equal([SystemTerminalKind.Shell], terminalCalls);
        Assert.Single(targetCalls);
        Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), builtinResult.Id)!.Value, 6);
        Assert.Equal(5, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);

        store.SetSystemTerminalsEnabled(false);
        Assert.True(service.Open(userEntry.Id, now));
        Assert.Equal(2, targetCalls.Count);
        Assert.Single(terminalCalls);
        Assert.Equal(6, engine.GetUsageDisplay(store.GetState(), userEntry.Id)!.Value, 6);
    }

    [Fact]
    public void Reserved_ids_are_stable_across_reloads_and_state_is_untouched_when_feature_disabled()
    {
        var dir = NewDir("reserved-disabled-stable");
        const string json = """
            {
              "version": 2,
              "systemTerminals": false,
              "entries": [
                { "id": "__system_cmd__", "name": "User Cmd", "target": "C:\\Users\\Public\\cmd.exe", "aliases": [], "icon": "" },
                { "id": "__system_shell__", "name": "User Shell", "target": "C:\\Users\\Public\\shell.exe", "aliases": [], "icon": "" }
              ],
              "match": { "settings": {}, "state": { "entries": { "__system_cmd__": { "usageCount": 5 }, "__system_shell__": { "usageCount": 3 } } } }
            }
            """;
        var path = Path.Combine(dir, "quickopen.json");
        File.WriteAllText(path, json, new UTF8Encoding(false));

        var first = new EntryStore(dir);
        var second = new EntryStore(dir);

        Assert.Equal(
            [SystemTerminalLauncher.CmdEntryId, SystemTerminalLauncher.ShellEntryId],
            first.GetEntriesSnapshot().Select(entry => entry.Id));
        Assert.Equal(
            first.GetEntriesSnapshot().Select(entry => entry.Id),
            second.GetEntriesSnapshot().Select(entry => entry.Id));
        Assert.False(first.SystemTerminalsEnabled);
        Assert.False(second.SystemTerminalsEnabled);
        Assert.Null(first.LoadNotice);
        Assert.Null(second.LoadNotice);
        Assert.Equal(5, first.GetState()["entries"]![SystemTerminalLauncher.CmdEntryId]!["usageCount"]!.GetValue<double>());
        Assert.Equal(3, first.GetState()["entries"]![SystemTerminalLauncher.ShellEntryId]!["usageCount"]!.GetValue<double>());
        Assert.Equal(first.GetState().ToJsonString(), second.GetState().ToJsonString());
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void Builtin_id_allocation_skips_user_owned_ids_with_numbered_suffixes()
    {
        var store = new EntryStore(_tempDirectory);
        var first = store.AddEntry(new Entry { Id = SystemTerminalLauncher.CmdEntryId, Name = "First", Target = @"C:\first.exe", Aliases = [] });
        var second = store.AddEntry(new Entry { Id = SystemTerminalLauncher.CmdEntryId + "#1", Name = "Second", Target = @"C:\second.exe", Aliases = [] });
        store.SetSystemTerminalsEnabled(true);
        var engine = EngineFor(store);
        var targetCalls = new List<string>();
        var terminalCalls = new List<SystemTerminalKind>();
        var definitions = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var service = new QueryService(
            store,
            engine,
            target =>
            {
                targetCalls.Add(target);
                return true;
            },
            kind =>
            {
                terminalCalls.Add(kind);
                return true;
            },
            definitions);

        var (_, entries) = service.SearchWithEntries("cmd");
        Assert.Equal("First", Assert.Single(entries, entry => entry.Id == first.Id).Name);
        Assert.Equal("Second", Assert.Single(entries, entry => entry.Id == second.Id).Name);
        var builtinResult = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId + "#2");
        Assert.Equal("cmd", builtinResult.Name);
        Assert.Equal(SystemTerminalLauncher.ResolveCmdExecutable(), builtinResult.Target);
        Assert.Equal(SystemTerminalLauncher.CmdSubtitleKey, service.GetBuiltinSubtitleKey(builtinResult.Id));
        Assert.Null(service.GetBuiltinSubtitleKey(first.Id));
        Assert.Null(service.GetBuiltinSubtitleKey(second.Id));

        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(service.Open(first.Id, now));
        Assert.True(service.Open(second.Id, now));
        Assert.Equal([@"C:\first.exe", @"C:\second.exe"], targetCalls);
        Assert.Empty(terminalCalls);

        Assert.True(service.Open(builtinResult.Id, now));
        Assert.Equal([SystemTerminalKind.Cmd], terminalCalls);
        Assert.Equal(2, targetCalls.Count);
        Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), builtinResult.Id)!.Value, 6);
    }

    [Fact]
    public void GetBuiltinSubtitleKey_maps_only_currently_allocated_builtin_ids()
    {
        var store = new EntryStore(_tempDirectory);
        var engine = EngineFor(store);
        var definitions = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var service = new QueryService(store, engine, _ => true, _ => true, definitions);

        // Disabled: no builtin ids are allocated.
        Assert.Null(service.GetBuiltinSubtitleKey(SystemTerminalLauncher.CmdEntryId));
        Assert.Null(service.GetBuiltinSubtitleKey(SystemTerminalLauncher.ShellEntryId));

        store.SetSystemTerminalsEnabled(true);
        Assert.Equal(SystemTerminalLauncher.CmdSubtitleKey, service.GetBuiltinSubtitleKey(SystemTerminalLauncher.CmdEntryId));
        Assert.Equal(SystemTerminalLauncher.ShellSubtitleKey, service.GetBuiltinSubtitleKey(SystemTerminalLauncher.ShellEntryId));
        Assert.Null(service.GetBuiltinSubtitleKey("regular-entry-id"));
        Assert.Null(service.GetBuiltinSubtitleKey(null));

        // A user entry claiming the preferred id pushes the builtin to "#1"; only the allocated id maps to the key.
        store.AddEntry(new Entry { Id = SystemTerminalLauncher.CmdEntryId, Name = "User", Target = "t", Aliases = [] });
        Assert.Null(service.GetBuiltinSubtitleKey(SystemTerminalLauncher.CmdEntryId));
        Assert.Equal(SystemTerminalLauncher.CmdSubtitleKey, service.GetBuiltinSubtitleKey(SystemTerminalLauncher.CmdEntryId + "#1"));
        Assert.Equal(SystemTerminalLauncher.ShellSubtitleKey, service.GetBuiltinSubtitleKey(SystemTerminalLauncher.ShellEntryId));
    }

    [Fact]
    public void User_entry_named_cmd_with_normal_id_coexists_with_builtin_and_routes_separately()
    {
        var store = new EntryStore(_tempDirectory);
        var userEntry = store.AddEntry(new Entry
        {
            Name = "cmd",
            Target = @"C:\Users\Public\user-cmd.exe",
            Aliases = []
        });
        store.SetSystemTerminalsEnabled(true);
        var engine = EngineFor(store);
        var terminalCalls = new List<SystemTerminalKind>();
        var targetCalls = new List<string>();
        var builtins = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var service = new QueryService(
            store,
            engine,
            target =>
            {
                targetCalls.Add(target);
                return true;
            },
            kind =>
            {
                terminalCalls.Add(kind);
                return true;
            },
            builtins);

        var (matches, entries) = service.SearchWithEntries("cmd");
        var userResult = Assert.Single(entries, entry => entry.Id == userEntry.Id);
        var builtinResult = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.Equal("cmd", userResult.Name);
        Assert.Equal("cmd", builtinResult.Name);
        Assert.Equal(@"C:\Users\Public\user-cmd.exe", userResult.Target);
        Assert.Contains(matches, hit => hit.EntryId == userEntry.Id);
        Assert.Contains(matches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);

        Assert.True(service.Open(userEntry.Id));
        Assert.Equal([@"C:\Users\Public\user-cmd.exe"], targetCalls);
        Assert.Empty(terminalCalls);

        Assert.True(service.Open(SystemTerminalLauncher.CmdEntryId));
        Assert.Equal([SystemTerminalKind.Cmd], terminalCalls);
        Assert.Single(targetCalls);
    }

    [Fact]
    public void QueryService_uses_injected_builtin_definitions_once_and_returns_fresh_entries()
    {
        var store = new EntryStore(_tempDirectory);
        store.SetSystemTerminalsEnabled(true);
        var engine = EngineFor(store);
        var definitions = new List<SystemTerminalDefinition>
        {
            new(SystemTerminalKind.Cmd, "cmd", @"X:\fake\cmd.exe", SystemTerminalLauncher.CmdSubtitleKey, string.Empty),
            new(SystemTerminalKind.Shell, "shell", @"X:\fake\pwsh.exe", SystemTerminalLauncher.ShellSubtitleKey, string.Empty)
        };
        var service = new QueryService(store, engine, _ => true, _ => true, definitions);

        var (firstMatches, firstEntries) = service.SearchWithEntries("cmd");
        var (secondMatches, secondEntries) = service.SearchWithEntries("cmd");

        var firstBuiltin = Assert.Single(firstEntries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        var secondBuiltin = Assert.Single(secondEntries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.NotSame(firstBuiltin, secondBuiltin);
        Assert.Equal(@"X:\fake\cmd.exe", firstBuiltin.Target);
        Assert.Equal(@"X:\fake\cmd.exe", secondBuiltin.Target);
        Assert.Empty(firstBuiltin.Aliases);
        Assert.Equal(string.Empty, firstBuiltin.Icon);
        Assert.Contains(firstMatches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);
        Assert.Contains(secondMatches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);
        Assert.Single(service.Search("shell"), hit => hit.EntryId == SystemTerminalLauncher.ShellEntryId);

        // Mutating a returned builtin entry must not leak into later queries.
        firstBuiltin.Name = "mutated";
        firstBuiltin.Target = @"X:\mutated.exe";
        var (_, thirdEntries) = service.SearchWithEntries("cmd");
        var thirdBuiltin = Assert.Single(thirdEntries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.Equal("cmd", thirdBuiltin.Name);
        Assert.Equal(@"X:\fake\cmd.exe", thirdBuiltin.Target);

        // Disabled: builtin entries are not appended at all.
        store.SetSystemTerminalsEnabled(false);
        var (disabledMatches, disabledEntries) = service.SearchWithEntries("cmd");
        Assert.DoesNotContain(disabledEntries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.DoesNotContain(disabledMatches, hit => hit.EntryId == SystemTerminalLauncher.CmdEntryId);
    }

    [Fact]
    public void Stale_cached_shell_path_still_resolves_to_system_powershell_when_opening()
    {
        const string programFiles = @"X:\Program Files";
        const string windowsRoot = @"X:\Windows";
        var stalePwsh7 = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        var windowsPowerShell = Path.Combine(windowsRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

        // Builtin entries cached at plugin start may point at a pwsh 7 that was later uninstalled.
        var staleCached = new Entry
        {
            Id = SystemTerminalLauncher.ShellEntryId,
            Name = "shell",
            Target = stalePwsh7,
            Aliases = []
        };

        // Opening resolves the executable fresh: pwsh 7 is gone, so it falls back to Windows PowerShell.
        var resolvedOnOpen = SystemTerminalLauncher.ResolveShellExecutable(
            path => path == windowsPowerShell,
            programFiles,
            windowsRoot);

        Assert.Equal(windowsPowerShell, resolvedOnOpen);
        Assert.NotEqual(staleCached.Target, resolvedOnOpen);
    }

    [Fact]
    public void ResolveSubtitle_maps_builtin_ids_to_translations_and_regular_entries_to_target()
    {
        var translations = new Dictionary<string, string>
        {
            [SystemTerminalLauncher.CmdSubtitleKey] = "cmd subtitle",
            [SystemTerminalLauncher.ShellSubtitleKey] = "shell subtitle"
        };
        string Translate(string key) => translations[key];
        var keysById = new Dictionary<string, string>
        {
            ["builtin-cmd-id"] = SystemTerminalLauncher.CmdSubtitleKey,
            ["builtin-shell-id"] = SystemTerminalLauncher.ShellSubtitleKey
        };
        string? Lookup(string? id) => id is not null && keysById.TryGetValue(id, out var key) ? key : null;

        var cmdEntry = new Entry { Id = "builtin-cmd-id", Name = "cmd", Target = @"C:\Windows\System32\cmd.exe" };
        var shellEntry = new Entry { Id = "builtin-shell-id", Name = "shell", Target = @"X:\pwsh.exe" };
        var userEntry = new Entry { Id = "regular", Name = "cmd", Target = @"C:\Users\Public\user-cmd.exe" };

        Assert.Equal("cmd subtitle", SystemTerminalLauncher.ResolveSubtitle(cmdEntry, Lookup, Translate));
        Assert.Equal("shell subtitle", SystemTerminalLauncher.ResolveSubtitle(shellEntry, Lookup, Translate));
        Assert.Equal(@"C:\Users\Public\user-cmd.exe", SystemTerminalLauncher.ResolveSubtitle(userEntry, Lookup, Translate));
    }

    [Fact]
    public void TryOpen_uses_fresh_environment_fixed_arguments_and_home_working_directory()
    {
        var executable = SystemTerminalLauncher.ResolveCmdExecutable();
        Assert.True(File.Exists(executable));
        var baseEnv = new Hashtable
        {
            ["BASE_ONLY"] = "base",
            ["HOMEDRIVE"] = "D:",
            ["HOMEPATH"] = @"\Home",
            ["USERPROFILE"] = @"C:\Users\stale",
            ["Path"] = @"C:\stale\path"
        };
        ProcessStartInfo? captured = null;
        var started = SystemTerminalLauncher.TryOpen(
            SystemTerminalKind.Cmd,
            info =>
            {
                captured = info;
                return null;
            },
            resolveExecutable: _ => executable,
            baseEnvironment: baseEnv,
            readMachine: () => [new EnvironmentEntry("Path", @"C:\machine\bin", false), new EnvironmentEntry("MACHINE_ONLY", "m", false)],
            readUser: () => [new EnvironmentEntry("Path", @"C:\user\bin", false), new EnvironmentEntry("USER_ONLY", "u", false)]);

        Assert.False(started);
        Assert.NotNull(captured);
        Assert.False(captured!.UseShellExecute);
        Assert.Equal(string.Empty, captured.Arguments);
        Assert.Equal(executable, captured.FileName);
        Assert.Equal(@"D:\Home", captured.WorkingDirectory);
        Assert.Equal(@"C:\machine\bin;C:\user\bin", captured.Environment["Path"]);
        Assert.Equal("m", captured.Environment["MACHINE_ONLY"]);
        Assert.Equal("u", captured.Environment["USER_ONLY"]);
        Assert.Equal("base", captured.Environment["BASE_ONLY"]);
        Assert.Equal(@"C:\Users\stale", captured.Environment["USERPROFILE"]);
        Assert.Equal(7, captured.Environment.Count);
        Assert.False(captured.Environment.ContainsKey("SystemRoot"));
    }

    [Fact]
    public void TryOpen_returns_false_when_start_throws_or_executable_missing()
    {
        var executable = SystemTerminalLauncher.ResolveCmdExecutable();
        var baseEnv = new Hashtable { ["USERPROFILE"] = @"C:\Users\demo" };

        Assert.False(SystemTerminalLauncher.TryOpen(
            SystemTerminalKind.Cmd,
            _ => throw new System.ComponentModel.Win32Exception("boom"),
            resolveExecutable: _ => executable,
            baseEnvironment: baseEnv,
            readMachine: () => [],
            readUser: () => []));

        Assert.False(SystemTerminalLauncher.TryOpen(
            SystemTerminalKind.Cmd,
            _ => null,
            resolveExecutable: _ => null,
            baseEnvironment: baseEnv,
            readMachine: () => [],
            readUser: () => []));

        var missing = Path.Combine(Path.GetTempPath(), "definitely-missing-" + Guid.NewGuid().ToString("N") + ".exe");
        Assert.False(SystemTerminalLauncher.TryOpen(
            SystemTerminalKind.Cmd,
            _ => throw new InvalidOperationException("should not start"),
            resolveExecutable: _ => missing,
            baseEnvironment: baseEnv,
            readMachine: () => [],
            readUser: () => []));
    }

    [Fact]
    public void TryOpen_returns_false_when_registry_read_fails()
    {
        var executable = SystemTerminalLauncher.ResolveCmdExecutable();
        var baseEnv = new Hashtable { ["USERPROFILE"] = @"C:\Users\demo" };
        var started = 0;
        Func<ProcessStartInfo, Process?> start = _ =>
        {
            started++;
            return null;
        };

        Assert.False(SystemTerminalLauncher.TryOpen(
            SystemTerminalKind.Cmd,
            start,
            resolveExecutable: _ => executable,
            baseEnvironment: baseEnv,
            readMachine: () => throw new UnauthorizedAccessException("machine"),
            readUser: () => []));

        Assert.False(SystemTerminalLauncher.TryOpen(
            SystemTerminalKind.Cmd,
            start,
            resolveExecutable: _ => executable,
            baseEnvironment: baseEnv,
            readMachine: () => [],
            readUser: () => throw new UnauthorizedAccessException("user")));

        Assert.Equal(0, started);
    }

    [Fact]
    public void ExpandVariables_max_length_applies_to_literal_text_and_unclosed_percent_paths()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = "1"
        };
        var literal = new string('x', 500);

        Assert.Throws<InvalidOperationException>(() => SystemTerminalLauncher.ExpandVariables(literal, env, 10));
        Assert.Throws<InvalidOperationException>(() => SystemTerminalLauncher.ExpandVariables("%A%" + literal, env, 10));
        Assert.Throws<InvalidOperationException>(() => SystemTerminalLauncher.ExpandVariables("%A" + literal, env, 10));
        Assert.Throws<InvalidOperationException>(() =>
            SystemTerminalLauncher.ExpandVariables("%A%", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["A"] = new string('y', 20)
            }, 10));

        // Within the limit the single-pass semantics are unchanged.
        Assert.Equal("1", SystemTerminalLauncher.ExpandVariables("%A%", env, 10));
        Assert.Equal("12345", SystemTerminalLauncher.ExpandVariables("12345", env, 10));
        Assert.Equal("%A", SystemTerminalLauncher.ExpandVariables("%A", env, 10));
    }

    [Fact]
    public void BuildFreshEnvironment_accounts_for_separators_and_nul_when_limiting_block_size()
    {
        // 400 variables of key 5 + value 75 chars: old key+value accounting allowed 32,000, but the real
        // Win32 block layout needs 400 * (5 + 1 + 75 + 1) + 1 = 32,801 chars (> 32,767).
        var many = Enumerable.Range(0, 400)
            .Select(index => new EnvironmentEntry($"V{index:D4}", new string('x', 75), false))
            .ToArray();
        Assert.Throws<InvalidOperationException>(() =>
            SystemTerminalLauncher.BuildFreshEnvironment(new Hashtable(), many, []));

        // Normal-scale environment is still accepted.
        var small = Enumerable.Range(0, 10)
            .Select(index => new EnvironmentEntry($"S{index:D4}", new string('x', 75), false))
            .ToArray();
        var env = SystemTerminalLauncher.BuildFreshEnvironment(new Hashtable(), small, []);
        Assert.Equal(10, env.Count);
    }

    [Fact]
    public void Open_system_terminal_returns_false_when_fallback_target_throws()
    {
        var store = new EntryStore(_tempDirectory);
        var engine = EngineFor(store);
        store.SetSystemTerminalsEnabled(true);
        var definitions = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var service = new QueryService(
            store,
            engine,
            _ => throw new InvalidOperationException("openTarget failed"),
            _ => false,
            definitions);
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);

        Assert.False(service.Open(SystemTerminalLauncher.CmdEntryId, now));
        Assert.Null(engine.GetUsageDisplay(store.GetState(), SystemTerminalLauncher.CmdEntryId));
    }

    [Fact]
    public void Legacy_v1_file_preserves_system_terminals_flag_during_migration()
    {
        var dir = NewDir("legacy-flag-true");
        File.WriteAllText(
            Path.Combine(dir, "quickopen.json"),
            """
            {
              "version": 1,
              "systemTerminals": true,
              "parameters": { "halfLifeDays": 5 },
              "entries": [
                {
                  "id": "legacy-1",
                  "name": "Legacy",
                  "target": "C:\\Legacy.exe",
                  "aliases": ["leg"],
                  "icon": "",
                  "usageCount": 2,
                  "lastUsedUtc": "2026-12-12T12:00:00Z"
                }
              ]
            }
            """,
            new UTF8Encoding(false));

        var store = new EntryStore(dir);
        Assert.True(store.SystemTerminalsEnabled);
        Assert.Null(store.LoadNotice);
        Assert.Equal("Legacy", Assert.Single(store.GetEntriesSnapshot()).Name);

        // Migration saved the v2 shape and kept the flag.
        var root = JsonNode.Parse(File.ReadAllText(store.DataFilePath))!.AsObject();
        Assert.True(root["systemTerminals"]!.GetValue<bool>());
        Assert.NotNull(root["match"]);
        var reloaded = new EntryStore(dir);
        Assert.True(reloaded.SystemTerminalsEnabled);
        Assert.Null(reloaded.LoadNotice);
    }

    [Fact]
    public void ResolveShellExecutable_prefers_system_folder_api_over_environment_variables()
    {
        const string folderProgramFiles = @"Y:\FolderProgramFiles";
        const string folderWindows = @"Y:\FolderWindows";
        var folderWindowsPowerShell = Path.Combine(folderWindows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

        // Injected parameters are absent; the SpecialFolder API wins over process environment variables.
        var resolvedFromFolder = SystemTerminalLauncher.ResolveShellExecutable(
            path => path == folderWindowsPowerShell,
            programFiles: null,
            systemRoot: null,
            getFolderPath: folder => folder switch
            {
                Environment.SpecialFolder.ProgramFiles => folderProgramFiles,
                Environment.SpecialFolder.Windows => folderWindows,
                _ => string.Empty
            });
        Assert.Equal(folderWindowsPowerShell, resolvedFromFolder);

        // Blank folder API results fall back to the environment variables.
        var envProgramFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        if (!string.IsNullOrWhiteSpace(envProgramFiles))
        {
            var pwsh7 = Path.Combine(envProgramFiles, "PowerShell", "7", "pwsh.exe");
            var resolvedFromEnvironment = SystemTerminalLauncher.ResolveShellExecutable(
                path => path == pwsh7,
                programFiles: null,
                systemRoot: null,
                getFolderPath: _ => "   ");
            Assert.Equal(pwsh7, resolvedFromEnvironment);
        }
    }

    [Fact]
    public void Open_falls_back_to_currently_resolved_executable_when_terminal_launch_fails()
    {
        var store = new EntryStore(_tempDirectory);
        var engine = EngineFor(store);
        store.SetSystemTerminalsEnabled(true);

        // Cached definitions may reference a pwsh 7 that was uninstalled after startup.
        var definitions = SystemTerminalLauncher.BuildBuiltinDefinitions(_ => true, @"X:\Program Files", @"X:\Windows");
        var targetCalls = new List<string>();
        var service = new QueryService(
            store,
            engine,
            target =>
            {
                targetCalls.Add(target);
                return true;
            },
            _ => false,
            definitions);
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);

        var (_, entries) = service.SearchWithEntries("cmd");
        var builtinCmd = Assert.Single(entries, entry => entry.Id == SystemTerminalLauncher.CmdEntryId);
        Assert.True(service.Open(builtinCmd.Id, now));
        Assert.Equal([SystemTerminalLauncher.ResolveCmdExecutable()], targetCalls);
        Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), builtinCmd.Id)!.Value, 6);

        var builtinShell = entries.FirstOrDefault(entry => entry.Name == "shell" && entry.Id.StartsWith(SystemTerminalLauncher.ShellEntryId, StringComparison.Ordinal));
        if (builtinShell is not null)
        {
            targetCalls.Clear();
            Assert.True(service.Open(builtinShell.Id, now));
            var currentExecutable = SystemTerminalLauncher.ResolveShellExecutable();
            Assert.NotNull(currentExecutable);
            Assert.Equal([currentExecutable!], targetCalls);
            Assert.NotEqual(builtinShell.Target, targetCalls[0]);
            Assert.Equal(1, engine.GetUsageDisplay(store.GetState(), builtinShell.Id)!.Value, 6);
        }
    }
}
