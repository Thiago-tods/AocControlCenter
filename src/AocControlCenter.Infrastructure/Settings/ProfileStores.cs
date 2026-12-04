using System.Text.Json;
using AocControlCenter.Core.Profiles;

namespace AocControlCenter.Infrastructure.Settings;

internal static class AtomicFile
{
    /// <summary>Writes to a temp file then renames over the target, so a crash never leaves a half-written file.</summary>
    public static async Task WriteAsync(string path, string content, CancellationToken ct, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
        await File.WriteAllTextAsync(temp, content, ct).ConfigureAwait(false);
        try { File.Move(temp, path, overwrite); }
        catch { if (File.Exists(temp)) File.Delete(temp); throw; }
    }

    /// <summary>Moves an unreadable file aside (never deletes it) so the next save cannot destroy it.</summary>
    public static void SetAside(string path)
    {
        if (!File.Exists(path)) return;
        var aside = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.unreadable-{DateTime.UtcNow:yyyyMMddTHHmmss}{Path.GetExtension(path)}");
        File.Move(path, aside, overwrite: true);
    }

    public static string DefaultDirectory(string name) =>
        AppDataLocation.Combine(name);
}

/// <summary>Profiles in <c>profiles.json</c> (versioned) and active-profile state in <c>profile-state.json</c>.</summary>
public sealed class JsonProfileStore(string? directory = null) : IProfileStore
{
    private readonly string _dir = directory ?? AtomicFile.DefaultDirectory("profiles");
    private string ProfilesPath => Path.Combine(_dir, "profiles.json");
    private string StatePath => Path.Combine(_dir, "profile-state.json");

    /// <inheritdoc />
    public async Task<ProfileDocument?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ProfilesPath)) return null;
        try
        {
            return ProfileJson.Deserialize(await File.ReadAllTextAsync(ProfilesPath, cancellationToken).ConfigureAwait(false));
        }
        catch (InvalidDataException)
        {
            AtomicFile.SetAside(ProfilesPath);
            throw;
        }
    }

    /// <inheritdoc />
    public Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default) =>
        AtomicFile.WriteAsync(ProfilesPath, ProfileJson.Serialize(document), cancellationToken);

    /// <inheritdoc />
    public async Task<ProfileState> LoadStateAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(StatePath)) return new ProfileState();
        try
        {
            var json = await File.ReadAllTextAsync(StatePath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ProfileState>(json, ProfileJson.Options) ?? new ProfileState();
        }
        catch (JsonException) { return new ProfileState(); }
    }

    /// <inheritdoc />
    public Task SaveStateAsync(ProfileState state, CancellationToken cancellationToken = default) =>
        AtomicFile.WriteAsync(StatePath, JsonSerializer.Serialize(state, ProfileJson.Options), cancellationToken);
}

/// <summary>Execution history in <c>history.json</c>, newest last, capped.</summary>
public sealed class JsonProfileHistoryStore(string? directory = null, int cap = 200) : IProfileHistoryStore
{
    private readonly string _path = Path.Combine(directory ?? AtomicFile.DefaultDirectory("profiles"), "history.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<List<ProfileHistoryEntry>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var json = await File.ReadAllTextAsync(_path, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<ProfileHistoryEntry>>(json, ProfileJson.Options) ?? [];
        }
        catch (JsonException) { AtomicFile.SetAside(_path); return []; }
    }

    /// <inheritdoc />
    public async Task AppendAsync(ProfileHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var all = await ReadAsync(cancellationToken).ConfigureAwait(false);
            all.Add(entry);
            if (all.Count > cap) all.RemoveRange(0, all.Count - cap);
            await AtomicFile.WriteAsync(_path, JsonSerializer.Serialize(all, ProfileJson.Options), cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProfileHistoryEntry>> ListAsync(int max = 100, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return (await ReadAsync(cancellationToken).ConfigureAwait(false)).AsEnumerable().Reverse().Take(max).ToList(); }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await AtomicFile.WriteAsync(_path, "[]", cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}

/// <summary>One file per profile recovery snapshot, never overwritten.</summary>
public sealed class JsonProfileSnapshotStore(string? directory = null) : IProfileSnapshotStore
{
    private readonly string _dir = directory ?? AtomicFile.DefaultDirectory("profile-snapshots");

    /// <inheritdoc />
    public async Task<string> SaveAsync(ProfileRecoverySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(_dir, $"profile-{snapshot.TakenAtUtc:yyyyMMddTHHmmssfff}-{snapshot.Id.ToString("N")[..8]}.json");
        await AtomicFile.WriteAsync(path, JsonSerializer.Serialize(snapshot, ProfileJson.Options), cancellationToken, overwrite: false).ConfigureAwait(false);
        return path;
    }

    /// <inheritdoc />
    public async Task<ProfileRecoverySnapshot> LoadAsync(string location, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(location, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<ProfileRecoverySnapshot>(json, ProfileJson.Options)
               ?? throw new InvalidDataException($"Snapshot '{location}' is empty or invalid.");
    }
}

/// <summary>Automation rules in <c>automation.json</c>.</summary>
public sealed class JsonAutomationStore(string? directory = null) : IAutomationStore
{
    private readonly string _path = Path.Combine(directory ?? AtomicFile.DefaultDirectory("profiles"), "automation.json");

    /// <inheritdoc />
    public async Task<AutomationDocument?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
            var doc = JsonSerializer.Deserialize<AutomationDocument>(json, ProfileJson.Options);
            if (doc is { SchemaVersion: > 1 }) throw new InvalidDataException("The automation file is from a newer version.");
            return doc;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            AtomicFile.SetAside(_path);
            throw new InvalidDataException("The automation file was unreadable and was set aside.", ex);
        }
    }

    /// <inheritdoc />
    public Task SaveAsync(AutomationDocument document, CancellationToken cancellationToken = default) =>
        AtomicFile.WriteAsync(_path, JsonSerializer.Serialize(document, ProfileJson.Options), cancellationToken);
}
