using System.Windows;
using System.Windows.Threading;
using AocControlCenter.App.Services;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Profiles;
using Microsoft.Extensions.DependencyInjection;

namespace AocControlCenter.App;

/// <summary>
/// Application entry. Startup only reads: it loads preferences, shows the window and runs read-only discovery.
/// No monitor setting is written at startup; the only thing that can apply a profile then is a Startup automation rule the user
/// enabled themselves (the shipped examples are disabled).
/// </summary>
public partial class App : Application
{
    /// <summary>Name of the single-instance mutex. The installer uses the same name to detect a running copy.</summary>
    public const string SingleInstanceName = "AocControlCenter.SingleInstance";

    private ServiceProvider? _services;
    private Mutex? _instance;
    private UnhandledErrorHandler? _errors;
    private AutomationEngine? _automation;

    /// <summary>
    /// Set by the UI test host before it creates the application. WPF raises <see cref="OnStartup"/> for any <see cref="App"/>
    /// created on a running dispatcher, and the real startup (real services, real stores, real monitor discovery, automation)
    /// must never run inside tests.
    /// </summary>
    public static bool SuppressStartup { get; set; }

    /// <inheritdoc />
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SuppressStartup) return;

        // Packaging check: loads everything, touches no hardware, opens no window, then exits.
        var args = e.Args;
        var check = Array.FindIndex(args, a => string.Equals(a, SelfCheck.Switch, StringComparison.OrdinalIgnoreCase));
        if (check >= 0)
        {
            Shutdown(SelfCheck.RunAndWrite(check + 1 < args.Length ? args[check + 1] : "self-check.json"));
            return;
        }

        // One instance at a time: two copies could write the same monitor and the same recovery files.
        _instance = new Mutex(true, SingleInstanceName, out var first);
        if (!first)
        {
            var loc = AocControlCenter.App.Localization.LocalizationManager.Instance;
            MessageBox.Show(loc["App.AlreadyRunning"], loc["App.Name"], MessageBoxButton.OK, MessageBoxImage.Information);
            _instance.Dispose();
            _instance = null;
            Shutdown(0);
            return;
        }

        _services = new ServiceCollection().AddAocControlCenter().BuildServiceProvider();
        var log = _services.GetRequiredService<OperationLog>();
        InstallErrorHandlers(log);
        try
        {
            await _services.GetRequiredService<ISettingsService>().LoadAsync();
            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();

            var session = _services.GetRequiredService<IMonitorSession>();
            session.StartMonitoring();
            await session.RefreshAsync();
            await StartAutomationAsync(log);
        }
        catch (Exception ex)
        {
            log.Add(OperationLevel.Error, "Startup", "Startup failed.", ex.ToString());
            var report = _errors?.Handle("Startup", ex);
            var text = AocControlCenter.App.Localization.LocalizationManager.Instance;
            MessageBox.Show(text.Format("App.StartupFailed", ex.Message) + (report is null ? "" : Environment.NewLine + Environment.NewLine + report),
                text["App.Name"], MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Loads profiles and rules off the UI thread and starts the automation engine (which only polls while a rule needs it).</summary>
    private async Task StartAutomationAsync(OperationLog log)
    {
        try
        {
            var services = _services!;
            var catalog = services.GetRequiredService<ProfileCatalog>();
            var state = services.GetRequiredService<ProfileStateService>();
            var engine = services.GetRequiredService<AutomationEngine>();
            _automation = engine;
            engine.ErrorOccurred += (_, message) => log.Add(OperationLevel.Error, "Automation", message);
            await Task.Run(async () =>
            {
                await catalog.LoadAsync();
                await state.LoadAsync();
                await engine.StartAsync();
            });
        }
        catch (Exception ex)
        {
            log.Add(OperationLevel.Error, "Automation", "Automation could not start.", ex.ToString());
        }
    }

    /// <summary>Every unexpected error becomes a Diagnostics entry and a local crash report; none is silent and none is uploaded.</summary>
    private void InstallErrorHandlers(OperationLog log)
    {
        _errors = new UnhandledErrorHandler(new CrashReporter(), log);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) _errors.Handle(args.IsTerminating ? "Fatal" : "AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _errors.Handle("BackgroundTask", args.Exception);
            args.SetObserved();
        };
        var existing = new CrashReporter().List();
        if (existing.Count > 0)
            log.Add(OperationLevel.Warning, "Startup", $"{existing.Count} crash report(s) from earlier runs are saved in {new CrashReporter().Directory}. They have not been sent anywhere.");
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // The window keeps running: monitor and display state are untouched by a UI fault, and the error is never silent.
        _errors?.Handle("UI", e.Exception);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        // Optional "on exit" rules. Bounded, so closing the app can never hang on a slow monitor.
        if (_automation is { } engine)
            ShutdownGuard.RunBounded(() => engine.ExitAsync(), TimeSpan.FromSeconds(5),
                problem => _errors?.Handle("Shutdown", new TimeoutException(problem)));
        try { _services?.Dispose(); }
        catch (Exception ex) { _errors?.Handle("Shutdown", ex); }
        try { _instance?.ReleaseMutex(); } catch (ApplicationException) { }
        _instance?.Dispose();
        base.OnExit(e);
    }
}
