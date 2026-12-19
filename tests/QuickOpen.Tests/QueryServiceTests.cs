using System.IO;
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

    [Fact]
    public void Empty_or_whitespace_query_returns_no_results()
    {
        var store = new EntryStore(_tempDirectory);
        store.AddEntry(new Entry { Name = "加速", Target = "x", Aliases = ["jiasu"] });
        var service = new QueryService(store, _ => true);

        Assert.Empty(service.Search(null));
        Assert.Empty(service.Search(""));
        Assert.Empty(service.Search("   "));
    }

    [Fact]
    public void Search_uses_store_entries_and_parameters()
    {
        var store = new EntryStore(_tempDirectory);
        var popular = store.AddEntry(new Entry { Name = "Zeta", Target = "z", Aliases = ["js"], UsageCount = 50 });
        var rare = store.AddEntry(new Entry { Name = "Alpha", Target = "a", Aliases = ["js"], UsageCount = 1 });
        var service = new QueryService(store, _ => true);
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

        store.SetParameters(new Flow.Launcher.Plugin.QuickOpen.Matching.MatchParameters { BoostCapPercent = 0 });
        var noBoost = service.Search("js", now);
        Assert.Equal(rare.Id, noBoost[0].Entry.Id);

        store.SetParameters(new Flow.Launcher.Plugin.QuickOpen.Matching.MatchParameters { BoostCapPercent = 20 });
        var boosted = service.Search("js", now);
        Assert.Equal(popular.Id, boosted[0].Entry.Id);
    }

    [Fact]
    public void Search_respects_fuzzy_threshold_from_store()
    {
        var store = new EntryStore(_tempDirectory);
        store.AddEntry(new Entry { Name = "WPS Office", Target = "wps.exe", Aliases = ["wpsoffice"] });
        var service = new QueryService(store, _ => true);

        Assert.Empty(service.Search("wxy"));
        store.SetParameters(new Flow.Launcher.Plugin.QuickOpen.Matching.MatchParameters { FuzzyThresholdPercent = 30 });
        Assert.Single(service.Search("wxy"));
    }

    [Fact]
    public void Open_launches_target_and_updates_usage_lazily()
    {
        var store = new EntryStore(_tempDirectory);
        var entry = store.AddEntry(new Entry
        {
            Name = "加速",
            Target = "https://example.com/",
            Aliases = ["jiasu"],
            UsageCount = 8,
            LastUsedUtc = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc)
        });
        string? openedTarget = null;
        var service = new QueryService(store, target =>
        {
            openedTarget = target;
            return true;
        });

        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(service.Open(entry.Id, now));

        Assert.Equal("https://example.com/", openedTarget);
        var updated = store.GetEntrySnapshot(entry.Id)!;
        Assert.Equal(5, updated.UsageCount, 6);
        Assert.Equal(now, updated.LastUsedUtc);

        Assert.True(service.Open(entry.Id, now.AddSeconds(1)));
        Assert.Equal(6, store.GetEntrySnapshot(entry.Id)!.UsageCount, 3);
    }

    [Fact]
    public void Open_does_not_update_usage_when_launch_fails_or_entry_missing()
    {
        var store = new EntryStore(_tempDirectory);
        var entry = store.AddEntry(new Entry { Name = "加速", Target = "missing", Aliases = ["jiasu"], UsageCount = 2 });
        var calls = 0;
        var service = new QueryService(store, _ =>
        {
            calls++;
            return false;
        });

        Assert.False(service.Open(entry.Id, DateTime.UtcNow));
        Assert.Equal(1, calls);
        Assert.Equal(2, store.GetEntrySnapshot(entry.Id)!.UsageCount);
        Assert.Null(store.GetEntrySnapshot(entry.Id)!.LastUsedUtc);

        Assert.False(service.Open("not-exist", DateTime.UtcNow));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Shell_launcher_returns_false_for_blank_or_invalid_targets()
    {
        Assert.False(ShellLauncher.TryOpen(null));
        Assert.False(ShellLauncher.TryOpen("   "));
        Assert.False(ShellLauncher.TryOpen("\"   \""));
        Assert.False(ShellLauncher.TryOpen("bad\0target"));
    }
}
