namespace AocControlCenter.Infrastructure.Settings;

/// <summary>
/// Where the application keeps its files. Production uses <c>%LOCALAPPDATA%\AocControlCenter</c>. The
/// <see cref="OverrideVariable"/> environment variable redirects every default store to another folder; the test projects set it
/// to a temporary folder, so a store created without an explicit path can never touch the real profiles, snapshots or settings.
/// </summary>
public static class AppDataLocation
{
    /// <summary>Name of the environment variable that redirects the data folder.</summary>
    public const string OverrideVariable = "AOC_CONTROL_CENTER_DATA";

    /// <summary>The root folder of all application data.</summary>
    public static string Root
    {
        get
        {
            var over = Environment.GetEnvironmentVariable(OverrideVariable);
            return !string.IsNullOrWhiteSpace(over)
                ? over
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AocControlCenter");
        }
    }

    /// <summary>A path below <see cref="Root"/>.</summary>
    public static string Combine(params string[] parts) => Path.Combine([Root, .. parts]);
}
