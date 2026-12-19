using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Flow.Launcher.Plugin.QuickOpen.Matching;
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
            return _data.Entries.Select(entry => entry.Clone()).ToList();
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
            return _data.Entries.FirstOrDefault(entry => entry.Id == id)?.Clone();
        }
    }

    public MatchParameters GetParameters()
    {
        lock (_lock)
        {
            return _data.Parameters.Clone();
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
            _data.Entries.Add(stored);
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
            var existing = _data.Entries.FirstOrDefault(entry => entry.Id == updated.Id);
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
            removed = _data.Entries.RemoveAll(entry => entry.Id == id) > 0;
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

    public bool UpdateUsage(string? id, double usageCount, DateTime lastUsedUtc)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        bool updated;
        lock (_lock)
        {
            var existing = _data.Entries.FirstOrDefault(entry => entry.Id == id);
            if (existing is null)
            {
                return false;
            }

            existing.UsageCount = usageCount;
            existing.LastUsedUtc = NormalizeUtc(lastUsedUtc);
            Save();
            updated = true;
        }

        if (updated)
        {
            RaiseChanged();
        }

        return updated;
    }

    public void SetParameters(MatchParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var normalized = parameters.Clone();
        normalized.Normalize();

        lock (_lock)
        {
            _data.Parameters = normalized;
            Save();
        }

        RaiseChanged();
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
            var loaded = JsonSerializer.Deserialize<StoreData>(json, _jsonOptions) ?? new StoreData();
            loaded.Entries ??= [];
            loaded.Parameters ??= new MatchParameters();
            loaded.Parameters.Normalize();

            loaded.Entries = loaded.Entries
                .Where(entry => entry is not null)
                .Select(SanitizeLoadedEntry)
                .ToList();

            _data = loaded;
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

        if (entry.LastUsedUtc is { } lastUsed && lastUsed.Kind != DateTimeKind.Utc)
        {
            entry.LastUsedUtc = NormalizeUtc(lastUsed);
        }

        if (double.IsNaN(entry.UsageCount) || double.IsInfinity(entry.UsageCount) || entry.UsageCount < 0)
        {
            entry.UsageCount = 0;
        }

        return entry;
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private void Save()
    {
        var directory = Path.GetDirectoryName(DataFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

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
        public int Version { get; set; } = 1;

        public MatchParameters Parameters { get; set; } = new();

        public List<Entry> Entries { get; set; } = [];
    }
}
