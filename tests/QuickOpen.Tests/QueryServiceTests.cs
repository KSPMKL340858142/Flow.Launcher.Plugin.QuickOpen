using System.IO;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Querying;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace QuickOpen.Tests;

public sealed class QueryServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "QuickOpenTests", Guid.NewGuid().ToString("N"));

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

    private static JsonObject StateWith(params (string Id, double Count, DateTime? LastUsed)[] usages)
    {
        var entries = new JsonObject();
        foreach (var (id, count, lastUsed) in usages)
        {
            var item = new JsonObject { ["usageCount"] = count };
            if (lastUsed is not null)
            {
                item["lastUsedUtc"] = JsonValue.Create(lastUsed.Value.ToUniversalTime());
            }

            entries[id] = item;
        }

        return new JsonObject { ["entries"] = entries };
    }

    [Fact]
    public void Empty_or_whitespace_query_returns_no_results()
    {
        var store = new EntryStore(_tempDirectory);
        store.AddEntry(new Entry { Name = "加速", Target = "x", Aliases = ["jiasu"] });
        var service = new QueryService(store, EngineFor(store), _ => true);

        Assert.Empty(service.Search(null));
        Assert.Empty(service.Search(""));
        Assert.Empty(service.Search("   "));
    }

    [Fact]
    public void Search_uses_store_entries_and_parameters()
    {
        var store = new EntryStore(_tempDirectory);
        var top = store.AddEntry(new Entry { Name = "Top", Target = "t", Aliases = ["js"] });
        var popular = store.AddEntry(new Entry { Name = "Zeta", Target = "z", Aliases = ["jiasu"] });
        var rare = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["jiasu"] });
        var engine = EngineFor(store);
        var service = new QueryService(store, engine, _ => true);
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

        store.SetState(StateWith((popular.Id, 50, null), (rare.Id, 1, null)));
        engine.LoadSettings(new JsonObject { ["boostCapPercent"] = 0 });
        var noBoost = service.Search("js", now);
        Assert.Equal(top.Id, noBoost[0].EntryId);
        Assert.Equal(rare.Id, noBoost[1].EntryId);

        engine.LoadSettings(new JsonObject { ["boostCapPercent"] = 20 });
        store.SetSettings(engine.SaveSettings());
        var boosted = service.Search("js", now);
        Assert.Equal(top.Id, boosted[0].EntryId);
        Assert.Equal(popular.Id, boosted[1].EntryId);
    }

    [Fact]
    public void Search_aligned_hit_is_unaffected_by_store_fuzzy_threshold()
    {
        var store = new EntryStore(_tempDirectory);
        store.AddEntry(new Entry { Name = "加速", Target = "x", Aliases = ["ajia"] });
        var engine = EngineFor(store);
        var service = new QueryService(store, engine, _ => true);

        var defaultMatched = Assert.Single(service.Search("ai"));
        Assert.Equal("ajia", defaultMatched.MatchedAlias);
        Assert.Equal(281.705, defaultMatched.Score, 3);
        engine.LoadSettings(new JsonObject { ["fuzzyThresholdPercent"] = 40 });
        store.SetSettings(engine.SaveSettings());
        var relaxed = Assert.Single(service.Search("ai"));
        Assert.Equal(defaultMatched.Score, relaxed.Score, 3);
    }

    [Fact]
    public void Open_launches_target_and_updates_usage_lazily()
    {
        var store = new EntryStore(_tempDirectory);
        var entry = store.AddEntry(new Entry
        {
            Name = "加速",
            Target = "https://example.com/",
            Aliases = ["jiasu"]
        });
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        store.SetState(StateWith((entry.Id, 8, now.AddDays(-7))));
        var engine = EngineFor(store);
        string? openedTarget = null;
        var service = new QueryService(store, engine, target =>
        {
            openedTarget = target;
            return true;
        });

        Assert.True(service.Open(entry.Id, now));

        Assert.Equal("https://example.com/", openedTarget);
        Assert.Equal(5, engine.GetUsageDisplay(store.GetState(), entry.Id)!.Value, 6);
        var lastUsed = store.GetState()["entries"]![entry.Id]!["lastUsedUtc"]!.GetValue<DateTime>().ToUniversalTime();
        Assert.Equal(now, lastUsed);

        Assert.True(service.Open(entry.Id, now.AddSeconds(1)));
        Assert.Equal(6, engine.GetUsageDisplay(store.GetState(), entry.Id)!.Value, 3);
    }

    [Fact]
    public void Open_does_not_update_usage_when_launch_fails_or_entry_missing()
    {
        var store = new EntryStore(_tempDirectory);
        var entry = store.AddEntry(new Entry { Name = "加速", Target = "missing", Aliases = ["jiasu"] });
        store.SetState(StateWith((entry.Id, 2, null)));
        var engine = EngineFor(store);
        var stateBefore = store.GetState().ToJsonString();
        var calls = 0;
        var service = new QueryService(store, engine, _ =>
        {
            calls++;
            return false;
        });

        Assert.False(service.Open(entry.Id, DateTime.UtcNow));
        Assert.Equal(1, calls);
        Assert.Equal(2, engine.GetUsageDisplay(store.GetState(), entry.Id)!.Value, 6);
        Assert.Equal(stateBefore, store.GetState().ToJsonString());

        Assert.False(service.Open("not-exist", DateTime.UtcNow));
        Assert.Equal(1, calls);
        Assert.Equal(stateBefore, store.GetState().ToJsonString());
    }

    [Fact]
    public void Query_service_works_with_a_replacement_engine()
    {
        var store = new EntryStore(_tempDirectory);
        var alpha = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["a"] });
        var beta = store.AddEntry(new Entry { Name = "Beta", Target = "b", Aliases = ["b"] });
        var engine = new FixedOrderEngine();
        var service = new QueryService(store, engine, _ => true);

        var hits = service.Search("anything");

        Assert.Equal([beta.Id, alpha.Id], hits.Select(hit => hit.EntryId));
        Assert.True(service.Open(beta.Id));
        Assert.Equal(1, engine.RecordUseCalls);
        Assert.Equal(beta.Id, engine.LastRecordedId);
        Assert.Equal(beta.Id, store.GetState()["recorded"]!.GetValue<string>());
    }

    [Fact]
    public void Shell_launcher_returns_false_for_blank_or_invalid_targets()
    {
        Assert.False(ShellLauncher.TryOpen(null));
        Assert.False(ShellLauncher.TryOpen("   "));
        Assert.False(ShellLauncher.TryOpen("\"   \""));
        Assert.False(ShellLauncher.TryOpen("bad\0target"));
    }

    private sealed class FixedOrderEngine : IMatchEngine
    {
        public int RecordUseCalls { get; private set; }

        public string? LastRecordedId { get; private set; }

        public IReadOnlyList<ParameterSpec> Parameters => [];

        public JsonObject SaveSettings() => new();

        public void LoadSettings(JsonObject? json)
        {
        }

        public void ClearCaches()
        {
        }

        public IReadOnlyList<MatchHit> Rank(string query, IReadOnlyList<Entry> entries, JsonObject? state, DateTime utcNow) =>
            entries
                .OrderByDescending(entry => entry.Name, StringComparer.Ordinal)
                .Select(entry => new MatchHit(entry.Id, 1, entry.Name))
                .ToList();

        public JsonObject RecordUse(JsonObject? state, string entryId, DateTime utcNow)
        {
            RecordUseCalls++;
            LastRecordedId = entryId;
            return new JsonObject { ["recorded"] = entryId };
        }

        public double? GetUsageDisplay(JsonObject? state, string entryId) => null;
    }
}
