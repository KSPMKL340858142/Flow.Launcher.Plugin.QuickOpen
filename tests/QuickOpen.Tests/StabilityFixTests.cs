using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Querying;
using Flow.Launcher.Plugin.QuickOpen.Storage;
using Xunit.Abstractions;

namespace QuickOpen.Tests;

public sealed class StabilityFixTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "QuickOpenStabilityFix", Guid.NewGuid().ToString("N"));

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

    private static void AssertSaveException(Exception ex)
    {
        Assert.True(ex is IOException or UnauthorizedAccessException or InvalidOperationException, ex.GetType().FullName);
    }

    [Fact]
    public void Duplicate_ids_are_made_unique_on_load_and_add()
    {
        var dir = NewDir("dup-current");
        File.WriteAllText(
            Path.Combine(dir, "quickopen.json"),
            """
            {
              "version": 2,
              "entries": [
                {"id":"dup","name":"Alpha","target":"t1","aliases":["foo"]},
                {"id":"dup","name":"Beta","target":"t2","aliases":["bar"]}
              ],
              "match": { "state": { "entries": { "dup": { "usageCount": 3 } } } }
            }
            """,
            new UTF8Encoding(false));
        var store = new EntryStore(dir);
        var entries = store.GetEntriesSnapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("dup", entries[0].Id);
        Assert.NotEqual(entries[0].Id, entries[1].Id);
        Assert.Equal(2, entries.Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count());

        var fooHits = new DefaultMatchEngine().Rank("foo", entries, store.GetState(), Now);
        Assert.Equal(entries[0].Id, Assert.Single(fooHits).EntryId);
        var barHits = new DefaultMatchEngine().Rank("bar", entries, store.GetState(), Now);
        Assert.NotEmpty(barHits);
        Assert.Equal(entries[1].Id, barHits[0].EntryId);
        Assert.Equal("bar", barHits[0].MatchedAlias);
        Assert.Equal(3, new DefaultMatchEngine().GetUsageDisplay(store.GetState(), "dup")!.Value, 6);

        var added = store.AddEntry(new Entry { Id = "dup", Name = "Gamma", Target = "t3", Aliases = ["baz"] });
        Assert.NotEqual("dup", added.Id);
        Assert.Equal(3, store.GetEntriesSnapshot().Count);
        Assert.Equal(3, store.GetEntriesSnapshot().Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count());

        var legacyDir = NewDir("dup-legacy");
        File.WriteAllText(
            Path.Combine(legacyDir, "quickopen.json"),
            """
            {
              "version": 1,
              "parameters": {},
              "entries": [
                {"id":"old","name":"First","target":"t1","aliases":["aa"],"usageCount":5},
                {"id":"old","name":"Second","target":"t2","aliases":["bb"],"usageCount":0}
              ]
            }
            """,
            new UTF8Encoding(false));
        var legacyStore = new EntryStore(legacyDir);
        var legacyEntries = legacyStore.GetEntriesSnapshot();
        Assert.Equal(2, legacyEntries.Count);
        Assert.Equal("old", legacyEntries[0].Id);
        Assert.NotEqual("old", legacyEntries[1].Id);
        Assert.Equal(5, new DefaultMatchEngine().GetUsageDisplay(legacyStore.GetState(), "old")!.Value, 6);
    }

    [Fact]
    public void Load_failure_refuses_to_overwrite_original_file()
    {
        var dir = NewDir("load-failure");
        var original = new EntryStore(dir);
        original.AddEntry(new Entry { Name = "Keep", Target = "t", Aliases = ["keep"] });
        var file = Path.Combine(dir, "quickopen.json");
        var originalContent = File.ReadAllText(file);

        EntryStore blocked;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            blocked = new EntryStore(dir);
            Assert.Empty(blocked.GetEntriesSnapshot());
        }

        var ex = Assert.Throws<InvalidOperationException>(() =>
            blocked.AddEntry(new Entry { Name = "New", Target = "t", Aliases = ["new"] }));
        Assert.Contains("refusing to overwrite", ex.Message);
        Assert.Empty(blocked.GetEntriesSnapshot());
        Assert.Equal(originalContent, File.ReadAllText(file));
    }

    [Fact]
    public void Save_failure_rolls_back_mutations_and_skips_events()
    {
        var dir = NewDir("save-failure");
        var store = new EntryStore(dir);
        var first = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        var changed = 0;
        var contentChanged = 0;
        store.Changed += (_, _) => changed++;
        store.ContentChanged += (_, _) => contentChanged++;

        using (new FileStream(Path.Combine(dir, "quickopen.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var addEx = Assert.ThrowsAny<Exception>(() =>
                store.AddEntry(new Entry { Name = "Beta", Target = "b", Aliases = ["b"] }));
            AssertSaveException(addEx);
            Assert.Single(store.GetEntriesSnapshot());

            var updated = first.Clone();
            updated.Name = "Changed";
            var updateEx = Assert.ThrowsAny<Exception>(() => store.UpdateEntry(updated));
            AssertSaveException(updateEx);
            Assert.Equal("Alpha", store.GetEntrySnapshot(first.Id)!.Name);

            var deleteEx = Assert.ThrowsAny<Exception>(() => store.DeleteEntry(first.Id));
            AssertSaveException(deleteEx);
            Assert.Single(store.GetEntriesSnapshot());

            var stateEx = Assert.ThrowsAny<Exception>(() => store.SetState(new JsonObject { ["entries"] = new JsonObject() }));
            AssertSaveException(stateEx);
            Assert.Empty(store.GetState());

            var settingsEx = Assert.ThrowsAny<Exception>(() => store.SetSettings(new JsonObject { ["halfLifeDays"] = 3 }));
            AssertSaveException(settingsEx);
            Assert.Empty(store.GetSettings());

            Assert.Equal(0, changed);
            Assert.Equal(0, contentChanged);
        }

        Assert.Single(new EntryStore(dir).GetEntriesSnapshot());
    }

    [Fact]
    public async Task Concurrent_open_updates_usage_without_loss()
    {
        var dir = NewDir("concurrent-open");
        var store = new EntryStore(dir);
        var entry = store.AddEntry(new Entry { Name = "Race", Target = "t", Aliases = ["race"] });
        var engine = new DefaultMatchEngine();
        var barrier = new Barrier(2);
        var service = new QueryService(store, engine, _ =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(5));
            return true;
        });

        await Task.WhenAll(
            Task.Run(() => service.Open(entry.Id, Now)),
            Task.Run(() => service.Open(entry.Id, Now)));

        Assert.Equal(2, engine.GetUsageDisplay(store.GetState(), entry.Id)!.Value, 6);
    }

    [Fact]
    public void Lone_surrogates_are_ignored_and_emoji_preserved()
    {
        var engine = new DefaultMatchEngine();
        var entry = new Entry { Id = "emoji", Name = "Emoji", Target = "t", Aliases = ["😀测试"] };

        Assert.Empty(engine.Rank("\uD800", [entry], new JsonObject(), Now));
        Assert.Equal(string.Empty, AliasIndex.Normalize("\uD800"));
        Assert.Equal(string.Empty, AliasIndex.NormalizeWithWordStarts("\uD800").Normalized);
        Assert.Equal("a测试", AliasIndex.Normalize("\uD800a测试\uDC00"));

        var normalized = AliasIndex.Normalize("😀测试");
        Assert.NotEmpty(normalized);
        Assert.Contains("😀", normalized);
    }

    [Fact]
    public void Null_entry_fields_are_tolerated_and_sanitized()
    {
        var clone = new Entry { Name = null!, Aliases = null! }.Clone();
        Assert.Empty(clone.Aliases);

        var engine = new DefaultMatchEngine();
        Assert.Empty(engine.Rank("x", [new Entry { Id = null!, Name = "x", Aliases = ["x"] }], new JsonObject(), Now));
        var hits = engine.Rank("x", [new Entry { Id = "n", Name = null!, Aliases = ["x"] }], new JsonObject(), Now);
        Assert.Equal("n", Assert.Single(hits).EntryId);

        var store = new EntryStore(NewDir("null-fields"));
        var added = store.AddEntry(new Entry { Id = null!, Name = null!, Target = null!, Icon = null!, Aliases = null! });
        Assert.False(string.IsNullOrWhiteSpace(added.Id));
        Assert.Equal(string.Empty, added.Name);
        Assert.Equal(string.Empty, added.Target);
        Assert.Equal(string.Empty, added.Icon);
        Assert.Empty(added.Aliases);
    }

    [Fact]
    public void Content_changed_does_not_fire_for_state_only_updates()
    {
        var store = new EntryStore(NewDir("events"));
        var changed = 0;
        var contentChanged = 0;
        store.Changed += (_, _) => changed++;
        store.ContentChanged += (_, _) => contentChanged++;

        var entry = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        Assert.Equal(1, changed);
        Assert.Equal(1, contentChanged);

        var updated = entry.Clone();
        updated.Name = "Alpha 2";
        Assert.True(store.UpdateEntry(updated));
        Assert.Equal(2, changed);
        Assert.Equal(2, contentChanged);

        store.SetSettings(new JsonObject { ["halfLifeDays"] = 3 });
        Assert.Equal(3, changed);
        Assert.Equal(3, contentChanged);

        store.SetState(new JsonObject { ["entries"] = new JsonObject() });
        Assert.Equal(4, changed);
        Assert.Equal(3, contentChanged);

        store.UpdateState(state =>
        {
            state["recorded"] = true;
            return state;
        });
        Assert.Equal(5, changed);
        Assert.Equal(3, contentChanged);

        Assert.True(store.DeleteEntry(entry.Id));
        Assert.Equal(6, changed);
        Assert.Equal(4, contentChanged);
    }

    [Fact]
    public void Save_uses_unique_temp_file_and_leaves_no_temp_artifacts()
    {
        var dir = NewDir("temp-file");
        var store = new EntryStore(dir);
        store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });

        var files = Directory.GetFiles(dir).Select(Path.GetFileName).ToList();
        Assert.Equal(["quickopen.json"], files);
    }
}
