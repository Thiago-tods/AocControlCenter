using System.IO;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Results;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;

namespace AocControlCenter.App.Tests;

public class SliderViewModelTests
{
    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(40);

    private static (FeatureSliderViewModel Slider, FakeSession Session) Make(WritableFeature f = WritableFeature.Brightness, TimeSpan? debounce = null)
    {
        var session = new FakeSession();
        return (new FeatureSliderViewModel(f, session, new LocalizationManager(), new OperationLog(), debounce ?? Quick), session);
    }

    private static async Task Until(Func<bool> condition, int ms = 3000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.True(condition(), "Condition not reached in time.");
    }

    [Fact]
    public void Loading_from_hardware_shows_the_reading_and_never_writes()
    {
        var (s, session) = Make();
        Assert.Equal(90, s.Value);
        Assert.Equal(100, s.Maximum);
        Assert.Equal(SliderState.Idle, s.State);
        Assert.Equal(90u, s.ConfirmedValue);
        Assert.Empty(session.Writes);

        session.State = TestData.Connected(brightness: 30);
        Assert.Equal(30, s.Value);
        Assert.Empty(session.Writes);
    }

    [Fact]
    public async Task Rapid_changes_are_debounced_into_one_write_of_the_last_value()
    {
        var (s, session) = Make(debounce: TimeSpan.FromMilliseconds(120));
        for (var v = 91; v <= 99; v++) { s.Value = v - 50; await Task.Delay(5); }
        s.Value = 40;
        Assert.Equal(SliderState.Pending, s.State);
        Assert.Empty(session.Writes);

        await Until(() => s.State == SliderState.Verified);
        Assert.Equal([(WritableFeature.Brightness, 40u)], session.Writes);
    }

    [Fact]
    public async Task Success_is_reported_only_after_the_verified_result()
    {
        var (s, session) = Make();
        var gate = new TaskCompletionSource();
        session.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.Applied, 90, v);
        session.WriteDuration = TimeSpan.FromMilliseconds(200);

