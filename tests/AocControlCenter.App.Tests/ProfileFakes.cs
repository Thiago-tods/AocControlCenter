using System.IO;
using AocControlCenter.App.Services;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace AocControlCenter.App.Tests;

internal sealed class InMemoryProfileStore : IProfileStore
{
    public ProfileDocument? Document { get; set; }
    public ProfileState StateValue { get; set; } = new();
    public string? CorruptMessage { get; set; }
    public bool FailSave { get; set; }
    public bool FailSaveState { get; set; }
    public int Saves { get; private set; }

    public Task<ProfileDocument?> LoadAsync(CancellationToken cancellationToken = default) =>
        CorruptMessage is { } m ? throw new InvalidDataException(m) : Task.FromResult(Document);

    public Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default)
    {
        if (FailSave) throw new IOException("disk full");
        Saves++;
        Document = document;
        return Task.CompletedTask;
    }

    public Task<ProfileState> LoadStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(StateValue);

    public Task SaveStateAsync(ProfileState state, CancellationToken cancellationToken = default)
    {
        if (FailSaveState) throw new IOException("disk full");
        StateValue = state;
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryProfileHistory : IProfileHistoryStore
{
    public List<ProfileHistoryEntry> Entries { get; } = [];
    public bool FailAppend { get; set; }
    public Task AppendAsync(ProfileHistoryEntry entry, CancellationToken cancellationToken = default) { if (FailAppend) throw new IOException("disk full"); lock (Entries) Entries.Add(entry); return Task.CompletedTask; }
    public Task<IReadOnlyList<ProfileHistoryEntry>> ListAsync(int max = 100, CancellationToken cancellationToken = default)
    {
        lock (Entries) return Task.FromResult<IReadOnlyList<ProfileHistoryEntry>>(Enumerable.Reverse(Entries).Take(max).ToList());
    }
    public Task ClearAsync(CancellationToken cancellationToken = default) { lock (Entries) Entries.Clear(); return Task.CompletedTask; }
}

internal sealed class InMemoryProfileSnapshots : IProfileSnapshotStore
{
    public Dictionary<string, ProfileRecoverySnapshot> Saved { get; } = [];
    public bool FailSave { get; set; }
    public Task<string> SaveAsync(ProfileRecoverySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (FailSave) throw new IOException("disk full");
        var location = $"memory://profile-{snapshot.Id:N}";
        Saved[location] = snapshot;
        return Task.FromResult(location);
    }
    public Task<ProfileRecoverySnapshot> LoadAsync(string location, CancellationToken cancellationToken = default) =>
        Saved.TryGetValue(location, out var s) ? Task.FromResult(s) : throw new FileNotFoundException(location);
}

internal sealed class InMemoryAutomationStore : IAutomationStore
{
    public AutomationDocument? Document { get; set; }
    public Task<AutomationDocument?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Document);
    public Task SaveAsync(AutomationDocument document, CancellationToken cancellationToken = default) { Document = document; return Task.CompletedTask; }
}

/// <summary>A clock the test moves by hand. The polling delay never completes on its own.</summary>
internal sealed class ManualAutomationClock : IAutomationClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource();
        cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        return tcs.Task;
    }
}

internal sealed class FakeRunningApps : IRunningApplications
{
    public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Lists { get; private set; }
    public IReadOnlySet<string> RunningNames() { Lists++; return Names.ToHashSet(StringComparer.OrdinalIgnoreCase); }
}

internal sealed class FakeSessionEvents : ISessionEvents
{
    public event EventHandler? Unlocked;
    public void Raise() => Unlocked?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeGate : IProfileGate
{
    public bool DisplayChangesAllowed { get; set; }
}

internal sealed class FakeFilePicker : IFilePicker
{
    public string? OpenPath { get; set; }
    public string? SavePath { get; set; }
    public string? PickOpen(string filter) => OpenPath;
    public string? PickSave(string filter, string suggestedName) => SavePath;
}

internal sealed class MemorySettings : ISettingsService
{
    public AppSettings Current { get; private set; } = new();
    public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task UpdateAsync(AppSettings settings, CancellationToken cancellationToken = default) { Current = settings; return Task.CompletedTask; }
}

/// <summary>Records what automation asked for, and answers with a scripted result.</summary>
internal sealed class FakeApplier : IProfileApplier
{
    public List<(Guid Id, ProfileTrigger Trigger)> Applied { get; } = [];
    public int Restores { get; private set; }
    public Func<Guid, ProfileTrigger, CancellationToken, Task<ProfileExecutionResult>>? Behavior { get; set; }
    public ProfileState? StateToSet { get; set; }
    public ProfileStateService? State { get; set; }

