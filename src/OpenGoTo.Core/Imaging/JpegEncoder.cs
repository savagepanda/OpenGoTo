namespace OpenGoTo.Core.Imaging;

/// <summary>The tables baseline JPEG uses (ITU T.81 Annex K), shared by the encoder and the decoder.</summary>
internal static class JpegTables
{
    /// <summary>For each position in zigzag order, its index in the 8×8 block (row by row).</summary>
    public static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    public static readonly int[] LumaQuant =
    [
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    ];

    public static readonly int[] ChromaQuant =
    [
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    ];

    public static readonly byte[] DcLumaBits = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    public static readonly byte[] DcLumaVals = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    public static readonly byte[] DcChromaBits = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    public static readonly byte[] DcChromaVals = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    public static readonly byte[] AcLumaBits = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d];
    public static readonly byte[] AcLumaVals =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
        0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
        0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];

    public static readonly byte[] AcChromaBits = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];
    public static readonly byte[] AcChromaVals =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0,
        0x15, 0x62, 0x72, 0xd1, 0x0a, 0x16, 0x24, 0x34, 0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26,
        0x27, 0x28, 0x29, 0x2a, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5,
        0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
        0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
        0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];

    /// <summary>cos((2x + 1)uπ/16)·C(u)/2, for the 8-point DCT, as [u * 8 + x].</summary>
    public static readonly float[] Dct = BuildDct();

    private static float[] BuildDct()
    {
        var t = new float[64];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                t[u * 8 + x] = (float)((u == 0 ? Math.Sqrt(0.5) : 1) / 2 * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        return t;
    }

    /// <summary>The Huffman code (and its length) for each symbol, from the table's counts per length and its symbols.</summary>
    public static (ushort Code, byte Len)[] Codes(byte[] bits, byte[] vals)
    {
        var codes = new (ushort, byte)[256];
        int code = 0, k = 0;
        for (int len = 1; len <= 16; len++)
        {
            for (int i = 0; i < bits[len - 1]; i++) codes[vals[k++]] = ((ushort)code++, (byte)len);
            code <<= 1;
        }
        return codes;
    }

    /// <summary>A quantisation table scaled for a quality of 1-100 (the IJG way), in natural order.</summary>
    public static int[] Scaled(int[] table, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        int scale = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        return table.Select(q => Math.Clamp((q * scale + 50) / 100, 1, 255)).ToArray();
    }
}

/// <summary>How much of the colour's resolution a JPEG keeps: all (4:4:4), half across (4:2:2), or half each way (4:2:0).</summary>
public enum JpegSampling
{
    S444,
    S422,
    S420,
}

/// <summary>A baseline JPEG encoder: colour or greyscale, the standard Huffman tables, adjustable quality.</summary>
public static class JpegEncoder
{
    private static readonly (ushort, byte)[] DcLuma = JpegTables.Codes(JpegTables.DcLumaBits, JpegTables.DcLumaVals);
    private static readonly (ushort, byte)[] AcLuma = JpegTables.Codes(JpegTables.AcLumaBits, JpegTables.AcLumaVals);
    private static readonly (ushort, byte)[] DcChroma = JpegTables.Codes(JpegTables.DcChromaBits, JpegTables.DcChromaVals);
    private static readonly (ushort, byte)[] AcChroma = JpegTables.Codes(JpegTables.AcChromaBits, JpegTables.AcChromaVals);

    /// <param name="pixels">8-bit pixels, interleaved: RGB when <paramref name="channels"/> is 3, grey when 1.</param>
    /// <param name="subsample">Halve the colour's resolution both ways (4:2:0); otherwise keep it (4:4:4).</param>
    public static byte[] Encode(byte[] pixels, int w, int h, int channels, int quality = 85, bool subsample = true) =>
        Encode(pixels, w, h, channels, quality, subsample ? JpegSampling.S420 : JpegSampling.S444);

