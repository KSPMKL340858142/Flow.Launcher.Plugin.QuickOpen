using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace QuickOpen.Tests;

public sealed class EntryStoreTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "QuickOpenTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void Json_roundtrip_preserves_entries_settings_and_state_without_bom()
    {
        var store = new EntryStore(_tempDirectory);
        store.SetSettings(new JsonObject { ["halfLifeDays"] = 3, ["boostCapPercent"] = 30, ["fuzzyThresholdPercent"] = 35 });
        var lastUsed = new DateTime(2026, 12, 19, 1, 2, 3, DateTimeKind.Utc);
        store.SetState(new JsonObject
        {
            ["entries"] = new JsonObject
            {
                ["state-entry"] = new JsonObject
                {
                    ["usageCount"] = 2.5,
                    ["lastUsedUtc"] = JsonValue.Create(lastUsed)
                }
            }
        });
        var added = store.AddEntry(new Entry
        {
            Name = "加速",
            Target = @"C:\Tools\Watt Toolkit.lnk",
            Aliases = ["加速", "js", "jiasu"],
            Icon = @"C:\icons\watt.png"
        });

        var bytes = File.ReadAllBytes(store.DataFilePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"name\": \"加速\"", json);
        Assert.Contains("\"aliases\"", json);
        Assert.Contains("\"settings\"", json);
        Assert.Contains("\"state\"", json);

        var reloaded = new EntryStore(_tempDirectory);
        var entry = Assert.Single(reloaded.GetEntriesSnapshot());
        Assert.Equal(added.Id, entry.Id);
        Assert.Equal("加速", entry.Name);
        Assert.Equal(@"C:\Tools\Watt Toolkit.lnk", entry.Target);
        Assert.Equal(["加速", "js", "jiasu"], entry.Aliases);
        Assert.Equal(@"C:\icons\watt.png", entry.Icon);

        var settings = reloaded.GetSettings();
        Assert.Equal(3, settings["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(30, settings["boostCapPercent"]!.GetValue<double>());
        Assert.Equal(35, settings["fuzzyThresholdPercent"]!.GetValue<double>());

        var state = reloaded.GetState();
        var usage = state["entries"]!["state-entry"]!.AsObject();
        Assert.Equal(2.5, usage["usageCount"]!.GetValue<double>());
        Assert.Equal(lastUsed, usage["lastUsedUtc"]!.GetValue<DateTime>().ToUniversalTime());
    }

    [Fact]
    public void Crud_supports_duplicate_targets_and_preserves_fields_on_edit()
    {
        var store = new EntryStore(_tempDirectory);
        var first = store.AddEntry(new Entry { Name = "One", Target = "C:\\same.exe", Aliases = ["one", "one"] });
        var second = store.AddEntry(new Entry { Name = "Two", Target = "C:\\same.exe", Aliases = ["two"] });

        var snapshot = store.GetEntriesSnapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.Equal(["one", "one"], snapshot[0].Aliases);

        var updated = store.GetEntrySnapshot(first.Id)!;
        updated.Name = "One Edited";
        updated.Target = "C:\\changed.exe";
        updated.Aliases = ["o", "one2"];
        updated.Icon = "C:\\i.ico";
        Assert.True(store.UpdateEntry(updated));

        var afterEdit = store.GetEntrySnapshot(first.Id)!;
        Assert.Equal("One Edited", afterEdit.Name);
        Assert.Equal("C:\\changed.exe", afterEdit.Target);
        Assert.Equal(["o", "one2"], afterEdit.Aliases);
        Assert.Equal("C:\\i.ico", afterEdit.Icon);

        Assert.True(store.DeleteEntry(second.Id));
        Assert.Single(store.GetEntriesSnapshot());
        Assert.False(store.DeleteEntry(second.Id));
    }

    [Fact]
    public void Missing_or_corrupt_file_loads_defaults()
    {
        var store = new EntryStore(_tempDirectory);
        Assert.Empty(store.GetEntriesSnapshot());
        Assert.Empty(store.GetSettings());
        Assert.Empty(store.GetState());

        Directory.CreateDirectory(_tempDirectory);
        File.WriteAllText(Path.Combine(_tempDirectory, "quickopen.json"), "this is not json");
        var corrupted = new EntryStore(_tempDirectory);
        Assert.Empty(corrupted.GetEntriesSnapshot());
        Assert.Empty(corrupted.GetSettings());
        Assert.Empty(corrupted.GetState());
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_survives_next_save()
    {
        Directory.CreateDirectory(_tempDirectory);
        var path = Path.Combine(_tempDirectory, "quickopen.json");
        const string corrupt = "{ \"entries\": [ broken";
        const string secondCorrupt = "{ \"entries\": [ also broken";
        File.WriteAllText(path, corrupt, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var store = new EntryStore(_tempDirectory);

        Assert.False(File.Exists(path));
        var backup = Assert.Single(Directory.GetFiles(_tempDirectory, "quickopen.json.corrupt-*"));
        Assert.Matches(@"^quickopen\.json\.corrupt-\d{8}-\d{6}(-\d+)?$", Path.GetFileName(backup));
        Assert.Equal(corrupt, File.ReadAllText(backup));

        store.AddEntry(new Entry { Name = "A", Target = "a", Aliases = [] });
        Assert.True(File.Exists(path));
        Assert.Equal(corrupt, File.ReadAllText(backup));

        File.WriteAllText(path, secondCorrupt, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var secondStore = new EntryStore(_tempDirectory);
        secondStore.AddEntry(new Entry { Name = "B", Target = "b", Aliases = [] });

        var backups = Directory.GetFiles(_tempDirectory, "quickopen.json.corrupt-*");
        Assert.Equal(2, backups.Length);
        Assert.Contains(backups, file => File.ReadAllText(file) == corrupt);
        Assert.Contains(backups, file => File.ReadAllText(file) == secondCorrupt);
    }

    [Fact]
    public void Legacy_json_is_migrated_into_settings_and_state()
    {
        Directory.CreateDirectory(_tempDirectory);
        var lastUsed = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        File.WriteAllText(
            Path.Combine(_tempDirectory, "quickopen.json"),
            """
            {
              "version": 1,
              "parameters": { "halfLifeDays": 5, "boostCapPercent": 15 },
              "entries": [
                {
                  "id": "legacy-1",
                  "name": "加速",
                  "target": "C:\\Tools\\Watt Toolkit.lnk",
                  "aliases": ["js", "jiasu"],
                  "icon": "C:\\icons\\watt.png",
                  "usageCount": 8,
                  "lastUsedUtc": "2026-12-12T12:00:00Z"
                },
                {
                  "id": "legacy-2",
                  "name": "微信",
                  "target": "C:\\WeChat.lnk",
                  "aliases": [],
                  "icon": "",
                  "usageCount": 0,
                  "lastUsedUtc": null
                }
              ]
            }
            """);

        var store = new EntryStore(_tempDirectory);

        var entries = store.GetEntriesSnapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("legacy-1", entries[0].Id);
        Assert.Equal("加速", entries[0].Name);
        Assert.Equal(@"C:\Tools\Watt Toolkit.lnk", entries[0].Target);
        Assert.Equal(["js", "jiasu"], entries[0].Aliases);
        Assert.Equal(@"C:\icons\watt.png", entries[0].Icon);
        Assert.Equal("legacy-2", entries[1].Id);
        Assert.Equal("微信", entries[1].Name);

        var engine = new DefaultMatchEngine();
        engine.LoadSettings(store.GetSettings());
        var saved = engine.SaveSettings();
        Assert.Equal(5, saved["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(15, saved["boostCapPercent"]!.GetValue<double>());
        Assert.Equal(50, saved["fuzzyThresholdPercent"]!.GetValue<double>());
        Assert.Equal(8, engine.GetUsageDisplay(store.GetState(), "legacy-1")!.Value, 6);
        Assert.Null(engine.GetUsageDisplay(store.GetState(), "legacy-2"));
        var decayed = engine.RecordUse(store.GetState(), "legacy-1", lastUsed.AddDays(5));
        Assert.Equal(5, engine.GetUsageDisplay(decayed, "legacy-1")!.Value, 6);

        var root = JsonNode.Parse(File.ReadAllText(store.DataFilePath))!.AsObject();
        Assert.False(root["entries"]![0]!.AsObject().ContainsKey("usageCount"));
        Assert.False(root["entries"]![0]!.AsObject().ContainsKey("lastUsedUtc"));
        Assert.Equal(5, root["match"]!["settings"]!["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(8, root["match"]!["state"]!["entries"]!["legacy-1"]!["usageCount"]!.GetValue<double>());

        var reloaded = new EntryStore(_tempDirectory);
        Assert.Equal("加速", reloaded.GetEntriesSnapshot()[0].Name);
        Assert.Equal(8, reloaded.GetState()["entries"]!["legacy-1"]!["usageCount"]!.GetValue<double>());
    }

    [Fact]
    public void Missing_fuzzy_threshold_in_old_json_falls_back_to_default()
    {
        Directory.CreateDirectory(_tempDirectory);
        File.WriteAllText(
            Path.Combine(_tempDirectory, "quickopen.json"),
            """
            {
              "version": 1,
              "parameters": { "halfLifeDays": 5, "boostCapPercent": 15 },
              "entries": []
            }
            """);

        var store = new EntryStore(_tempDirectory);
        var engine = new DefaultMatchEngine();
        engine.LoadSettings(store.GetSettings());
        var saved = engine.SaveSettings();

        Assert.Equal(5, saved["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(15, saved["boostCapPercent"]!.GetValue<double>());
        Assert.Equal(50, saved["fuzzyThresholdPercent"]!.GetValue<double>());
    }

    [Fact]
    public void Settings_and_state_are_isolated_clones_and_persisted()
    {
        var store = new EntryStore(_tempDirectory);
        var settings = new JsonObject { ["halfLifeDays"] = 3, ["boostCapPercent"] = 30 };
        var state = new JsonObject { ["entries"] = new JsonObject { ["a"] = new JsonObject { ["usageCount"] = 2 } } };

        store.SetSettings(settings);
        store.SetState(state);
        settings["halfLifeDays"] = 99;
        state["entries"]!["a"]!["usageCount"] = 99;
        state["entries"]!["a"]!["extra"] = true;

        var storedSettings = store.GetSettings();
        var storedState = store.GetState();
        Assert.Equal(3, storedSettings["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(2, storedState["entries"]!["a"]!["usageCount"]!.GetValue<double>());
        Assert.Null(storedState["entries"]!["a"]!["extra"]);

        storedSettings["halfLifeDays"] = 88;
        storedState["entries"]!["a"]!["usageCount"] = 88;
        var reloaded = new EntryStore(_tempDirectory);
        Assert.Equal(3, reloaded.GetSettings()["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(2, reloaded.GetState()["entries"]!["a"]!["usageCount"]!.GetValue<double>());
    }

    [Fact]
    public void Changed_event_is_raised_on_mutations()
    {
        var store = new EntryStore(_tempDirectory);
        var count = 0;
        store.Changed += (_, _) => count++;

        var entry = store.AddEntry(new Entry { Name = "A", Target = "a", Aliases = ["a"] });
        store.UpdateEntry(entry);
        store.SetSettings(new JsonObject());
        store.SetState(new JsonObject());
        store.DeleteEntry(entry.Id);

        Assert.Equal(5, count);
    }
}

public class EntryInputTests
{
    [Fact]
    public void Create_from_path_uses_file_stem_or_folder_name_and_leaves_aliases_empty()
    {
        var file = EntryInput.CreateFromPath(@"C:\Tools\Rayburst.lnk");
        Assert.Equal("Rayburst", file.Name);
        Assert.Equal(@"C:\Tools\Rayburst.lnk", file.Target);
        Assert.Empty(file.Aliases);

        var directory = EntryInput.CreateFromPath(@"C:\Program Files\Some Folder");
        Assert.Equal("Some Folder", directory.Name);
        Assert.Equal(@"C:\Program Files\Some Folder", directory.Target);
        Assert.Empty(directory.Aliases);
    }
}
