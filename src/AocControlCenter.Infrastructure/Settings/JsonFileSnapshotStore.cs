using System.Text.Json;
using System.Text.Json.Serialization;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.Infrastructure.Settings;

/// <summary>Stores each snapshot as a JSON file. Writes to a temp file and renames, so a crash never leaves a partial snapshot.</summary>
public sealed class JsonFileSnapshotStore : ISnapshotStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _directory;

    /// <summary>Creates a store in <paramref name="directory"/>. Defaults to <c>%LOCALAPPDATA%\AocControlCenter\snapshots</c>.</summary>
    public JsonFileSnapshotStore(string? directory = null)
    {
        _directory = directory ?? AppDataLocation.Combine("snapshots");
    }

    /// <inheritdoc />
    public async Task<string> SaveAsync(MonitorSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Directory.CreateDirectory(_directory);
        var name = $"snapshot-{snapshot.TakenAtUtc:yyyyMMddTHHmmssfff}-{snapshot.Id.ToString("N")[..8]}.json";
        var path = Path.Combine(_directory, name);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(snapshot, Options), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: false);
        return path;
    }

    /// <inheritdoc />
    public async Task<MonitorSnapshot> LoadAsync(string location, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(location, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<MonitorSnapshot>(json, Options)
               ?? throw new InvalidDataException($"Snapshot file '{location}' is empty or invalid.");
    }
}
