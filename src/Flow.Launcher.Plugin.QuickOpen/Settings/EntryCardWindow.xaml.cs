using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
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
    private const int AutoIconDebounceMilliseconds = 400;
    private const int IconPreviewDebounceMilliseconds = 300;
    private static readonly HttpClient FaviconHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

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
    private CancellationTokenSource? _autoIconDebounceCts;
    private CancellationTokenSource? _iconPreviewDebounceCts;
    private string? _newFaviconWrittenPath;
    private bool _autoIconAttempted;
    private bool _isClosed;
    private int _iconVersion;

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
        UpdateRetryButtonState();

        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _iconVersion++;
        CancelAutoIconDebounce();
        CancelIconPreviewDebounce();
        CleanupNewFavicon();
        base.OnClosed(e);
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
        if (!IsInitialized || HeaderTitle is null || IconLetter is null || TargetBox is null || RetryIconButton is null)
        {
            return;
        }

        UpdateHeader();
        if (ReferenceEquals(sender, TargetBox))
        {
            UpdateRetryButtonState();
            ScheduleAutoIconFetch();
            ScheduleIconPreviewUpdate();
        }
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
            SuppressAutoIconFetch();
            _iconVersion++;
            _iconPath = dialog.FileName;
            UpdateIconVisual();
        }
    }

    private void OnIconButtonRightClick(object sender, MouseButtonEventArgs e)
    {
        SuppressAutoIconFetch();
        _iconVersion++;
        _iconPath = string.Empty;
        UpdateIconVisual();
        RetryIconButton.IsEnabled = false;
        e.Handled = true;
    }

    private async void OnRetryIconClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetHttpUri(TargetBox.Text, out _))
        {
            UpdateRetryButtonState();
            return;
        }

        SuppressAutoIconFetch();
        await TryFetchFaviconAsync();
    }

    private void UpdateRetryButtonState()
    {
        if (RetryIconButton is null || TargetBox is null)
        {
            return;
        }

        RetryIconButton.IsEnabled = TryGetHttpUri(TargetBox.Text, out _);
    }

    private void ScheduleAutoIconFetch()
    {
        CancelAutoIconDebounce();

        if (_isClosed || !_isNew || _autoIconAttempted || !TryGetHttpUri(TargetBox.Text, out _))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _autoIconDebounceCts = cts;
        _ = DebounceAutoIconFetchAsync(cts);
    }

    private async Task DebounceAutoIconFetchAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(AutoIconDebounceMilliseconds, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_autoIconDebounceCts, cts))
        {
            return;
        }

        _autoIconDebounceCts = null;
        cts.Dispose();

        if (_isClosed || !_isNew || _autoIconAttempted || !TryGetHttpUri(TargetBox.Text, out _))
        {
            return;
        }

        _autoIconAttempted = true;
        await TryFetchFaviconAsync();
    }

    private void SuppressAutoIconFetch()
    {
        _autoIconAttempted = true;
        CancelAutoIconDebounce();
    }

    private void CancelAutoIconDebounce()
    {
        var cts = _autoIconDebounceCts;
        _autoIconDebounceCts = null;
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        cts.Dispose();
    }

    private void ScheduleIconPreviewUpdate()
    {
        CancelIconPreviewDebounce();
        if (_isClosed || !IsLoaded)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _iconPreviewDebounceCts = cts;
        _ = DebounceIconPreviewAsync(cts);
    }

    private async Task DebounceIconPreviewAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(IconPreviewDebounceMilliseconds, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_iconPreviewDebounceCts, cts))
        {
            return;
        }

        _iconPreviewDebounceCts = null;
        cts.Dispose();

        if (_isClosed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            ApplyIconPreview();
        }
        else
        {
            _ = Dispatcher.InvokeAsync(ApplyIconPreview);
        }
    }

    private void ApplyIconPreview()
    {
        if (_isClosed)
        {
            return;
        }

        try
        {
            UpdateIconVisual();
        }
        catch (Exception)
        {
        }
    }

    private void CancelIconPreviewDebounce()
    {
        var cts = _iconPreviewDebounceCts;
        _iconPreviewDebounceCts = null;
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        cts.Dispose();
    }

    private void CleanupNewFavicon()
    {
        if (!_isNew)
        {
            return;
        }

        var path = _newFaviconWrittenPath;
        _newFaviconWrittenPath = null;
        if (!string.IsNullOrEmpty(path))
        {
            TryDeleteFile(path);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    private async Task TryFetchFaviconAsync()
    {
        var version = _iconVersion;

        try
        {
            var targetText = TargetBox.Text.Trim();
            if (!TryGetHttpUri(targetText, out var targetUri))
            {
                return;
            }

            var dataDirectory = Path.GetDirectoryName(_store.DataFilePath);
            if (string.IsNullOrWhiteSpace(dataDirectory))
            {
                return;
            }

            var faviconUri = new Uri(targetUri.GetLeftPart(UriPartial.Authority) + "/favicon.ico");
            using var response = await FaviconHttpClient.GetAsync(faviconUri);
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsByteArrayAsync();
            var iconBytes = ConvertFaviconToIco(content);
            if (iconBytes is null || !CanApplyFetchedIcon(version, targetText))
            {
                return;
            }

            var iconsDirectory = Path.Combine(dataDirectory, "icons");
            Directory.CreateDirectory(iconsDirectory);
            var iconPath = Path.Combine(iconsDirectory, _entryId + ".ico");
            await File.WriteAllBytesAsync(iconPath, iconBytes);

            if (_isNew)
            {
                if (_isClosed)
                {
                    TryDeleteFile(iconPath);
                    return;
                }

                _newFaviconWrittenPath = iconPath;
            }

            if (!CanApplyFetchedIcon(version, targetText))
            {
                return;
            }

            _iconPath = iconPath;
            UpdateIconVisual();
        }
        catch (Exception)
        {
        }
    }

    private bool CanApplyFetchedIcon(int version, string targetText)
    {
        return !_isClosed &&
               version == _iconVersion &&
               string.Equals(TargetBox.Text.Trim(), targetText, StringComparison.Ordinal);
    }

    private static bool TryGetHttpUri(string? text, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrEmpty(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static byte[]? ConvertFaviconToIco(byte[] data)
    {
        if (HasPngHeader(data))
        {
            if (data.Length < 24)
            {
                return null;
            }

            var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
            var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
            var icon = new byte[22 + data.Length];
            icon[2] = 1;
            icon[4] = 1;
            icon[6] = width >= 256 ? (byte)0 : (byte)width;
            icon[7] = height >= 256 ? (byte)0 : (byte)height;
            icon[10] = 1;
            icon[12] = 32;
            BinaryPrimitives.WriteUInt32LittleEndian(icon.AsSpan(14, 4), (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(icon.AsSpan(18, 4), 22);
            Buffer.BlockCopy(data, 0, icon, 22, data.Length);
            return icon;
        }

        if (HasIcoHeader(data))
        {
            return data;
        }

        return null;
    }

    private static bool HasPngHeader(byte[] data)
    {
        return data.Length >= 8 &&
               data[0] == 0x89 &&
               data[1] == 0x50 &&
               data[2] == 0x4E &&
               data[3] == 0x47 &&
               data[4] == 0x0D &&
               data[5] == 0x0A &&
               data[6] == 0x1A &&
               data[7] == 0x0A;
    }

    private static bool HasIcoHeader(byte[] data)
    {
        return data.Length >= 4 &&
               data[0] == 0x00 &&
               data[1] == 0x00 &&
               data[2] == 0x01 &&
               data[3] == 0x00;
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

        try
        {
            if (_isNew)
            {
                _store.AddEntry(entry);
            }
            else
            {
                _store.UpdateEntry(entry);
            }
        }
        catch (Exception ex)
        {
            ShowSaveFailed(ex);
            return;
        }

        if (_isNew)
        {
            _newFaviconWrittenPath = null;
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
            try
            {
                _store.DeleteEntry(_entryId);
            }
            catch (Exception ex)
            {
                ShowSaveFailed(ex);
                return;
            }

            Close();
        }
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

        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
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
