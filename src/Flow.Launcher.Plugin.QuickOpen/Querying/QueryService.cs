using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace Flow.Launcher.Plugin.QuickOpen.Querying;

public sealed class QueryService
{
    private readonly EntryStore _store;
    private readonly Func<string, bool> _openTarget;

    public QueryService(EntryStore store, Func<string, bool>? openTarget = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _openTarget = openTarget ?? ShellLauncher.TryOpen;
    }

    public IReadOnlyList<ScoredEntry> Search(string? query) => Search(query, DateTime.UtcNow);

    public IReadOnlyList<ScoredEntry> Search(string? query, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var entries = _store.GetEntriesSnapshot();
        var parameters = _store.GetParameters();
        return MatchRanker.Rank(query, entries, parameters, utcNow);
    }

    public bool Open(string? entryId) => Open(entryId, DateTime.UtcNow);

    public bool Open(string? entryId, DateTime utcNow)
    {
        var snapshot = _store.GetEntrySnapshot(entryId);
        if (snapshot is null)
        {
            return false;
        }

        if (!_openTarget(snapshot.Target))
        {
            return false;
        }

        var parameters = _store.GetParameters();
        var updated = snapshot.Clone();
        MatchRanker.RecordUse(updated, parameters, utcNow);

        if (updated.LastUsedUtc is { } lastUsedUtc)
        {
            _store.UpdateUsage(entryId, updated.UsageCount, lastUsedUtc);
        }

        return true;
    }
}
