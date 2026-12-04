namespace AocControlCenter.Core.Profiles;

/// <summary>Persists profiles and their state. Implementations must write atomically.</summary>
public interface IProfileStore
{
    /// <summary>Loads the profiles, or null when none were saved. Throws <see cref="InvalidDataException"/> for an unreadable file (after setting it aside so it is never overwritten).</summary>
    Task<ProfileDocument?> LoadAsync(CancellationToken cancellationToken = default);
    /// <summary>Saves atomically.</summary>
    Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default);
    /// <summary>Loads the active-profile state (defaults when absent or unreadable).</summary>
    Task<ProfileState> LoadStateAsync(CancellationToken cancellationToken = default);
    /// <summary>Saves the active-profile state atomically.</summary>
    Task SaveStateAsync(ProfileState state, CancellationToken cancellationToken = default);
}

/// <summary>Persists the execution history (newest last), capped.</summary>
public interface IProfileHistoryStore
{
    /// <summary>Adds an entry.</summary>
    Task AppendAsync(ProfileHistoryEntry entry, CancellationToken cancellationToken = default);
    /// <summary>The most recent entries, newest first.</summary>
    Task<IReadOnlyList<ProfileHistoryEntry>> ListAsync(int max = 100, CancellationToken cancellationToken = default);
    /// <summary>Removes all entries.</summary>
    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>Persists profile recovery snapshots. One file per snapshot; never overwritten.</summary>
public interface IProfileSnapshotStore
{
    /// <summary>Saves and returns the location. Throws when it cannot be written.</summary>
    Task<string> SaveAsync(ProfileRecoverySnapshot snapshot, CancellationToken cancellationToken = default);
    /// <summary>Loads a snapshot.</summary>
    Task<ProfileRecoverySnapshot> LoadAsync(string location, CancellationToken cancellationToken = default);
}

/// <summary>The profile list: create, edit, duplicate, rename, delete, import, export, restore defaults.</summary>
public sealed class ProfileCatalog(IProfileStore store, ProfileValidator validator, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<Profile> _profiles = [];

    /// <summary>Raised after the list changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Profiles in display order.</summary>
    public IReadOnlyList<Profile> Profiles => Volatile.Read(ref _profiles);

    /// <summary>Why the saved file could not be used (it was set aside and defaults were restored), or null.</summary>
    public string? LoadError { get; private set; }

    /// <summary>The profile with this id, or null.</summary>
    public Profile? Get(Guid id) => Profiles.FirstOrDefault(p => p.Id == id);

    /// <summary>Loads the saved profiles, or seeds the four built-in ones the first time.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProfileDocument? doc = null;
            try { doc = await store.LoadAsync(cancellationToken).ConfigureAwait(false); }
            catch (InvalidDataException ex) { LoadError = ex.Message; }
            if (doc is null || doc.Profiles.Count == 0)
            {
                _profiles = DefaultProfiles.Create(_time.GetUtcNow()).ToList();
                await store.SaveAsync(new ProfileDocument { Profiles = _profiles }, cancellationToken).ConfigureAwait(false);
            }
            else _profiles = doc.Profiles.ToList();
        }
        finally { _gate.Release(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private IEnumerable<string> NamesExcept(Guid? id) => _profiles.Where(p => p.Id != id).Select(p => p.Name);

    private static InvalidDataException Invalid(ProfileValidationResult r) => ProfileErrorInfo.Validation(r.Errors.First());

    private async Task CommitAsync(List<Profile> next, CancellationToken ct)
    {
        await store.SaveAsync(new ProfileDocument { Profiles = next }, ct).ConfigureAwait(false);   // save first: memory only changes if disk did
        _profiles = next;
    }

    /// <summary>Creates a profile with nothing configured.</summary>
    public async Task<Profile> CreateAsync(string name, string description = "", CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var p = new Profile { Id = Guid.NewGuid(), Name = name.Trim(), Description = description, Kind = ProfileKind.Custom, ModifiedUtc = _time.GetUtcNow() };
            var v = validator.ValidateDefinition(p, NamesExcept(null));
            if (!v.IsValid) throw Invalid(v);
            await CommitAsync([.. _profiles, p], cancellationToken).ConfigureAwait(false);
            Raise();
            return p;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Saves changes to an existing profile.</summary>
    public async Task<Profile> UpdateAsync(Profile profile, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var i = _profiles.FindIndex(p => p.Id == profile.Id);
            if (i < 0) throw new KeyNotFoundException("The profile no longer exists.");
            var updated = profile with { Name = profile.Name.Trim(), ModifiedUtc = _time.GetUtcNow() };
            var v = validator.ValidateDefinition(updated, NamesExcept(updated.Id));
            if (!v.IsValid) throw Invalid(v);
            var next = _profiles.ToList();
            next[i] = updated;
            await CommitAsync(next, cancellationToken).ConfigureAwait(false);
            Raise();
            return updated;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Renames a profile.</summary>
    public Task<Profile> RenameAsync(Guid id, string name, CancellationToken cancellationToken = default) =>
        Get(id) is { } p ? UpdateAsync(p with { Name = name }, cancellationToken) : throw new KeyNotFoundException("The profile no longer exists.");

    /// <summary>
    /// Copies a profile under a new unique name. <paramref name="baseName"/> is the already-translated name the copy starts from
    /// (for example "Jogos (cópia)"); without it the stored name plus " (copy)" is used. Duplicates get " 2", " 3", … appended.
    /// </summary>
    public async Task<Profile> DuplicateAsync(Guid id, string? baseName = null, string? description = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var source = Get(id) ?? throw new KeyNotFoundException("The profile no longer exists.");
            var copy = source with { Id = Guid.NewGuid(), Name = UniqueName(string.IsNullOrWhiteSpace(baseName) ? source.Name + " (copy)" : baseName.Trim()), Description = description ?? source.Description, Kind = ProfileKind.Custom, ModifiedUtc = _time.GetUtcNow() };
            await CommitAsync([.. _profiles, copy], cancellationToken).ConfigureAwait(false);
            Raise();
            return copy;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Deletes a profile. Returns false when it did not exist.</summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_profiles.All(p => p.Id != id)) return false;
            await CommitAsync(_profiles.Where(p => p.Id != id).ToList(), cancellationToken).ConfigureAwait(false);
            Raise();
            return true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>One profile as a portable, versioned JSON document.</summary>
    public string Export(Guid id) =>
        Get(id) is { } p ? ProfileJson.Serialize(new ProfileDocument { Profiles = [p] }) : throw new KeyNotFoundException("The profile no longer exists.");

    /// <summary>All profiles as one JSON document.</summary>
    public string ExportAll() => ProfileJson.Serialize(new ProfileDocument { Profiles = Profiles });

    /// <summary>Imports the profiles in <paramref name="json"/> as new profiles (new ids, unique names). Nothing is imported if any is invalid.</summary>
    public async Task<IReadOnlyList<Profile>> ImportAsync(string json, CancellationToken cancellationToken = default)
    {
        var doc = ProfileJson.Deserialize(json);
        if (doc.Profiles.Count == 0) throw ProfileErrorInfo.File(ProfileFileError.NoProfiles, "The file contains no profiles.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var added = new List<Profile>();
            var names = _profiles.Select(p => p.Name).ToList();
            foreach (var source in doc.Profiles)
            {
                var candidate = source with { Id = Guid.NewGuid(), Name = Unique(source.Name?.Trim() ?? "", names), ModifiedUtc = _time.GetUtcNow() };
                var v = validator.ValidateDefinition(candidate, names);
                if (!v.IsValid) throw Invalid(v);
                names.Add(candidate.Name);
                added.Add(candidate);
            }
            await CommitAsync([.. _profiles, .. added], cancellationToken).ConfigureAwait(false);
            Raise();
            return added;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Puts the four built-in profiles back to their defaults. Other profiles are kept.</summary>
    public async Task RestoreDefaultsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var defaults = DefaultProfiles.Create(_time.GetUtcNow());
            var ids = defaults.Select(d => d.Id).ToHashSet();
            var others = _profiles.Where(p => !ids.Contains(p.Id)).ToList();
            var taken = others.Select(p => p.Name).ToList();
            // A user profile that took a built-in name keeps working: the built-in is restored next to it with the name made unique.
            var restored = defaults.Select(d => { var n = Unique(d.Name, taken); taken.Add(n); return d with { Name = n }; }).ToList();
            await CommitAsync([.. restored, .. others], cancellationToken).ConfigureAwait(false);
            Raise();
        }
        finally { _gate.Release(); }
    }

    private string UniqueName(string wanted) => Unique(wanted, _profiles.Select(p => p.Name).ToList());

    private static string Unique(string wanted, List<string> names)
    {
        if (!names.Any(n => string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase))) return wanted;
        for (var i = 2; ; i++)
        {
            var candidate = wanted.EndsWith(')') && (wanted.Contains("(copy") || wanted.Contains("(cópia")) ? wanted[..^1] + $" {i})" : $"{wanted} ({i})";
            if (!names.Any(n => string.Equals(n, candidate, StringComparison.OrdinalIgnoreCase))) return candidate;
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