    public async Task<ProfileExecutionResult> ApplyAsync(Guid profileId, ProfileTrigger trigger, CancellationToken cancellationToken = default)
    {
        Applied.Add((profileId, trigger));
        if (Behavior is not null) return await Behavior(profileId, trigger, cancellationToken);
        if (State is not null) await State.UpdateAsync(s => s with { ActiveProfileId = profileId, PreviousProfileId = s.ActiveProfileId });
        return new ProfileExecutionResult { ProfileId = profileId, ProfileName = "x", Trigger = trigger, Status = ProfileExecutionStatus.Applied };
    }

    public async Task<ProfileExecutionResult> RestoreLastAsync(ProfileTrigger trigger, CancellationToken cancellationToken = default)
    {
        Restores++;
        if (State is not null) await State.UpdateAsync(s => s with { ActiveProfileId = null });
        return new ProfileExecutionResult { Trigger = trigger, Status = ProfileExecutionStatus.Applied };
    }
}

/// <summary>Everything the profile feature needs, over fakes. Nothing here can reach a monitor or a display.</summary>
internal sealed class ProfileRig : IDisposable
{
    public FakeSession Session { get; }
    public DisplayRig Display { get; } = new();
    public InMemoryProfileStore Store { get; } = new();
    public InMemoryProfileHistory History { get; } = new();
    public InMemoryProfileSnapshots Snapshots { get; } = new();
    public InMemoryAutomationStore AutomationStore { get; } = new();
    public ManualAutomationClock Clock { get; } = new();
    public FakeRunningApps Apps { get; } = new();
    public FakeSessionEvents Events { get; } = new();
    public FakeGate Gate { get; } = new();
    public ProfileValidator Validator { get; }
    public ProfileCatalog Catalog { get; }
    public ProfileStateService State { get; }
    public ProfileRestorationService Restoration { get; }
    public ProfileApplicationService Service { get; }

    public ProfileRig(bool gate = false)
    {
        Gate.DisplayChangesAllowed = gate;
        Session = new FakeSession { State = TestData.StateFor([TestData.Monitor(gdi: DisplayData.AocGdi)], saved: null) };
        Display.Service.ConfirmationTimeout = TimeSpan.FromSeconds(30);
        Validator = new ProfileValidator(Display.Service);
        Catalog = new ProfileCatalog(Store, Validator);
        State = new ProfileStateService(Store);
        Restoration = new ProfileRestorationService(Session, Display.Service, Snapshots, History, Gate, State);
        Service = new ProfileApplicationService(Catalog, Validator, Session, Display.Service, Snapshots, History, Gate, State, Restoration);
    }

    public async Task<ProfileRig> InitAsync()
    {
        await Catalog.LoadAsync();
        await State.LoadAsync();
        return this;
    }

    public AutomationEngine Engine(IProfileApplier? applier = null, bool withEvents = false) =>
        new(AutomationStore, applier ?? Service, Catalog, State, History, Clock, Apps, withEvents ? Events : null);

    /// <summary>Starts applying and keeps the display change when it is pending (the user pressing Keep).</summary>
    public async Task<ProfileExecutionResult> ApplyAndKeepAsync(Guid id, ProfileTrigger trigger = ProfileTrigger.Manual, bool keep = true)
    {
        var task = Service.ApplyAsync(id, trigger);
        await DisplayRig.Until(() => Display.Service.Pending is not null || task.IsCompleted);
        if (!task.IsCompleted)
        {
            if (keep) await Display.Service.KeepAsync(); else await Display.Service.RevertAsync();
        }
        return await task;
    }

    public void Dispose() => Display.Dispose();
}

internal static class ProfileTestServices
{
    /// <summary>Swaps the profile stores and the platform hooks for in-memory fakes so no test writes to disk or lists processes.</summary>
    public static IServiceCollection UseFakeProfiles(this IServiceCollection services)
    {
        services.AddSingleton<IProfileStore>(new InMemoryProfileStore());
        services.AddSingleton<IProfileHistoryStore>(new InMemoryProfileHistory());
        services.AddSingleton<IProfileSnapshotStore>(new InMemoryProfileSnapshots());
        services.AddSingleton<IAutomationStore>(new InMemoryAutomationStore());
        services.AddSingleton<IAutomationClock>(new ManualAutomationClock());
        services.AddSingleton<IRunningApplications>(new FakeRunningApps());
        services.AddSingleton<ISessionEvents>(new FakeSessionEvents());
        services.AddSingleton<IFilePicker>(new FakeFilePicker());
        return services;
    }
}
