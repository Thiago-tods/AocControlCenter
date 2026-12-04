using System.Text.Json;
using AocControlCenter.Core.Preferences;

namespace AocControlCenter.Infrastructure.Settings;

/// <summary>Stores <see cref="AppSettings"/> as JSON, replacing the file atomically.</summary>
public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;

    /// <summary>Creates a store. Defaults to <c>%LOCALAPPDATA%\AocControlCenter\settings.json</c>.</summary>
    public JsonAppSettingsStore(string? path = null)
    {
        _path = path ?? AppDataLocation.Combine("settings.json");
    }

    /// <inheritdoc />
    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return new AppSettings();
        var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, Options)
                   ?? throw new InvalidDataException($"Settings file '{_path}' is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Settings file '{_path}' is corrupt: {ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(settings, Options), cancellationToken).ConfigureAwait(false);
        File.Move(temp, _path, overwrite: true);
    }
}
