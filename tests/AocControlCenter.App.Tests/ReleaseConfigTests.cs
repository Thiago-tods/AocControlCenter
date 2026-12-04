using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Releases;

namespace AocControlCenter.App.Tests;

/// <summary>The release configuration is code too: version, metadata, publish settings and installer rules are pinned by tests.</summary>
public class ReleaseConfigTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AocControlCenter.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Root(), .. parts]));

    private static string PropsVersion() => XDocument.Parse(Read("Directory.Build.props")).Descendants("Version").Single().Value;

    private static string Iss() => Read("installer", "AocControlCenter.iss");

    private static string IssSection(string name)
    {
        var m = Regex.Match(Iss(), @"^\[" + name + @"\]\s*$(?<body>.*?)(?=^\[|\z)", RegexOptions.Multiline | RegexOptions.Singleline);
        return m.Success ? m.Groups["body"].Value : "";
    }

    // ---- identity and versioning ---------------------------------------------------------------------------------

    [Fact]
    public void The_release_version_is_1_0_0_and_a_valid_semantic_version()
    {
        Assert.Equal("1.0.0", PropsVersion());
        Assert.True(SemanticVersion.TryParse(PropsVersion(), out _));
    }

    [Fact]
    public void Source_paths_are_mapped_to_a_stable_root_so_assemblies_and_pdbs_carry_no_build_machine_folder()
    {
        var props = XDocument.Parse(Read("Directory.Build.props"));
        string Prop(string name) => props.Descendants(name).Single().Value;

        Assert.Equal("true", Prop("Deterministic"));
        Assert.Equal("portable", Prop("DebugType"));                                         // portable PDBs, as before
        Assert.Contains("MSBuildThisFileDirectory", Prop("RepositoryRootDirectory"));       // the root is this repository, wherever it is cloned
        Assert.Equal("$(RepositoryRootDirectory)=/_/", Prop("PathMap"));                    // repository root -> /_/
        Assert.DoesNotMatch(@"[A-Za-z]:\\", Read("Directory.Build.props"));                  // no hard-coded drive path

        // No project may switch the mapping or determinism off, add SourceLink-style rewriting, or drop PDBs on its own.
        foreach (var csproj in Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(csproj);
            Assert.DoesNotContain("<PathMap", text);
            Assert.DoesNotContain("<Deterministic>false", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<DeterministicSourcePaths>false", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<EmbedAllSources", text);                                // embedded-source behavior stays the SDK default
        }

        // The release script must neither override the mapping on the command line nor skip the check of its output.
        var script = Read("scripts", "Build-Release.ps1");
        Assert.DoesNotContain("-p:PathMap", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/p:PathMap", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-p:Deterministic", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Test-PathMapping.ps1", script);
        var check = Read("scripts", "Test-PathMapping.ps1");
        Assert.Contains("exit 1", check);
        Assert.Contains("ReadAllBytes", check);                                              // read-only check
        Assert.DoesNotContain("WriteAllBytes", check);
        Assert.DoesNotContain("Remove-Item", check);
    }

    [Fact]
    public void Every_assembly_carries_the_release_version_and_the_product_metadata()
    {
        foreach (var assembly in new[] { typeof(App).Assembly, typeof(ProfileCatalog).Assembly, typeof(AocControlCenter.Infrastructure.Settings.AppDataLocation).Assembly, typeof(AocControlCenter.Hardware.IMonitorNativeApi).Assembly })
        {
            var info = FileVersionInfo.GetVersionInfo(assembly.Location);
            Assert.Equal(PropsVersion(), info.ProductVersion);
            Assert.Equal("AOC Control Center", info.ProductName);
            Assert.Equal(PropsVersion() + ".0", info.FileVersion);
            Assert.False(string.IsNullOrWhiteSpace(info.CompanyName));
        }
        Assert.Equal(PropsVersion(), new AppInfo().Version);          // what the About section shows
        Assert.Equal("AocControlCenter", typeof(App).Assembly.GetName().Name);
    }

    [Fact]
    public void No_publisher_certificate_or_license_is_invented()
    {
        var props = Read("Directory.Build.props");
        Assert.DoesNotContain("PackageLicense", props);
        Assert.DoesNotContain("SignAssembly", props);
        Assert.DoesNotContain("Certificate", Read("src", "AocControlCenter.App", "AocControlCenter.App.csproj"));
        Assert.Contains("\"codeSigned\": false", Read("scripts", "Build-Release.ps1").Replace("codeSigned = $false", "\"codeSigned\": false"));
    }

    [Fact]
    public void The_MIT_license_is_present_and_the_copyright_holder_is_never_invented()
    {
        var license = Read("LICENSE");
        Assert.StartsWith("MIT License", license);
        Assert.Contains("Permission is hereby granted, free of charge", license);
        Assert.Contains("THE SOFTWARE IS PROVIDED \"AS IS\"", license);

        // Either the owner confirmed a holder (placeholder gone) or the placeholder is still clearly marked and the decision document says so.
        var holderLine = license.Split('\n').Single(l => l.StartsWith("Copyright (c)"));
        var decision = Read("docs", "LICENSE_DECISION.md");
        Assert.Contains("MIT", decision);
        if (holderLine.Contains("COPYRIGHT HOLDER", StringComparison.Ordinal))
            Assert.Contains("not confirmed", decision, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("MIT", Read("README.md"));
        Assert.Contains("not affiliated", Read("README.md"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Apache-2.0", Read("THIRD_PARTY_NOTICES.md"));
    }

    [Fact]
    public void The_release_script_and_installer_ship_the_license_files_and_the_holder_is_consistent()
    {
        var script = Read("scripts", "Build-Release.ps1");
        Assert.Contains("Copy-Item (Join-Path $root 'LICENSE') $publish", script);          // publish folder: installer and zip both get it
        Assert.Contains("THIRD_PARTY_NOTICES.md", script);
        Assert.Contains("THIRD-PARTY-NOTICES.TXT", script);
        Assert.Contains("IO.Compression.ZipArchive", script);                                // portable zip entries use forward slashes
        Assert.DoesNotContain("Compress-Archive -Path", script);                             // PowerShell 5.1 writes backslash entry names
        Assert.Contains("licenses\\microsoft-extensions", script);                           // package-level notices ship too
        Assert.Contains("licenses\\microsoft-extensions\\THIRD-PARTY-NOTICES.TXT", Read("scripts", "Test-Installer.ps1"));
        Assert.Contains("* @Thiago-tods", Read(".github", "CODEOWNERS"));
        Assert.DoesNotContain("REPLACE-WITH", Read(".github", "CODEOWNERS"));
        Assert.Contains("LicenseFile={#SourceDir}\\LICENSE", Read("installer", "AocControlCenter.iss"));

        var holder = "Thiago Oliveira da Silva";
        Assert.Contains($"Copyright (c) 2026 {holder}", Read("LICENSE"));
        Assert.Contains($"<Company>{holder}</Company>", Read("Directory.Build.props"));
        Assert.Contains($"AppPublisher={holder}", Read("installer", "AocControlCenter.iss"));
    }

    [Fact]
    public void Public_repository_community_files_and_workflows_exist_and_the_ci_never_runs_hardware_tests()
    {
        foreach (var file in new[] { "SECURITY.md", "CONTRIBUTING.md", "CODE_OF_CONDUCT.md", ".editorconfig", ".gitignore", "CHANGELOG.md",
                     Path.Combine(".github", "pull_request_template.md"), Path.Combine(".github", "workflows", "ci.yml"),
                     Path.Combine(".github", "workflows", "dependency-review.yml"), Path.Combine(".github", "ISSUE_TEMPLATE", "bug_report.yml") })
            Assert.True(File.Exists(Path.Combine(Root(), file)), file);

        var ci = Read(".github", "workflows", "ci.yml");
        Assert.Contains("contents: read", ci);
        Assert.DoesNotContain("AOC_HARDWARE_TESTS", ci.Replace("(AOC_HARDWARE_TESTS,", ""));   // only named in a comment, never set
        Assert.DoesNotContain("secrets.", ci);
        Assert.DoesNotContain("upload-artifact", ci);
        Assert.DoesNotContain("gh release", ci);
        Assert.DoesNotContain("contents: write", ci);
    }

    [Fact]
    public void The_application_icon_is_a_real_multi_size_icon_used_by_the_exe_and_the_window()
    {
        var icon = File.ReadAllBytes(Path.Combine(Root(), "src", "AocControlCenter.App", "Assets", "app.ico"));
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, icon[..4]);
        var count = BitConverter.ToUInt16(icon, 4);
        Assert.True(count >= 6);
        Assert.Contains(Enumerable.Range(0, count), i => icon[6 + 16 * i] == 0);       // a 256 px frame
        Assert.Contains("Assets/app.ico", Read("src", "AocControlCenter.App", "AocControlCenter.App.csproj"));
        Assert.Contains("Assets/app.ico", Read("src", "AocControlCenter.App", "MainWindow.xaml"));
        Assert.Contains("Title=\"{Binding AppName}\"", Read("src", "AocControlCenter.App", "MainWindow.xaml"));
    }

    [Fact]
    public void The_manifest_never_asks_for_elevation()
    {
        var manifest = Read("src", "AocControlCenter.App", "app.manifest");
        Assert.Contains("asInvoker", manifest);
        Assert.DoesNotContain("requireAdministrator", manifest);
        Assert.DoesNotContain("highestAvailable", manifest);
    }

    // ---- publish configuration -----------------------------------------------------------------------------------

    [Fact]
    public void The_publish_configuration_is_self_contained_win_x64_without_trimming_or_single_file()
    {
        var csproj = Read("src", "AocControlCenter.App", "AocControlCenter.App.csproj");
        var publish = XDocument.Parse(csproj).Descendants("PropertyGroup").Single(g => (string?)g.Attribute("Condition") == "'$(RuntimeIdentifier)' == 'win-x64'");
        Assert.Equal("true", publish.Element("SelfContained")!.Value);
        Assert.Equal("false", publish.Element("PublishTrimmed")!.Value);       // WPF, reflection DI and resource lookup are not trim-safe
        Assert.Equal("false", publish.Element("PublishSingleFile")!.Value);    // evaluated: see docs/RELEASE_PROCESS.md
        Assert.Contains("<UseWPF>true</UseWPF>", csproj);
        Assert.Contains("<OutputType>WinExe</OutputType>", csproj);
        Assert.Contains("<SatelliteResourceLanguages>en;pt-BR</SatelliteResourceLanguages>", csproj);
    }

    [Fact]
    public void Runtime_dependencies_stay_minimal()
    {
        // Only Microsoft.Extensions packages are allowed in production projects; anything else needs a deliberate, reviewed change.
        var packages = Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(f => XDocument.Load(f).Descendants("PackageReference").Select(p => (string)p.Attribute("Include")!))
            .Distinct().ToList();
        Assert.NotEmpty(packages);
        Assert.All(packages, p => Assert.StartsWith("Microsoft.Extensions.", p));
        Assert.Contains("<NuGetAudit>true</NuGetAudit>", Read("Directory.Build.props"));
    }

    [Fact]
    public void The_production_assemblies_and_native_libraries_load_through_the_self_check()
    {
        var checks = SelfCheck.Run();
        Assert.All(checks.Where(c => c.Name != "theme-resources"), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Contains(checks, c => c.Name == "service-graph" && c.Passed);
        Assert.Contains(checks, c => c.Name == "localization" && c.Passed);
    }

    [Fact]
    public void The_self_check_writes_only_its_report_and_creates_no_application_data()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aoc-selfcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            var report = Path.Combine(dir, "report.json");
            var dataRoot = AocControlCenter.Infrastructure.Settings.AppDataLocation.Root;
            var before = Directory.Exists(dataRoot) ? Directory.GetFiles(dataRoot, "*", SearchOption.AllDirectories).Length : 0;
            var exit = SelfCheck.RunAndWrite(report);
            Assert.True(File.Exists(report));
            Assert.Equal(["report.json"], Directory.GetFiles(dir).Select(Path.GetFileName));
            Assert.Contains("\"version\": \"" + PropsVersion() + "\"", File.ReadAllText(report));
            Assert.True(exit is 0 or 1);
            var data = AocControlCenter.Infrastructure.Settings.AppDataLocation.Root;
            Assert.Equal(before, Directory.Exists(data) ? Directory.GetFiles(data, "*", SearchOption.AllDirectories).Length : 0);   // no application data created
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Native_libraries_are_loaded_from_system32_only()
    {
        foreach (var assembly in new[] { typeof(App).Assembly, typeof(AocControlCenter.Hardware.IMonitorNativeApi).Assembly, typeof(AocControlCenter.Windows.WindowsDisplayDeviceProvider).Assembly })
        {
            var attribute = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute>(assembly);
            Assert.NotNull(attribute);
            Assert.Equal(System.Runtime.InteropServices.DllImportSearchPath.System32, attribute!.Paths);
        }
    }

    [Fact]
    public void Every_dll_import_names_a_system_library_without_a_path()
    {
        var imports = Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(File.ReadAllLines).Where(l => l.Contains("[DllImport(")).ToList();
        Assert.NotEmpty(imports);
        Assert.All(imports, l => Assert.DoesNotMatch(@"DllImport\(\s*""[^""]*[\\/:]", l));       // no absolute or relative paths
    }

    // ---- installer -----------------------------------------------------------------------------------------------

    [Fact]
    public void The_installer_version_default_matches_the_release_version()
    {
        Assert.Matches("#define AppVersion \"" + Regex.Escape(PropsVersion()) + "\"", Iss());
        Assert.Contains("#define AppVersionNumeric \"" + PropsVersion() + ".0\"", Iss());
        Assert.Contains("OutputBaseFilename=AOCControlCenter-{#AppVersion}-win-x64-setup", Iss());
        Assert.Contains("AOCControlCenter-$version-win-x64-portable", Read("scripts", "Build-Release.ps1"));
    }

    [Fact]
    public void The_installer_needs_no_administrator_rights_and_targets_x64_windows_10()
    {
        var iss = Iss();
        Assert.Contains("PrivilegesRequired=lowest", iss);
        Assert.DoesNotContain("PrivilegesRequired=admin", iss);
        Assert.Contains("ArchitecturesAllowed=x64compatible", iss);
        Assert.Contains("MinVersion=10.0", iss);
        Assert.Contains("DefaultDirName={autopf}", iss);
        Assert.DoesNotContain("DisableDirPage=yes", iss);                       // the installation folder can be chosen
    }

    [Fact]
    public void The_installer_adds_no_startup_entry_and_the_desktop_shortcut_is_optional()
    {
        var iss = Iss();
        Assert.Equal("", IssSection("Registry").Trim());
        Assert.DoesNotContain(@"CurrentVersion\Run", iss, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("{userstartup}", iss);
        Assert.DoesNotContain("{commonstartup}", iss);
        Assert.Matches(@"Name: ""desktopicon"".*Flags: unchecked", iss);
        Assert.Contains("Tasks: desktopicon", iss);
        Assert.Contains("{group}", IssSection("Icons"));                         // Start Menu shortcut
    }

    [Fact]
    public void Uninstalling_never_deletes_user_data_snapshots_or_recovery_files()
    {
        var iss = Iss();
        Assert.Equal("", IssSection("UninstallDelete").Trim());
        Assert.Equal("", IssSection("InstallDelete").Trim());
        Assert.DoesNotContain("deleteafterinstall", iss, StringComparison.OrdinalIgnoreCase);
        var files = IssSection("Files");
        Assert.DoesNotContain("{localappdata}", files);
        Assert.DoesNotContain("{userappdata}", files);
        Assert.All(Regex.Matches(files, "DestDir: \"([^\"]+)\"").Select(m => m.Groups[1].Value), d => Assert.StartsWith("{app}", d));
        // The only mention of the data folder is the message telling people it was kept.
        foreach (var word in new[] { "DelTree", "DeleteFile", "RemoveDir", "RenameFile" }) Assert.DoesNotContain(word, iss);
        for (var at = iss.IndexOf("{localappdata}", StringComparison.Ordinal); at >= 0; at = iss.IndexOf("{localappdata}", at + 1, StringComparison.Ordinal))
            Assert.Contains("MsgBox(", iss[Math.Max(0, at - 300)..at]);   // the only mention is the message that says the data was kept
        var data = AocControlCenter.Infrastructure.Settings.AppDataLocation.Root;
        Assert.DoesNotContain("Program Files", data);                            // data is per user, outside any install folder
    }

    [Fact]
    public void The_installer_is_version_aware_and_refuses_downgrades_and_running_copies()
    {
        var iss = Iss();
        Assert.Contains("CompareVersions('{#AppVersion}', Existing) < 0", iss);
        Assert.Contains("Uninstall\\{{#AppGuid}}_is1'", iss);   // the registry key name carries the braces around the AppId
        Assert.Contains("AppMutex={#AppMutexName}", iss);
        Assert.Contains("#define AppMutexName \"" + App.SingleInstanceName + "\"", iss);
        Assert.Contains("CloseApplications=yes", iss);
        Assert.Contains("UsePreviousAppDir=yes", iss);
        Assert.Matches(@"#define AppGuid ""[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}""", iss);
    }

    [Fact]
    public void The_installer_ships_both_languages_and_branding()
    {
        var iss = Iss();
        Assert.Contains("BrazilianPortuguese.isl", iss);
        Assert.Contains("SetupIconFile=..\\src\\AocControlCenter.App\\Assets\\app.ico", iss);
        Assert.Contains("AppPublisher=", iss);
        Assert.True(File.Exists(Path.Combine(Root(), "installer", "wizard-large.bmp")));
        Assert.True(File.Exists(Path.Combine(Root(), "installer", "wizard-small.bmp")));
        var notice = Read("installer", "InstallNotice.txt");
        Assert.Contains("not code-signed", notice);
        Assert.Contains("0xC0262582", notice);
        Assert.Contains("Physically verified on an AOC 22B30HM23: brightness, contrast and red gain.", notice);
    }

    [Fact]
    public void The_release_scripts_run_the_required_validation_commands_in_order()
    {
        var script = Read("scripts", "Build-Release.ps1");
        var order = new[] { "dotnet restore", "dotnet build --no-restore", "dotnet build -c Release --no-restore --no-incremental", "dotnet test", "dotnet publish src/AocControlCenter.App/AocControlCenter.App.csproj -c Release -r win-x64 --self-contained true", "--self-check", "ISCC" };
        var last = -1;
        foreach (var step in order)
        {
            var i = script.IndexOf(step, last + 1, StringComparison.Ordinal);
            Assert.True(i > last, $"'{step}' is missing or out of order in Build-Release.ps1");
            last = i;
        }
        Assert.DoesNotContain("git ", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Invoke-WebRequest", script);
        Assert.DoesNotContain("AOC_HARDWARE_TESTS", script);                      // hardware tests stay opt-in and are never part of a release build
        Assert.DoesNotContain("AOC_PHYSICAL_DISPLAY_TESTS", script);
    }

    // ---- hardware claims ----------------------------------------------------------------------------------------

    [Fact]
    public void Compatibility_documents_state_the_verified_results_without_overstating_them()
    {
        var doc = Read("docs", "HARDWARE_COMPATIBILITY.md");
        Assert.Contains("0xC0262582", doc);
        foreach (var feature in new[] { "Brightness", "Contrast", "Red gain", "Green gain", "Blue gain", "Color preset", "Input switching", "Windows display" })
            Assert.Contains(feature, doc);
        Assert.DoesNotMatch(@"(?i)(green|blue) gain[^\n]*\bphysically verified\b(?![^\n]*not)", doc.Replace("Not physically verified", "").Replace("not physically verified", ""));
        var readme = Read("README.md");
        Assert.Contains("not physically verified", readme, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fully tested on hardware", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Physical_hardware_tests_remain_opt_in()
    {
        var tests = Directory.EnumerateFiles(Path.Combine(Root(), "tests", "AocControlCenter.Hardware.Tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).Select(File.ReadAllText).ToList();
        Assert.Contains(tests, t => t.Contains("AOC_HARDWARE_TESTS"));
        Assert.Contains(tests, t => t.Contains("AOC_PHYSICAL_DISPLAY_TESTS"));
    }
}
