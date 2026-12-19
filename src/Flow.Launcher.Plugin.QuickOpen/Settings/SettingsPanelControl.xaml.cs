using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private readonly ObservableCollection<ParameterItem> _parameterItems;
    private string? _entriesSignature;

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
        _parameterItems = new ObservableCollection<ParameterItem>(
            _engine.Parameters.Select(spec => new ParameterItem(
                spec,
                Translate(spec.LabelKey),
                spec.UnitKey is null ? string.Empty : Translate(spec.UnitKey))));
        ParametersList.ItemsSource = _parameterItems;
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
                UpdateSummary();
            }));
            return;
        }

        RefreshEntries();
        UpdateSummary();
    }

    private void RefreshAll()
    {
        RefreshEntries();
        RefreshParameterBoxes();
        UpdateSummary();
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
        EntriesList.ItemsSource = entries;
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
                .Append(string.Join('\u001d', entry.Aliases)).Append('\u001f');
        }

        return builder.ToString();
    }

    private void RefreshParameterBoxes()
    {
        var settings = _engine.SaveSettings();
        foreach (var item in _parameterItems)
        {
            var value = TryGetSettingNumber(settings, item.Spec.Key) ?? item.Spec.Default;
            item.Text = FormatNumber(value);
        }
    }

    private void UpdateSummary()
    {
        var settings = _engine.SaveSettings();
        var template = Translate("flowlauncher_plugin_quickopen_fold_summary");
        var parts = new List<string>(_parameterItems.Count);
        foreach (var item in _parameterItems)
        {
            var value = TryGetSettingNumber(settings, item.Spec.Key) ?? item.Spec.Default;
            var valueText = FormatValueWithUnit(FormatNumber(value), item.Unit);
            string part;
            try
            {
                part = string.Format(CultureInfo.CurrentCulture, template, item.Label, valueText);
            }
            catch (FormatException)
            {
                part = $"{item.Label} {valueText}";
            }

            parts.Add(part);
        }

        FoldSummary.Text = string.Join(" · ", parts);
    }

    private static double? TryGetSettingNumber(JsonObject settings, string key)
    {
        if (settings[key] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            return doubleValue;
        }

        if (value.TryGetValue<long>(out var longValue))
        {
            return longValue;
        }

        if (value.TryGetValue<int>(out var intValue))
        {
            return intValue;
        }

        return null;
    }

    private static string FormatValueWithUnit(string number, string unit)
    {
        if (unit.Length == 0)
        {
            return number;
        }

        return unit == "%" ? number + "%" : $"{number} {unit}";
    }

    private void OnFoldToggleClick(object sender, RoutedEventArgs e)
    {
        var opening = FoldBody.Visibility != Visibility.Visible;
        FoldBody.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        FoldChevronRotate.Angle = opening ? 90 : 0;

        if (opening)
        {
            RefreshParameterBoxes();
        }

        UpdateSummary();
    }

    private void OnParameterBoxLostFocus(object sender, RoutedEventArgs e)
    {
        CommitParameters();
    }

    private void OnParameterBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            RefreshParameterBoxes();
        }
    }

    private void CommitParameters()
    {
        var current = _engine.SaveSettings();
        var requested = (JsonObject)current.DeepClone();
        foreach (var item in _parameterItems)
        {
            var parsed = TryParseNumber(item.Text);
            if (parsed is not null)
            {
                requested[item.Spec.Key] = parsed.Value;
            }
        }

        _engine.LoadSettings(requested);
        var normalized = _engine.SaveSettings();
        if (!string.Equals(current.ToJsonString(), normalized.ToJsonString(), StringComparison.Ordinal))
        {
            _store.SetSettings(normalized);
        }

        RefreshParameterBoxes();
        UpdateSummary();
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
            _store.DeleteEntry(entry.Id);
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

            _store.AddEntry(EntryInput.CreateFromPath(path));
        }

        e.Handled = true;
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

    private static string FormatNumber(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    private static double? TryParseNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && !double.IsNaN(value) && !double.IsInfinity(value))
        {
            return value;
        }

        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value))
        {
            return value;
        }

        return null;
    }

    private sealed class ParameterItem : INotifyPropertyChanged
    {
        private string _text = string.Empty;

        public ParameterItem(ParameterSpec spec, string label, string unit)
        {
            Spec = spec;
            Label = label;
            Unit = unit;
        }

        public ParameterSpec Spec { get; }

        public string Label { get; }

        public string Unit { get; }

        public string Text
        {
            get => _text;
            set
            {
                if (_text == value)
                {
                    return;
                }

                _text = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
