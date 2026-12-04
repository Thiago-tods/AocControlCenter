using System.Runtime.InteropServices;

namespace AocControlCenter.Windows.Display;

/// <summary>
/// The ONLY native function that can change a display: <c>ChangeDisplaySettingsExW</c>. Kept in its own class so a test can
/// prove it is imported exactly once, and that only <see cref="Win32DisplayWriteApi"/> calls it.
/// </summary>
internal static class NativeDisplayWriteMethods
{
    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    internal static extern int ChangeDisplaySettingsEx(string deviceName, ref WindowsDisplayModeProvider.DEVMODE devMode, nint hwnd, uint flags, nint param);
}
