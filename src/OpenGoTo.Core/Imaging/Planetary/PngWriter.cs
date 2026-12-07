using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace OpenGoTo.Core.Imaging.Planetary;

/// <summary>Writes 16-bit PNG (RGB or grey): what planetary pictures are kept as for further processing.</summary>
public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>The picture (values 0..1, clipped) as a 16-bit PNG.</summary>
    public static byte[] Write16(RgbImage img)
    {
        int w = img.W, h = img.H, ch = img.Channels == 1 ? 1 : 3;
        using var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 16; // bits per sample
        ihdr[9] = (byte)(ch == 1 ? 0 : 2); // grey or RGB
        Chunk(ms, "IHDR", ihdr);

        int rowBytes = 1 + w * ch * 2;
        var raw = new byte[rowBytes * h];
        for (int y = 0; y < h; y++)
        {
            int o = y * rowBytes;
            raw[o++] = 0; // filter: none
            for (int x = 0; x < w; x++)
                for (int c = 0; c < ch; c++, o += 2)
                {
                    float v = img.Planes[c][y * w + x];
                    ushort s = (ushort)Math.Clamp(Math.Round(v * 65535), 0, 65535);
                    raw[o] = (byte)(s >> 8);
                    raw[o + 1] = (byte)s;
                }
        }
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(raw);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    /// <summary>The PNG/zlib CRC-32, continued from <paramref name="crc"/> (start with 0xFFFFFFFF, finish by inverting).</summary>
    public static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
}

/// <summary>
/// Writes a recording as SER (v3), the planetary imagers' video format that AutoStakkert, PIPP and Siril read:
/// a 178-byte header, the frames, then each frame's UTC time.
/// </summary>
public sealed class SerWriter : IDisposable
{
    public const int HeaderBytes = 178;

    private readonly Stream _s;
    private readonly int _w, _h, _channels;
    private readonly List<long> _times = [];
    private bool _finished;

    /// <param name="channels">3 for RGB (colour id 100), 1 for grey (colour id 0); 8 bits per sample.</param>
    public SerWriter(Stream s, int w, int h, int channels, string observer = "", string instrument = "", string telescope = "")
    {
        if (channels is not (1 or 3)) throw new ArgumentOutOfRangeException(nameof(channels));
        _s = s;
        _w = w;
        _h = h;
        _channels = channels;
        var header = new byte[HeaderBytes];
        Encoding.ASCII.GetBytes("LUCAM-RECORDER").CopyTo(header, 0);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(14), 0); // LuID
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(18), channels == 3 ? 100 : 0); // ColorID: RGB or mono
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(22), 0); // LittleEndian (only matters past 8 bits)
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(26), w);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(30), h);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(34), 8); // bits per plane
        // FrameCount (38) is written when finished.
        Text(header, 42, observer);
        Text(header, 82, instrument);
        Text(header, 122, telescope);
        var now = DateTime.UtcNow;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(162), now.ToLocalTime().Ticks);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(170), now.Ticks);
        _s.Write(header);
    }

    public int Frames => _times.Count;

    /// <summary>How big a recording of <paramref name="frames"/> frames of this size will be (bytes).</summary>
    public static long SizeFor(int w, int h, int channels, long frames) => HeaderBytes + frames * (w * (long)h * channels + 8);

    public void Add(BytePicture frame, DateTime utc)
    {
        if (frame.W != _w || frame.H != _h || frame.Channels != _channels) throw new ArgumentException("The frame's size differs from the recording's.");
        _s.Write(frame.Pixels, 0, _w * _h * _channels);
        _times.Add(DateTime.SpecifyKind(utc, DateTimeKind.Utc).Ticks);
    }

    /// <summary>Writes the frame count and the time of each frame.</summary>
    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        Span<byte> b = stackalloc byte[8];
        foreach (long t in _times)
        {
            BinaryPrimitives.WriteInt64LittleEndian(b, t);
            _s.Write(b);
        }
        if (_s.CanSeek)
        {
            long end = _s.Position;
            _s.Position = 38;
            BinaryPrimitives.WriteInt32LittleEndian(b, _times.Count);
            _s.Write(b[..4]);
            _s.Position = end;
        }
        _s.Flush();
    }

    private static void Text(byte[] header, int at, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        bytes.AsSpan(0, Math.Min(40, bytes.Length)).CopyTo(header.AsSpan(at));
    }

    public void Dispose()
    {
        Finish();
        _s.Dispose();
    }
}