        s.Value = 70;
        await Until(() => s.State == SliderState.Applying);
        Assert.NotEqual(Tone.Good, s.Tone);                      // nothing reported as done yet
        Assert.DoesNotContain("Verified", s.StatusText);
        await Until(() => s.State == SliderState.Verified);
        Assert.Equal(Tone.Good, s.Tone);
        Assert.Contains("70", s.StatusText);
        Assert.Equal(70u, s.ConfirmedValue);
        gate.SetResult();
    }

    [Fact]
    public async Task Unverified_write_is_not_shown_as_success_and_shows_the_real_value()
    {
        var (s, session) = Make();
        session.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.AppliedUnverified, 90, 85);
        s.Value = 70;
        await Until(() => s.State == SliderState.Unverified);
        Assert.Equal(Tone.Warning, s.Tone);
        Assert.Equal(85, s.Value);
        Assert.Contains("85", s.StatusText);
    }

    [Fact]
    public async Task Rejected_write_reverts_the_slider_and_explains_in_the_user_language()
    {
        var (s, session) = Make();
        session.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.Rejected, rejection: WriteRejection.SnapshotFailed);
        s.Value = 10;
        await Until(() => s.State == SliderState.Failed);
        Assert.Equal(90, s.Value);
        Assert.Equal(Tone.Bad, s.Tone);
        Assert.Equal(new LocalizationManager()["Reject.SnapshotFailed"], s.StatusText);
    }

    [Fact]
    public async Task Failed_write_shows_the_native_error_code_in_the_details()
    {
        var (s, session) = Make();
        session.Responder = (f, v) => TestData.Result(f, v, FeatureWriteStatus.WriteFailed,
            error: HardwareError.FromWin32("SetVCPFeature", unchecked((int)0xC0262582)));
        s.Value = 10;
        await Until(() => s.State == SliderState.Failed);
        Assert.Contains("0xC0262582", s.Detail);
        Assert.Equal(90, s.Value);
    }

    [Fact]
    public async Task Writes_are_never_concurrent_and_changes_during_a_write_are_coalesced()
    {
        var (s, session) = Make(debounce: TimeSpan.FromMilliseconds(10));
        session.WriteDuration = TimeSpan.FromMilliseconds(150);

        s.Value = 60;
        await Until(() => s.State == SliderState.Applying);
        s.Value = 61; await Task.Delay(30); s.Value = 62; await Task.Delay(30); s.Value = 63;
        await Until(() => s.State == SliderState.Verified && s.ConfirmedValue == 63, 5000);

        Assert.Equal(1, session.MaxInFlight);
        Assert.Equal([60u, 63u], session.Writes.Select(w => w.Value));   // 61 and 62 never sent
    }

    [Fact]
    public async Task Returning_to_the_confirmed_value_sends_nothing()
    {
        var (s, session) = Make(debounce: TimeSpan.FromMilliseconds(60));
        s.Value = 50;
        s.Value = 90;
        await Task.Delay(250);
        Assert.Empty(session.Writes);
        Assert.Equal(SliderState.Idle, s.State);
    }

    [Fact]
    public void Unsupported_feature_disables_the_slider_with_a_reason()
    {
        var session = new FakeSession { State = TestData.Connected(brightnessSupported: false) };
        var s = new FeatureSliderViewModel(WritableFeature.Brightness, session, new LocalizationManager(), new OperationLog(), Quick);
        Assert.False(s.IsAvailable);
        Assert.Equal(SliderState.Unavailable, s.State);
        Assert.Contains("does not list", s.UnavailableReason);
        Assert.Equal(Tone.Neutral, s.CapabilityTone);
        s.Value = 50;          // ignored: no write can be scheduled
        Assert.Empty(session.Writes);
    }

    [Fact]
    public void Missing_capabilities_mean_unknown_support_and_a_disabled_slider()
    {
        var session = new FakeSession { State = TestData.Connected(capsOk: false) };
        // Features exist in the fixture, so emulate "unknown": support Unknown, nothing readable.
        var unknown = TestData.Connected(capsOk: false) with
        {
            Monitor = TestData.Connected(capsOk: false).Monitor! with
            {
                Features = [TestData.Continuous(0x10, "Brightness", 0, read: VcpReadStatus.NotAttempted, support: FeatureSupport.Unknown)],
            },
        };
        session.State = unknown;
        var s = new FeatureSliderViewModel(WritableFeature.Brightness, session, new LocalizationManager(), new OperationLog(), Quick);
        Assert.False(s.IsAvailable);
        Assert.Contains("capabilities", s.UnavailableReason);
    }

    [Fact]
    public void Disconnection_disables_the_slider_and_reconnection_restores_it_without_writing()
    {
        var (s, session) = Make();
        session.State = TestData.Disconnected();
        Assert.False(s.IsAvailable);
        session.State = TestData.Connected(brightness: 42);
        Assert.True(s.IsAvailable);
        Assert.Equal(42, s.Value);
        Assert.Empty(session.Writes);
    }

    [Fact]
    public async Task Contrast_slider_writes_contrast_only()
    {
        var (s, session) = Make(WritableFeature.Contrast);
        s.Value = 55;
        await Until(() => s.State == SliderState.Verified);
        Assert.Equal([(WritableFeature.Contrast, 55u)], session.Writes);
    }

    [Fact]
    public void Language_change_relocalizes_without_writing()
    {
        var loc = new LocalizationManager();
        var session = new FakeSession();
        var s = new FeatureSliderViewModel(WritableFeature.Brightness, session, loc, new OperationLog(), Quick);
        var before = s.Title;
        loc.SetLanguage(AppLanguages.PortugueseBrazil);
        Assert.NotEqual(before, s.Title);
        Assert.Equal("Brilho", s.Title);
        Assert.Empty(session.Writes);
    }
}

public class PageViewModelTests
{
    private static LocalizationManager En() { var l = new LocalizationManager(); l.SetLanguage(AppLanguages.English); return l; }

    [Fact]
    public void Dashboard_shows_values_from_the_session_state()
    {
        var d = new DashboardViewModel(new FakeSession(), En(), new OperationLog());
        Assert.Equal("22B30HM23", d.Model);
        Assert.Equal("Connected", d.ConnectionText);
        Assert.Equal(Tone.Good, d.ConnectionTone);
        Assert.Equal("HDMI-1", d.ActiveInput);
        Assert.Equal("90 / 100", d.Brightness);
        Assert.Equal("50 / 100", d.Contrast);
        Assert.Equal("1920 × 1080", d.Resolution);
        Assert.Equal("144 Hz", d.RefreshRate);
    }

