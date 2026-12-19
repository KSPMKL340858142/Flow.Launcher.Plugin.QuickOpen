using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Storage;
using Microsoft.Win32;

namespace Flow.Launcher.Plugin.QuickOpen.Settings;

public partial class EntryCardWindow : Window
{
    private readonly EntryStore _store;
    private readonly IMatchEngine _engine;
    private readonly Func<string, string> _translate;
    private readonly Func<string, string, MessageBoxResult> _confirm;
    private readonly bool _isNew;
    private readonly string _entryId;
    private readonly double _usageCount;
    private readonly string _storedName;
    private readonly Brush _iconBrush;
    private readonly ObservableCollection<string> _aliases;

    private string _iconPath;

    public EntryCardWindow(
        Entry? entry,
        EntryStore store,
        IMatchEngine engine,
        Func<string, string> translate,
        Func<string, string, MessageBoxResult> confirm,
        string paletteColor)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _translate = translate ?? throw new ArgumentNullException(nameof(translate));
        _confirm = confirm ?? throw new ArgumentNullException(nameof(confirm));
        _iconBrush = CreateBrush(paletteColor);
        _aliases = new ObservableCollection<string>(
            entry?.Aliases?.Where(alias => !string.IsNullOrWhiteSpace(alias)) ?? []);

        InitializeComponent();
        AliasesList.ItemsSource = _aliases;

        if (entry is null)
        {
            _isNew = true;
            _entryId = Guid.NewGuid().ToString("N");
            _usageCount = 0;
            _storedName = string.Empty;
            _iconPath = string.Empty;
        }
        else
        {
            _isNew = false;
            _entryId = entry.Id;
            _usageCount = _engine.GetUsageDisplay(_store.GetState(), entry.Id) ?? 0;
            _storedName = entry.Name;
            _iconPath = entry.Icon ?? string.Empty;
            NameBox.Text = entry.Name;
            TargetBox.Text = entry.Target;
        }

        UsageText.Text = FormatUsageText(_usageCount);
        UpdateHeader();
        UpdateIconVisual();

        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var owner = Owner;
        if (owner is not null)
        {
            FontFamily = owner.FontFamily;
            Left = owner.Left;
            Top = owner.Top;
            Width = owner.ActualWidth;
            Height = owner.ActualHeight;
        }
        else
        {
            Width = 760;
            Height = 520;
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = (SystemParameters.PrimaryScreenHeight - Height) / 2;
        }

        Card.Width = Math.Min(420, Math.Max(260, Width - 48));
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            (ReferenceEquals(source, Card) || Card.IsAncestorOf(source)))
        {
            return;
        }

        Close();
    }

    private void OnFieldTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsInitialized || HeaderTitle is null || IconLetter is null || TargetBox is null)
        {
            return;
        }

        UpdateHeader();
        UpdateIconVisual();
    }

    private void UpdateHeader()
    {
        var name = NameBox.Text.Trim();
        HeaderTitle.Text = name.Length > 0 ? name : Translate("flowlauncher_plugin_quickopen_new_entry");
        IconLetter.Text = name.Length > 0
            ? StringInfo.GetNextTextElement(name)
            : Translate("flowlauncher_plugin_quickopen_new_icon");
    }

    private void UpdateIconVisual()
    {
        ImageSource? image = null;
        if (!string.IsNullOrWhiteSpace(_iconPath))
        {
            TryLoadImage(_iconPath, out image);
        }

        if (image is null)
        {
            image = ShellIconLoader.TryLoad(TargetBox.Text);
        }

        if (image is not null)
        {
            IconButton.Background = Brushes.Transparent;
            IconImage.Source = image;
            IconImage.Visibility = Visibility.Visible;
            IconLetter.Visibility = Visibility.Collapsed;
            return;
        }

        IconButton.Background = _iconBrush;
        IconImage.Source = null;
        IconImage.Visibility = Visibility.Collapsed;
        IconLetter.Visibility = Visibility.Visible;
    }

    private void OnIconButtonClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Translate("flowlauncher_plugin_quickopen_choose_icon_title"),
            Filter = Translate("flowlauncher_plugin_quickopen_icon_filter"),
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            _iconPath = dialog.FileName;
            UpdateIconVisual();
        }
    }

    private void OnIconButtonRightClick(object sender, MouseButtonEventArgs e)
    {
        _iconPath = string.Empty;
        UpdateIconVisual();
        e.Handled = true;
    }

    private void OnAddAliasClick(object sender, RoutedEventArgs e) => AddAlias();

    private void OnAliasInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddAlias();
        }
    }

    private void AddAlias()
    {
        var alias = AliasInputBox.Text.Trim();
        if (alias.Length == 0)
        {
            AliasInputBox.Clear();
            AliasInputBox.Focus();
            return;
        }

        _aliases.Add(alias);
        AliasInputBox.Clear();
        AliasInputBox.Focus();
    }

    private void OnRemoveAliasClick(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject source)
        {
            var container = ItemsControl.ContainerFromElement(AliasesList, source);
            var containerIndex = container is null ? -1 : AliasesList.ItemContainerGenerator.IndexFromContainer(container);
            if (containerIndex >= 0)
            {
                RemoveAliasAt(containerIndex);
                return;
            }
        }

        if ((sender as FrameworkElement)?.DataContext is string alias)
        {
            RemoveAliasAt(_aliases.IndexOf(alias));
        }
    }

    private void RemoveAliasAt(int index)
    {
        if (index >= 0 && index < _aliases.Count)
        {
            _aliases.RemoveAt(index);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            NameBox.Focus();
            return;
        }

        var target = TargetBox.Text.Trim();
        if (target.Length == 0)
        {
            TargetBox.Focus();
            return;
        }

        var entry = new Entry
        {
            Id = _entryId,
            Name = name,
            Target = target,
            Aliases = [.. _aliases],
            Icon = _iconPath
        };

        if (_isNew)
        {
            _store.AddEntry(entry);
        }
        else
        {
            _store.UpdateEntry(entry);
        }

        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_isNew)
        {
            Close();
            return;
        }

        var template = Translate("flowlauncher_plugin_quickopen_delete_confirm");
        string message;
        try
        {
            message = string.Format(CultureInfo.CurrentCulture, template, _storedName);
        }
        catch (FormatException)
        {
            message = template;
        }

        var title = Translate("flowlauncher_plugin_quickopen_delete_confirm_title");
        if (_confirm(message, title) == MessageBoxResult.Yes)
        {
            _store.DeleteEntry(_entryId);
            Close();
        }
    }

    private string FormatUsageText(double count)
    {
        var template = Translate("flowlauncher_plugin_quickopen_usage_times");
        var countText = count.ToString("0.#", CultureInfo.CurrentCulture);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, countText);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    private string Translate(string key)
    {
        var value = _translate(key);
        return string.IsNullOrEmpty(value) ? key : value;
    }

    private static Brush CreateBrush(string? colorText)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(colorText))
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorText));
                brush.Freeze();
                return brush;
            }
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidOperationException)
        {
        }

        var fallback = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0x9E));
        fallback.Freeze();
        return fallback;
    }

    private static bool TryLoadImage(string path, out ImageSource? image)
    {
        image = null;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UriFormatException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }
}
