using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Diagnostics;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Profiles;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Settings;
using AocControlCenter.Hardware;
using AocControlCenter.Hardware.Native;
using AocControlCenter.Infrastructure.Settings;
using AocControlCenter.Windows;
using AocControlCenter.Windows.Display;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AocControlCenter.App;

/// <summary>Composition root.</summary>
public static class ServiceRegistration
{
    /// <summary>Registers every service and view model. Nothing here touches monitor hardware.</summary>
    public static IServiceCollection AddAocControlCenter(this IServiceCollection services)
    {
        services.AddLogging();
        services.AddSingleton<ILoggerProvider>(sp => new OperationLogLoggerProvider(sp.GetRequiredService<OperationLog>()));

        // Platform and hardware (read path and the single gated write path).
        services.AddSingleton<IMonitorNativeApi, Win32MonitorNativeApi>();
        services.AddSingleton<IMonitorWriteNativeApi, Win32MonitorWriteApi>();
        services.AddSingleton<IDisplayDeviceProvider, WindowsDisplayDeviceProvider>();
        services.AddSingleton<IDisplayModeProvider, WindowsDisplayModeProvider>();
        services.AddSingleton<IDisplayConnectionProvider, WindowsDisplayConnectionProvider>();
        services.AddSingleton<ISelectedMonitorStore>(_ => new JsonSelectedMonitorStore());
        services.AddSingleton<ISnapshotStore>(_ => new JsonFileSnapshotStore());
        services.AddSingleton<IAppSettingsStore>(_ => new JsonAppSettingsStore());
        services.AddSingleton<IMonitorDiagnosticService, MonitorDiagnosticService>();
        services.AddSingleton<IMonitorSettingsWriter, MonitorSettingsWriter>();
        services.AddSingleton<IDisplayApi, Win32DisplayApi>();
        services.AddSingleton<IDisplayWriteApi, Win32DisplayWriteApi>();
        services.AddSingleton<IDisplaySnapshotStore>(_ => new JsonDisplaySnapshotStore());
        services.AddSingleton<ICountdownClock, SystemCountdownClock>();
        services.AddSingleton<IDisplayConfigurationService, DisplayConfigurationService>();

        // Application services.
        services.AddSingleton<OperationLog>();
        services.AddSingleton(LocalizationManager.Instance);
        services.AddSingleton<ILocalizer>(sp => sp.GetRequiredService<LocalizationManager>());
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IStartupRegistration, RegistryStartupRegistration>();
        services.AddSingleton<IAppInfo, AppInfo>();
        services.AddSingleton<IDisplayChangeNotifier, SystemEventsDisplayChangeNotifier>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IMonitorSession, MonitorSession>();
        services.AddSingleton<IProfileStore>(_ => new JsonProfileStore());
        services.AddSingleton<IProfileHistoryStore>(_ => new JsonProfileHistoryStore());
        services.AddSingleton<IProfileSnapshotStore>(_ => new JsonProfileSnapshotStore());
        services.AddSingleton<IAutomationStore>(_ => new JsonAutomationStore());
        services.AddSingleton<ProfileValidator>(sp => new ProfileValidator(sp.GetRequiredService<IDisplayConfigurationService>()));
        services.AddSingleton<ProfileCatalog>();
        services.AddSingleton<ProfileStateService>();
        services.AddSingleton<IProfileGate, SettingsProfileGate>();
        services.AddSingleton<ProfileRestorationService>();
        services.AddSingleton<ProfileApplicationService>();
        services.AddSingleton<IProfileApplier>(sp => sp.GetRequiredService<ProfileApplicationService>());
        services.AddSingleton<IAutomationClock, SystemAutomationClock>();
        services.AddSingleton<IRunningApplications, ProcessRunningApplications>();
        services.AddSingleton<ISessionEvents, SystemEventsSessionEvents>();
        services.AddSingleton<IFilePicker, WpfFilePicker>();
        services.AddSingleton<AutomationEngine>();

        // View models.
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<PictureViewModel>(sp => new PictureViewModel(
            sp.GetRequiredService<IMonitorSession>(), sp.GetRequiredService<ILocalizer>(), sp.GetRequiredService<OperationLog>()));
        services.AddSingleton<ColorViewModel>(sp => new ColorViewModel(
            sp.GetRequiredService<IMonitorSession>(), sp.GetRequiredService<ILocalizer>(), sp.GetRequiredService<OperationLog>()));
        services.AddSingleton<InputViewModel>();
        services.AddSingleton<MonitorSelectorViewModel>();
        services.AddSingleton<DisplayViewModel>();
        services.AddSingleton<ProfilesViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton(sp => new MainViewModel(
            [
                sp.GetRequiredService<DashboardViewModel>(),
                sp.GetRequiredService<PictureViewModel>(),
                sp.GetRequiredService<ColorViewModel>(),
                sp.GetRequiredService<InputViewModel>(),
                sp.GetRequiredService<DisplayViewModel>(),
                sp.GetRequiredService<ProfilesViewModel>(),
                sp.GetRequiredService<DiagnosticsViewModel>(),
                sp.GetRequiredService<SettingsViewModel>(),
            ],
            sp.GetRequiredService<IMonitorSession>(), sp.GetRequiredService<ILocalizer>(), sp.GetRequiredService<MonitorSelectorViewModel>()));
        services.AddSingleton<MainWindow>();
        return services;
    }
}
