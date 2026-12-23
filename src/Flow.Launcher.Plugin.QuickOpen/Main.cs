using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Flow.Launcher.Plugin;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Querying;
using Flow.Launcher.Plugin.QuickOpen.Settings;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace Flow.Launcher.Plugin.QuickOpen;

public class Main : IAsyncPlugin, ISettingProvider, IPluginI18n
{
    private const string PluginIconPath = "Images\\app.png";
    private const int MaxResults = 30;
    private static readonly TimeSpan ReloadRetryInterval = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, string> _iconCache = new(StringComparer.Ordinal);

    private PluginInitContext _context = null!;
    private EntryStore _store = null!;
    private IMatchEngine _engine = null!;
    private QueryService _queryService = null!;
    private DateTime _lastReloadAttemptUtc = DateTime.MinValue;

    public Task InitAsync(PluginInitContext context)
    {
        _context = context;
        _iconCache.Clear();
        if (_store is not null)
        {
            _store.MarkSuperseded();
        }

        var dataDirectory = context.CurrentPluginMetadata.PluginSettingsDirectoryPath;
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FlowLauncher",
                "Settings",
                "Plugins",
                "Flow.Launcher.Plugin.QuickOpen");
        }

        _store = new EntryStore(dataDirectory);
        ShowStoreNotices();
        _store.ContentChanged += (_, _) =>
        {
            _iconCache.Clear();
            _engine.LoadSettings(_store.GetSettings());
            _engine.ClearCaches();
        };
        _engine = new DefaultMatchEngine();
        _engine.LoadSettings(_store.GetSettings());
        _queryService = new QueryService(_store, _engine);
        return Task.CompletedTask;
    }

    public Task<List<Result>> QueryAsync(Flow.Launcher.Plugin.Query query, CancellationToken token)
    {
        if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(query.Search))
        {
            return Task.FromResult(new List<Result>());
        }

        if (_store.IsLoadFailed && DateTime.UtcNow - _lastReloadAttemptUtc >= ReloadRetryInterval)
        {
            _lastReloadAttemptUtc = DateTime.UtcNow;
            _store.TryReload();
        }

        var (matches, snapshot) = _queryService.SearchWithEntries(query.Search);
        var entries = new Dictionary<string, Entry>(snapshot.Count, StringComparer.Ordinal);
        foreach (var entry in snapshot)
        {
            if (!string.IsNullOrEmpty(entry.Id))
            {
                entries.TryAdd(entry.Id, entry);
            }
        }

        var resultCount = Math.Min(matches.Count, MaxResults);
        var results = new List<Result>(resultCount);

        for (var index = 0; index < resultCount; index++)
        {
            var match = matches[index];
            if (!entries.TryGetValue(match.EntryId, out var entry))
            {
                continue;
            }

            var iconPath = ResolveIcon(entry);

            results.Add(new Result
            {
                Title = entry.Name,
                SubTitle = SystemTerminalLauncher.ResolveSubtitle(entry, _queryService.GetBuiltinSubtitleKey, Translate),
                IcoPath = iconPath,
                // Flow Launcher re-sorts plugin results by Score, so encode Rank order as descending scores.
                Score = resultCount - index,
                AddSelectedCount = false,
                RecordKey = entry.Id,
                Action = _ =>
                {
                    if (!_queryService.Open(entry.Id))
                    {
                        var template = Translate("flowlauncher_plugin_quickopen_open_failed_subtitle");
                        var subtitle = string.Format(CultureInfo.CurrentCulture, template, entry.Target);
                        _context.API.ShowMsg(Translate("flowlauncher_plugin_quickopen_open_failed_title"), subtitle);
                    }

                    return true;
                }
            });
        }

        return Task.FromResult(results);
    }

    public Control CreateSettingPanel()
    {
        return new SettingsPanelControl(_store, _engine, Translate, Confirm);
    }

    public string GetTranslatedPluginTitle() => Translate("flowlauncher_plugin_quickopen_plugin_name");

    public string GetTranslatedPluginDescription() => Translate("flowlauncher_plugin_quickopen_plugin_description");

    private string Translate(string key) => _context.API.GetTranslation(key);

    private void ShowStoreNotices()
    {
        if (_store.LoadNotice is not null)
        {
            var title = Translate("flowlauncher_plugin_quickopen_load_notice_title");
            string content;
            if (_store.CorruptBackupPath is { } backupPath)
            {
                content = string.Format(
                    CultureInfo.CurrentCulture,
                    Translate("flowlauncher_plugin_quickopen_load_notice_corrupt_backup"),
                    backupPath);
            }
            else if (_store.SkippedEntryCount > 0)
            {
                content = string.Format(
                    CultureInfo.CurrentCulture,
                    Translate("flowlauncher_plugin_quickopen_load_notice_skipped_entries"),
                    _store.SkippedEntryCount);
            }
            else
            {
                content = Translate("flowlauncher_plugin_quickopen_load_notice_repaired");
            }

            _context.API.ShowMsg(title, content);
        }

        if (_store.IsLoadFailed)
        {
            _context.API.ShowMsg(
                Translate("flowlauncher_plugin_quickopen_load_failed_title"),
                Translate("flowlauncher_plugin_quickopen_load_failed_subtitle"));
        }
    }

    private MessageBoxResult Confirm(string message, string title) =>
        _context.API.ShowMsgBox(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

    private string ResolveIcon(Entry entry)
    {
        if (_iconCache.TryGetValue(entry.Id, out var cached))
        {
            if (!IsMissingCachedFileIcon(cached))
            {
                return cached;
            }

            _iconCache.TryRemove(entry.Id, out _);
        }

        var customIcon = entry.Icon?.Trim();
        if (!string.IsNullOrWhiteSpace(customIcon) && IsUsableIcon(customIcon))
        {
            _iconCache[entry.Id] = customIcon;
            return customIcon;
        }

        var target = entry.Target?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(target) && (File.Exists(target) || Directory.Exists(target)))
        {
            _iconCache[entry.Id] = target;
            return target;
        }

        _iconCache[entry.Id] = PluginIconPath;
        return PluginIconPath;
    }

    private static bool IsUsableIcon(string icon)
    {
        return icon.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               icon.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
               icon.StartsWith("data:image", StringComparison.OrdinalIgnoreCase) ||
               File.Exists(icon);
    }

    private static bool IsMissingCachedFileIcon(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            return true;
        }

        if (icon.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            icon.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            icon.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Path.IsPathRooted(icon))
        {
            return false;
        }

        return !File.Exists(icon) && !Directory.Exists(icon);
    }
}
