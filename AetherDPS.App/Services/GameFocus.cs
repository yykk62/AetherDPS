using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AetherDPS.App.Services;

/// <summary>Ist gerade AION oder AetherDPS selbst (Overlay, Hauptfenster) das Fenster im Vordergrund?</summary>
public static partial class GameFocus
{
    private static readonly string[] GameProcessNames = ["AION2"];
    private static readonly int OwnProcessId = Environment.ProcessId;

    public static bool GameOrOwnInForeground()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return false;
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == OwnProcessId) return true;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return GameProcessNames.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
