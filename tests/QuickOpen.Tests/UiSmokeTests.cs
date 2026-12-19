using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Flow.Launcher.Plugin.QuickOpen.Settings;
using Flow.Launcher.Plugin.QuickOpen.Storage;

namespace QuickOpen.Tests;

public sealed class UiSmokeTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "QuickOpenUiTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static DefaultMatchEngine EngineFor(EntryStore store)
    {
        var engine = new DefaultMatchEngine();
        engine.LoadSettings(store.GetSettings());
        return engine;
    }

    [Fact]
    public void Settings_panel_and_card_construct_on_sta_thread()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var engine = EngineFor(store);
            var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            var entry = store.AddEntry(new Entry { Name = "Notepad", Target = notepad, Aliases = [] });

            var panel = new SettingsPanelControl(store, engine, key => key, (_, _) => MessageBoxResult.Yes);
            panel.Measure(new Size(800, 600));
            panel.Arrange(new Rect(0, 0, 800, 600));
            Assert.NotNull(panel.FindName("FoldToggle"));
            var parameters = Assert.IsType<ItemsControl>(panel.FindName("ParametersList"));
            Assert.Equal(3, parameters.Items.Count);
            var scroll = Assert.IsType<ScrollViewer>(panel.FindName("EntriesScroll"));
            Assert.Equal(252, scroll.MaxHeight);
            Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
            Assert.Equal(DependencyProperty.UnsetValue, panel.ReadLocalValue(Control.FontFamilyProperty));

            var dialog = new EntryCardWindow(entry, store, engine, key => key, (_, _) => MessageBoxResult.Yes, "#2B7A4B");
            var image = Assert.IsType<Image>(dialog.FindName("IconImage"));
            var letter = Assert.IsType<TextBlock>(dialog.FindName("IconLetter"));
            var iconButton = Assert.IsType<Button>(dialog.FindName("IconButton"));
            Assert.Equal(DependencyProperty.UnsetValue, dialog.ReadLocalValue(Control.FontFamilyProperty));

            dialog.Measure(new Size(1060, 700));

            if (File.Exists(notepad))
            {
                Assert.Equal(Visibility.Visible, image.Visibility);
                Assert.NotNull(image.Source);
                Assert.Equal(Visibility.Collapsed, letter.Visibility);
                Assert.Same(Brushes.Transparent, iconButton.Background);
            }
        });
    }

    [Fact]
    public void Card_without_target_uses_palette_background_and_letter()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var engine = EngineFor(store);
            var dialog = new EntryCardWindow(null, store, engine, key => key, (_, _) => MessageBoxResult.Yes, "#2B7A4B");
            var image = Assert.IsType<Image>(dialog.FindName("IconImage"));
            var letter = Assert.IsType<TextBlock>(dialog.FindName("IconLetter"));
            var iconButton = Assert.IsType<Button>(dialog.FindName("IconButton"));

            Assert.Equal(Visibility.Collapsed, image.Visibility);
            Assert.Equal(Visibility.Visible, letter.Visibility);
            Assert.NotNull(iconButton.Background);
            Assert.NotSame(Brushes.Transparent, iconButton.Background);
        });
    }

    [Fact]
    public void Card_reads_usage_display_from_engine_state()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var engine = EngineFor(store);
            var entry = store.AddEntry(new Entry { Name = "Notepad", Target = "notepad.exe", Aliases = [] });
            store.SetState(new JsonObject
            {
                ["entries"] = new JsonObject
                {
                    [entry.Id] = new JsonObject { ["usageCount"] = 12 }
                }
            });
            var dialog = new EntryCardWindow(
                entry,
                store,
                engine,
                key => key == "flowlauncher_plugin_quickopen_usage_times" ? "{0} 次" : key,
                (_, _) => MessageBoxResult.Yes,
                "#2B7A4B");

            var usage = Assert.IsType<TextBlock>(dialog.FindName("UsageText"));
            Assert.Equal("12 次", usage.Text);
        });
    }

    [Fact]
    public void Settings_panel_limits_height_and_scrolls_long_entry_lists()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            for (var index = 0; index < 12; index++)
            {
                store.AddEntry(new Entry { Name = $"Entry {index}", Target = $"target-{index}", Aliases = [] });
            }

            var panel = new SettingsPanelControl(store, EngineFor(store), key => key, (_, _) => MessageBoxResult.Yes);
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            panel.Measure(new Size(760, 800));
            panel.Arrange(new Rect(0, 0, 760, 800));
            panel.UpdateLayout();

            var scroll = Assert.IsType<ScrollViewer>(panel.FindName("EntriesScroll"));
            Assert.True(scroll.ActualHeight <= 252.01);
            Assert.True(scroll.ScrollableHeight > 0);
        });
    }

    [Fact]
    public void Settings_panel_does_not_reset_list_on_usage_update()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var engine = EngineFor(store);
            var entry = store.AddEntry(new Entry { Name = "Entry", Target = "target", Aliases = [] });
            var panel = new SettingsPanelControl(store, engine, key => key, (_, _) => MessageBoxResult.Yes);
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var list = Assert.IsType<ItemsControl>(panel.FindName("EntriesList"));
            var source = list.ItemsSource;

            store.SetState(new JsonObject
            {
                ["entries"] = new JsonObject
                {
                    [entry.Id] = new JsonObject { ["usageCount"] = 5 }
                }
            });

            Assert.Same(source, list.ItemsSource);

            store.AddEntry(new Entry { Name = "Entry 2", Target = "target-2", Aliases = [] });

            Assert.NotSame(source, list.ItemsSource);
        });
    }

    [Fact]
    public void Settings_panel_generates_and_commits_parameters_from_engine_specs()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var engine = EngineFor(store);
            var panel = new SettingsPanelControl(store, engine, key => key, (_, _) => MessageBoxResult.Yes);
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var foldToggle = Assert.IsType<Button>(panel.FindName("FoldToggle"));
            foldToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.Measure(new Size(800, 600));
            panel.Arrange(new Rect(0, 0, 800, 600));
            panel.UpdateLayout();

            var parameters = Assert.IsType<ItemsControl>(panel.FindName("ParametersList"));
            Assert.Equal(3, parameters.Items.Count);
            var textBoxes = FindVisualChildren<TextBox>(panel).ToList();
            Assert.Equal(3, textBoxes.Count);
            var first = textBoxes[0];
            Assert.False(first.IsReadOnly);
            Assert.True(first.IsEnabled);
            Assert.Equal("7", first.Text);

            first.Text = "3";
            first.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));

            Assert.Equal(3, store.GetSettings()["halfLifeDays"]!.GetValue<double>());
            var reloaded = new DefaultMatchEngine();
            reloaded.LoadSettings(new EntryStore(_tempDirectory).GetSettings());
            Assert.Equal(3, reloaded.SaveSettings()["halfLifeDays"]!.GetValue<double>());

            first.Text = "not-a-number";
            first.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(3, store.GetSettings()["halfLifeDays"]!.GetValue<double>());
            Assert.Equal("3", first.Text);

            first.Text = "0";
            first.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(1, store.GetSettings()["halfLifeDays"]!.GetValue<double>());
            Assert.Equal("1", first.Text);
        });
    }

    [Fact]
    public void Card_alias_tags_add_and_remove_whole_aliases()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var engine = EngineFor(store);
            var dialog = new EntryCardWindow(null, store, engine, key => key, (_, _) => MessageBoxResult.Yes, "#2B7A4B");
            var input = Assert.IsType<TextBox>(dialog.FindName("AliasInputBox"));
            var addButton = Assert.IsType<Button>(dialog.FindName("AddAliasButton"));
            var list = Assert.IsType<ItemsControl>(dialog.FindName("AliasesList"));

            input.Text = "  VS Code  ";
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            input.Text = "js,jiasu 加速";
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            input.Text = "   ";
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(["VS Code", "js,jiasu 加速"], list.Items.Cast<string>());
            Assert.Equal(string.Empty, input.Text);

            var removeMethod = typeof(EntryCardWindow).GetMethod(
                "OnRemoveAliasClick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(removeMethod);
            removeMethod.Invoke(dialog, [new Button { DataContext = "VS Code" }, new RoutedEventArgs()]);

            Assert.Equal(["js,jiasu 加速"], list.Items.Cast<string>());
        });
    }

    [Fact]
    public void Card_alias_remove_at_index_targets_duplicate_exactly()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var entry = new Entry { Id = "dup", Name = "Entry", Target = "target", Aliases = ["dup", "dup", "keep"] };
            var dialog = new EntryCardWindow(entry, store, EngineFor(store), key => key, (_, _) => MessageBoxResult.Yes, "#2B7A4B");
            var list = Assert.IsType<ItemsControl>(dialog.FindName("AliasesList"));
            var removeAt = typeof(EntryCardWindow).GetMethod(
                "RemoveAliasAt",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(removeAt);

            removeAt.Invoke(dialog, [1]);

            Assert.Equal(["dup", "keep"], list.Items.Cast<string>());
        });
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error is not null)
        {
            throw new Xunit.Sdk.XunitException(error.ToString());
        }
    }
}