    [Fact]
    public void Dashboard_marks_unsupported_and_unavailable_values_honestly()
    {
        var session = new FakeSession { State = TestData.Connected(brightnessSupported: false) };
        var d = new DashboardViewModel(session, En(), new OperationLog());
        Assert.Equal("Not supported", d.Brightness);
        session.State = TestData.Disconnected();
        Assert.Equal("—", d.Brightness);
        Assert.Equal("Disconnected", d.ConnectionText);
        Assert.Equal(Tone.Bad, d.ConnectionTone);
        Assert.Equal("—", d.Resolution);
    }

    [Fact]
    public void Dashboard_reports_a_monitor_without_ddc_as_a_warning()
    {
        var d = new DashboardViewModel(new FakeSession { State = TestData.Connected(capsOk: false) }, En(), new OperationLog());
        Assert.Equal(Tone.Warning, d.ConnectionTone);
        Assert.Contains("did not answer", d.ConnectionHint);
    }

    [Fact]
    public void Dashboard_follows_the_language()
    {
        var loc = En();
        var d = new DashboardViewModel(new FakeSession(), loc, new OperationLog());
        loc.SetLanguage(AppLanguages.PortugueseBrazil);
        Assert.Equal("Painel", d.Title);
        Assert.Equal("Conectado", d.ConnectionText);
    }

    [Fact]
    public void Color_page_lists_gains_and_the_preset_the_monitor_reported()
    {
        var c = new ColorViewModel(new FakeSession(), En(), new OperationLog());
        Assert.Equal(["Red", "Green", "Blue"], new[] { c.Red, c.Green, c.Blue }.Select(g => g.Title));
        Assert.Equal("54 / 100", c.Red.ValueText);
        Assert.Equal("46 / 100", c.Green.ValueText);
        Assert.Equal("43 / 100", c.Blue.ValueText);
        Assert.Equal("User 1", c.Preset.CurrentText);
    }

    [Fact]
    public async Task Display_page_lists_displays_and_reads_the_current_mode_without_changing_anything()
    {
        var rig = new DisplayRig();
        var session = new FakeSession { State = TestData.StateFor([TestData.Monitor(gdi: DisplayData.AocGdi)], saved: null) };
        var d = new DisplayViewModel(rig.Service, session, En(), new OperationLog());
        await DisplayRig.Until(() => d.DisplayItems.Count == 2);
        Assert.Empty(rig.Write.Calls);
        Assert.NotNull(d.SelectedDisplay);
        Assert.Equal("1920 × 1080", d.CurrentResolution);
        Assert.Equal("144 Hz", d.CurrentRefreshRate);
        Assert.Equal("Landscape", d.CurrentOrientation);
        Assert.Equal("125 %", d.ScalingText);
    }

    [Fact]
    public void Diagnostics_shows_identity_ddc_codes_and_errors()
    {
        var d = new DiagnosticsViewModel(new FakeSession(), En(), new OperationLog());
        Assert.Equal("AOC2203", d.HardwareId);
        Assert.Equal("2.2", d.MccsVersion);
        Assert.Equal("22B30HM23", d.Model);
        Assert.Contains("Working", d.DdcStatus);
        Assert.Contains(d.Codes, c => c.Code == "0x10" && c.Read == "Readable");
        Assert.True(d.HasNoErrors);

        var failing = new DiagnosticsViewModel(new FakeSession { State = TestData.Connected(capsOk: false) }, En(), new OperationLog());
        Assert.Equal(Tone.Bad, failing.DdcTone);
        Assert.Contains(failing.Errors, e => e.Contains("0x000006F8"));   // 1784
        Assert.False(failing.HasNoErrors);
    }

    [Fact]
    public void Diagnostics_lists_recent_operations_from_the_log()
    {
        var log = new OperationLog();
        var d = new DiagnosticsViewModel(new FakeSession(), En(), log);
        log.Add(OperationLevel.Error, "Write", "boom", "0xC0262582");
        Assert.Single(d.Operations);
        Assert.Equal("0xC0262582", d.Operations[0].Details);
    }

