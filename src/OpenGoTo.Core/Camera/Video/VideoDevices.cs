namespace OpenGoTo.Core.Camera.Video;

/// <summary>The USB video cameras this computer has, and opening one, whichever system it runs on.</summary>
public static class VideoDevices
{
    /// <summary>Whether this system can capture video (Windows and Linux; not macOS yet).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>The cameras found; empty where video isn't supported.</summary>
    public static List<VideoDeviceInfo> List()
    {
        if (OperatingSystem.IsWindows()) return MediaFoundationSource.List();
        if (OperatingSystem.IsLinux()) return V4l2Source.List();
        return [];
    }

    /// <summary>A source for the camera with this id (from <see cref="List"/>), not opened yet.</summary>
    public static IVideoSource Create(string id, string? name = null)
    {
        if (OperatingSystem.IsWindows()) return new MediaFoundationSource(id, name);
        if (OperatingSystem.IsLinux()) return new V4l2Source(id, name);
        throw new PlatformNotSupportedException("Planetary video works on Windows and Linux; macOS isn't supported yet.");
    }
}
