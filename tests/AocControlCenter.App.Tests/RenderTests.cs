using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Profiles;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Settings;
using AocControlCenter.Hardware;
using AocControlCenter.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AocControlCenter.App.Tests;

/// <summary>One STA thread with a running dispatcher and the real <see cref="App"/> resources, shared by all render tests.</summary>
internal static class WpfHost
{
    private static readonly Lazy<Dispatcher> Host = new(Start);
    private static Dispatcher Dispatcher => Host.Value;

    private static Dispatcher Start()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            App.SuppressStartup = true;          // the real OnStartup would use real services, stores and monitors
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();           // the real App.xaml: theme colors, styles, converters
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;   // App.xaml may set another mode; closing a test window must not end the host
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "wpf-test-sta" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    public static Task Run(Func<Task> work) => Dispatcher.InvokeAsync(work).Task.Unwrap();

    /// <summary>Lets layout, bindings and posted messages settle.</summary>
    public static Task Flush() => Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
}

internal sealed class BindingErrorListener : TraceListener
{
    private readonly List<string> _messages = [];
    public IReadOnlyList<string> Messages { get { lock (_messages) return [.. _messages]; } }
    public override void Write(string? message) { if (!string.IsNullOrWhiteSpace(message)) lock (_messages) _messages.Add(message); }
    public override void WriteLine(string? message) => Write(message);
}