    [Fact]
    public void Main_view_model_selects_the_first_page_and_shows_a_banner_only_when_not_connected()
    {
        var session = new FakeSession();
        var loc = En();
        var pages = new PageViewModel[] { new DashboardViewModel(session, loc, new OperationLog()), new ColorViewModel(session, loc, new OperationLog()) };
        var main = new MainViewModel(pages, session, loc, new MonitorSelectorViewModel(session, loc, new OperationLog()));
        Assert.Same(pages[0], main.SelectedPage);
        Assert.False(main.ShowBanner);
        session.State = TestData.Disconnected();
        Assert.True(main.ShowBanner);
        Assert.Contains("No monitor detected", main.BannerText);
        main.SelectedPage = pages[1];
        Assert.Same(pages[1], main.SelectedPage);
    }

    [Fact]
    public async Task Picture_restore_reports_verified_or_failed_honestly()
    {
        var session = new FakeSession { HasRestorePoint = true };
        var p = new PictureViewModel(session, En(), new OperationLog());
        session.RestoreResults = [TestData.Result(WritableFeature.Brightness, 90, FeatureWriteStatus.Applied, 80, 90)];
        await p.RestoreCommand.ExecuteAsync();
        Assert.Equal(Tone.Good, p.RestoreTone);

        session.RestoreResults = [TestData.Result(WritableFeature.Brightness, 90, FeatureWriteStatus.AppliedUnverified, 80, 85)];
        await p.RestoreCommand.ExecuteAsync();
        Assert.Equal(Tone.Bad, p.RestoreTone);

        session.RestoreResults = [];
        await p.RestoreCommand.ExecuteAsync();
        Assert.Equal(Tone.Warning, p.RestoreTone);
    }

    [Fact]
    public void Picture_page_construction_and_loading_never_write()
    {
        var session = new FakeSession();
        _ = new PictureViewModel(session, En(), new OperationLog());
        session.State = TestData.Connected(brightness: 10);
        session.State = TestData.Disconnected();
        session.State = TestData.Connected();
        Assert.Empty(session.Writes);
    }
}

public class SettingsViewModelTests
{
    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();
        public List<AppSettings> Updates { get; } = [];
        public bool Fail { get; set; }
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new IOException("disk full");
            Updates.Add(settings);
            Current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class Info : IAppInfo
    {
        public string Version => "1.2.3";
        public string Runtime => ".NET test";
        public string OperatingSystem => "OS test";
    }

    [Fact]
    public void Defaults_are_dark_theme_system_language_and_startup_off()
    {
        var s = new SettingsViewModel(new FakeSettings(), new Info(), new LocalizationManager(), new OperationLog());
        Assert.False(s.StartWithWindows);
        Assert.True(s.Themes.Single(t => t.Code == AppThemes.Dark).IsSelected);
        Assert.True(s.Languages.Single(l => l.Code == AppLanguages.System).IsSelected);
        Assert.Equal("1.2.3", s.Version);
    }

    [Fact]
    public async Task Choosing_a_language_theme_or_startup_updates_settings()
    {
        var store = new FakeSettings();
        var s = new SettingsViewModel(store, new Info(), new LocalizationManager(), new OperationLog());
        s.Languages.Single(l => l.Code == AppLanguages.PortugueseBrazil).IsSelected = true;
        s.Themes.Single(t => t.Code == AppThemes.Light).IsSelected = true;
        s.StartWithWindows = true;
        await Task.Delay(100);
        Assert.Equal(AppLanguages.PortugueseBrazil, store.Current.Language);
        Assert.Equal(AppThemes.Light, store.Current.Theme);
        Assert.True(store.Current.StartWithWindows);
    }

    [Fact]
    public async Task A_failed_save_is_shown_and_logged_not_swallowed()
    {
        var log = new OperationLog();
        var s = new SettingsViewModel(new FakeSettings { Fail = true }, new Info(), new LocalizationManager(), log);
        s.StartWithWindows = true;
        await Task.Delay(100);
        Assert.Contains("disk full", s.Error);
        Assert.Contains(log.Entries, e => e.Level == OperationLevel.Error);
        Assert.False(s.StartWithWindows);   // reverted to what is actually stored
    }
}
