using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Hardware;
using AocControlCenter.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace AocControlCenter.App.Services;

/// <summary>
/// <c>AocControlCenter.exe --self-check &lt;report.json&gt;</c>: verifies that a published or installed build can load its
/// assemblies, build the service graph and read both languages, then exits. It reads no monitor, changes no display, starts no
/// automation, writes no profile and opens no window; the only file it writes is the report it was asked for.
/// </summary>
public static class SelfCheck
{
    /// <summary>The command-line switch.</summary>
    public const string Switch = "--self-check";

    /// <summary>One named check and its outcome.</summary>
    public sealed record Check(string Name, bool Passed, string Detail);

    /// <summary>Runs every check and returns them (never throws).</summary>
    public static IReadOnlyList<Check> Run()
    {
        var checks = new List<Check>();
        void Try(string name, Func<string> body)
        {
            try { checks.Add(new Check(name, true, body())); }
            catch (Exception ex) { checks.Add(new Check(name, false, ex.GetType().Name + ": " + ex.Message)); }
        }

        var assembly = typeof(SelfCheck).Assembly;
        Try("assembly-version", () => assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? throw new InvalidOperationException("No version."));
        Try("referenced-assemblies-load", () =>
        {
            var names = assembly.GetReferencedAssemblies().Where(a => a.Name!.StartsWith("AocControlCenter", StringComparison.Ordinal) || a.Name.StartsWith("Microsoft.Extensions", StringComparison.Ordinal)).ToList();
            foreach (var n in names) Assembly.Load(n);
            return $"{names.Count} assemblies";
        });
        Try("native-library-imports-resolve", () =>
        {
            // Resolves the DLL names the P/Invoke layers use, without calling any function that talks to a device.
            foreach (var dll in new[] { "dxva2.dll", "user32.dll", "gdi32.dll", "shcore.dll" })
                if (!System.Runtime.InteropServices.NativeLibrary.TryLoad(dll, assembly, DllImportSearchPath.System32, out var handle)) throw new DllNotFoundException(dll);
                else System.Runtime.InteropServices.NativeLibrary.Free(handle);
            return "dxva2, user32, gdi32, shcore";
        });
        Try("data-folder", () => AppDataLocation.Root);
        Try("service-graph", () =>
        {
            var services = new ServiceCollection().AddAocControlCenter();
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false });
            foreach (var type in new[]
                     {
                         typeof(ILocalizer), typeof(OperationLog), typeof(IMonitorNativeApi), typeof(IMonitorWriteNativeApi), typeof(IDisplayApi),
                         typeof(IDisplayWriteApi), typeof(IProfileStore), typeof(IProfileSnapshotStore), typeof(ProfileCatalog), typeof(ProfileValidator),
                         typeof(ProfileApplicationService), typeof(IAppSettingsStore), typeof(IAppInfo),
                     })
                _ = provider.GetRequiredService(type);
            // The automation engine is resolved but never started.
            var engine = provider.GetRequiredService<AutomationEngine>();
            if (engine.IsLoopRunning) throw new InvalidOperationException("The automation loop must not run during a self-check.");
            return "resolved without starting automation";
        });
        Try("localization", () =>
        {
            var loc = new LocalizationManager();
            loc.SetLanguage(AppLanguages.English);
            var en = loc["Profile.Gaming"];
            loc.SetLanguage(AppLanguages.PortugueseBrazil);
            var pt = loc["Profile.Gaming"];
            if (en == pt || string.IsNullOrWhiteSpace(pt)) throw new InvalidOperationException("Brazilian Portuguese resources did not load.");
            return $"en='{en}' pt-BR='{pt}'";
        });
        Try("built-in-profiles", () =>
            string.Join(",", DefaultProfiles.Create(DateTimeOffset.UnixEpoch).Select(p => p.Id.ToString("N")[^1])));
        Try("theme-resources", () =>
        {
            foreach (var name in new[] { "Colors.Dark.xaml", "Colors.Light.xaml", "Styles.xaml" })
            {
                var info = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/AocControlCenter;component/Themes/{name}"))
                           ?? throw new FileNotFoundException(name);
                info.Stream.Dispose();
            }
            return "themes found";
        });
        return checks;
    }

    /// <summary>Runs the checks, writes the JSON report and returns the process exit code (0 when everything passed).</summary>
    public static int RunAndWrite(string reportPath)
    {
        var checks = Run();
        var ok = checks.All(c => c.Passed);
        var report = new { version = new AppInfo().Version, ok, runtime = new AppInfo().Runtime, checks };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 3; }
        return ok ? 0 : 1;
    }
}