public sealed class RenderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aoc-render-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptedMonitor _monitor = new();
    private readonly BindingErrorListener _errors = new();
    private readonly ServiceProvider _provider;

    public RenderTests()
    {
        var services = new ServiceCollection().AddAocControlCenter();
        services.AddSingleton<IMonitorNativeApi>(_monitor);
        services.AddSingleton<IMonitorWriteNativeApi>(_monitor);
        services.AddSingleton<IDisplayDeviceProvider, FakeDisplayDevices>();
        services.AddSingleton<IDisplayModeProvider, FakeModes>();
        services.AddSingleton<ISnapshotStore>(new JsonFileSnapshotStore(Path.Combine(_dir, "snapshots")));
        services.AddSingleton<IAppSettingsStore>(new JsonAppSettingsStore(Path.Combine(_dir, "settings.json")));
        services.AddSingleton<IDisplayChangeNotifier, FakeNotifier>();
        services.UseFakeDisplays();
        services.UseFakeProfiles();
        services.AddSingleton<IStartupRegistration, StubStartup>();
        _provider = services.BuildServiceProvider();   // real ThemeService on purpose

        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(_errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    public void Dispose()
    {
        // Every step runs even when an earlier one throws, so a failed test cannot leave the shared language or listeners behind.
        try { PresentationTraceSources.DataBindingSource.Listeners.Remove(_errors); }
        finally
        {
            try { LocalizationManager.Instance.SetLanguage(AppLanguages.English); }
            finally
            {
                try { _provider.Dispose(); }
                finally { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
            }
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        if (root is not (Visual or System.Windows.Media.Media3D.Visual3D)) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var d in Walk(VisualTreeHelper.GetChild(root, i))) yield return d;
    }

    private static List<string> Texts(DependencyObject root) =>
        Walk(root).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).Where(t => t.Length > 0).ToList();

    private static BitmapSource Snap(Window window)
    {
        var bmp = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(window);
        return bmp;
    }

    private static int DistinctColors(BitmapSource bmp)
    {
        var stride = bmp.PixelWidth * 4;
        var pixels = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(pixels, stride, 0);
        var seen = new HashSet<int>();
        for (var i = 0; i < pixels.Length; i += 4) seen.Add(BitConverter.ToInt32(pixels, i));
        return seen.Count;
    }

    private static void Save(BitmapSource bmp, string name)
    {
        var dir = Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(dir, name + ".png"));
        encoder.Save(stream);
    }

    private async Task<(MainWindow Window, MainViewModel Main, IMonitorSession Session)> OpenAsync(string language, string theme)
    {
        var settings = _provider.GetRequiredService<ISettingsService>();
        await settings.LoadAsync();
        await settings.UpdateAsync(settings.Current with { Language = language, Theme = theme });

        var window = _provider.GetRequiredService<MainWindow>();
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.ShowInTaskbar = false;
        window.Show();

        var session = _provider.GetRequiredService<IMonitorSession>();
        await session.RefreshAsync();
        await WpfHost.Flush();
        return (window, _provider.GetRequiredService<MainViewModel>(), session);
    }

    private void AssertNoBindingErrors() => Assert.True(_errors.Messages.Count == 0, "WPF binding errors:\n" + string.Join("\n", _errors.Messages));

    private static void AssertNoMissingKeys(IEnumerable<string> texts) =>
        Assert.DoesNotContain(texts, t => t.Length > 2 && t[0] == '[' && t[^1] == ']' && t.Contains('.'));

    // ---- tests -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AppLanguages.English, AppThemes.Dark)]
    [InlineData(AppLanguages.PortugueseBrazil, AppThemes.Dark)]
    [InlineData(AppLanguages.English, AppThemes.Light)]
    [InlineData(AppLanguages.PortugueseBrazil, AppThemes.Light)]
    public async Task Every_page_renders_with_localized_text_and_no_binding_errors(string language, string theme)
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(language, theme);
            var loc = LocalizationManager.Instance;
            try
            {
                foreach (var page in main.Pages)
                {
                    main.SelectedPage = page;
                    await WpfHost.Flush();

                    var texts = Texts(window);
                    Assert.Contains(page.Title, texts);                         // page header shows its localized title
                    foreach (var p in main.Pages) Assert.Contains(p.Title, texts);   // navigation lists every page
                    AssertNoMissingKeys(texts);

                    if (Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR") is { Length: > 0 })
                    {
                        await Task.Delay(450);        // let the page fade-in finish so the screenshot shows the settled UI
                        await WpfHost.Flush();
                    }
                    var snap = Snap(window);
                    Assert.True(DistinctColors(snap) > 40, $"{page.GetType().Name} rendered blank");
                    Save(snap, $"{language}-{theme}-{page.GetType().Name.Replace("ViewModel", "")}");
                }
                Assert.Equal(8, main.Pages.Count);
                Assert.Equal(language == AppLanguages.English ? "Dashboard" : "Painel", loc["Nav.Dashboard"]);
                AssertNoBindingErrors();
                Assert.Empty(_monitor.Writes);                                  // looking at every page never writes
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Color_page_shows_the_gains_and_only_the_presets_the_monitor_listed()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            try
            {
                main.SelectedPage = main.Pages.OfType<ColorViewModel>().Single();
                await WpfHost.Flush();
                var texts = string.Join(" | ", Texts(window));
                Assert.Contains("54 / 100", texts);
                Assert.Contains("46 / 100", texts);
                Assert.Contains("43 / 100", texts);
                Assert.Contains("sRGB", texts);
                Assert.Contains("6500 K", texts);
                Assert.Contains("User 1", texts);
                Assert.DoesNotContain("9300 K", texts);     // not in this monitor's capabilities string
                Assert.DoesNotContain("7500 K", texts);
                AssertNoBindingErrors();
                Assert.Empty(_monitor.Writes);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Sidebar_lists_the_connected_monitor_with_manufacturer_and_resolution()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            try
            {
                var texts = string.Join(" | ", Texts(window));
                Assert.Contains("22B30HM23", texts);
                Assert.Contains("AOC", texts);
                Assert.Contains("2560 × 1440", texts);
                Assert.Single(main.Monitors.Items);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Input_page_asks_for_confirmation_before_anything_is_sent()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            var loc = LocalizationManager.Instance;
            try
            {
                var page = main.Pages.OfType<InputViewModel>().Single();
                main.SelectedPage = page;
                await WpfHost.Flush();
                Assert.DoesNotContain(loc["Input.ConfirmTitle"], Texts(window));

                page.Source.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
                await WpfHost.Flush();
                var texts = Texts(window);
                Assert.Contains(loc["Input.ConfirmTitle"], texts);                 // the overlay is really on screen
                Assert.Empty(_monitor.Writes);                                      // and nothing was sent yet

                if (Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR") is { Length: > 0 })
                {
                    await Task.Delay(450);
                    await WpfHost.Flush();
                    Save(Snap(window), "en-dark-Input-confirm");
                }

                page.Source.CancelCommand.Execute(null);
                await WpfHost.Flush();
                Assert.DoesNotContain(loc["Input.ConfirmTitle"], Texts(window));
                Assert.Empty(_monitor.Writes);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Confirming_on_the_input_page_sends_exactly_one_input_write_and_reports_the_verified_input()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, session) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            try
            {
                var page = main.Pages.OfType<InputViewModel>().Single();
                main.SelectedPage = page;
                await WpfHost.Flush();
                page.Source.Options.Single(o => o.Value == 0x01).PickCommand.Execute(null);
                await page.Source.ConfirmCommand.ExecuteAsync();
                await WpfHost.Flush();

                Assert.Equal([((byte)0x60, 0x01u)], _monitor.Writes);
                Assert.Equal(SliderState.Verified, page.Source.State);
                Assert.Equal(0x01u, session.State.Reading(0x60)!.Current & 0xFF);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Dashboard_shows_readings_that_come_from_the_monitor_session()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, session) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            try
            {
                main.SelectedPage = main.Pages.OfType<DashboardViewModel>().Single();
                await WpfHost.Flush();
                var texts = string.Join("\n", Texts(window));
                Assert.Contains("22B30HM23", texts);                            // model from the capabilities string
                Assert.Contains("90", texts);                                   // brightness read from the scripted monitor
                Assert.Contains("50", texts);                                   // contrast
                Assert.Contains("2560 × 1440", texts);                          // resolution from the display-mode provider
                Assert.Contains("165 Hz", texts);                               // refresh rate from the display-mode provider
                Assert.Equal(ConnectionStatus.Connected, session.State.Status);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Switching_language_while_the_window_is_open_relabels_it_in_place()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            var settings = _provider.GetRequiredService<ISettingsService>();
            try
            {
                main.SelectedPage = main.Pages.OfType<PictureViewModel>().Single();
                await WpfHost.Flush();
                var before = Texts(window);
                Assert.Contains("Brightness", before);

                await settings.UpdateAsync(settings.Current with { Language = AppLanguages.PortugueseBrazil });
                await WpfHost.Flush();
                var after = Texts(window);

                Assert.Contains("Brilho", after);
                Assert.DoesNotContain("Brightness", after);
                Assert.Contains("Painel", after);
                AssertNoMissingKeys(after);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Switching_theme_replaces_the_color_palette_and_the_ui_keeps_rendering()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            var settings = _provider.GetRequiredService<ISettingsService>();
            try
            {
                var dark = ((SolidColorBrush)Application.Current.Resources["BgBrush"]).Color;
                await settings.UpdateAsync(settings.Current with { Theme = AppThemes.Light });
                await WpfHost.Flush();
                var light = ((SolidColorBrush)Application.Current.Resources["BgBrush"]).Color;

                Assert.NotEqual(dark, light);
                Assert.True(dark.R < 0x40 && light.R > 0xC0, "dark is charcoal, light is light");
                Assert.True(DistinctColors(Snap(window)) > 40);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Dragging_the_brightness_slider_in_the_real_view_drives_one_verified_write()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            try
            {
                var picture = main.Pages.OfType<PictureViewModel>().Single();
                main.SelectedPage = picture;
                await WpfHost.Flush();

                var slider = Walk(window).OfType<Slider>().First();
                Assert.True(slider.IsEnabled);
                Assert.Equal(90, slider.Value);                                  // bound to the hardware reading
                Assert.Empty(_monitor.Writes);                                   // showing it wrote nothing

                slider.Value = 72;                                               // what a drag ends with
                var end = DateTime.UtcNow.AddSeconds(5);
                while (picture.Brightness.State != SliderState.Verified && DateTime.UtcNow < end) await Task.Delay(20);

                Assert.Equal(SliderState.Verified, picture.Brightness.State);
                Assert.Equal([((byte)0x10, 72u)], _monitor.Writes);
                await WpfHost.Flush();
                Assert.Contains(Texts(window), t => t.Contains("72"));
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Unplugging_the_monitor_shows_the_disconnected_banner_and_disables_the_sliders()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, session) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            try
            {
                main.SelectedPage = main.Pages.OfType<PictureViewModel>().Single();
                _monitor.Present = false;
                await session.RefreshAsync();
                await WpfHost.Flush();

                Assert.True(Walk(window).OfType<Slider>().All(s => !s.IsEnabled));
                Assert.Contains(Texts(window), t => t == LocalizationManager.Instance["Connection.Message.Disconnected"]);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(AppLanguages.English, AppThemes.Dark)]
    [InlineData(AppLanguages.PortugueseBrazil, AppThemes.Light)]
    public async Task The_display_confirmation_overlay_shows_both_configurations_and_keep_revert(string language, string theme)
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(language, theme);
            var loc = LocalizationManager.Instance;
            var page = main.Pages.OfType<DisplayViewModel>().Single();
            var api = _provider.GetRequiredService<FakeDisplayApi>();
            var write = (FakeDisplayWriteApi)_provider.GetRequiredService<IDisplayWriteApi>();
            try
            {
                main.SelectedPage = page;
                await WpfHost.Flush();
                await DisplayRig.Until(() => page.SelectedDisplay is not null);
                await WpfHost.Flush();
                Assert.DoesNotContain(Texts(window), t => t == loc["Display.Confirm.Keep"]);       // nothing pending: no overlay

                if (Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR") is { Length: > 0 })
                {
                    await Task.Delay(450);
                    await WpfHost.Flush();
                    Save(Snap(window), $"{language}-{theme}-Display-page");
                }

                var target = api.Get(DisplayData.AocGdi);
                await page.ApplyAsync(DisplayData.Request(target, DisplayData.M(1280, 960, 120)));
                await WpfHost.Flush();

                var texts = Texts(window);
                Assert.Contains(loc["Display.Confirm.Title"], texts);
                Assert.Contains(loc["Display.Confirm.Keep"], texts);
                Assert.Contains(loc["Display.Confirm.Revert"], texts);
                Assert.Contains(texts, t => t.Contains("1280 × 960"));
                Assert.Contains(texts, t => t.Contains("1920 × 1080"));
                AssertNoMissingKeys(texts);
                var snap = Snap(window);
                Assert.True(DistinctColors(snap) > 40);
                Save(snap, $"{language}-{theme}-Display-confirmation");

                await page.RevertCommand.ExecuteAsync();
                await WpfHost.Flush();
                Assert.DoesNotContain(Texts(window), t => t == loc["Display.Confirm.Keep"]);
                Assert.Equal(DisplayData.M(1920, 1080, 144), api.Get(DisplayData.AocGdi).Current);
                Assert.DoesNotContain(write.Calls, c => c.Op == "Persistent");
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task A_failed_recovery_is_rendered_prominently_with_manual_steps()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            var page = main.Pages.OfType<DisplayViewModel>().Single();
            var api = _provider.GetRequiredService<FakeDisplayApi>();
            var write = (FakeDisplayWriteApi)_provider.GetRequiredService<IDisplayWriteApi>();
            try
            {
                main.SelectedPage = page;
                await DisplayRig.Until(() => page.SelectedDisplay is not null);
                await page.ApplyAsync(DisplayData.Request(api.Get(DisplayData.AocGdi), DisplayData.M(1280, 960, 120)));
                write.Hook = (op, _) => op == "Temporary" ? Core.Results.HardwareError.Other("ChangeDisplaySettingsEx", "DISP_CHANGE_FAILED (-1)") : null;
                await page.RevertCommand.ExecuteAsync();
                await WpfHost.Flush();
                await Task.Delay(450);
                await WpfHost.Flush();

                var texts = Texts(window);
                Assert.Contains(LocalizationManager.Instance["Display.Recovery.Title"], texts);
                Assert.Contains(texts, t => t.Contains("Win+Ctrl+Shift+B"));
                Save(Snap(window), "English-Dark-Display-recovery-failed");
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(AppLanguages.English, AppThemes.Dark)]
    [InlineData(AppLanguages.PortugueseBrazil, AppThemes.Light)]
    public async Task Profiles_page_shows_cards_actions_gate_and_asks_before_a_display_change(string language, string theme)
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(language, theme);
            var loc = LocalizationManager.Instance;
            var page = main.Pages.OfType<ProfilesViewModel>().Single();
            var api = _provider.GetRequiredService<FakeDisplayApi>();
            var write = (FakeDisplayWriteApi)_provider.GetRequiredService<IDisplayWriteApi>();
            try
            {
                main.SelectedPage = page;
                await DisplayRig.Until(() => page.Cards.Count == 4 && page.Rules.Count == 2);
                await WpfHost.Flush();

                var texts = Texts(window);
                foreach (var key in new[] { "Gaming", "Work", "Night", "Custom" }) Assert.Contains(loc[$"Profile.{key}"], texts);   // translated in the current language
                foreach (var key in new[] { "Profiles.Apply", "Profiles.Edit", "Profiles.Duplicate", "Profiles.Delete", "Profiles.Create", "Profiles.Gate.Title", "Automation.Title" })
                    Assert.Contains(loc[key], texts);
                Assert.Contains(loc["Profiles.NoneActive"], texts);
                Assert.Contains(texts, t => t.Contains("1280 × 960"));                  // what Gaming changes is visible on its card
                AssertNoMissingKeys(texts);

                if (Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR") is { Length: > 0 })
                {
                    await Task.Delay(450);
                    await WpfHost.Flush();
                    Save(Snap(window), $"{language}-{theme}-Profiles-page");
                }

                // Applying a profile that changes the display asks first; nothing is written until the user answers.
                await page.Cards.Single(c => c.Profile.Id == DefaultProfiles.GamingId).ApplyCommand.ExecuteAsync();
                await WpfHost.Flush();
                texts = Texts(window);
                var pendingTitle = page.PendingTitle;
                Assert.Contains(pendingTitle, texts);                                   // the confirmation card is on screen
                Assert.Empty(_monitor.Writes);
                Assert.Empty(write.Calls);
                if (Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR") is { Length: > 0 })
                {
                    await Task.Delay(450);
                    await WpfHost.Flush();
                    Save(Snap(window), $"{language}-{theme}-Profiles-confirm");
                }
                page.CancelPendingCommand.Execute(null);
                await WpfHost.Flush();
                Assert.DoesNotContain(pendingTitle, Texts(window));

                // The editor.
                page.Cards.Single(c => c.Profile.Id == DefaultProfiles.NightId).EditCommand.Execute(null);
                await WpfHost.Flush();
                texts = Texts(window);
                Assert.Contains(loc["Editor.Windows"], texts);
                Assert.Contains(loc["Editor.Monitor"], texts);
                AssertNoMissingKeys(texts);
                Assert.Contains(Walk(window).OfType<Slider>(), s => s.IsVisible);
                if (Environment.GetEnvironmentVariable("AOC_UI_SNAPSHOT_DIR") is { Length: > 0 })
                {
                    await Task.Delay(450);
                    await WpfHost.Flush();
                    Save(Snap(window), $"{language}-{theme}-Profiles-editor");
                }

                Assert.Empty(_monitor.Writes);
                Assert.Empty(write.Calls);
                Assert.Equal(DisplayData.M(1920, 1080, 144), api.Get(DisplayData.AocGdi).Current);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Applying_a_monitor_only_profile_from_the_page_writes_one_verified_brightness_and_shows_the_active_badge()
    {
        await WpfHost.Run(async () =>
        {
            var (window, main, _) = await OpenAsync(AppLanguages.English, AppThemes.Dark);
            var page = main.Pages.OfType<ProfilesViewModel>().Single();
            try
            {
                main.SelectedPage = page;
                await DisplayRig.Until(() => page.Cards.Count == 4);
                await page.Cards.Single(c => c.Profile.Id == DefaultProfiles.NightId).ApplyCommand.ExecuteAsync();
                await DisplayRig.Until(() => page.Cards.Single(c => c.Profile.Id == DefaultProfiles.NightId).IsActive);
                await WpfHost.Flush();

                Assert.Equal([((byte)0x10, 25u)], _monitor.Writes);          // 25 % of the monitor's 0-100 range
                var texts = Texts(window);
                Assert.Contains(LocalizationManager.Instance["Profile.Night"], texts);
                Assert.Contains(LocalizationManager.Instance["Profiles.ActiveBadge"], texts);
                AssertNoBindingErrors();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task The_test_host_never_runs_the_real_application_startup()
    {
        await WpfHost.Run(() => Task.CompletedTask);
        Assert.True(App.SuppressStartup);      // otherwise the real OnStartup would use real stores, real monitors and real automation rules
    }
}
