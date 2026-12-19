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

    private PluginInitContext _context = null!;
    private EntryStore _store = null!;
    private IMatchEngine _engine = null!;
    private QueryService _queryService = null!;

    public Task InitAsync(PluginInitContext context)
    {
        _context = context;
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

        var matches = _queryService.Search(query.Search);
        var entries = _store.GetEntriesSnapshot().ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var results = new List<Result>(matches.Count);

        for (var index = 0; index < matches.Count; index++)
        {
            var match = matches[index];
            if (!entries.TryGetValue(match.EntryId, out var entry))
            {
                continue;
            }

            results.Add(new Result
            {
                Title = entry.Name,
                SubTitle = entry.Target,
                IcoPath = ResolveIcon(entry),
                // Flow Launcher re-sorts plugin results by Score, so encode Rank order as descending scores.
                Score = matches.Count - index,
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

    private MessageBoxResult Confirm(string message, string title) =>
        _context.API.ShowMsgBox(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

    private static string ResolveIcon(Entry entry)
    {
        var customIcon = entry.Icon?.Trim();
        if (!string.IsNullOrWhiteSpace(customIcon) && IsUsableIcon(customIcon))
        {
            return customIcon;
        }

        var target = entry.Target?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(target) && (File.Exists(target) || Directory.Exists(target)))
        {
            return target;
        }

        return PluginIconPath;
    }

    private static bool IsUsableIcon(string icon)
    {
        return icon.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               icon.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
               icon.StartsWith("data:image", StringComparison.OrdinalIgnoreCase) ||
               File.Exists(icon);
    }
}
