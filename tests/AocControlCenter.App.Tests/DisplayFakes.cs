using AocControlCenter.Core.Display;
using Microsoft.Extensions.DependencyInjection;
using AocControlCenter.Core.Monitors;
using AocControlCenter.Core.Results;

namespace AocControlCenter.App.Tests;

/// <summary>Builds displays without Windows.</summary>
internal static class DisplayData
{
    public const string AocGdi = @"\\.\DISPLAY11";
    public const string OtherGdi = @"\\.\DISPLAY2";

    public static DisplayMode M(int w, int h, int hz, bool interlaced = false) => new(w, h, RefreshRate.FromHz(hz), 32, interlaced);

    public static readonly IReadOnlyList<DisplayMode> AocModes =
    [
        M(1920, 1080, 144), M(1920, 1080, 120), M(1920, 1080, 60), M(1920, 1080, 60, interlaced: true),
        M(1280, 960, 144), M(1280, 960, 120), M(1280, 960, 60), M(1280, 720, 60),
    ];

    public static DisplayDescriptor Aoc(
        DisplayMode? current = null, DisplayOrientation orientation = DisplayOrientation.Landscape, string gdi = AocGdi,
        uint dpi = 120, IReadOnlyList<DisplayMode>? modes = null, bool primary = false, bool active = true) => new()
    {
        Identity = new DisplayIdentity(gdi, @"\\?\DISPLAY#AOC2203#5&abc&0&UID4352#{e6f07b5f}", "AOC2203", "22B30HM23"),
        IsPrimary = primary, IsActive = active, Current = current ?? M(1920, 1080, 144), Orientation = orientation,
        Connection = DisplayOutputTechnology.DVI, AdapterDescription = "NVIDIA GeForce RTX 2070", EffectiveDpi = dpi,
        Modes = modes ?? AocModes,
    };

    public static DisplayDescriptor Other(DisplayMode? current = null, string gdi = OtherGdi) => new()
    {
        Identity = new DisplayIdentity(gdi, @"\\?\DISPLAY#DEL4000#5&def&0&UID1#{e6f07b5f}", "DEL4000", "U2415"),
        IsPrimary = true, Current = current ?? M(1920, 1200, 60), Orientation = DisplayOrientation.Landscape,
        Connection = DisplayOutputTechnology.DisplayPort, EffectiveDpi = 96,
        Modes = [M(1920, 1200, 60), M(1280, 800, 60)],
    };

    public static DisplayModeRequest Request(DisplayDescriptor target, DisplayMode mode, DisplayOrientation? orientation = null) =>
        new(target.Identity, mode, orientation ?? target.Orientation);
}

/// <summary>A scriptable "Windows": holds the displays, changes them when the fake write API is told to, and records every call.</summary>
internal sealed class FakeDisplayApi : IDisplayApi
{
    private readonly object _lock = new();
    public List<DisplayDescriptor> Displays { get; set; } = [DisplayData.Aoc(primary: false), DisplayData.Other()];
    public HardwareError? ReadError { get; set; }
    public int Reads { get; private set; }
    public Action? OnRead { get; set; }

    public HardwareOperationResult<IReadOnlyList<DisplayDescriptor>> GetDisplays()
    {
        lock (_lock)
        {
            Reads++;
            OnRead?.Invoke();
            return ReadError is not null
                ? HardwareOperationResult.Failure<IReadOnlyList<DisplayDescriptor>>(ReadError)
                : HardwareOperationResult.Success<IReadOnlyList<DisplayDescriptor>>(Displays.ToList());
        }
    }

