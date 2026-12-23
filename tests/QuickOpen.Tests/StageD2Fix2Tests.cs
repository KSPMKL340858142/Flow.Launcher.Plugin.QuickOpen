using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Querying;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace QuickOpen.Tests;

public sealed class StageD2Fix2Tests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "QuickOpenStageD2Fix2", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string NewDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static EntryStore StoreFromJson(string dir, string json)
    {
        File.WriteAllText(Path.Combine(dir, "quickopen.json"), json, new UTF8Encoding(false));
        return new EntryStore(dir);
    }

    [Fact]
    public void Legacy_duplicate_ids_keep_usage_for_each_entry()
    {
        var dir = NewDir("legacy-dup-usage");
        var store = StoreFromJson(dir, """
            {
              "version": 1,
              "parameters": {},
              "entries": [
                {"id":"old","name":"First","target":"t1","aliases":["aa"],"usageCount":5},
                {"id":"old","name":"Second","target":"t2","aliases":["bb"],"usageCount":7}
              ]
            }
            """);

        var entries = store.GetEntriesSnapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("old", entries[0].Id);
        Assert.NotEqual("old", entries[1].Id);
        var engine = new DefaultMatchEngine();
        var state = store.GetState();
        Assert.Equal(5, engine.GetUsageDisplay(state, entries[0].Id)!.Value, 6);
        Assert.Equal(7, engine.GetUsageDisplay(state, entries[1].Id)!.Value, 6);
        Assert.Equal(2, state["entries"]!.AsObject().Count);
    }

    [Fact]
    public void DamerauLevenshtein_handles_overflowing_matrix_size()
    {
        Assert.Equal(1, FuzzyMatcher.DamerauLevenshteinDistance("abc", "abd"));
        var left = new string('a', 46340);
        var right = new string('b', 46340);
        Assert.Equal(46340, FuzzyMatcher.DamerauLevenshteinDistance(left, right));
    }

    [Fact]
    public void DeleteEntry_removes_usage_state_key_for_deleted_entry()
    {
        var store = new EntryStore(NewDir("delete-state"));
        var first = store.AddEntry(new Entry { Name = "First", Target = "a", Aliases = ["a"] });
        var second = store.AddEntry(new Entry { Name = "Second", Target = "b", Aliases = ["b"] });
        store.SetState(new JsonObject
        {
            ["entries"] = new JsonObject
            {
                [first.Id] = new JsonObject { ["usageCount"] = 3 },
                [second.Id] = new JsonObject { ["usageCount"] = 4 },
                ["state-entry"] = new JsonObject { ["usageCount"] = 9 }
            },
            ["other"] = "keep"
        });

        Assert.True(store.DeleteEntry(first.Id));

        var state = store.GetState();
        var entriesState = state["entries"]!.AsObject();
        Assert.False(entriesState.ContainsKey(first.Id));
        Assert.True(entriesState.ContainsKey(second.Id));
        Assert.True(entriesState.ContainsKey("state-entry"));
        Assert.Equal("keep", state["other"]!.GetValue<string>());
    }

    [Fact]
    public void DeleteEntry_rolls_back_usage_state_when_save_fails()
    {
        var dir = NewDir("delete-state-rollback");
        var store = new EntryStore(dir);
        var entry = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        store.SetState(new JsonObject
        {
            ["entries"] = new JsonObject
            {
                [entry.Id] = new JsonObject { ["usageCount"] = 3 }
            }
        });

        using (new FileStream(store.DataFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<Exception>(() => store.DeleteEntry(entry.Id));
            Assert.Single(store.GetEntriesSnapshot());
            Assert.Equal(3, store.GetState()["entries"]![entry.Id]!["usageCount"]!.GetValue<double>());
        }

        Assert.True(store.DeleteEntry(entry.Id));
        Assert.False(store.GetState()["entries"]!.AsObject().ContainsKey(entry.Id));
    }

    [Fact]
    public void Open_does_not_write_usage_for_entry_deleted_during_launch()
    {
        var store = new EntryStore(NewDir("open-deleted"));
        var entry = store.AddEntry(new Entry { Name = "Race", Target = "t", Aliases = ["race"] });
        var engine = new DefaultMatchEngine();
        var service = new QueryService(store, engine, target =>
        {
            Assert.Equal("t", target);
            Assert.True(store.DeleteEntry(entry.Id));
            return true;
        });

        Assert.True(service.Open(entry.Id, Now));

        var state = store.GetState();
        Assert.Null(state["entries"]);
        Assert.Empty(store.GetEntriesSnapshot());
    }

    [Fact]
    public void Nested_UpdateState_throws_and_flag_resets()
    {
        var store = new EntryStore(NewDir("nested-update"));
        store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });

        store.UpdateState(state =>
        {
            state["outer"] = 1;
            var ex = Assert.Throws<InvalidOperationException>(() =>
                store.UpdateState(inner =>
                {
                    inner["inner"] = 1;
                    return inner;
                }));
            Assert.Contains("Nested", ex.Message);
            return state;
        });

        var afterOuter = store.GetState();
        Assert.Equal(1, afterOuter["outer"]!.GetValue<int>());
        Assert.Null(afterOuter["inner"]);

        store.UpdateState(state =>
        {
            state["after"] = true;
            return state;
        });
        Assert.True(store.GetState()["after"]!.GetValue<bool>());
    }

    [Fact]
    public void DeleteEntry_removes_associated_icon_file()
    {
        var dir = NewDir("delete-icon");
        var store = new EntryStore(dir);
        var entry = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        var iconsDir = Path.Combine(dir, "icons");
        Directory.CreateDirectory(iconsDir);
        var iconPath = Path.Combine(iconsDir, entry.Id + ".ico");
        var otherIconPath = Path.Combine(iconsDir, "someone-else.ico");
        File.WriteAllBytes(iconPath, [1, 2, 3]);
        File.WriteAllBytes(otherIconPath, [4, 5, 6]);

        Assert.True(store.DeleteEntry(entry.Id));

        Assert.False(File.Exists(iconPath));
        Assert.True(File.Exists(otherIconPath));
    }

    [Fact]
    public void Corrupt_backups_are_pruned_to_latest_five()
    {
        var dir = NewDir("prune-backups");
        var path = Path.Combine(dir, "quickopen.json");
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        EntryStore? lastStore = null;
        for (var i = 1; i <= 7; i++)
        {
            File.WriteAllText(path, $"corrupt-{i}", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, baseTime.AddMinutes(i));
            lastStore = new EntryStore(dir);
            Assert.NotNull(lastStore.LoadNotice);
            Assert.NotNull(lastStore.CorruptBackupPath);
        }

        var backups = Directory.GetFiles(dir, "quickopen.json.corrupt-*");
        Assert.Equal(5, backups.Length);
        Assert.Equal("corrupt-7", File.ReadAllText(lastStore!.CorruptBackupPath!));
        var contents = backups.Select(File.ReadAllText).OrderBy(text => text, StringComparer.Ordinal).ToList();
        Assert.Equal(["corrupt-3", "corrupt-4", "corrupt-5", "corrupt-6", "corrupt-7"], contents);
    }

    [Fact]
    public void Identity_state_update_skips_save_and_events()
    {
        var dir = NewDir("identity-update");
        var store = new EntryStore(dir);
        var entry = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        store.SetState(new JsonObject
        {
            ["entries"] = new JsonObject
            {
                [entry.Id] = new JsonObject { ["usageCount"] = 1 }
            }
        });
        store.SetSettings(new JsonObject { ["halfLifeDays"] = 3 });

        var changed = 0;
        var contentChanged = 0;
        store.Changed += (_, _) => changed++;
        store.ContentChanged += (_, _) => contentChanged++;
        var contentBefore = File.ReadAllText(store.DataFilePath);
        var writeTimeBefore = File.GetLastWriteTimeUtc(store.DataFilePath);

        store.UpdateState(state => state);

        Assert.Equal(0, changed);
        Assert.Equal(0, contentChanged);
        Assert.Equal(contentBefore, File.ReadAllText(store.DataFilePath));
        Assert.Equal(writeTimeBefore, File.GetLastWriteTimeUtc(store.DataFilePath));

        store.UpdateState(state =>
        {
            state["entries"]![entry.Id]!["usageCount"] = 2;
            return state;
        });

        Assert.Equal(1, changed);
        Assert.Equal(0, contentChanged);
        Assert.NotEqual(contentBefore, File.ReadAllText(store.DataFilePath));
        Assert.Equal(2, store.GetState()["entries"]![entry.Id]!["usageCount"]!.GetValue<double>());
    }

    [Fact]
    public void AliasIndex_caches_are_partitioned_by_max_length()
    {
        var index = new AliasIndex();

        var six = index.GetPrimaryAliasVariants("fangan", 6);
        var one = index.GetPrimaryAliasVariants("fangan", 1);

        Assert.Contains(six, blocks => blocks.Length == 2);
        Assert.All(one, blocks => Assert.Equal(6, blocks.Length));
        Assert.Equal(AliasClassifier.Pinyin, index.GetAliasType("fangan", 6));
        Assert.Equal(AliasClassifier.English, index.GetAliasType("fangan", 1));
        Assert.Equal(AliasClassifier.Pinyin, index.GetAliasType("fangan", 6));
        Assert.Contains(index.GetPrimaryAliasVariants("fangan", 6), blocks => blocks.Length == 2);
    }

    [Fact]
    public void Superseded_store_rejects_writes_and_keeps_data()
    {
        var dir = NewDir("superseded");
        var store = new EntryStore(dir);
        var entry = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        var contentBefore = File.ReadAllText(store.DataFilePath);

        store.MarkSuperseded();

        var addEx = Assert.Throws<InvalidOperationException>(() =>
            store.AddEntry(new Entry { Name = "Beta", Target = "b", Aliases = ["b"] }));
        Assert.Contains("superseded", addEx.Message);
        Assert.Single(store.GetEntriesSnapshot());

        var updated = store.GetEntrySnapshot(entry.Id)!;
        updated.Name = "Changed";
        var updateEx = Assert.Throws<InvalidOperationException>(() => store.UpdateEntry(updated));
        Assert.Contains("superseded", updateEx.Message);
        Assert.Equal("Alpha", store.GetEntrySnapshot(entry.Id)!.Name);
        Assert.Equal(contentBefore, File.ReadAllText(store.DataFilePath));

        var fresh = new EntryStore(dir);
        Assert.Equal("Alpha", Assert.Single(fresh.GetEntriesSnapshot()).Name);
        fresh.AddEntry(new Entry { Name = "Beta", Target = "b", Aliases = ["b"] });
        Assert.Equal(2, fresh.GetEntriesSnapshot().Count);
    }

    [Fact]
    public void Dead_code_helpers_are_removed()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Assert.Null(typeof(FuzzyMatcher).GetMethod("TryScoreFuzzyFallback", flags));
        Assert.Null(typeof(AliasIndex).GetMethod("GetAliasVariants", flags));
    }
}
