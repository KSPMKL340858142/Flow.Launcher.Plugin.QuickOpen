using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace Flow.Launcher.Plugin.QuickOpen.Storage;

public sealed class EntryStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _lock = new();
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private const int LoadAttempts = 3;
    private const int MaxCorruptBackups = 5;
    private static readonly TimeSpan LoadRetryDelay = TimeSpan.FromMilliseconds(100);

    private StoreData _data = new();

    private volatile bool _loadFailed;
    private volatile bool _superseded;
    private bool _updatingState;

    public EntryStore(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            throw new ArgumentException("Data directory is required.", nameof(dataDirectory));
        }

        DataFilePath = Path.Combine(dataDirectory, "quickopen.json");
        Load();
    }

    public string DataFilePath { get; }

    public bool IsLoadFailed => _loadFailed;

    public string? LoadNotice { get; private set; }

    public string? CorruptBackupPath { get; private set; }

    public int SkippedEntryCount { get; private set; }

    public bool SystemTerminalsEnabled
    {
        get
        {
            lock (_lock)
            {
                return _data.SystemTerminals;
            }
        }
    }

    public void MarkSuperseded() => _superseded = true;

    public bool TryReload()
    {
        lock (_lock)
        {
            if (!_loadFailed)
            {
                return true;
            }

            _loadFailed = false;
            Load();
            return !_loadFailed;
        }
    }

    public event EventHandler? Changed;

    public event EventHandler? ContentChanged;

    public IReadOnlyList<Entry> GetEntriesSnapshot()
    {
        lock (_lock)
        {
            return _data.Entries!.Select(entry => entry.Clone()).ToList();
        }
    }

    public Entry? GetEntrySnapshot(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        lock (_lock)
        {
            return _data.Entries!.FirstOrDefault(entry => entry.Id == id)?.Clone();
        }
    }

    public JsonObject GetSettings()
    {
        lock (_lock)
        {
            return CloneJson(_data.Match?.Settings);
        }
    }

    public JsonObject GetState()
    {
        lock (_lock)
        {
            return CloneJson(_data.Match?.State);
        }
    }

    public Entry AddEntry(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var stored = SanitizeEntry(entry.Clone());
        lock (_lock)
        {
            var entries = _data.Entries!;
            if (entries.Any(existing => existing.Id == stored.Id))
            {
                stored.Id = CreateUniqueId(entries);
            }

            entries.Add(stored);
            try
            {
                Save();
            }
            catch
            {
                entries.RemoveAt(entries.Count - 1);
                throw;
            }
        }

        RaiseChanged();
        RaiseContentChanged();
        return stored.Clone();
    }

    public bool UpdateEntry(Entry updated)
    {
        ArgumentNullException.ThrowIfNull(updated);

        lock (_lock)
        {
            var entries = _data.Entries!;
            var existing = entries.FirstOrDefault(entry => entry.Id == updated.Id);
            if (existing is null)
            {
                return false;
            }

            var previous = existing.Clone();
            existing.Name = updated.Name ?? string.Empty;
            existing.Target = updated.Target ?? string.Empty;
            existing.Aliases = SanitizeAliases(updated.Aliases);
            existing.Icon = updated.Icon ?? string.Empty;
            try
            {
                Save();
            }
            catch
            {
                existing.Name = previous.Name;
                existing.Target = previous.Target;
                existing.Aliases = previous.Aliases;
                existing.Icon = previous.Icon;
                throw;
            }
        }

        RaiseChanged();
        RaiseContentChanged();
        return true;
    }

    public bool DeleteEntry(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        lock (_lock)
        {
            var entries = _data.Entries!;
            if (!entries.Any(entry => entry.Id == id))
            {
                return false;
            }

            var backup = entries.ToList();
            var stateEntries = _data.Match?.State?["entries"] as JsonObject;
            var hadStateKey = false;
            JsonNode? removedState = null;
            if (stateEntries is not null && stateEntries.TryGetPropertyValue(id, out removedState))
            {
                hadStateKey = true;
                stateEntries.Remove(id);
            }

            entries.RemoveAll(entry => entry.Id == id);
            try
            {
                Save();
            }
            catch
            {
                _data.Entries = backup;
                if (hadStateKey && stateEntries is not null)
                {
                    stateEntries[id] = removedState?.DeepClone();
                }

                throw;
            }
        }

        DeleteEntryIconFile(id);
        RaiseChanged();
        RaiseContentChanged();
        return true;
    }

    public void SetSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_lock)
        {
            var match = EnsureMatch();
            var previousSettings = match.Settings;
            match.Settings = CloneJson(settings);
            try
            {
                Save();
            }
            catch
            {
                match.Settings = previousSettings;
                throw;
            }
        }

        RaiseChanged();
        RaiseContentChanged();
    }

    public void SetSystemTerminalsEnabled(bool enabled)
    {
        lock (_lock)
        {
            var previous = _data.SystemTerminals;
            _data.SystemTerminals = enabled;
            try
            {
                Save();
            }
            catch
            {
                _data.SystemTerminals = previous;
                throw;
            }
        }

        RaiseChanged();
        RaiseContentChanged();
    }

    public void SetState(JsonObject state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_lock)
        {
            var match = EnsureMatch();
            var previousState = match.State;
            match.State = CloneJson(state);
            try
            {
                Save();
            }
            catch
            {
                match.State = previousState;
                throw;
            }
        }

        RaiseChanged();
    }

    public void UpdateState(Func<JsonObject, JsonObject> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        lock (_lock)
        {
            if (_updatingState)
            {
                throw new InvalidOperationException("Nested UpdateState is not supported.");
            }

            _updatingState = true;
            try
            {
                var match = EnsureMatch();
                var previousState = match.State;
                var nextState = update(CloneJson(match.State));
                if (nextState is null)
                {
                    throw new InvalidOperationException("State update returned null.");
                }

                var storedNextState = CloneJson(nextState);
                if (JsonNode.DeepEquals(previousState, storedNextState))
                {
                    return;
                }

                match.State = storedNextState;
                try
                {
                    Save();
                }
                catch
                {
                    match.State = previousState;
                    throw;
                }
            }
            finally
            {
                _updatingState = false;
            }
        }

        RaiseChanged();
    }

    private MatchData EnsureMatch()
    {
        _data.Match ??= new MatchData();
        _data.Match.Settings ??= new JsonObject();
        _data.Match.State ??= new JsonObject();
        return _data.Match;
    }

    private void Load()
    {
        LoadNotice = null;
        CorruptBackupPath = null;
        SkippedEntryCount = 0;
        _data = new StoreData();

        if (!File.Exists(DataFilePath))
        {
            return;
        }

        string json;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                json = File.ReadAllText(DataFilePath, Encoding.UTF8);
                break;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= LoadAttempts)
                {
                    _loadFailed = true;
                    return;
                }

                Thread.Sleep(LoadRetryDelay);
            }
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        }
        catch (JsonException)
        {
            HandleCorruptFile();
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                HandleCorruptFile();
                return;
            }

            if (TryGetPropertyIgnoreCase(root, "match", out _))
            {
                LoadCurrent(root);
            }
            else if (LoadLegacy(root))
            {
                TrySaveMigrated();
            }
        }
    }

    private void HandleCorruptFile()
    {
        CorruptBackupPath = BackupCorruptFile();
        _data = new StoreData();
        LoadNotice = CorruptBackupPath is null
            ? "The data file is corrupt and could not be backed up."
            : $"The data file is corrupt and was backed up to {CorruptBackupPath}.";
    }

    private void LoadCurrent(JsonElement root)
    {
        var degraded = false;
        var skipped = 0;
        var data = new StoreData();

        if (TryGetPropertyIgnoreCase(root, "version", out var versionElement) && !IsAbsent(versionElement))
        {
            if (TryReadVersion(versionElement, out var version))
            {
                data.Version = version;
            }
            else
            {
                degraded = true;
            }
        }

        if (TryGetPropertyIgnoreCase(root, "systemTerminals", out var systemTerminalsElement) &&
            systemTerminalsElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            data.SystemTerminals = systemTerminalsElement.GetBoolean();
        }

        var entries = new List<Entry>();
        if (TryGetPropertyIgnoreCase(root, "entries", out var entriesElement) && !IsAbsent(entriesElement))
        {
            if (entriesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in entriesElement.EnumerateArray())
                {
                    var entry = TryDeserializeEntry(element);
                    if (entry is null)
                    {
                        skipped++;
                        continue;
                    }

                    entries.Add(entry);
                }
            }
            else
            {
                degraded = true;
            }
        }

        EnsureUniqueIds(entries);
        data.Entries = entries;

        var match = new MatchData();
        if (TryGetPropertyIgnoreCase(root, "match", out var matchElement) && !IsAbsent(matchElement))
        {
            if (matchElement.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyIgnoreCase(matchElement, "version", out var matchVersion) && !IsAbsent(matchVersion))
                {
                    if (TryReadVersion(matchVersion, out var version))
                    {
                        match.Version = version;
                    }
                    else
                    {
                        degraded = true;
                    }
                }

                match.Settings = ReadJsonObject(matchElement, "settings", ref degraded);
                match.State = ReadJsonObject(matchElement, "state", ref degraded);
            }
            else
            {
                degraded = true;
            }
        }

        data.Match = match;
        _data = data;
        SkippedEntryCount = skipped;
        if (degraded || skipped > 0)
        {
            LoadNotice = skipped > 0
                ? $"Skipped {skipped} unreadable entries while loading the data file."
                : "Invalid field types in the data file were repaired while loading.";
        }
    }

    private bool LoadLegacy(JsonElement root)
    {
        var degraded = false;
        var skipped = 0;
        var legacy = new LegacyStoreData();
        var systemTerminals = false;

        if (TryGetPropertyIgnoreCase(root, "version", out var versionElement) && !IsAbsent(versionElement))
        {
            if (!TryReadVersion(versionElement, out _))
            {
                degraded = true;
            }
        }

        if (TryGetPropertyIgnoreCase(root, "systemTerminals", out var systemTerminalsElement) &&
            systemTerminalsElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            systemTerminals = systemTerminalsElement.GetBoolean();
        }

        if (TryGetPropertyIgnoreCase(root, "parameters", out var parametersElement) && !IsAbsent(parametersElement))
        {
            legacy.Parameters = ReadJsonObject(root, "parameters", ref degraded);
        }

        var entries = new List<Entry>();
        var stateEntries = new JsonObject();
        if (TryGetPropertyIgnoreCase(root, "entries", out var entriesElement) && !IsAbsent(entriesElement))
        {
            if (entriesElement.ValueKind != JsonValueKind.Array)
            {
                degraded = true;
            }
            else
            {
                foreach (var rawElement in entriesElement.EnumerateArray())
                {
                    var raw = TryDeserializeLegacyEntry(rawElement);
                    if (raw is null)
                    {
                        skipped++;
                        continue;
                    }

                    var entry = SanitizeEntry(new Entry
                    {
                        Id = raw.Id ?? string.Empty,
                        Name = raw.Name ?? string.Empty,
                        Target = raw.Target ?? string.Empty,
                        Aliases = raw.Aliases?.Where(alias => alias is not null).Select(alias => alias!).ToList() ?? [],
                        Icon = raw.Icon ?? string.Empty
                    });
                    if (entries.Any(existing => existing.Id == entry.Id))
                    {
                        entry.Id = CreateUniqueId(entries);
                    }

                    entries.Add(entry);

                    var usageCount = raw.UsageCount;
                    if (double.IsNaN(usageCount) || double.IsInfinity(usageCount) || usageCount < 0)
                    {
                        usageCount = 0;
                    }

                    var lastUsed = raw.LastUsedUtc is { } last ? NormalizeUtc(last) : (DateTime?)null;
                    if (usageCount > 0 || lastUsed is not null)
                    {
                        var usage = new JsonObject
                        {
                            ["usageCount"] = usageCount
                        };
                        if (lastUsed is { } lastUsedUtc)
                        {
                            usage["lastUsedUtc"] = JsonValue.Create(lastUsedUtc);
                        }

                        stateEntries[entry.Id] = usage;
                    }
                }
            }
        }

        EnsureUniqueIds(entries);

        _data = new StoreData
        {
            Version = 2,
            SystemTerminals = systemTerminals,
            Entries = entries,
            Match = new MatchData
            {
                Version = 1,
                Settings = legacy.Parameters is null ? new JsonObject() : CloneJson(legacy.Parameters),
                State = new JsonObject
                {
                    ["entries"] = stateEntries
                }
            }
        };
        SkippedEntryCount = skipped;
        if (degraded || skipped > 0)
        {
            LoadNotice = skipped > 0
                ? $"Skipped {skipped} unreadable entries while loading the data file."
                : "Invalid field types in the data file were repaired while loading.";
            return false;
        }

        return true;
    }

    private Entry? TryDeserializeEntry(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<Entry>(element, _jsonOptions);
            return entry is null ? null : SanitizeEntry(entry);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private LegacyEntry? TryDeserializeLegacyEntry(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LegacyEntry>(element, _jsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private JsonObject ReadJsonObject(JsonElement parent, string propertyName, ref bool degraded)
    {
        if (!TryGetPropertyIgnoreCase(parent, propertyName, out var element) || IsAbsent(element))
        {
            return new JsonObject();
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            degraded = true;
            return new JsonObject();
        }

        try
        {
            return JsonSerializer.Deserialize<JsonObject>(element, _jsonOptions) ?? new JsonObject();
        }
        catch (JsonException)
        {
            degraded = true;
            return new JsonObject();
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool IsAbsent(JsonElement element) =>
        element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;

    private static bool TryReadVersion(JsonElement element, out int version)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number when element.TryGetInt32(out version):
                return true;
            case JsonValueKind.String when int.TryParse(
                element.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out version):
                return true;
            default:
                version = 0;
                return false;
        }
    }

    private void TrySaveMigrated()
    {
        try
        {
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string? BackupCorruptFile()
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var basePath = $"{DataFilePath}.corrupt-{timestamp}";
        var backupPath = basePath;
        var suffix = 1;
        while (File.Exists(backupPath))
        {
            backupPath = $"{basePath}-{suffix++}";
        }

        try
        {
            File.Move(DataFilePath, backupPath);
            PruneCorruptBackups(backupPath);
            return backupPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _loadFailed = true;
            return null;
        }
    }

    private void PruneCorruptBackups(string newestBackupPath)
    {
        try
        {
            var directory = Path.GetDirectoryName(DataFilePath);
            var fileName = Path.GetFileName(DataFilePath);
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
            {
                return;
            }

            var prefix = fileName + ".corrupt-";
            var candidates = new List<(FileInfo Info, int Suffix)>();
            foreach (var path in Directory.GetFiles(directory, prefix + "*"))
            {
                if (string.Equals(path, newestBackupPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var info = new FileInfo(path);
                var remainder = info.Name.Length > prefix.Length ? info.Name[prefix.Length..] : string.Empty;
                var suffix = 0;
                if (remainder.Length > 16 && remainder[15] == '-' &&
                    int.TryParse(remainder[16..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    suffix = parsed;
                }

                candidates.Add((info, suffix));
            }

            foreach (var candidate in candidates
                         .OrderByDescending(item => item.Info.LastWriteTimeUtc)
                         .ThenByDescending(item => item.Suffix)
                         .ThenByDescending(item => item.Info.Name, StringComparer.Ordinal)
                         .Skip(MaxCorruptBackups - 1))
            {
                try
                {
                    candidate.Info.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void DeleteEntryIconFile(string id)
    {
        try
        {
            var directory = Path.GetDirectoryName(DataFilePath);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            var iconPath = Path.Combine(directory, "icons", id + ".ico");
            if (File.Exists(iconPath))
            {
                File.Delete(iconPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    private static Entry SanitizeEntry(Entry entry)
    {
        entry.Name ??= string.Empty;
        entry.Target ??= string.Empty;
        entry.Icon ??= string.Empty;
        entry.Aliases = SanitizeAliases(entry.Aliases);
        if (string.IsNullOrWhiteSpace(entry.Id))
        {
            entry.Id = Guid.NewGuid().ToString("N");
        }

        return entry;
    }

    private static List<string> SanitizeAliases(List<string>? aliases) =>
        aliases is null ? [] : aliases.Where(alias => alias is not null).ToList();

    private static void EnsureUniqueIds(List<Entry> entries)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!string.IsNullOrEmpty(entry.Id) && seen.Add(entry.Id))
            {
                continue;
            }

            string id;
            do
            {
                id = Guid.NewGuid().ToString("N");
            }
            while (!seen.Add(id));
            entry.Id = id;
        }
    }

    private static string CreateUniqueId(IEnumerable<Entry> entries)
    {
        var seen = new HashSet<string>(entries.Select(entry => entry.Id), StringComparer.Ordinal);
        string id;
        do
        {
            id = Guid.NewGuid().ToString("N");
        }
        while (!seen.Add(id));
        return id;
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static JsonObject CloneJson(JsonObject? value) =>
        value is null ? new JsonObject() : (JsonObject)JsonNode.Parse(value.ToJsonString())!;

    private void Save()
    {
        if (_superseded)
        {
            throw new InvalidOperationException("This store instance has been superseded.");
        }

        if (_loadFailed)
        {
            throw new InvalidOperationException("The store file could not be read; refusing to overwrite it.");
        }

        var directory = Path.GetDirectoryName(DataFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var match = EnsureMatch();
        match.Settings ??= new JsonObject();
        match.State ??= new JsonObject();
        _data.Entries ??= [];
        _data.Match = match;

        var json = JsonSerializer.Serialize(_data, _jsonOptions);
        var tempPath = DataFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, DataFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private void RaiseContentChanged() => ContentChanged?.Invoke(this, EventArgs.Empty);

    private sealed class StoreData
    {
        public int Version { get; set; } = 2;

        public bool SystemTerminals { get; set; }

        public List<Entry>? Entries { get; set; } = [];

        public MatchData? Match { get; set; } = new();
    }

    private sealed class MatchData
    {
        public int Version { get; set; } = 1;

        public JsonObject? Settings { get; set; } = new();

        public JsonObject? State { get; set; } = new();
    }

    private sealed class LegacyStoreData
    {
        public JsonObject? Parameters { get; set; }
    }

    private sealed class LegacyEntry
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? Target { get; set; }

        public List<string?>? Aliases { get; set; }

        public string? Icon { get; set; }

        public double UsageCount { get; set; }

        public DateTime? LastUsedUtc { get; set; }
    }
}
