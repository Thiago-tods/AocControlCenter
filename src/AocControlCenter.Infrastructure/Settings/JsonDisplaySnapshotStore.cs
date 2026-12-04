using System.Text.Json;
using System.Text.Json.Serialization;
using AocControlCenter.Core.Display;

namespace AocControlCenter.Infrastructure.Settings;

/// <summary>
/// Stores display recovery snapshots as one JSON file each (never overwritten) plus a small pending-change marker.
/// Files are written to a temp file and renamed, so a crash never leaves a partial snapshot.
/// </summary>
public sealed class JsonDisplaySnapshotStore : IDisplaySnapshotStore
{
    private const string MarkerName = "pending-change.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _directory;

    /// <summary>Creates a store. Defaults to <c>%LOCALAPPDATA%\AocControlCenter\display-snapshots</c>.</summary>
    public JsonDisplaySnapshotStore(string? directory = null) =>
        _directory = directory ?? AppDataLocation.Combine("display-snapshots");

    /// <inheritdoc />
    public async Task<string> SaveAsync(DisplayConfigurationSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, $"display-{snapshot.TakenAtUtc:yyyyMMddTHHmmssfff}-{snapshot.Id.ToString("N")[..8]}.json");
        await WriteAtomicAsync(path, JsonSerializer.Serialize(snapshot, Options), overwrite: false, cancellationToken).ConfigureAwait(false);
        return path;
    }

    /// <inheritdoc />
    public async Task<DisplayConfigurationSnapshot> LoadAsync(string location, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(location, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<DisplayConfigurationSnapshot>(json, Options)
               ?? throw new InvalidDataException($"Snapshot file '{location}' is empty or invalid.");
    }

    /// <inheritdoc />
    public async Task SetPendingAsync(PendingChangeMarker marker, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_directory);
        await WriteAtomicAsync(Path.Combine(_directory, MarkerName), JsonSerializer.Serialize(marker, Options), overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PendingChangeMarker?> GetPendingAsync(CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(_directory, MarkerName);
        if (!File.Exists(path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PendingChangeMarker>(json, Options);
        }
        catch (JsonException) { return null; }
    }

    /// <inheritdoc />
    public Task ClearPendingAsync(CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(_directory, MarkerName);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private static async Task WriteAtomicAsync(string path, string content, bool overwrite, CancellationToken ct)
    {
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, content, ct).ConfigureAwait(false);
        File.Move(temp, path, overwrite);
    }
}
