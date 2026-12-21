using Microsoft.Win32;

namespace OpenGoTo.Core.Mount;

/// <summary>
/// Spots ASCOM drivers that can't run inside OpenGoTo. A driver written for the older .NET Framework and
/// registered as a DLL (in-process) loads the .NET Framework runtime into OpenGoTo's own process, and Windows
/// then ends the whole program at once: no error to catch, the server just closes. ZWO's camera driver is one.
/// Drivers that run as their own program (a LocalServer, like Celestron's) are fine.
/// </summary>
public static class AscomInProcCheck
{
    /// <summary>Whether the driver with this ProgID is a .NET Framework DLL that would close OpenGoTo when loaded.</summary>
    public static bool WouldCrash(string progId)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(progId)) return false;
        try
        {
            using var clsidKey = Registry.ClassesRoot.OpenSubKey(progId.Trim() + @"\CLSID");
            if (clsidKey?.GetValue(null) is not string clsid || clsid.Length == 0) return false;
            using var inproc = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}\InprocServer32");
            return inproc?.GetValue(null) is string server && IsFrameworkShim(server);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>mscoree.dll is the .NET Framework's loader: a COM DLL registered with it is a .NET Framework one.</summary>
    public static bool IsFrameworkShim(string inprocServer)
    {
        // Split on both separators: the path is a Windows one, but the check also runs on Linux.
        string path = inprocServer.Trim().Trim('"');
        string name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.Equals("mscoree.dll", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What to tell the user instead of loading such a driver.</summary>
    public static string Message(string what) =>
        $"{what} is an older .NET Framework driver that runs inside the program using it. OpenGoTo can't host it: " +
        "Windows would close the server the moment it loaded.";
}
