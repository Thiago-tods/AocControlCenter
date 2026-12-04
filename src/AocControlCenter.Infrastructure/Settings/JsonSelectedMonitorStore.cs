using System.Text.Json;
using AocControlCenter.Core.Monitors;

namespace AocControlCenter.Infrastructure.Settings;

/// <summary>Stores the selected monitor identity as JSON, replacing the file atomically.</summary>
public sealed class JsonSelectedMonitorStore : ISelectedMonitorStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    /// <summary>Creates a store. Defaults to <c>%LOCALAPPDATA%\AocControlCenter\selected-monitor.json</c>.</summary>
    public JsonSelectedMonitorStore(string? path = null)
    {
        _path = path ?? AppDataLocation.Combine("selected-monitor.json");
    }

    /// <inheritdoc />
    public async Task<SavedMonitor?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return null;
        var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<SavedMonitor>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Selected-monitor file '{_path}' is corrupt: {ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(SavedMonitor? monitor, CancellationToken cancellationToken = default)
    {
        if (monitor is null)
        {
            if (File.Exists(_path)) File.Delete(_path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(monitor, Options), cancellationToken).ConfigureAwait(false);
        File.Move(temp, _path, overwrite: true);
    }
}
