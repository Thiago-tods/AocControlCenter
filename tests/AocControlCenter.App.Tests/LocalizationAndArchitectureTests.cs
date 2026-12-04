using System.Globalization;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Settings;
using AocControlCenter.Core.Vcp;
using AocControlCenter.Core.Monitors;

namespace AocControlCenter.App.Tests;

internal static class Repo
{
    public static string Root { get; } = Find();
    public static string AppDir => Path.Combine(Root, "src", "AocControlCenter.App");

    private static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (d.GetFiles("*.slnx").Length > 0) return d.FullName;
        throw new DirectoryNotFoundException("Solution root not found.");
    }

    public static IEnumerable<string> AppFiles(string pattern) =>
        Directory.EnumerateFiles(AppDir, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
}

public class LocalizationTests
{
    private static readonly ResourceManager Rm = new("AocControlCenter.App.Resources.Strings", typeof(LocalizationManager).Assembly);

    private static HashSet<string> Keys(CultureInfo culture) =>
        Rm.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();

    [Fact]
    public void English_and_Portuguese_define_exactly_the_same_keys()
    {
        var en = Keys(CultureInfo.InvariantCulture);
        var pt = Keys(CultureInfo.GetCultureInfo("pt-BR"));
        Assert.Empty(en.Except(pt));
        Assert.Empty(pt.Except(en));
        Assert.True(en.Count > 100);
    }