    public void Update(string gdi, Func<DisplayDescriptor, DisplayDescriptor> change)
    {
        lock (_lock)
        {
            var i = Displays.FindIndex(d => string.Equals(d.Identity.GdiDeviceName, gdi, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) Displays[i] = change(Displays[i]);
        }
    }

    public void Remove(string gdi)
    {
        lock (_lock) Displays.RemoveAll(d => string.Equals(d.Identity.GdiDeviceName, gdi, StringComparison.OrdinalIgnoreCase));
    }

    public DisplayDescriptor Get(string gdi)
    {
        lock (_lock) return Displays.First(d => string.Equals(d.Identity.GdiDeviceName, gdi, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Never touches Windows. Applying updates the <see cref="FakeDisplayApi"/>, like a driver that accepted the mode.</summary>
internal sealed class FakeDisplayWriteApi(FakeDisplayApi api) : IDisplayWriteApi
{
    public List<(string Op, DisplayApplyRequest Request)> Calls { get; } = [];
    /// <summary>Returns an error to make the call fail, or null to let it succeed.</summary>
    public Func<string, DisplayApplyRequest, HardwareError?>? Hook { get; set; }
    /// <summary>When true, "applying" succeeds but the display stays as it was (a driver that lies).</summary>
    public bool IgnoreApply { get; set; }

    public int Writes => Calls.Count(c => c.Op != "Test");

    public HardwareError? TestMode(DisplayApplyRequest request) => Run("Test", request, change: false);
    public HardwareError? ApplyTemporary(DisplayApplyRequest request) => Run("Temporary", request, change: true);
    public HardwareError? ApplyPersistent(DisplayApplyRequest request) => Run("Persistent", request, change: false);

    private HardwareError? Run(string op, DisplayApplyRequest request, bool change)
    {
        lock (Calls) Calls.Add((op, request));
        var error = Hook?.Invoke(op, request);
        if (error is not null) return error;
        if (change && !IgnoreApply)
            api.Update(request.GdiDeviceName, d => d with { Current = request.Mode, Orientation = request.Orientation, ExactRefreshRate = null });
        return null;
    }
}

internal sealed class InMemoryDisplayStore : IDisplaySnapshotStore
{
    public Dictionary<string, DisplayConfigurationSnapshot> Snapshots { get; } = [];
    public PendingChangeMarker? Marker { get; set; }
    public bool FailSave { get; set; }
    public int Saves { get; private set; }

    public Task<string> SaveAsync(DisplayConfigurationSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (FailSave) throw new System.IO.IOException("disk full");
        Saves++;
        var location = $"memory://{snapshot.Id:N}";
        Snapshots[location] = snapshot;
        return Task.FromResult(location);
    }

    public Task<DisplayConfigurationSnapshot> LoadAsync(string location, CancellationToken cancellationToken = default) =>
        Snapshots.TryGetValue(location, out var s) ? Task.FromResult(s) : throw new System.IO.FileNotFoundException(location);

    public Task SetPendingAsync(PendingChangeMarker marker, CancellationToken cancellationToken = default) { Marker = marker; return Task.CompletedTask; }
    public Task<PendingChangeMarker?> GetPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult(Marker);
    public Task ClearPendingAsync(CancellationToken cancellationToken = default) { Marker = null; return Task.CompletedTask; }
}

/// <summary>A clock the test advances one second at a time.</summary>
internal sealed class ManualCountdownClock : ICountdownClock
{
    private TaskCompletionSource? _current;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        Volatile.Write(ref _current, tcs);
        return tcs.Task;
    }

    /// <summary>Lets the pending delay finish. Waits until the countdown is actually waiting.</summary>
    public async Task TickAsync()
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        TaskCompletionSource? t;
        while ((t = Interlocked.Exchange(ref _current, null)) is null)
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("The countdown never started waiting.");
            await Task.Delay(5);
        }
        t.TrySetResult();
    }
}

/// <summary>A configuration service over the fakes.</summary>
internal sealed class DisplayRig : IDisposable
{
    public FakeDisplayApi Api { get; } = new();
    public FakeDisplayWriteApi Write { get; }
    public InMemoryDisplayStore Store { get; } = new();
    public ManualCountdownClock Clock { get; } = new();
    public AocControlCenter.Windows.Display.DisplayConfigurationService Service { get; }

    public DisplayRig(TimeSpan? timeout = null)
    {
        Write = new FakeDisplayWriteApi(Api);
        Service = new AocControlCenter.Windows.Display.DisplayConfigurationService(Api, Write, Store, Clock) { ConfirmationTimeout = timeout ?? TimeSpan.FromSeconds(3) };
    }

    public DisplayDescriptor Aoc => Api.Get(DisplayData.AocGdi);
    public DisplayDescriptor Other => Api.Get(DisplayData.OtherGdi);

    public static async Task Until(Func<bool> condition, int ms = 5000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < end) await Task.Delay(5);
        Assert.True(condition(), "Condition not reached in time.");
    }

    public void Dispose() => Service.Dispose();
}

internal static class DisplayTestServices
{
    /// <summary>Swaps the real Windows display services for fakes so no test can read or change a real display.</summary>
    public static IServiceCollection UseFakeDisplays(this IServiceCollection services)
    {
        var api = new FakeDisplayApi();
        services.AddSingleton<IDisplayApi>(api);
        services.AddSingleton(api);
        services.AddSingleton<IDisplayWriteApi>(new FakeDisplayWriteApi(api));
        services.AddSingleton<IDisplaySnapshotStore>(new InMemoryDisplayStore());
        services.AddSingleton<ICountdownClock>(new ManualCountdownClock());
        return services;
    }
}
