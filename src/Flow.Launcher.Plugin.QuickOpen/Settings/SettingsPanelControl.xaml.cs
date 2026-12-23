using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace Flow.Launcher.Plugin.QuickOpen.Settings;

public partial class SettingsPanelControl : UserControl
{
    private static readonly string[] Palette =
    [
        "#2B7A4B", "#6B4FA8", "#B06A1F", "#2F6F9E", "#8A5A3C", "#3F7D7A", "#8A4A5E"
    ];

    private readonly EntryStore _store;
    private readonly IMatchEngine _engine;
    private readonly Func<string, string> _translate;
    private readonly Func<string, string, MessageBoxResult> _confirm;
    private string? _entriesSignature;
    private IReadOnlyList<Entry>? _allEntries;
    private bool _initializing;

    public SettingsPanelControl(
        EntryStore store,
        IMatchEngine engine,
        Func<string, string> translate,
        Func<string, string, MessageBoxResult> confirm)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _translate = translate ?? throw new ArgumentNullException(nameof(translate));
        _confirm = confirm ?? throw new ArgumentNullException(nameof(confirm));

        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal static string GetPaletteColor(string? id)
    {
        var hash = 17;
        if (!string.IsNullOrEmpty(id))
        {
            foreach (var ch in id)
            {
                hash = unchecked(hash * 31 + ch);
            }
        }

        return Palette[(hash & int.MaxValue) % Palette.Length];
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _store.Changed -= OnStoreChanged;
        _store.Changed += OnStoreChanged;
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _store.Changed -= OnStoreChanged;
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshEntries();
                RefreshSystemTerminalsToggle();
            }));
            return;
        }

        RefreshEntries();
        RefreshSystemTerminalsToggle();
    }

    private void RefreshAll()
    {
        RefreshEntries();
        RefreshSystemTerminalsToggle();
    }

    private void RefreshSystemTerminalsToggle()
    {
        var enabled = _store.SystemTerminalsEnabled;
        if (SystemTerminalsToggle.IsChecked == enabled)
        {
            return;
        }

        _initializing = true;
        try
        {
            SystemTerminalsToggle.IsChecked = enabled;
        }
        finally
        {
            _initializing = false;
        }
    }

    private void OnSystemTerminalsToggleClick(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        try
        {
            _store.SetSystemTerminalsEnabled(SystemTerminalsToggle.IsChecked == true);
        }
        catch (Exception ex)
        {
            RefreshSystemTerminalsToggle();
            ShowSaveFailed(ex);
        }
    }

    private void RefreshEntries()
    {
        var entries = _store.GetEntriesSnapshot();
        var signature = BuildEntriesSignature(entries);
        if (signature == _entriesSignature)
        {
            return;
        }

        _entriesSignature = signature;
        _allEntries = entries;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_allEntries is null)
        {
            return;
        }

        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            EntriesList.ItemsSource = _allEntries;
            SearchWatermark.Visibility = Visibility.Visible;
            return;
        }

        EntriesList.ItemsSource = _allEntries
            .Where(entry =>
                entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (entry.Aliases ?? []).Any(alias => alias is not null && alias.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        SearchWatermark.Visibility = Visibility.Collapsed;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private static string BuildEntriesSignature(IReadOnlyList<Entry> entries)
    {
        var builder = new StringBuilder();
        foreach (var entry in entries)
        {
            builder
                .Append(entry.Id).Append('\u001e')
                .Append(entry.Name).Append('\u001e')
                .Append(entry.Target).Append('\u001e')
                .Append(entry.Icon).Append('\u001e')
                .Append(string.Join('\u001d', entry.Aliases ?? [])).Append('\u001f');
        }

        return builder.ToString();
    }

    private void OnAddEntryClick(object sender, RoutedEventArgs e)
    {
        OpenCard(null);
    }

    private void OnEditEntryClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Entry entry)
        {
            return;
        }

        var snapshot = _store.GetEntrySnapshot(entry.Id);
        if (snapshot is not null)
        {
            OpenCard(snapshot);
        }
    }

    private void OnDeleteEntryClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Entry entry)
        {
            return;
        }

        if (ConfirmDelete(entry.Name))
        {
            try
            {
                _store.DeleteEntry(entry.Id);
            }
            catch (Exception ex)
            {
                ShowSaveFailed(ex);
            }
        }
    }

    private void OpenCard(Entry? entry)
    {
        var dialog = new EntryCardWindow(entry, _store, _engine, _translate, _confirm, GetPaletteColor(entry?.Id))
        {
            Owner = Window.GetWindow(this)
        };
        dialog.ShowDialog();
    }

    private bool ConfirmDelete(string name)
    {
        var template = Translate("flowlauncher_plugin_quickopen_delete_confirm");
        string message;
        try
        {
            message = string.Format(CultureInfo.CurrentCulture, template, name);
        }
        catch (FormatException)
        {
            message = template;
        }

        var title = Translate("flowlauncher_plugin_quickopen_delete_confirm_title");
        return _confirm(message, title) == MessageBoxResult.Yes;
    }

    private void OnDragEnter(object sender, DragEventArgs e) => HandleDragOver(e);

    private void OnDragOver(object sender, DragEventArgs e) => HandleDragOver(e);

    private void OnDragLeave(object sender, DragEventArgs e) => SetDragHighlight(false);

    private void HandleDragOver(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            SetDragHighlight(true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            SetDragHighlight(false);
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        SetDragHighlight(false);
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return;
        }

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                _store.AddEntry(EntryInput.CreateFromPath(path));
            }
            catch (Exception ex)
            {
                ShowSaveFailed(ex);
                break;
            }
        }

        e.Handled = true;
    }

    private void ShowSaveFailed(Exception ex)
    {
        var title = Translate("flowlauncher_plugin_quickopen_save_failed_title");
        var template = Translate("flowlauncher_plugin_quickopen_save_failed_subtitle");
        string message;
        try
        {
            message = string.Format(CultureInfo.CurrentCulture, template, ex.Message);
        }
        catch (FormatException)
        {
            message = template;
        }

        var owner = Window.GetWindow(this);
        if (owner is not null)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetDragHighlight(bool active)
    {
        if (active)
        {
            DropBorder.SetResourceReference(Shape.StrokeProperty, "BasicSystemAccentColor");
            DropHint.SetResourceReference(TextBlock.ForegroundProperty, "BasicSystemAccentColor");
        }
        else
        {
            DropBorder.SetResourceReference(Shape.StrokeProperty, "Color08B");
            DropHint.SetResourceReference(TextBlock.ForegroundProperty, "Color08B");
        }
    }

    private string Translate(string key)
    {
        var value = _translate(key);
        return string.IsNullOrEmpty(value) ? key : value;
    }
}