    [Fact]
    public void Every_key_used_in_xaml_exists()
    {
        var keys = Keys(CultureInfo.InvariantCulture);
        var used = Repo.AppFiles("*.xaml")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{loc:Loc\s+([A-Za-z0-9_.]+)\}").Select(m => m.Groups[1].Value))
            .ToHashSet();
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(keys));
    }

    [Fact]
    public void Every_literal_key_used_in_code_exists()
    {
        var keys = Keys(CultureInfo.InvariantCulture);
        var used = Repo.AppFiles("*.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:Loc|_loc|loc|localizer)(?:\.Format\(|\[)\s*""([A-Za-z0-9_.]+)""").Select(m => m.Groups[1].Value))
            .Concat(Repo.AppFiles("*.cs").SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:TitleKey|titleKey|\bbase\()\s*[^""\n]*""(Nav\.[A-Za-z]+)""").Select(m => m.Groups[1].Value)))
            .Concat(Repo.AppFiles("*.cs").SelectMany(f => Regex.Matches(File.ReadAllText(f), @"""((?:Slider|Picture|Value|Dashboard|Color|Display|Diag|Settings|Profile|Profiles|Connection)\.[A-Za-z0-9_.]+)""").Select(m => m.Groups[1].Value)))
            .ToHashSet();
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(keys));
    }

    [Fact]
    public void Keys_built_from_enums_exist_for_every_enum_value()
    {
        var keys = Keys(CultureInfo.InvariantCulture);
        var expected = new List<string>();
        expected.AddRange(Enum.GetNames<FeatureSupport>().Select(n => $"Support.{n}"));
        expected.AddRange(Enum.GetNames<VcpReadStatus>().Select(n => $"Read.{n}"));
        expected.AddRange(Enum.GetNames<WriteRejection>().Where(n => n != "None").Select(n => $"Reject.{n}"));
        expected.AddRange(Enum.GetNames<ConnectionStatus>().SelectMany(n => new[] { $"Connection.{n}", $"Connection.Message.{n}" }));
        expected.AddRange(Enum.GetNames<DisplayOrientation>().Select(n => $"Orientation.{n}"));
        expected.AddRange(Enum.GetNames<DisplayOutputTechnology>().Where(n => n != "Unknown").Select(n => $"Output.{n}"));
        Assert.Empty(expected.Except(keys));
    }

    [Fact]
    public void Portuguese_is_really_translated()
    {
        var en = new LocalizationManager(); en.SetLanguage(AppLanguages.English);
        var pt = new LocalizationManager(); pt.SetLanguage(AppLanguages.PortugueseBrazil);
        string[] sameOk = ["App.Name", "Settings.Runtime", "Profiles.Result", "Profiles.Trigger.Manual", "Editor.Monitor", "Summary.Monitor"];
        var untranslated = Keys(CultureInfo.InvariantCulture).Where(k => !sameOk.Contains(k) && en[k] == pt[k]).ToList();
        Assert.True(untranslated.Count <= 8, "Possibly untranslated: " + string.Join(", ", untranslated));
        Assert.Equal("Painel", pt["Nav.Dashboard"]);
        Assert.Equal("Dashboard", en["Nav.Dashboard"]);
    }

    [Fact]
    public void Format_strings_keep_their_placeholders_in_both_languages()
    {
        var en = new LocalizationManager(); en.SetLanguage(AppLanguages.English);
        var pt = new LocalizationManager(); pt.SetLanguage(AppLanguages.PortugueseBrazil);
        foreach (var k in Keys(CultureInfo.InvariantCulture))
        {
            var a = Regex.Matches(en[k], @"\{\d\}").Select(m => m.Value).Order().ToArray();
            var b = Regex.Matches(pt[k], @"\{\d\}").Select(m => m.Value).Order().ToArray();
            Assert.True(a.SequenceEqual(b), $"Placeholder mismatch in '{k}'");
        }
    }

    [Fact]
    public void Switching_language_raises_change_notifications_and_a_missing_key_is_visible_not_silent()
    {
        var loc = new LocalizationManager();
        var changed = new List<string?>();
        var culture = 0;
        loc.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        loc.CultureChanged += (_, _) => culture++;
        loc.SetLanguage(AppLanguages.PortugueseBrazil);
        Assert.Contains("Item[]", changed);
        Assert.Equal(1, culture);
        loc.SetLanguage(AppLanguages.PortugueseBrazil);   // no change, no notification
        Assert.Equal(1, culture);

        Assert.Equal("[No.Such.Key]", loc["No.Such.Key"]);
        Assert.Contains("No.Such.Key", LocalizationManager.MissingKeys);
        LocalizationManager.MissingKeys.Remove("No.Such.Key");
    }

    [Theory]
    [InlineData(AppLanguages.English, "en")]
    [InlineData(AppLanguages.PortugueseBrazil, "pt-BR")]
    public void Language_codes_resolve_to_cultures(string code, string expected) =>
        Assert.Equal(expected, LocalizationManager.Resolve(code).Name);
}

public class ArchitectureTests
{
    [Fact]
    public void Code_behind_and_xaml_contain_no_hardware_logic()
    {
        string[] forbidden = ["AocControlCenter.Hardware", "IMonitorNativeApi", "IMonitorWriteNativeApi", "IMonitorSettingsWriter", "SetVcp", "SetFeature", "WriteAsync", "NativeMethods", "DllImport"];
        var codeBehind = Repo.AppFiles("*.xaml.cs").Concat(Repo.AppFiles("Controls.cs")).ToList();
        Assert.NotEmpty(codeBehind);
        foreach (var f in codeBehind.Concat(Repo.AppFiles("*.xaml")))
        {
            var text = File.ReadAllText(f);
            foreach (var word in forbidden)
                Assert.False(text.Contains(word, StringComparison.Ordinal), $"{Path.GetFileName(f)} contains '{word}'");
        }
    }

    [Fact]
    public void View_models_depend_on_the_session_not_on_hardware_types()
    {
        var vmTypes = typeof(MainViewModel).Assembly.GetTypes().Where(t => t.Namespace == "AocControlCenter.App.ViewModels").ToList();
        Assert.NotEmpty(vmTypes);
        foreach (var t in vmTypes)
        {
            var used = t.GetConstructors().SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                .Concat(t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Select(f => f.FieldType));
            Assert.DoesNotContain(used, u => u.Namespace?.StartsWith("AocControlCenter.Hardware", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(used, u => u == typeof(IMonitorSettingsWriter));
        }
    }

    [Fact]
    public void Only_the_session_holds_the_settings_writer()
    {
        var holders = typeof(MonitorSession).Assembly.GetTypes()
            .Where(t => t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Any(f => f.FieldType == typeof(IMonitorSettingsWriter)))
            .Select(t => t.Name);
        Assert.Equal(["MonitorSession"], holders);
    }

    [Fact]
    public void No_color_or_input_or_display_or_profile_write_apis_exist_in_the_app()
    {
        var methods = typeof(MonitorSession).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Select(m => m.Name);
        Assert.DoesNotContain(methods, n => n.Contains("InputSource", StringComparison.OrdinalIgnoreCase) || n.Contains("ApplyProfile", StringComparison.OrdinalIgnoreCase)
            || n.Contains("SetRgb", StringComparison.OrdinalIgnoreCase) || n.Contains("ChangeDisplaySettings", StringComparison.OrdinalIgnoreCase)
            || n.Contains("SetResolution", StringComparison.OrdinalIgnoreCase));
        // The only thing the session can write is WritableFeature (brightness, contrast, RGB gains, preset, input).
        var write = typeof(IMonitorSession).GetMethod(nameof(IMonitorSession.WriteAsync))!;
        Assert.Equal(typeof(WritableFeature), write.GetParameters()[0].ParameterType);
    }

    [Fact]
    public void No_hardcoded_language_conditionals_in_views_or_view_models()
    {
        var files = Repo.AppFiles("*.cs").Where(f => f.Contains("ViewModels") || f.Contains("Views")).ToList();
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            Assert.DoesNotMatch(@"Culture(\.Name|\.TwoLetterISOLanguageName)?\s*==", text);
            Assert.DoesNotMatch(@"==\s*""(en|pt)(-BR)?""", text);
        }
    }

    [Fact]
    public void Startup_code_never_writes()
    {
        var app = File.ReadAllText(Path.Combine(Repo.AppDir, "App.xaml.cs"));
        Assert.DoesNotContain("WriteAsync", app);
        Assert.DoesNotContain("RestoreOriginalAsync", app);
        Assert.Contains("RefreshAsync", app);
    }

    [Fact]
    public void Input_switching_is_reachable_only_from_the_confirmation_command()
    {
        var callers = Repo.AppFiles("*.cs")
            .Where(f => File.ReadAllText(f).Contains("SwitchInputAsync(", StringComparison.Ordinal))
            .Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["DiscreteFeatureViewModels.cs", "MonitorSession.cs"], callers);

        var vm = File.ReadAllText(Path.Combine(Repo.AppDir, "ViewModels", "DiscreteFeatureViewModels.cs"));
        Assert.Single(Regex.Matches(vm, @"SwitchInputAsync\("));
        Assert.Contains("userConfirmed: true", vm);
        // ...and that single call sits inside ConfirmAsync, which only the confirm command runs.
        var confirm = vm[vm.IndexOf("private async Task ConfirmAsync", StringComparison.Ordinal)..];
        Assert.True(confirm.IndexOf("SwitchInputAsync(", StringComparison.Ordinal) > 0);
        Assert.DoesNotContain("SwitchInputAsync", vm[..vm.IndexOf("private async Task ConfirmAsync", StringComparison.Ordinal)]);
    }

    [Fact]
    public void View_models_and_views_import_no_native_functions()
    {
        foreach (var f in Repo.AppFiles("*.cs").Where(f => f.Contains("ViewModels") || f.Contains("Views")))
        {
            var text = File.ReadAllText(f);
            Assert.False(text.Contains("DllImport", StringComparison.Ordinal) || text.Contains("LibraryImport", StringComparison.Ordinal), f);
        }
    }

    [Fact]
    public void Startup_and_navigation_never_switch_the_input_or_change_a_preset()
    {
        foreach (var name in new[] { "App.xaml.cs", "ServiceRegistration.cs" })
        {
            var text = File.ReadAllText(Path.Combine(Repo.AppDir, name));
            Assert.DoesNotContain("SwitchInputAsync", text);
            Assert.DoesNotContain("ColorPreset", text);
        }
    }

    [Fact]
    public void Preset_changes_are_reachable_only_from_the_confirmation_command()
    {
        var callers = Repo.AppFiles("*.cs")
            .Where(f => File.ReadAllText(f).Contains("ApplyPresetAsync(", StringComparison.Ordinal))
            .Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["DiscreteFeatureViewModels.cs", "MonitorSession.cs"], callers);
        var vm = File.ReadAllText(Path.Combine(Repo.AppDir, "ViewModels", "DiscreteFeatureViewModels.cs"));
        Assert.Single(Regex.Matches(vm, @"ApplyPresetAsync\("));
        Assert.Contains("userConfirmed: true", vm);
        // No view model writes the preset through the generic path either.
        Assert.DoesNotContain("WriteAsync(WritableFeature.ColorPreset", vm);
    }
}
