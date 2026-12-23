using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace QuickOpen.Tests;

public sealed class StageD2Fix1Tests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "QuickOpenStageD2Fix1", Guid.NewGuid().ToString("N"));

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

    private static string[] NoCorruptBackups(string dir) =>
        Directory.GetFiles(dir, "quickopen.json.corrupt-*");

    [Fact]
    public void Stale_snapshot_cannot_repopulate_alias_cache_after_content_change()
    {
        var store = new EntryStore(NewDir("stale-snapshot"));
        var engine = new DefaultMatchEngine();
        store.ContentChanged += (_, _) => engine.ClearCaches();
        var entry = store.AddEntry(new Entry { Name = "Zxcvb", Target = "t", Aliases = ["qwrtypsdfg"] });
        var stale = store.GetEntriesSnapshot();

        Assert.NotEmpty(engine.Rank("qwrtypsdfg", stale, new JsonObject(), Now));

        var updated = store.GetEntrySnapshot(entry.Id)!;
        updated.Aliases = ["zxcvbnmklj"];
        Assert.True(store.UpdateEntry(updated));

        Assert.NotEmpty(engine.Rank("qwrtypsdfg", stale, new JsonObject(), Now));

        var fresh = store.GetEntriesSnapshot();
        var newHits = engine.Rank("zxcvbnmklj", fresh, new JsonObject(), Now);
        Assert.Equal(entry.Id, Assert.Single(newHits).EntryId);
        Assert.Empty(engine.Rank("qwrtypsdfg", fresh, new JsonObject(), Now));
    }

    [Fact]
    public void Renamed_entry_does_not_keep_stale_name_alias_in_cache()
    {
        var store = new EntryStore(NewDir("stale-name"));
        var engine = new DefaultMatchEngine();
        store.ContentChanged += (_, _) => engine.ClearCaches();
        var entry = store.AddEntry(new Entry { Name = "OldName", Target = "t", Aliases = [] });
        var stale = store.GetEntriesSnapshot();

        Assert.NotEmpty(engine.Rank("oldname", stale, new JsonObject(), Now));

        var updated = store.GetEntrySnapshot(entry.Id)!;
        updated.Name = "Zxcvb";
        Assert.True(store.UpdateEntry(updated));

        Assert.NotEmpty(engine.Rank("oldname", stale, new JsonObject(), Now));

        var fresh = store.GetEntriesSnapshot();
        Assert.Equal(entry.Id, Assert.Single(engine.Rank("zxcvb", fresh, new JsonObject(), Now)).EntryId);
        Assert.Empty(engine.Rank("oldname", fresh, new JsonObject(), Now));
    }

    [Fact]
    public void Structural_field_type_mismatches_keep_usable_entries_without_backup()
    {
        var stringVersionDir = NewDir("bad-version");
        var stringVersion = StoreFromJson(stringVersionDir, """
            {
              "version": "two",
              "entries": [
                {"id":"a","name":"Alpha","target":"t1","aliases":["al"]}
              ],
              "match": { "settings": { "halfLifeDays": 5 }, "state": { "entries": { "a": { "usageCount": 2 } } } }
            }
            """);
        Assert.Equal("Alpha", Assert.Single(stringVersion.GetEntriesSnapshot()).Name);
        Assert.Equal(5, stringVersion.GetSettings()["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(2, stringVersion.GetState()["entries"]!["a"]!["usageCount"]!.GetValue<double>());
        Assert.Empty(NoCorruptBackups(stringVersionDir));
        Assert.Null(stringVersion.CorruptBackupPath);
        Assert.NotNull(stringVersion.LoadNotice);

        var badMatchDir = NewDir("bad-match");
        var badMatch = StoreFromJson(badMatchDir, """
            {
              "version": 2,
              "entries": [
                {"id":"a","name":"Alpha","target":"t1","aliases":["al"]}
              ],
              "match": 5
            }
            """);
        Assert.Equal("a", Assert.Single(badMatch.GetEntriesSnapshot()).Id);
        Assert.Empty(badMatch.GetSettings());
        Assert.Empty(badMatch.GetState());
        Assert.Empty(NoCorruptBackups(badMatchDir));
        Assert.NotNull(badMatch.LoadNotice);

        var badEntriesDir = NewDir("bad-entries");
        const string badEntriesJson = """
            {
              "version": 2,
              "entries": { "id": "a" },
              "match": { "settings": {}, "state": {} }
            }
            """;
        var badEntriesPath = Path.Combine(badEntriesDir, "quickopen.json");
        var badEntries = StoreFromJson(badEntriesDir, badEntriesJson);
        Assert.Empty(badEntries.GetEntriesSnapshot());
        Assert.Empty(NoCorruptBackups(badEntriesDir));
        Assert.NotNull(badEntries.LoadNotice);
        Assert.True(File.Exists(badEntriesPath));
        Assert.Equal(badEntriesJson, File.ReadAllText(badEntriesPath));

        var badStateDir = NewDir("bad-state");
        var badState = StoreFromJson(badStateDir, """
            {
              "version": 2,
              "entries": [
                {"id":"a","name":"Alpha","target":"t1","aliases":["al"]}
              ],
              "match": { "settings": { "halfLifeDays": 4 }, "state": 5 }
            }
            """);
        Assert.Equal("a", Assert.Single(badState.GetEntriesSnapshot()).Id);
        Assert.Equal(4, badState.GetSettings()["halfLifeDays"]!.GetValue<double>());
        Assert.Empty(badState.GetState());
        Assert.Empty(NoCorruptBackups(badStateDir));
        Assert.NotNull(badState.LoadNotice);
    }

    [Fact]
    public void Unreadable_entries_are_skipped_and_counted_without_backup()
    {
        var dir = NewDir("skip-current");
        var store = StoreFromJson(dir, """
            {
              "version": 2,
              "entries": [
                {"id":"ok","name":"Ok","target":"t","aliases":["ok"]},
                {"id":"bad","name":"Bad","aliases":5},
                "not-an-object"
              ],
              "match": { "settings": {}, "state": {} }
            }
            """);
        Assert.Equal("ok", Assert.Single(store.GetEntriesSnapshot()).Id);
        Assert.Equal(2, store.SkippedEntryCount);
        Assert.NotNull(store.LoadNotice);
        Assert.Empty(NoCorruptBackups(dir));

        var legacyDir = NewDir("skip-legacy");
        const string legacyJson = """
            {
              "version": 1,
              "parameters": {},
              "entries": [
                {"id":"legacy-1","name":"Ok","target":"t","aliases":["ok"],"usageCount":1},
                {"id":"legacy-2","name":"Bad","aliases":"not-an-array"}
              ]
            }
            """;
        var legacyPath = Path.Combine(legacyDir, "quickopen.json");
        var legacyStore = StoreFromJson(legacyDir, legacyJson);
        Assert.Equal("legacy-1", Assert.Single(legacyStore.GetEntriesSnapshot()).Id);
        Assert.Equal(1, legacyStore.SkippedEntryCount);
        Assert.NotNull(legacyStore.LoadNotice);
        Assert.Empty(NoCorruptBackups(legacyDir));
        Assert.Equal(legacyJson, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void Syntax_corruption_still_backs_up_and_exposes_notice()
    {
        var dir = NewDir("syntax-corrupt");
        var store = StoreFromJson(dir, "{ \"entries\": [ broken");
        Assert.Empty(store.GetEntriesSnapshot());
        var backup = Assert.Single(NoCorruptBackups(dir));
        Assert.Equal(backup, store.CorruptBackupPath);
        Assert.NotNull(store.LoadNotice);
        Assert.Equal("{ \"entries\": [ broken", File.ReadAllText(backup));
    }

    [Fact]
    public void Overlong_query_returns_no_results_and_exact_limit_still_matches()
    {
        var engine = new DefaultMatchEngine();
        var entries = new List<Entry>
        {
            new() { Id = "long-alias", Name = "Long Alias", Target = "t", Aliases = [new string('a', 200)] }
        };

        var stopwatch = Stopwatch.StartNew();
        var overlong = engine.Rank(new string('a', 5000), entries, new JsonObject(), Now);
        stopwatch.Stop();

        Assert.Empty(overlong);
        Assert.Empty(engine.Rank(new string('a', DefaultMatchEngine.MaxQueryLength + 1), entries, new JsonObject(), Now));
        Assert.NotEmpty(engine.Rank(new string('a', DefaultMatchEngine.MaxQueryLength), entries, new JsonObject(), Now));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"overlong query took {stopwatch.Elapsed}");
    }

    [Fact]
    public void Overlong_aliases_are_truncated_and_scored_within_bounded_time()
    {
        var engine = new DefaultMatchEngine();
        var entries = new List<Entry>
        {
            new() { Id = "ascii", Name = "Ascii", Target = "t", Aliases = ["tool" + new string('x', 500)] },
            new() { Id = "cjk", Name = "Cjk", Target = "t", Aliases = [new string('加', 400)] },
            new() { Id = "plain", Name = "Plain", Target = "t", Aliases = ["jiasu"] }
        };

        var stopwatch = Stopwatch.StartNew();
        var prefixHits = engine.Rank("tool", entries, new JsonObject(), Now);
        var longCjkHits = engine.Rank(new string('加', 60), entries, new JsonObject(), Now);
        var nonPrefix = engine.Rank(new string('q', 60), entries, new JsonObject(), Now);
        stopwatch.Stop();

        Assert.Contains(prefixHits, hit => hit.EntryId == "ascii" && hit.Tier == MatchTier.Prefix);
        Assert.Contains(longCjkHits, hit => hit.EntryId == "cjk" && hit.MatchedAlias == new string('加', 400));
        Assert.DoesNotContain(nonPrefix, hit => hit.EntryId == "plain");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"long alias queries took {stopwatch.Elapsed}");
    }

    [Fact]
    public void Alignment_dp_gate_rejects_cell_products_above_limit()
    {
        var parameters = new MatchParameters();
        var blocks32 = Enumerable.Repeat("a", 32).ToArray();
        var blocks33 = Enumerable.Repeat("a", 33).ToArray();
        var blocks65 = Enumerable.Repeat("a", 65).ToArray();
        var blocks16 = Enumerable.Repeat("a", 16).ToArray();

        Assert.Null(AlignmentScorer.ScoreAlignment(blocks33, blocks32, 0, parameters));
        Assert.Null(AlignmentScorer.ScoreAlignment(blocks32, blocks33, 0, parameters));
        Assert.Null(AlignmentScorer.ScoreAlignment(blocks16, blocks65, 0, parameters));
        Assert.NotNull(AlignmentScorer.ScoreAlignment(blocks32, blocks32, 0, parameters));
    }

    [Fact]
    public void Load_failure_can_recover_via_TryReload_after_file_unlocked()
    {
        var dir = NewDir("reload");
        var original = new EntryStore(dir);
        original.AddEntry(new Entry { Name = "Keep", Target = "t", Aliases = ["keep"] });
        var file = Path.Combine(dir, "quickopen.json");
        var originalContent = File.ReadAllText(file);

        EntryStore blocked;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            blocked = new EntryStore(dir);
            Assert.True(blocked.IsLoadFailed);
            Assert.Empty(blocked.GetEntriesSnapshot());
            Assert.False(blocked.TryReload());
            Assert.True(blocked.IsLoadFailed);
        }

        Assert.True(blocked.IsLoadFailed);
        Assert.Equal(originalContent, File.ReadAllText(file));

        Assert.True(blocked.TryReload());
        Assert.False(blocked.IsLoadFailed);
        Assert.Equal("Keep", Assert.Single(blocked.GetEntriesSnapshot()).Name);

        blocked.AddEntry(new Entry { Name = "New", Target = "t2", Aliases = ["new"] });
        Assert.Equal(2, blocked.GetEntriesSnapshot().Count);
        Assert.Equal(2, new EntryStore(dir).GetEntriesSnapshot().Count);
    }

    [Fact]
    public void TryReload_is_a_noop_when_store_is_healthy()
    {
        var store = new EntryStore(NewDir("healthy"));
        store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });

        Assert.False(store.IsLoadFailed);
        Assert.True(store.TryReload());
        Assert.False(store.IsLoadFailed);
        Assert.Single(store.GetEntriesSnapshot());
    }
}
