using System.Globalization;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace Flow.Launcher.Plugin.QuickOpen.Querying;

public sealed class QueryService
{
    private readonly EntryStore _store;
    private readonly IMatchEngine _engine;
    private readonly Func<string, bool> _openTarget;
    private readonly Func<SystemTerminalKind, bool> _openTerminal;
    private readonly IReadOnlyList<SystemTerminalDefinition> _builtinDefinitions;

    public QueryService(
        EntryStore store,
        IMatchEngine engine,
        Func<string, bool>? openTarget = null,
        Func<SystemTerminalKind, bool>? openTerminal = null,
        IReadOnlyList<SystemTerminalDefinition>? builtinDefinitions = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _openTarget = openTarget ?? ShellLauncher.TryOpen;
        _openTerminal = openTerminal ?? SystemTerminalLauncher.TryOpen;
        // Resolved once per QueryService lifetime (plugin start/reload); opening still resolves the executable fresh.
        _builtinDefinitions = builtinDefinitions ?? SystemTerminalLauncher.GetBuiltinDefinitions();
    }

    public IReadOnlyList<MatchHit> Search(string? query) => Search(query, DateTime.UtcNow);

    public IReadOnlyList<MatchHit> Search(string? query, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var entries = GetRankableEntries();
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

        var snapshot = GetRankableEntries();
        var state = _store.GetState();
        var matches = _engine.Rank(query, snapshot, state, DateTime.UtcNow);
        return (matches, snapshot);
    }

    public string? GetBuiltinSubtitleKey(string? entryId)
    {
        if (!_store.SystemTerminalsEnabled)
        {
            return null;
        }

        return ResolveAllocatedBuiltinKind(entryId) is { } kind
            ? SystemTerminalLauncher.SubtitleKeyForKind(kind)
            : null;
    }

    public bool Open(string? entryId) => Open(entryId, DateTime.UtcNow);

    public bool Open(string? entryId, DateTime utcNow)
    {
        var snapshot = _store.GetEntrySnapshot(entryId);
        if (snapshot is not null)
        {
            if (!_openTarget(snapshot.Target))
            {
                return false;
            }

            RecordUse(snapshot.Id, utcNow, isBuiltin: false);
            return true;
        }

        if (_store.SystemTerminalsEnabled && ResolveAllocatedBuiltinKind(entryId) is { } terminalKind)
        {
            return OpenSystemTerminal(entryId!, terminalKind, utcNow);
        }

        return false;
    }

    private bool OpenSystemTerminal(string entryId, SystemTerminalKind kind, DateTime utcNow)
    {
        if (!_store.SystemTerminalsEnabled)
        {
            return false;
        }

        if (!_openTerminal(kind))
        {
            try
            {
                var executable = SystemTerminalLauncher.ResolveExecutable(kind);
                if (string.IsNullOrWhiteSpace(executable) || !_openTarget(executable))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        RecordUse(entryId, utcNow, isBuiltin: true);
        return true;
    }

    private void RecordUse(string entryId, DateTime utcNow, bool isBuiltin)
    {
        try
        {
            _store.UpdateState(state =>
            {
                if (!isBuiltin && _store.GetEntrySnapshot(entryId) is null)
                {
                    return state;
                }

                return _engine.RecordUse(state, entryId, utcNow);
            });
        }
        catch (Exception)
        {
        }
    }

    private IReadOnlyList<Entry> GetRankableEntries()
    {
        var entries = _store.GetEntriesSnapshot();
        if (!_store.SystemTerminalsEnabled)
        {
            return entries;
        }

        var usedIds = CollectUserEntryIds(entries);
        var combined = new List<Entry>(entries.Count + _builtinDefinitions.Count);
        combined.AddRange(entries);
        foreach (var definition in _builtinDefinitions)
        {
            var id = AllocateBuiltinId(definition.Kind, usedIds);
            usedIds.Add(id);
            combined.Add(SystemTerminalLauncher.CreateEntry(definition, id));
        }

        return combined;
    }

    private SystemTerminalKind? ResolveAllocatedBuiltinKind(string? entryId)
    {
        if (string.IsNullOrEmpty(entryId) || _builtinDefinitions.Count == 0)
        {
            return null;
        }

        var usedIds = CollectUserEntryIds(_store.GetEntriesSnapshot());
        foreach (var definition in _builtinDefinitions)
        {
            var id = AllocateBuiltinId(definition.Kind, usedIds);
            usedIds.Add(id);
            if (string.Equals(id, entryId, StringComparison.Ordinal))
            {
                return definition.Kind;
            }
        }

        return null;
    }

    private static HashSet<string> CollectUserEntryIds(IReadOnlyList<Entry> entries)
    {
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!string.IsNullOrEmpty(entry.Id))
            {
                usedIds.Add(entry.Id);
            }
        }

        return usedIds;
    }

    private static string AllocateBuiltinId(SystemTerminalKind kind, HashSet<string> usedIds)
    {
        var preferredId = SystemTerminalLauncher.PreferredEntryId(kind);
        if (!usedIds.Contains(preferredId))
        {
            return preferredId;
        }

        for (var suffix = 1; ; suffix++)
        {
            var candidate = preferredId + "#" + suffix.ToString(CultureInfo.InvariantCulture);
            if (!usedIds.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}
