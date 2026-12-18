namespace OpenGoTo.Core.Camera.Video;

/// <summary>The video cameras this computer has (USB video cameras, and ZWO cameras), and opening one, whichever system it runs on.</summary>
public static class VideoDevices
{
    /// <summary>Whether this system can capture video (Windows and Linux; not macOS yet).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>The cameras found; empty where video isn't supported. ZWO cameras are listed when ZWO's library is installed.</summary>
    public static List<VideoDeviceInfo> List()
    {
        List<VideoDeviceInfo> list = OperatingSystem.IsWindows() ? MediaFoundationSource.List()
            : OperatingSystem.IsLinux() ? V4l2Source.List()
            : [];
        if (Supported) list.AddRange(ZwoSource.List());
        return list;
    }

    /// <summary>A source for the camera with this id (from <see cref="List"/>), not opened yet.</summary>
    public static IVideoSource Create(string id, string? name = null)
    {
        if (Supported && id.StartsWith(ZwoSource.IdPrefix, StringComparison.Ordinal)) return new ZwoSource(id, name);
        if (OperatingSystem.IsWindows()) return new MediaFoundationSource(id, name);
        if (OperatingSystem.IsLinux()) return new V4l2Source(id, name);
        throw new PlatformNotSupportedException("Planetary video works on Windows and Linux; macOS isn't supported yet.");
    }
}
