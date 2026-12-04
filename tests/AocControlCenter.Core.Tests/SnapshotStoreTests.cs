using AocControlCenter.Core.Settings;
using AocControlCenter.Infrastructure.Settings;

namespace AocControlCenter.Core.Tests;

public class SnapshotStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aoc-snap-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static MonitorSnapshot Sample() => new()
    {
        Id = Guid.NewGuid(), TakenAtUtc = DateTimeOffset.UtcNow, HardwareId = "AOC2203", GdiDeviceName = @"\\.\DISPLAY1",
        Values = [new SnapshotValue(WritableFeature.Brightness, 0x10, 90, 100), new SnapshotValue(WritableFeature.Contrast, 0x12, 50, 100)],
    };

    [Fact]
    public async Task Round_trips_and_leaves_no_temp_files()
    {
        var store = new JsonFileSnapshotStore(_dir);
        var s = Sample();
        var path = await store.SaveAsync(s);
        var loaded = await store.LoadAsync(path);

        Assert.Equal(s.Id, loaded.Id);
        Assert.Equal("AOC2203", loaded.HardwareId);
        Assert.Equal(s.Values, loaded.Values);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task Loading_a_missing_file_throws_instead_of_returning_defaults()
    {
        var store = new JsonFileSnapshotStore(_dir);
        await Assert.ThrowsAnyAsync<IOException>(() => store.LoadAsync(Path.Combine(_dir, "nope.json")));
    }
}
