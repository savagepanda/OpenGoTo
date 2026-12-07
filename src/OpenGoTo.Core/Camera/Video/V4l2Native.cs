using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>
/// The parts of the Linux video capture interface (V4L2) and libc that <see cref="V4l2Source"/> uses.
/// The layouts are 64-bit Linux's (x64 and arm64 agree), which is all OpenGoTo publishes for; they are
/// public so a test can pin them, because a wrong struct size gives a wrong ioctl number and an EINVAL
/// that is hard to trace.
/// </summary>
public static unsafe partial class V4l2Native
{
    // ---- ioctl numbers: _IOC(dir, 'V', nr, size) ----

    private const uint IocWrite = 1, IocRead = 2;

    private static uint Ioc(uint dir, uint nr, int size) => dir << 30 | (uint)size << 16 | 'V' << 8 | nr;

    public static uint VIDIOC_QUERYCAP => Ioc(IocRead, 0, sizeof(Capability));
    public static uint VIDIOC_ENUM_FMT => Ioc(IocRead | IocWrite, 2, sizeof(FmtDesc));
    public static uint VIDIOC_S_FMT => Ioc(IocRead | IocWrite, 5, sizeof(Format));
    public static uint VIDIOC_REQBUFS => Ioc(IocRead | IocWrite, 8, sizeof(RequestBuffers));
    public static uint VIDIOC_QUERYBUF => Ioc(IocRead | IocWrite, 9, sizeof(Buffer));
    public static uint VIDIOC_QBUF => Ioc(IocRead | IocWrite, 15, sizeof(Buffer));
    public static uint VIDIOC_DQBUF => Ioc(IocRead | IocWrite, 17, sizeof(Buffer));
    public static uint VIDIOC_STREAMON => Ioc(IocWrite, 18, sizeof(int));
    public static uint VIDIOC_STREAMOFF => Ioc(IocWrite, 19, sizeof(int));
    public static uint VIDIOC_S_PARM => Ioc(IocRead | IocWrite, 22, sizeof(StreamParm));
    public static uint VIDIOC_G_CTRL => Ioc(IocRead | IocWrite, 27, sizeof(Control));
    public static uint VIDIOC_S_CTRL => Ioc(IocRead | IocWrite, 28, sizeof(Control));
    public static uint VIDIOC_QUERYCTRL => Ioc(IocRead | IocWrite, 36, sizeof(QueryCtrl));
    public static uint VIDIOC_ENUM_FRAMESIZES => Ioc(IocRead | IocWrite, 74, sizeof(FrmSizeEnum));
    public static uint VIDIOC_ENUM_FRAMEINTERVALS => Ioc(IocRead | IocWrite, 75, sizeof(FrmIvalEnum));

    // ---- constants ----

    public const uint BufTypeVideoCapture = 1;
    public const uint MemoryMmap = 1;
    public const uint FieldNone = 1;
    public const uint CapVideoCapture = 0x1;
    public const uint CapStreaming = 0x0400_0000;
    public const uint CapDeviceCaps = 0x8000_0000;
    public const uint FrmSizeDiscrete = 1;
    public const uint FrmIvalDiscrete = 1;
    public const uint CtrlFlagDisabled = 0x1;

    public const uint CidAutoWhiteBalance = 0x0098_090C;
    public const uint CidAutoGain = 0x0098_0912;
    public const uint CidGain = 0x0098_0913;
    public const uint CidExposureAuto = 0x009A_0901;
    public const uint CidExposureAbsolute = 0x009A_0902; // 100 µs units
    public const uint CidExposureAutoPriority = 0x009A_0903;
    public const int ExposureManual = 1;

    public static uint FourCc(string s) => (uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24);

    public static readonly uint PixMjpg = FourCc("MJPG"), PixYuyv = FourCc("YUYV"), PixNv12 = FourCc("NV12");

    // ---- structs (linux/videodev2.h) ----

