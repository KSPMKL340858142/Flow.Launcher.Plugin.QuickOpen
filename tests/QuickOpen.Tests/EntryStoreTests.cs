using System.IO;
using System.Text;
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
    public void Json_roundtrip_preserves_entries_and_parameters_without_bom()
    {
        var store = new EntryStore(_tempDirectory);
        store.SetParameters(new MatchParameters { HalfLifeDays = 3, BoostCapPercent = 30, FuzzyThresholdPercent = 35 });
        var lastUsed = new DateTime(2026, 12, 19, 1, 2, 3, DateTimeKind.Utc);
        var added = store.AddEntry(new Entry
        {
            Name = "加速",
            Target = @"C:\Tools\Watt Toolkit.lnk",
            Aliases = ["加速", "js", "jiasu"],
            Icon = @"C:\icons\watt.png",
            UsageCount = 2.5,
            LastUsedUtc = lastUsed
        });

        var bytes = File.ReadAllBytes(store.DataFilePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        var json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"name\": \"加速\"", json);
        Assert.Contains("\"aliases\"", json);

        var reloaded = new EntryStore(_tempDirectory);
        var entry = Assert.Single(reloaded.GetEntriesSnapshot());
        Assert.Equal(added.Id, entry.Id);
        Assert.Equal("加速", entry.Name);
        Assert.Equal(@"C:\Tools\Watt Toolkit.lnk", entry.Target);
        Assert.Equal(["加速", "js", "jiasu"], entry.Aliases);
        Assert.Equal(@"C:\icons\watt.png", entry.Icon);
        Assert.Equal(2.5, entry.UsageCount);
        Assert.Equal(lastUsed, entry.LastUsedUtc);

        var parameters = reloaded.GetParameters();
        Assert.Equal(3, parameters.HalfLifeDays);
        Assert.Equal(30, parameters.BoostCapPercent);
        Assert.Equal(35, parameters.FuzzyThresholdPercent);
    }

    [Fact]
    public void Crud_supports_duplicate_targets_and_preserves_usage_on_edit()
    {
        var store = new EntryStore(_tempDirectory);
        var first = store.AddEntry(new Entry { Name = "One", Target = "C:\\same.exe", Aliases = ["one", "one"] });
        var second = store.AddEntry(new Entry { Name = "Two", Target = "C:\\same.exe", Aliases = ["two"] });

        var snapshot = store.GetEntriesSnapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.Equal(["one", "one"], snapshot[0].Aliases);

        store.UpdateUsage(first.Id, 7, new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc));
        var updated = store.GetEntrySnapshot(first.Id)!;
        updated.Name = "One Edited";
        updated.Target = "C:\\changed.exe";
        updated.Aliases = ["o", "one2"];
        updated.Icon = "C:\\i.ico";
        updated.UsageCount = 999;
        Assert.True(store.UpdateEntry(updated));

        var afterEdit = store.GetEntrySnapshot(first.Id)!;
        Assert.Equal("One Edited", afterEdit.Name);
        Assert.Equal("C:\\changed.exe", afterEdit.Target);
        Assert.Equal(["o", "one2"], afterEdit.Aliases);
        Assert.Equal("C:\\i.ico", afterEdit.Icon);
        Assert.Equal(7, afterEdit.UsageCount);

        Assert.True(store.DeleteEntry(second.Id));
        Assert.Single(store.GetEntriesSnapshot());
        Assert.False(store.DeleteEntry(second.Id));
    }

    [Fact]
    public void Missing_or_corrupt_file_loads_defaults()
    {
        var store = new EntryStore(_tempDirectory);
        Assert.Empty(store.GetEntriesSnapshot());
        Assert.Equal(MatchParameters.DefaultHalfLifeDays, store.GetParameters().HalfLifeDays);

        Directory.CreateDirectory(_tempDirectory);
        File.WriteAllText(Path.Combine(_tempDirectory, "quickopen.json"), "this is not json");
        var corrupted = new EntryStore(_tempDirectory);
        Assert.Empty(corrupted.GetEntriesSnapshot());
        Assert.Equal(MatchParameters.DefaultBoostCapPercent, corrupted.GetParameters().BoostCapPercent);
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

        Assert.Equal(5, store.GetParameters().HalfLifeDays);
        Assert.Equal(15, store.GetParameters().BoostCapPercent);
        Assert.Equal(MatchParameters.DefaultFuzzyThresholdPercent, store.GetParameters().FuzzyThresholdPercent);
    }

    [Fact]
    public void Set_parameters_clamps_values_and_persists()
    {
        var store = new EntryStore(_tempDirectory);
        store.SetParameters(new MatchParameters { HalfLifeDays = -5, BoostCapPercent = 999, FuzzyThresholdPercent = 999 });

        var reloaded = new EntryStore(_tempDirectory);
        Assert.Equal(1, reloaded.GetParameters().HalfLifeDays);
        Assert.Equal(100, reloaded.GetParameters().BoostCapPercent);
        Assert.Equal(100, reloaded.GetParameters().FuzzyThresholdPercent);
    }

    [Fact]
    public void Changed_event_is_raised_on_mutations()
    {
        var store = new EntryStore(_tempDirectory);
        var count = 0;
        store.Changed += (_, _) => count++;

        var entry = store.AddEntry(new Entry { Name = "A", Target = "a", Aliases = ["a"] });
        store.UpdateEntry(entry);
        store.SetParameters(new MatchParameters());
        store.UpdateUsage(entry.Id, 2, DateTime.UtcNow);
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
