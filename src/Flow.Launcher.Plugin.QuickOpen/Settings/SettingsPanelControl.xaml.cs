using System.Globalization;
using System.Text;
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
    private readonly Func<string, string> _translate;
    private readonly Func<string, string, MessageBoxResult> _confirm;
    private string? _entriesSignature;

    public SettingsPanelControl(
        EntryStore store,
        Func<string, string> translate,
        Func<string, string, MessageBoxResult> confirm)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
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
        var parameters = _store.GetParameters();
        HalfLifeBox.Text = FormatNumber(parameters.HalfLifeDays);
        BoostCapBox.Text = FormatNumber(parameters.BoostCapPercent);
        FuzzyThresholdBox.Text = FormatNumber(parameters.FuzzyThresholdPercent);
    }

    private void UpdateSummary()
    {
        var parameters = _store.GetParameters();
        var template = Translate("flowlauncher_plugin_quickopen_fold_summary");
        try
        {
            FoldSummary.Text = string.Format(
                CultureInfo.CurrentCulture,
                template,
                FormatNumber(parameters.HalfLifeDays),
                FormatNumber(parameters.BoostCapPercent),
                FormatNumber(parameters.FuzzyThresholdPercent));
        }
        catch (FormatException)
        {
            FoldSummary.Text = template;
        }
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
        var current = _store.GetParameters();
        var halfLife = TryParseNumber(HalfLifeBox.Text);
        var boostCap = TryParseNumber(BoostCapBox.Text);
        var fuzzyThreshold = TryParseNumber(FuzzyThresholdBox.Text);

        var updated = new MatchParameters
        {
            HalfLifeDays = halfLife ?? current.HalfLifeDays,
            BoostCapPercent = boostCap ?? current.BoostCapPercent,
            FuzzyThresholdPercent = fuzzyThreshold ?? current.FuzzyThresholdPercent
        };
        updated.Normalize();

        if (Math.Abs(updated.HalfLifeDays - current.HalfLifeDays) > 1e-9 ||
            Math.Abs(updated.BoostCapPercent - current.BoostCapPercent) > 1e-9 ||
            Math.Abs(updated.FuzzyThresholdPercent - current.FuzzyThresholdPercent) > 1e-9)
        {
            _store.SetParameters(updated);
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
        var dialog = new EntryCardWindow(entry, _store, _translate, _confirm, GetPaletteColor(entry?.Id))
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
}