    [StructLayout(LayoutKind.Sequential)]
    public struct Capability
    {
        public fixed byte Driver[16];
        public fixed byte Card[32];
        public fixed byte BusInfo[32];
        public uint Version, Capabilities, DeviceCaps;
        public fixed uint Reserved[3];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FmtDesc
    {
        public uint Index, Type, Flags;
        public fixed byte Description[32];
        public uint PixelFormat, MbusCode;
        public fixed uint Reserved[3];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PixFormat
    {
        public uint Width, Height, PixelFormat, Field, BytesPerLine, SizeImage, Colorspace, Priv, Flags, YcbcrEnc, Quantization, XferFunc;
    }

    /// <summary>struct v4l2_format: the union holds pointers, so it starts 8-aligned and is 200 bytes.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 208)]
    public struct Format
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public PixFormat Pix;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RequestBuffers
    {
        public uint Count, Type, Memory, Capabilities;
        public byte Flags;
        public fixed byte Reserved[3];
    }

    /// <summary>struct v4l2_buffer, 64-bit: a 16-byte timeval and an 8-byte union.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 88)]
    public struct Buffer
    {
        [FieldOffset(0)] public uint Index;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public uint BytesUsed;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(16)] public uint Field;
        [FieldOffset(24)] public long TimestampSec;
        [FieldOffset(32)] public long TimestampUsec;
        [FieldOffset(56)] public uint Sequence;
        [FieldOffset(60)] public uint Memory;
        [FieldOffset(64)] public uint Offset;
        [FieldOffset(72)] public uint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Fract
    {
        public uint Numerator, Denominator;
    }

    /// <summary>struct v4l2_streamparm with the capture parameters (a 200-byte union).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 204)]
    public struct StreamParm
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Capability;
        [FieldOffset(8)] public uint CaptureMode;
        [FieldOffset(12)] public Fract TimePerFrame;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Control
    {
        public uint Id;
        public int Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QueryCtrl
    {
        public uint Id, Type;
        public fixed byte Name[32];
        public int Minimum, Maximum, Step, DefaultValue;
        public uint Flags;
        public fixed uint Reserved[2];
    }

    /// <summary>struct v4l2_frmsizeenum (the union is the 24-byte stepwise case).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 44)]
    public struct FrmSizeEnum
    {
        [FieldOffset(0)] public uint Index;
        [FieldOffset(4)] public uint PixelFormat;
        [FieldOffset(8)] public uint Type;
        [FieldOffset(12)] public uint Width; // discrete; stepwise: min width
        [FieldOffset(16)] public uint Height; // discrete; stepwise: max width
        [FieldOffset(28)] public uint StepMaxHeight; // stepwise: max height
    }

    /// <summary>struct v4l2_frmivalenum (the union is the 24-byte stepwise case).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    public struct FrmIvalEnum
    {
        [FieldOffset(0)] public uint Index;
        [FieldOffset(4)] public uint PixelFormat;
        [FieldOffset(8)] public uint Width;
        [FieldOffset(12)] public uint Height;
        [FieldOffset(16)] public uint Type;
        [FieldOffset(20)] public Fract Discrete; // stepwise: the shortest interval
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events, REvents;
    }

    /// <summary>Each struct's size, for the test that pins them to the kernel's.</summary>
    public static IReadOnlyDictionary<string, int> Sizes => new Dictionary<string, int>
    {
        ["v4l2_capability"] = sizeof(Capability),
        ["v4l2_fmtdesc"] = sizeof(FmtDesc),
        ["v4l2_format"] = sizeof(Format),
        ["v4l2_requestbuffers"] = sizeof(RequestBuffers),
        ["v4l2_buffer"] = sizeof(Buffer),
        ["v4l2_streamparm"] = sizeof(StreamParm),
        ["v4l2_control"] = sizeof(Control),
        ["v4l2_queryctrl"] = sizeof(QueryCtrl),
        ["v4l2_frmsizeenum"] = sizeof(FrmSizeEnum),
        ["v4l2_frmivalenum"] = sizeof(FrmIvalEnum),
    };

    // ---- libc ----

    public const int O_RDWR = 2, O_NONBLOCK = 0x800;
    public const int PROT_READ = 1, PROT_WRITE = 2, MAP_SHARED = 1;
    public const short POLLIN = 1;
    public const int EINTR = 4, EAGAIN = 11, EACCES = 13, EBUSY = 16, ENODEV = 19, EINVAL = 22, ENOENT = 2, ENOTTY = 25;

    [SupportedOSPlatform("linux")]
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string path, int flags);

    [SupportedOSPlatform("linux")]
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int fd);

    [SupportedOSPlatform("linux")]
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, void* arg);

    [SupportedOSPlatform("linux")]
    [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
    public static partial nint Mmap(nint addr, nuint length, int prot, int flags, int fd, long offset);

    [SupportedOSPlatform("linux")]
    [LibraryImport("libc", EntryPoint = "munmap", SetLastError = true)]
    public static partial int Munmap(nint addr, nuint length);

    [SupportedOSPlatform("linux")]
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollFd* fds, nuint nfds, int timeoutMs);

    /// <summary>ioctl, tried again when a signal interrupts it; returns 0 or the errno.</summary>
    [SupportedOSPlatform("linux")]
    public static int Call<T>(int fd, uint request, ref T arg) where T : unmanaged
    {
        fixed (T* p = &arg)
            while (true)
            {
                if (Ioctl(fd, request, p) == 0) return 0;
                int e = Marshal.GetLastPInvokeError();
                if (e != EINTR) return e;
            }
    }

    public static string Text(byte* p, int max)
    {
        int n = 0;
        while (n < max && p[n] != 0) n++;
        return System.Text.Encoding.UTF8.GetString(p, n);
    }
}