    /// <param name="restartInterval">MCUs between restart markers (as many USB cameras write them); 0 for none.</param>
    public static byte[] Encode(byte[] pixels, int w, int h, int channels, int quality, JpegSampling sampling, int restartInterval = 0)
    {
        if (channels is not (1 or 3)) throw new ArgumentOutOfRangeException(nameof(channels));
        if (pixels.Length < w * h * channels) throw new ArgumentException("Too few pixels.", nameof(pixels));
        var qLuma = JpegTables.Scaled(JpegTables.LumaQuant, quality);
        var qChroma = JpegTables.Scaled(JpegTables.ChromaQuant, quality);
        // Luma blocks per MCU, across and down.
        int hs = channels == 3 && sampling != JpegSampling.S444 ? 2 : 1;
        int vs = channels == 3 && sampling == JpegSampling.S420 ? 2 : 1;

        var ms = new MemoryStream(w * h * channels / 8 + 1024);
        void Marker(int m) { ms.WriteByte(0xFF); ms.WriteByte((byte)m); }
        void U16(int v) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }

        Marker(0xD8);
        Marker(0xE0); U16(16); ms.Write("JFIF\0"u8); ms.WriteByte(1); ms.WriteByte(1); ms.WriteByte(0); U16(1); U16(1); ms.WriteByte(0); ms.WriteByte(0);
        void Dqt(int id, int[] q) { Marker(0xDB); U16(67); ms.WriteByte((byte)id); for (int k = 0; k < 64; k++) ms.WriteByte((byte)q[JpegTables.ZigZag[k]]); }
        Dqt(0, qLuma);
        if (channels == 3) Dqt(1, qChroma);
        Marker(0xC0); U16(8 + 3 * channels); ms.WriteByte(8); U16(h); U16(w); ms.WriteByte((byte)channels);
        ms.WriteByte(1); ms.WriteByte((byte)(hs << 4 | vs)); ms.WriteByte(0);
        if (channels == 3)
        {
            ms.WriteByte(2); ms.WriteByte(0x11); ms.WriteByte(1);
            ms.WriteByte(3); ms.WriteByte(0x11); ms.WriteByte(1);
        }
        void Dht(int cls, int id, byte[] bits, byte[] vals)
        {
            Marker(0xC4); U16(19 + vals.Length); ms.WriteByte((byte)(cls << 4 | id)); ms.Write(bits); ms.Write(vals);
        }
        Dht(0, 0, JpegTables.DcLumaBits, JpegTables.DcLumaVals);
        Dht(1, 0, JpegTables.AcLumaBits, JpegTables.AcLumaVals);
        if (channels == 3)
        {
            Dht(0, 1, JpegTables.DcChromaBits, JpegTables.DcChromaVals);
            Dht(1, 1, JpegTables.AcChromaBits, JpegTables.AcChromaVals);
        }
        if (restartInterval > 0) { Marker(0xDD); U16(4); U16(restartInterval); }
        Marker(0xDA); U16(6 + 2 * channels); ms.WriteByte((byte)channels);
        ms.WriteByte(1); ms.WriteByte(0x00);
        if (channels == 3) { ms.WriteByte(2); ms.WriteByte(0x11); ms.WriteByte(3); ms.WriteByte(0x11); }
        ms.WriteByte(0); ms.WriteByte(63); ms.WriteByte(0);

