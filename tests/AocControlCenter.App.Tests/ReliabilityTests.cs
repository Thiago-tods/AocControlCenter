using System.IO;
using AocControlCenter.App.Services;

namespace AocControlCenter.App.Tests;

public sealed class ReliabilityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aoc-crash-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static Exception Thrown(string message)
    {
        try { throw new InvalidOperationException(message); } catch (Exception ex) { return ex; }
    }

    // ---- crash reports ----------------------------------------------------------------------------------------

    [Fact]
    public void A_crash_report_is_a_local_text_file_with_version_exception_and_recent_operations()
    {
        var reporter = new CrashReporter(_dir);
        var recent = new[] { new OperationEntry(DateTimeOffset.UtcNow, OperationLevel.Error, "Write", "Brightness write failed", "0x1234\nstack") };
        var path = reporter.Write("UI", Thrown("boom"), recent);

        Assert.NotNull(path);
        Assert.StartsWith(_dir, path);
        var text = File.ReadAllText(path!);
        Assert.Contains("InvalidOperationException: boom", text);
        Assert.Contains("Source:     UI", text);
        Assert.Contains("Version:    1.0.0", text);
        Assert.Contains("Brightness write failed", text);
        Assert.Contains("Nothing is sent anywhere", text);
        Assert.DoesNotContain("stack", text.Split("Recent operations")[1]);        // only the first line of details
        Assert.Single(reporter.List());
    }

    [Fact]
    public void Reports_do_not_contain_the_windows_user_name_or_machine_name()
    {
        var user = Environment.UserName;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var raw = $@"File not found: C:\Users\{user}\AppData\Local\AocControlCenter\profiles\profiles.json on {Environment.MachineName}; also {profile}\x.txt and D:\Users\Someone Else\y";
        var clean = CrashReporter.Sanitize(raw);

        Assert.DoesNotContain(@"\Users\" + user + @"\", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(profile, clean, StringComparison.OrdinalIgnoreCase);
        if (Environment.MachineName.Length >= 3) Assert.DoesNotContain(Environment.MachineName, clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"\Users\<user>\AppData", clean);
        Assert.Contains(@"AocControlCenter\profiles\profiles.json", clean);          // the useful part stays
        Assert.Contains(@"D:\Users\<user>", clean);
    }

    [Fact]
    public void Only_the_newest_reports_are_kept()
    {
        var reporter = new CrashReporter(_dir, time: new StepClock());
        for (var i = 0; i < CrashReporter.MaxReports + 5; i++) Assert.NotNull(reporter.Write("Test", Thrown("n" + i)));
        var kept = reporter.List();
        Assert.Equal(CrashReporter.MaxReports, kept.Count);
        Assert.Contains("n24", File.ReadAllText(kept[0]));                           // newest first
        Assert.DoesNotContain(kept, f => File.ReadAllText(f).Contains("Exception\r\nSystem.InvalidOperationException: n0\r"));
    }

    private sealed class StepClock : TimeProvider
    {
        private long _ticks;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero).AddMilliseconds(++_ticks * 5);
    }

    [Fact]
    public void A_disk_that_refuses_the_report_never_throws()
    {
        File.WriteAllText(_dir, "a file where the folder should be");               // CreateDirectory fails
        var reporter = new CrashReporter(_dir);
        Assert.Null(reporter.Write("UI", Thrown("x")));
        Assert.Empty(reporter.List());
        var log = new OperationLog();
        var path = new UnhandledErrorHandler(reporter, log).Handle("UI", Thrown("x"));
        Assert.Null(path);
        Assert.Contains(log.Entries, e => e.Level == OperationLevel.Error && e.Message.Contains("could not be saved"));
    }

    [Fact]
    public void An_unhandled_error_is_never_silent_it_lands_in_the_log_and_in_a_report()
    {
        var log = new OperationLog();
        var handler = new UnhandledErrorHandler(new CrashReporter(_dir), log);
        var path = handler.Handle("BackgroundTask", Thrown("late failure"));

        Assert.NotNull(path);
        var entry = Assert.Single(log.Entries);
        Assert.Equal(OperationLevel.Error, entry.Level);
        Assert.Equal("BackgroundTask", entry.Source);
        Assert.Contains(path!, entry.Message);
        Assert.Contains("InvalidOperationException", entry.Message);
    }

    [Fact]
    public void Crash_handling_has_no_network_and_no_process_launching_code_anywhere_in_the_application()
    {
        var src = Path.Combine(AppContext.BaseDirectory);
        var root = new DirectoryInfo(src);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AocControlCenter.slnx"))) root = root.Parent;
        var forbidden = new[] { "HttpClient", "WebClient", "WebRequest", "System.Net.Sockets", "TcpClient", "UdpClient", "SmtpClient", "Process.Start", "ProcessStartInfo", "ShellExecute", "Assembly.LoadFrom", "Assembly.LoadFile" };
        var offenders = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => forbidden.Where(File.ReadAllText(f).Contains).Select(t => $"{Path.GetFileName(f)}: {t}"))
            .ToList();
        Assert.Empty(offenders);        // nothing is uploaded, no update is downloaded, and no profile or file can start a program
    }

    // ---- shutdown ---------------------------------------------------------------------------------------------

    [Fact]
    public void Shutdown_work_that_finishes_in_time_reports_no_problem()
    {
        var problems = new List<string>();
        var ran = false;
        Assert.True(ShutdownGuard.RunBounded(() => { ran = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(5), problems.Add));
        Assert.True(ran);
        Assert.Empty(problems);
    }

    [Fact]
    public void Shutdown_work_that_hangs_is_abandoned_after_the_limit_and_reported()
    {
        var problems = new List<string>();
        var release = new TaskCompletionSource();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(ShutdownGuard.RunBounded(() => release.Task, TimeSpan.FromMilliseconds(150), problems.Add));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Contains("did not finish", Assert.Single(problems));
        release.SetResult();
    }

    [Fact]
    public void Shutdown_work_that_throws_is_reported_not_propagated()
    {
        var problems = new List<string>();
        Assert.False(ShutdownGuard.RunBounded(() => throw new IOException("monitor gone"), TimeSpan.FromSeconds(5), problems.Add));
        Assert.Equal("monitor gone", Assert.Single(problems));
    }

    [Fact]
    public void The_application_wires_every_unexpected_error_source_and_a_bounded_shutdown()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AocControlCenter.slnx"))) root = root.Parent;
        var app = File.ReadAllText(Path.Combine(root!.FullName, "src", "AocControlCenter.App", "App.xaml.cs"));
        Assert.Contains("DispatcherUnhandledException +=", app);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException +=", app);
        Assert.Contains("TaskScheduler.UnobservedTaskException +=", app);
        Assert.Contains("args.SetObserved()", app);
        Assert.Contains("ShutdownGuard.RunBounded", app);
        Assert.Contains("SingleInstanceName", app);
        Assert.Contains("RunAndWrite", app);
    }
}
