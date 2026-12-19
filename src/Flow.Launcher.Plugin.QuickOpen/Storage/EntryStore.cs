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

    private StoreData _data = new();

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

    public event EventHandler? Changed;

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

        var stored = entry.Clone();
        if (string.IsNullOrWhiteSpace(stored.Id))
        {
            stored.Id = Guid.NewGuid().ToString("N");
        }

        stored.Aliases ??= [];
        lock (_lock)
        {
            _data.Entries!.Add(stored);
            Save();
        }

        RaiseChanged();
        return stored.Clone();
    }

    public bool UpdateEntry(Entry updated)
    {
        ArgumentNullException.ThrowIfNull(updated);

        lock (_lock)
        {
            var existing = _data.Entries!.FirstOrDefault(entry => entry.Id == updated.Id);
            if (existing is null)
            {
                return false;
            }

            existing.Name = updated.Name;
            existing.Target = updated.Target;
            existing.Aliases = updated.Aliases is null ? [] : [.. updated.Aliases];
            existing.Icon = updated.Icon;
            Save();
        }

        RaiseChanged();
        return true;
    }

    public bool DeleteEntry(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        bool removed;
        lock (_lock)
        {
            removed = _data.Entries!.RemoveAll(entry => entry.Id == id) > 0;
            if (removed)
            {
                Save();
            }
        }

        if (removed)
        {
            RaiseChanged();
        }

        return removed;
    }

    public void SetSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_lock)
        {
            var match = EnsureMatch();
            match.Settings = CloneJson(settings);
            Save();
        }

        RaiseChanged();
    }

    public void SetState(JsonObject state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_lock)
        {
            var match = EnsureMatch();
            match.State = CloneJson(state);
            Save();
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
        if (!File.Exists(DataFilePath))
        {
            _data = new StoreData();
            return;
        }

        try
        {
            var json = File.ReadAllText(DataFilePath, Encoding.UTF8);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("The store root must be a JSON object.");
            }

            var hasMatch = document.RootElement.EnumerateObject()
                .Any(property => string.Equals(property.Name, "match", StringComparison.OrdinalIgnoreCase));

            if (hasMatch)
            {
                LoadCurrent(json);
            }
            else
            {
                LoadLegacy(json);
                TrySaveMigrated();
            }
        }
        catch (JsonException)
        {
            BackupCorruptFile();
            _data = new StoreData();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _data = new StoreData();
        }
    }

    private void LoadCurrent(string json)
    {
        var loaded = JsonSerializer.Deserialize<StoreData>(json, _jsonOptions) ?? new StoreData();
        loaded.Entries = (loaded.Entries ?? [])
            .Where(entry => entry is not null)
            .Select(SanitizeLoadedEntry)
            .ToList();
        loaded.Match ??= new MatchData();
        loaded.Match.Settings ??= new JsonObject();
        loaded.Match.State ??= new JsonObject();
        _data = loaded;
    }

    private void LoadLegacy(string json)
    {
        var legacy = JsonSerializer.Deserialize<LegacyStoreData>(json, _jsonOptions) ?? new LegacyStoreData();
        var entries = new List<Entry>();
        var stateEntries = new JsonObject();

        foreach (var raw in legacy.Entries ?? [])
        {
            if (raw is null)
            {
                continue;
            }

            var entry = SanitizeLoadedEntry(new Entry
            {
                Id = raw.Id ?? string.Empty,
                Name = raw.Name ?? string.Empty,
                Target = raw.Target ?? string.Empty,
                Aliases = raw.Aliases?.Where(alias => alias is not null).Select(alias => alias!).ToList() ?? [],
                Icon = raw.Icon ?? string.Empty
            });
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

        _data = new StoreData
        {
            Version = 2,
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

    private void BackupCorruptFile()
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
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static Entry SanitizeLoadedEntry(Entry entry)
    {
        entry.Name ??= string.Empty;
        entry.Target ??= string.Empty;
        entry.Icon ??= string.Empty;
        entry.Aliases ??= [];
        entry.Aliases = entry.Aliases.Where(alias => alias is not null).ToList();
        if (string.IsNullOrWhiteSpace(entry.Id))
        {
            entry.Id = Guid.NewGuid().ToString("N");
        }

        return entry;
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
        var tempPath = DataFilePath + ".tmp";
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

    private sealed class StoreData
    {
        public int Version { get; set; } = 2;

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

        public List<LegacyEntry?>? Entries { get; set; }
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