        var bw = new BitWriter(ms);
        int mcuW = 8 * hs, mcuH = 8 * vs, mcusX = (w + mcuW - 1) / mcuW, mcusY = (h + mcuH - 1) / mcuH;
        Span<float> block = stackalloc float[64];
        Span<float> tmp = stackalloc float[64];
        int dcY = 0, dcCb = 0, dcCr = 0, mcuCount = 0, restarts = 0;
        for (int my = 0; my < mcusY; my++)
            for (int mx = 0; mx < mcusX; mx++)
            {
                if (restartInterval > 0 && mcuCount > 0 && mcuCount % restartInterval == 0)
                {
                    bw.Flush();
                    Marker(0xD0 + (restarts++ & 7));
                    dcY = dcCb = dcCr = 0;
                }
                mcuCount++;
                int ox = mx * mcuW, oy = my * mcuH;
                for (int by = 0; by < vs; by++)
                    for (int bx = 0; bx < hs; bx++)
                    {
                        for (int y = 0; y < 8; y++)
                        {
                            int py = Math.Min(oy + by * 8 + y, h - 1);
                            for (int x = 0; x < 8; x++)
                            {
                                int px = Math.Min(ox + bx * 8 + x, w - 1);
                                int i = (py * w + px) * channels;
                                block[y * 8 + x] = channels == 1
                                    ? pixels[i] - 128f
                                    : 0.299f * pixels[i] + 0.587f * pixels[i + 1] + 0.114f * pixels[i + 2] - 128f;
                            }
                        }
                        dcY = EncodeBlock(bw, block, tmp, qLuma, dcY, DcLuma, AcLuma);
                    }
                if (channels == 1) continue;
                for (int comp = 0; comp < 2; comp++)
                {
                    for (int y = 0; y < 8; y++)
                        for (int x = 0; x < 8; x++)
                        {
                            float sum = 0;
                            for (int sy = 0; sy < vs; sy++)
                                for (int sx = 0; sx < hs; sx++)
                                {
                                    int py = Math.Min(oy + y * vs + sy, h - 1), px = Math.Min(ox + x * hs + sx, w - 1);
                                    int i = (py * w + px) * 3;
                                    sum += comp == 0
                                        ? -0.168736f * pixels[i] - 0.331264f * pixels[i + 1] + 0.5f * pixels[i + 2]
                                        : 0.5f * pixels[i] - 0.418688f * pixels[i + 1] - 0.081312f * pixels[i + 2];
                                }
                            block[y * 8 + x] = sum / (hs * vs);
                        }
                    if (comp == 0) dcCb = EncodeBlock(bw, block, tmp, qChroma, dcCb, DcChroma, AcChroma);
                    else dcCr = EncodeBlock(bw, block, tmp, qChroma, dcCr, DcChroma, AcChroma);
                }
            }
        bw.Flush();
        Marker(0xD9);
        return ms.ToArray();
    }

    /// <summary>Transforms, quantises and Huffman-codes one level-shifted 8×8 block; returns its DC value for the next block.</summary>
    private static int EncodeBlock(BitWriter bw, Span<float> block, Span<float> tmp, int[] q, int prevDc, (ushort, byte)[] dc, (ushort, byte)[] ac)
    {
        Fdct(block, tmp);
        Span<int> coef = stackalloc int[64];
        for (int k = 0; k < 64; k++)
        {
            int n = JpegTables.ZigZag[k];
            coef[k] = (int)MathF.Round(block[n] / q[n]);
        }
        int diff = coef[0] - prevDc;
        int cat = Category(diff);
        bw.Write(dc[cat]);
        if (cat > 0) bw.Write(Bits(diff, cat), cat);
        int run = 0;
        for (int k = 1; k < 64; k++)
        {
            int v = coef[k];
            if (v == 0) { run++; continue; }
            while (run > 15) { bw.Write(ac[0xF0]); run -= 16; }
            int c = Category(v);
            bw.Write(ac[run << 4 | c]);
            bw.Write(Bits(v, c), c);
            run = 0;
        }
        if (run > 0) bw.Write(ac[0x00]);
        return coef[0];
    }

    private static int Category(int v)
    {
        v = Math.Abs(v);
        int n = 0;
        while (v > 0) { n++; v >>= 1; }
        return n;
    }

    private static int Bits(int v, int cat) => v >= 0 ? v : (v - 1) & ((1 << cat) - 1);

    /// <summary>The 2D DCT of an 8×8 block, in place (rows, then columns).</summary>
    private static void Fdct(Span<float> block, Span<float> tmp)
    {
        var c = JpegTables.Dct;
        for (int y = 0; y < 8; y++)
            for (int u = 0; u < 8; u++)
            {
                float s = 0;
                for (int x = 0; x < 8; x++) s += c[u * 8 + x] * block[y * 8 + x];
                tmp[y * 8 + u] = s;
            }
        for (int u = 0; u < 8; u++)
            for (int v = 0; v < 8; v++)
            {
                float s = 0;
                for (int y = 0; y < 8; y++) s += c[v * 8 + y] * tmp[y * 8 + u];
                block[v * 8 + u] = s;
            }
    }

    private sealed class BitWriter(Stream s)
    {
        private int _acc, _n;

        public void Write((ushort Code, byte Len) code) => Write(code.Code, code.Len);

        public void Write(int bits, int len)
        {
            for (int i = len - 1; i >= 0; i--)
            {
                _acc = _acc << 1 | (bits >> i & 1);
                if (++_n == 8) Emit();
            }
        }

        private void Emit()
        {
            s.WriteByte((byte)_acc);
            if ((byte)_acc == 0xFF) s.WriteByte(0);
            _acc = _n = 0;
        }

        public void Flush()
        {
            while (_n != 0) Write(1, 1);
        }
    }
}
