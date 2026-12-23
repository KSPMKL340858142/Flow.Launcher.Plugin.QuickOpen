using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace Flow.Launcher.Plugin.QuickOpen.Querying;

public sealed class QueryService
{
    private readonly EntryStore _store;
    private readonly IMatchEngine _engine;
    private readonly Func<string, bool> _openTarget;

    public QueryService(EntryStore store, IMatchEngine engine, Func<string, bool>? openTarget = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _openTarget = openTarget ?? ShellLauncher.TryOpen;
    }

    public IReadOnlyList<MatchHit> Search(string? query) => Search(query, DateTime.UtcNow);

    public IReadOnlyList<MatchHit> Search(string? query, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var entries = _store.GetEntriesSnapshot();
        var state = _store.GetState();
        var hits = _engine.Rank(query, entries, state, utcNow);
        return hits;
    }

    public (IReadOnlyList<MatchHit> Matches, IReadOnlyList<Entry> Entries) SearchWithEntries(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return ([], []);
        }

        var snapshot = _store.GetEntriesSnapshot();
        var state = _store.GetState();
        var matches = _engine.Rank(query, snapshot, state, DateTime.UtcNow);
        return (matches, snapshot);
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

        try
        {
            _store.UpdateState(state =>
            {
                if (_store.GetEntrySnapshot(snapshot.Id) is null)
                {
                    return state;
                }

                return _engine.RecordUse(state, snapshot.Id, utcNow);
            });
        }
        catch (Exception)
        {
        }

        return true;
    }
}
