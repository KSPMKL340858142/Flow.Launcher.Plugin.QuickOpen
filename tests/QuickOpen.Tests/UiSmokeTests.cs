using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    [Fact]
    public void Settings_panel_and_card_construct_on_sta_thread()
    {
        RunSta(() =>
        {
            var store = new EntryStore(_tempDirectory);
            var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            var entry = store.AddEntry(new Entry { Name = "Notepad", Target = notepad, Aliases = [] });

            var panel = new SettingsPanelControl(store, key => key, (_, _) => MessageBoxResult.Yes);
            panel.Measure(new Size(800, 600));
            panel.Arrange(new Rect(0, 0, 800, 600));
            Assert.NotNull(panel.FindName("FoldToggle"));
            Assert.NotNull(panel.FindName("HalfLifeBox"));
            Assert.NotNull(panel.FindName("BoostCapBox"));
            Assert.NotNull(panel.FindName("FuzzyThresholdBox"));

            var dialog = new EntryCardWindow(entry, store, key => key, (_, _) => MessageBoxResult.Yes, "#2B7A4B");
            var image = Assert.IsType<Image>(dialog.FindName("IconImage"));
            var letter = Assert.IsType<TextBlock>(dialog.FindName("IconLetter"));
            var iconButton = Assert.IsType<Button>(dialog.FindName("IconButton"));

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
            var dialog = new EntryCardWindow(null, store, key => key, (_, _) => MessageBoxResult.Yes, "#2B7A4B");
            var image = Assert.IsType<Image>(dialog.FindName("IconImage"));
            var letter = Assert.IsType<TextBlock>(dialog.FindName("IconLetter"));
            var iconButton = Assert.IsType<Button>(dialog.FindName("IconButton"));

            Assert.Equal(Visibility.Collapsed, image.Visibility);
            Assert.Equal(Visibility.Visible, letter.Visibility);
            Assert.NotNull(iconButton.Background);
            Assert.NotSame(Brushes.Transparent, iconButton.Background);
        });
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
