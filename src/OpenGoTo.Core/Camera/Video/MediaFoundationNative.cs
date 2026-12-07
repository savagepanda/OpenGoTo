using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace OpenGoTo.Core.Camera.Video;

// The parts of Windows Media Foundation that MediaFoundationSource uses, as source-generated COM interop.
// Slots it never calls are declared only to keep the vtable in order (their signatures are placeholders).

[GeneratedComInterface]
[Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
internal partial interface IMFAttributes
{
    [PreserveSig] int GetItem(nint key, nint value);
    [PreserveSig] int GetItemType(nint key, nint type);
    [PreserveSig] int CompareItem(nint key, nint value, nint result);
    [PreserveSig] int Compare(nint other, int matchType, nint result);
    [PreserveSig] int GetUINT32(in Guid key, out uint value);
    [PreserveSig] int GetUINT64(in Guid key, out ulong value);
    [PreserveSig] int GetDouble(nint key, nint value);
    [PreserveSig] int GetGUID(in Guid key, out Guid value);
    [PreserveSig] int GetStringLength(nint key, nint length);
    [PreserveSig] int GetString(nint key, nint buffer, uint size, nint length);
    [PreserveSig] int GetAllocatedString(in Guid key, out nint value, out uint length);
    [PreserveSig] int GetBlobSize(nint key, nint size);
    [PreserveSig] int GetBlob(nint key, nint buffer, uint size, nint used);
    [PreserveSig] int GetAllocatedBlob(nint key, nint buffer, nint size);
    [PreserveSig] int GetUnknown(nint key, nint iid, nint obj);
    [PreserveSig] int SetItem(nint key, nint value);
    [PreserveSig] int DeleteItem(nint key);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(in Guid key, uint value);
    [PreserveSig] int SetUINT64(in Guid key, ulong value);
    [PreserveSig] int SetDouble(nint key, double value);
    [PreserveSig] int SetGUID(in Guid key, in Guid value);
    [PreserveSig] int SetString(in Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int SetBlob(nint key, nint buffer, uint size);
    [PreserveSig] int SetUnknown(nint key, nint unknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetItemByIndex(uint index, nint key, nint value);
    [PreserveSig] int CopyAllItems(nint dest);
}

[GeneratedComInterface]
[Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
internal partial interface IMFMediaType : IMFAttributes
{
}

[GeneratedComInterface]
[Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66")]
internal partial interface IMFMediaSource
{
    // IMFMediaEventGenerator
    [PreserveSig] int GetEvent(uint flags, nint evt);
    [PreserveSig] int BeginGetEvent(nint callback, nint state);
    [PreserveSig] int EndGetEvent(nint result, nint evt);
    [PreserveSig] int QueueEvent(uint type, nint extendedType, int status, nint value);
    // IMFMediaSource
    [PreserveSig] int GetCharacteristics(out uint characteristics);
    [PreserveSig] int CreatePresentationDescriptor(nint descriptor);
    [PreserveSig] int Start(nint descriptor, nint timeFormat, nint startPosition);
    [PreserveSig] int Stop();
    [PreserveSig] int Pause();
    [PreserveSig] int Shutdown();
}

[GeneratedComInterface]
[Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
internal partial interface IMFSourceReader
{
    [PreserveSig] int GetStreamSelection(uint stream, out int selected);
    [PreserveSig] int SetStreamSelection(uint stream, int selected);
    [PreserveSig] int GetNativeMediaType(uint stream, uint index, out IMFMediaType? type);
    [PreserveSig] int GetCurrentMediaType(uint stream, out IMFMediaType? type);
    [PreserveSig] int SetCurrentMediaType(uint stream, nint reserved, IMFMediaType type);
    [PreserveSig] int SetCurrentPosition(nint timeFormat, nint position);
    /// <param name="sample">An IMFSample*, or 0 (a gap in the stream): released by the caller.</param>
    [PreserveSig] int ReadSample(uint stream, uint control, out uint actualStream, out uint streamFlags, out long timestamp, out nint sample);
    [PreserveSig] int Flush(uint stream);
}

/// <summary>Camera controls (DirectShow's, which Media Foundation's camera source also answers to).</summary>
[GeneratedComInterface]
[Guid("C6E13370-30AC-11d0-A18C-00A0C9118956")]
internal partial interface IAMCameraControl
{
    [PreserveSig] int GetRange(int property, out int min, out int max, out int step, out int defaultValue, out int capsFlags);
    [PreserveSig] int Set(int property, int value, int flags);
    [PreserveSig] int Get(int property, out int value, out int flags);
}

[GeneratedComInterface]
[Guid("C6E13360-30AC-11d0-A18C-00A0C9118956")]
internal partial interface IAMVideoProcAmp
{
    [PreserveSig] int GetRange(int property, out int min, out int max, out int step, out int defaultValue, out int capsFlags);
    [PreserveSig] int Set(int property, int value, int flags);
    [PreserveSig] int Get(int property, out int value, out int flags);
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class MF
{
    public static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    public static readonly Guid SourceTypeVidcap = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    public static readonly Guid FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    public static readonly Guid SymbolicLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    public static readonly Guid DisableConverters = new("98d5b065-1374-4847-8d5d-31520fee7156");
    public static readonly Guid MtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MtFrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");

    /// <summary>A video subtype: the FOURCC in the base media GUID.</summary>
    public static Guid Subtype(string fourCc) =>
        new((uint)(fourCc[0] | fourCc[1] << 8 | fourCc[2] << 16 | fourCc[3] << 24), 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

    public static readonly Guid Mjpg = Subtype("MJPG"), Yuy2 = Subtype("YUY2"), Nv12 = Subtype("NV12");

    public const uint FirstVideoStream = 0xFFFF_FFFC, AllStreams = 0xFFFF_FFFE;
    public const uint ReaderFlagError = 0x1, ReaderFlagEndOfStream = 0x2;
    public const int NoMoreTypes = unchecked((int)0xC00D36B9);
    public const int AccessDenied = unchecked((int)0x80070005);
    public const int HardwareMftFailedStartStreaming = unchecked((int)0xC00D3EA2);
    public const int VideoRecordingDeviceInUse = unchecked((int)0xC00DABE0);
    public const int CameraControlExposure = 4;
    public const int ProcAmpWhiteBalance = 7, ProcAmpGain = 9;
    public const int FlagsAuto = 1, FlagsManual = 2;

    private const uint Version = 0x0002_0070;

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateAttributes(out IMFAttributes? attributes, uint initialSize);

    [LibraryImport("mf.dll")]
    public static partial int MFEnumDeviceSources(IMFAttributes attributes, out nint activates, out uint count);

    [LibraryImport("mf.dll")]
    public static partial int MFCreateDeviceSource(IMFAttributes attributes, out IMFMediaSource? source);

    [LibraryImport("mfreadwrite.dll")]
    public static partial int MFCreateSourceReaderFromMediaSource(IMFMediaSource source, IMFAttributes? attributes, out IMFSourceReader? reader);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);

    private static readonly Lazy<int> Started = new(() => MFStartup(Version, 0));

    /// <summary>COM (multithreaded) on this thread, and Media Foundation once for the process.</summary>
    public static void Start()
    {
        CoInitializeEx(0, 0); // already initialised is fine
        Check(Started.Value, "start Media Foundation");
    }

    public static readonly StrategyBasedComWrappers Wrappers = new();

    public static void Check(int hr, string what)
    {
        if (hr >= 0) return;
        throw hr switch
        {
            AccessDenied => new UnauthorizedAccessException(
                $"Windows refused the camera when trying to {what}. Allow desktop apps to use the camera " +
                "(Settings › Privacy & security › Camera); a Windows service can't use one, so run OpenGoTo as an app for planetary video."),
            VideoRecordingDeviceInUse or HardwareMftFailedStartStreaming => new IOException($"Couldn't {what}: the camera is in use by another program."),
            _ => new IOException($"Couldn't {what} (0x{hr:X8})."),
        };
    }

    /// <summary>Lets go of a COM object now rather than when the garbage collector gets to it.</summary>
    public static void Release(object? o)
    {
        if (o is ComObject c) c.FinalRelease();
    }

    public static string? String(IMFAttributes a, Guid key)
    {
        if (a.GetAllocatedString(key, out nint p, out _) < 0 || p == 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    // ---- IMFSample / IMFMediaBuffer, called through the vtable: one of each a frame, released at once ----

    private static nint Slot(nint obj, int i) => (*(nint**)obj)[i];

    /// <summary>The sample's bytes as one buffer (IMFSample::ConvertToContiguousBuffer); release it after.</summary>
    public static int ContiguousBuffer(nint sample, out nint buffer)
    {
        nint b = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(sample, 41))(sample, &b);
        buffer = b;
        return hr;
    }

    public static int Lock(nint buffer, out byte* data, out int length)
    {
        byte* p = null;
        uint max = 0, cur = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &p, &max, &cur);
        data = p;
        length = (int)cur;
        return hr;
    }

    public static int Unlock(nint buffer) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, 4))(buffer);
}
