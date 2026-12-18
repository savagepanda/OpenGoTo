namespace OpenGoTo.Core.Imaging;

/// <summary>A rectangle of pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;

    /// <summary>This rectangle cut to fit a picture of <paramref name="w"/> × <paramref name="h"/>.</summary>
    public PixelRect ClampTo(int w, int h)
    {
        int x0 = Math.Clamp(X, 0, w), y0 = Math.Clamp(Y, 0, h);
        int x1 = Math.Clamp(Right, x0, w), y1 = Math.Clamp(Bottom, y0, h);
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>A square of side <paramref name="size"/> centred on (cx, cy).</summary>
    public static PixelRect Around(double cx, double cy, int size) =>
        new((int)Math.Round(cx - size / 2.0), (int)Math.Round(cy - size / 2.0), size, size);
}

/// <summary>8-bit pixels, interleaved: grey (1 channel) or RGB (3).</summary>
public sealed record BytePicture(byte[] Pixels, int W, int H, int Channels)
{
    /// <summary>The brightness of each pixel (the mean of R, G and B), 0..255.</summary>
    public float[] Grey()
    {
        var g = new float[W * H];
        if (Channels == 1) { for (int i = 0; i < g.Length; i++) g[i] = Pixels[i]; return g; }
        for (int i = 0; i < g.Length; i++) g[i] = (Pixels[3 * i] + Pixels[3 * i + 1] + Pixels[3 * i + 2]) / 3f;
        return g;
    }
}

/// <summary>
/// A baseline JPEG decoder, for the MJPG video USB cameras send: Huffman coding, any chroma sampling
/// (4:2:2 and 4:2:0 are usual), restart markers, and frames that leave out their Huffman tables (the
/// standard ones are meant then). It can decode just a rectangle (the Huffman pass still runs up to its
/// last row, but nothing outside it is transformed) or a 1/8-scale grey thumbnail from the DC terms alone.
/// </summary>
public static class JpegDecoder
{
    private static readonly HuffmanTable StdDcLuma = new(JpegTables.DcLumaBits, JpegTables.DcLumaVals);
    private static readonly HuffmanTable StdAcLuma = new(JpegTables.AcLumaBits, JpegTables.AcLumaVals);
    private static readonly HuffmanTable StdDcChroma = new(JpegTables.DcChromaBits, JpegTables.DcChromaVals);
    private static readonly HuffmanTable StdAcChroma = new(JpegTables.AcChromaBits, JpegTables.AcChromaVals);

    /// <summary>The picture's size and number of colour components, from its header.</summary>
    public static (int W, int H, int Components) ReadSize(ReadOnlySpan<byte> jpeg)
    {
        var h = Header.Parse(jpeg);
        return (h.W, h.H, h.Components.Length);
    }

    public static BytePicture Decode(ReadOnlySpan<byte> jpeg) => DecodeRegion(jpeg, null);

    /// <summary>Decodes only <paramref name="rect"/> (cut to the picture), or all of it when null.</summary>
    public static BytePicture DecodeRegion(ReadOnlySpan<byte> jpeg, PixelRect? rect)
    {
        var h = Header.Parse(jpeg);
        var r = (rect ?? new PixelRect(0, 0, h.W, h.H)).ClampTo(h.W, h.H);
        if (r.W == 0 || r.H == 0) return new BytePicture([], 0, 0, h.Components.Length == 1 ? 1 : 3);

        int mcuW = 8 * h.HMax, mcuH = 8 * h.VMax;
        int mx0 = r.X / mcuW, mx1 = (r.Right - 1) / mcuW, my0 = r.Y / mcuH, my1 = (r.Bottom - 1) / mcuH;
        int spanX = mx1 - mx0 + 1, spanY = my1 - my0 + 1;
        // Each component's samples over the MCUs the rectangle touches.
        var planes = new byte[h.Components.Length][];
        var strides = new int[h.Components.Length];
        for (int c = 0; c < h.Components.Length; c++)
        {
            var comp = h.Components[c];
            strides[c] = spanX * comp.H * 8;
            planes[c] = new byte[strides[c] * spanY * comp.V * 8];
        }

        Span<int> coef = stackalloc int[64];
        Span<float> work = stackalloc float[64];
        var reader = new ScanReader(jpeg, h, my1);
        while (reader.NextMcu(out int mx, out int my))
        {
            bool wanted = mx >= mx0 && mx <= mx1 && my >= my0;
            for (int c = 0; c < h.Components.Length; c++)
            {
                var comp = h.Components[c];
                for (int by = 0; by < comp.V; by++)
                    for (int bx = 0; bx < comp.H; bx++)
                    {
                        reader.DecodeBlock(c, coef, acNeeded: wanted);
                        if (!wanted) continue;
                        int px = (mx - mx0) * comp.H * 8 + bx * 8, py = (my - my0) * comp.V * 8 + by * 8;
                        Idct(coef, h.Quant[comp.Tq], work, planes[c], py * strides[c] + px, strides[c]);
                    }
            }
        }

        // Colour: each output pixel takes its component samples at that component's resolution.
        int ox = mx0 * mcuW, oy = my0 * mcuH;
        if (h.Components.Length == 1)
        {
            var grey = new byte[r.W * r.H];
            for (int y = 0; y < r.H; y++)
                planes[0].AsSpan((r.Y - oy + y) * strides[0] + (r.X - ox), r.W).CopyTo(grey.AsSpan(y * r.W, r.W));
            return new BytePicture(grey, r.W, r.H, 1);
        }
        var rgb = new byte[r.W * r.H * 3];
        var (cy, cb, cr) = (h.Components[0], h.Components[1], h.Components[2]);
        for (int y = 0; y < r.H; y++)
        {
            int sy = r.Y - oy + y;
            int rowY = sy * cy.V / h.VMax * strides[0], rowB = sy * cb.V / h.VMax * strides[1], rowR = sy * cr.V / h.VMax * strides[2];
            int o = y * r.W * 3;
            for (int x = 0; x < r.W; x++, o += 3)
            {
                int sx = r.X - ox + x;
                float Y = planes[0][rowY + sx * cy.H / h.HMax];
                float Cb = planes[1][rowB + sx * cb.H / h.HMax] - 128f;
                float Cr = planes[2][rowR + sx * cr.H / h.HMax] - 128f;
                rgb[o] = Clamp(Y + 1.402f * Cr);
                rgb[o + 1] = Clamp(Y - 0.344136f * Cb - 0.714136f * Cr);
                rgb[o + 2] = Clamp(Y + 1.772f * Cb);
            }
        }
        return new BytePicture(rgb, r.W, r.H, 3);
    }

    /// <summary>A grey picture at 1/8 scale, one pixel per 8×8 luma block (its mean), from the DC terms alone: fast.</summary>
    public static BytePicture Thumbnail(ReadOnlySpan<byte> jpeg)
    {
        var h = Header.Parse(jpeg);
        var luma = h.Components[0];
        int tw = (h.W + 7) / 8, th = (h.H + 7) / 8;
        var thumb = new byte[tw * th];
        Span<int> coef = stackalloc int[64];
        var reader = new ScanReader(jpeg, h, int.MaxValue);
        int q0 = h.Quant[luma.Tq][0];
        while (reader.NextMcu(out int mx, out int my))
            for (int c = 0; c < h.Components.Length; c++)
            {
                var comp = h.Components[c];
                for (int by = 0; by < comp.V; by++)
                    for (int bx = 0; bx < comp.H; bx++)
                    {
                        reader.DecodeBlock(c, coef, acNeeded: false);
                        if (c != 0) continue;
                        int x = mx * comp.H + bx, y = my * comp.V + by;
                        if (x < tw && y < th) thumb[y * tw + x] = Clamp(coef[0] * q0 / 8f + 128);
                    }
            }
        return new BytePicture(thumb, tw, th, 1);
    }

    private static byte Clamp(float v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);

    /// <summary>Dequantises a block (coefficients in zigzag order), transforms it back and writes it, level-shifted, to the plane.</summary>
    private static void Idct(ReadOnlySpan<int> coef, int[] q, Span<float> work, byte[] plane, int offset, int stride)
    {
        var c = JpegTables.Dct;
        Span<float> f = stackalloc float[64];
        f.Clear();
        for (int k = 0; k < 64; k++)
            if (coef[k] != 0)
            {
                int n = JpegTables.ZigZag[k];
                f[n] = coef[k] * q[n];
            }
        // Columns first: work[y, u] = Σv c[v, y] f[v, u]
        for (int u = 0; u < 8; u++)
        {
            bool zero = true;
            for (int v = 1; v < 8; v++) if (f[v * 8 + u] != 0) { zero = false; break; }
            if (zero)
            {
                float dc = f[u] * c[0];
                for (int y = 0; y < 8; y++) work[y * 8 + u] = dc;
                continue;
            }
            for (int y = 0; y < 8; y++)
            {
                float s = 0;
                for (int v = 0; v < 8; v++) s += c[v * 8 + y] * f[v * 8 + u];
                work[y * 8 + u] = s;
            }
        }
        for (int y = 0; y < 8; y++)
        {
            int row = offset + y * stride;
            for (int x = 0; x < 8; x++)
            {
                float s = 0;
                for (int u = 0; u < 8; u++) s += c[u * 8 + x] * work[y * 8 + u];
                plane[row + x] = Clamp(s + 128);
            }
        }
    }

    // --- the header ---------------------------------------------------------------------------

    private sealed record Component(int Id, int H, int V, int Tq);

    private sealed class Header
    {
        public int W, H, HMax = 1, VMax = 1, RestartInterval, ScanStart;
        public Component[] Components = [];
        public readonly int[][] Quant = new int[4][];
        public readonly HuffmanTable?[] Dc = new HuffmanTable?[4], Ac = new HuffmanTable?[4];
        public int[] ScanDc = [], ScanAc = [];

        public static Header Parse(ReadOnlySpan<byte> d)
        {
            var h = new Header();
            if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) throw new InvalidDataException("Not a JPEG.");
            int p = 2;
            while (true)
            {
                while (p < d.Length && d[p] != 0xFF) p++; // tolerate junk between segments
                while (p < d.Length && d[p] == 0xFF) p++;
                if (p >= d.Length) throw new InvalidDataException("The JPEG ends before its picture data.");
                int marker = d[p++];
                if (marker is 0xD8 or (>= 0xD0 and <= 0xD7) or 0x01) continue;
                if (marker == 0xD9) throw new InvalidDataException("The JPEG has no picture data.");
                if (p + 2 > d.Length) throw new InvalidDataException("The JPEG is cut short.");
                int len = d[p] << 8 | d[p + 1];
                if (len < 2 || p + len > d.Length) throw new InvalidDataException("The JPEG is cut short.");
                var seg = d.Slice(p + 2, len - 2);
                switch (marker)
                {
                    case 0xC0 or 0xC1: h.ReadFrame(seg); break;
                    case 0xC2 or 0xC3 or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF):
                        throw new NotSupportedException("Only baseline JPEG is supported (this one is progressive or lossless).");
                    case 0xC4: h.ReadHuffman(seg); break;
                    case 0xDB: h.ReadQuant(seg); break;
                    case 0xDD: h.RestartInterval = seg[0] << 8 | seg[1]; break;
                    case 0xDA:
                        h.ReadScan(seg);
                        h.ScanStart = p + len;
                        return h;
                }
                p += len;
            }
        }

        private void ReadFrame(ReadOnlySpan<byte> s)
        {
            if (s[0] != 8) throw new NotSupportedException("Only 8-bit JPEG is supported.");
            H = s[1] << 8 | s[2];
            W = s[3] << 8 | s[4];
            int n = s[5];
            if (W == 0 || H == 0) throw new InvalidDataException("The JPEG has no size.");
            if (n is not (1 or 3)) throw new NotSupportedException($"JPEG with {n} colour components isn't supported.");
            Components = new Component[n];
            for (int i = 0; i < n; i++)
            {
                int hv = s[7 + 3 * i];
                // A single component is coded block by block, whatever sampling it declares.
                Components[i] = n == 1 ? new Component(s[6], 1, 1, s[8] & 3)
                    : new Component(s[6 + 3 * i], Math.Max(1, hv >> 4), Math.Max(1, hv & 15), s[8 + 3 * i] & 3);
            }
            HMax = Components.Max(c => c.H);
            VMax = Components.Max(c => c.V);
        }

        private void ReadQuant(ReadOnlySpan<byte> s)
        {
            int p = 0;
            while (p < s.Length)
            {
                int pq = s[p] >> 4, id = s[p] & 3;
                p++;
                var q = new int[64];
                for (int k = 0; k < 64; k++)
                {
                    q[JpegTables.ZigZag[k]] = pq == 0 ? s[p] : s[p] << 8 | s[p + 1];
                    p += pq == 0 ? 1 : 2;
                }
                Quant[id] = q;
            }
        }

        private void ReadHuffman(ReadOnlySpan<byte> s)
        {
            int p = 0;
            while (p < s.Length)
            {
                int cls = s[p] >> 4, id = s[p] & 3;
                var bits = s.Slice(p + 1, 16).ToArray();
                int count = bits.Sum(b => b);
                var vals = s.Slice(p + 17, count).ToArray();
                p += 17 + count;
                (cls == 0 ? Dc : Ac)[id] = new HuffmanTable(bits, vals);
            }
        }

        private void ReadScan(ReadOnlySpan<byte> s)
        {
            int n = s[0];
            if (n != Components.Length) throw new NotSupportedException("Only JPEG with all its components in one scan is supported.");
            ScanDc = new int[n];
            ScanAc = new int[n];
            var order = new Component[n];
            for (int i = 0; i < n; i++)
            {
                int id = s[1 + 2 * i], tables = s[2 + 2 * i];
                int c = Array.FindIndex(Components, k => k.Id == id);
                if (c < 0) throw new InvalidDataException("The JPEG's scan names a component it doesn't have.");
                order[i] = Components[c];
                ScanDc[i] = tables >> 4;
                ScanAc[i] = tables & 15;
            }
            Components = order;
            // Motion-JPEG frames often leave out their Huffman tables: the standard ones are meant.
            for (int i = 0; i < n; i++)
            {
                Dc[ScanDc[i]] ??= i == 0 ? StdDcLuma : StdDcChroma;
                Ac[ScanAc[i]] ??= i == 0 ? StdAcLuma : StdAcChroma;
                if (Quant[Components[i].Tq] is null) throw new InvalidDataException("The JPEG is missing a quantisation table.");
            }
        }
    }

    // --- Huffman decoding -----------------------------------------------------------------------

    private sealed class HuffmanTable
    {
        public const int FastBits = 9;
        /// <summary>For each 9-bit prefix: the code's length << 8 | its symbol, or 0 when the code is longer.</summary>
        public readonly ushort[] Fast = new ushort[1 << FastBits];
        public readonly int[] MaxCode = new int[18];
        public readonly int[] Delta = new int[17];
        public readonly byte[] Values;

        public HuffmanTable(byte[] bits, byte[] values)
        {
            Values = values;
            int code = 0, k = 0;
            for (int len = 1; len <= 16; len++)
            {
                Delta[len] = k - code;
                for (int i = 0; i < bits[len - 1]; i++, k++, code++)
                    if (len <= FastBits)
                    {
                        int first = code << (FastBits - len), n = 1 << (FastBits - len);
                        for (int j = 0; j < n; j++) Fast[first + j] = (ushort)(len << 8 | values[k]);
                    }
                MaxCode[len] = bits[len - 1] > 0 ? code - 1 : -1;
                code <<= 1;
            }
            MaxCode[17] = int.MaxValue;
        }
    }

    /// <summary>Reads the entropy-coded data MCU by MCU, with byte stuffing and restart markers.</summary>
    private ref struct ScanReader
    {
        private readonly ReadOnlySpan<byte> _d;
        private readonly Header _h;
        private readonly int _lastRow, _mcusX, _mcusY;
        private readonly int[] _pred;
        private int _pos, _bits, _mcu, _toRestart;
        private ulong _acc;
        private bool _hitMarker;

        public ScanReader(ReadOnlySpan<byte> d, Header h, int lastRow)
        {
            _d = d;
            _h = h;
            _pos = h.ScanStart;
            _mcusX = (h.W + 8 * h.HMax - 1) / (8 * h.HMax);
            _mcusY = (h.H + 8 * h.VMax - 1) / (8 * h.VMax);
            _lastRow = Math.Min(lastRow, _mcusY - 1);
            _pred = new int[h.Components.Length];
            _toRestart = h.RestartInterval;
        }

        /// <summary>Moves to the next MCU (handling a restart marker before it); false after the last row wanted.</summary>
        public bool NextMcu(out int mx, out int my)
        {
            mx = _mcu % _mcusX;
            my = _mcu / _mcusX;
            if (my > _lastRow) return false;
            if (_h.RestartInterval > 0)
            {
                if (_toRestart == 0)
                {
                    Restart();
                    _toRestart = _h.RestartInterval;
                }
                _toRestart--;
            }
            _mcu++;
            return true;
        }

        private void Restart()
        {
            // Drop the padding bits, then find the RSTn marker.
            _bits = 0;
            _acc = 0;
            _hitMarker = false;
            while (_pos + 1 < _d.Length && !(_d[_pos] == 0xFF && _d[_pos + 1] is >= 0xD0 and <= 0xD7)) _pos++;
            _pos = Math.Min(_pos + 2, _d.Length);
            Array.Clear(_pred);
        }

        private void Fill()
        {
            while (_bits <= 56)
            {
                int b = 0;
                if (!_hitMarker && _pos < _d.Length)
                {
                    b = _d[_pos];
                    if (b == 0xFF)
                    {
                        int next = _pos + 1 < _d.Length ? _d[_pos + 1] : 0xD9;
                        if (next == 0x00) _pos += 2;
                        else { _hitMarker = true; b = 0; } // a marker: the data ends; feed zeros
                    }
                    else _pos++;
                }
                _acc |= (ulong)b << (56 - _bits);
                _bits += 8;
            }
        }

        private int Bits(int n)
        {
            if (n == 0) return 0;
            if (_bits < n) Fill();
            int v = (int)(_acc >> (64 - n));
            _acc <<= n;
            _bits -= n;
            return v;
        }

        /// <summary>An n-bit magnitude, sign-extended as JPEG does.</summary>
        private int Receive(int n)
        {
            int v = Bits(n);
            return n == 0 ? 0 : v < 1 << (n - 1) ? v - (1 << n) + 1 : v;
        }

        private int Symbol(HuffmanTable t)
        {
            if (_bits < 16) Fill();
            int peek = (int)(_acc >> (64 - HuffmanTable.FastBits));
            int fast = t.Fast[peek];
            if (fast != 0)
            {
                int len = fast >> 8;
                _acc <<= len;
                _bits -= len;
                return fast & 0xFF;
            }
            int look = (int)(_acc >> 48);
            for (int len = HuffmanTable.FastBits + 1; len <= 16; len++)
            {
                int code = look >> (16 - len);
                if (code <= t.MaxCode[len])
                {
                    _acc <<= len;
                    _bits -= len;
                    return t.Values[code + t.Delta[len]];
                }
            }
            throw new InvalidDataException("Bad Huffman code in the JPEG.");
        }

        /// <summary>Decodes one block of component <paramref name="c"/> (in scan order) into zigzag-ordered coefficients.</summary>
        /// <param name="acNeeded">False to read past the AC terms without keeping them (only the DC term is wanted).</param>
        public void DecodeBlock(int c, scoped Span<int> coef, bool acNeeded)
        {
            var dc = _h.Dc[_h.ScanDc[c]]!;
            var ac = _h.Ac[_h.ScanAc[c]]!;
            int s = Symbol(dc);
            _pred[c] += Receive(s);
            if (acNeeded) coef.Clear();
            coef[0] = _pred[c];
            for (int k = 1; k < 64;)
            {
                int rs = Symbol(ac);
                int run = rs >> 4, size = rs & 15;
                if (size == 0)
                {
                    if (run != 15) break; // end of block
                    k += 16;
                    continue;
                }
                k += run;
                if (k > 63) throw new InvalidDataException("Bad JPEG block.");
                int v = Receive(size);
                if (acNeeded) coef[k] = v;
                k++;
            }
        }
    }
}

/// <summary>The uncompressed formats USB cameras send (BT.601, limited range), to RGB.</summary>
public static class VideoPixels
{
    /// <summary>YUY2 (YUYV 4:2:2: Y0 U Y1 V for each pair of pixels) to RGB, for <paramref name="rect"/> (all when null).</summary>
    public static BytePicture Yuy2ToRgb(ReadOnlySpan<byte> src, int w, int h, PixelRect? rect = null)
    {
        var r = (rect ?? new PixelRect(0, 0, w, h)).ClampTo(w, h);
        var rgb = new byte[r.W * r.H * 3];
        for (int y = 0; y < r.H; y++)
        {
            int row = (r.Y + y) * w * 2, o = y * r.W * 3;
            for (int x = 0; x < r.W; x++, o += 3)
            {
                int sx = r.X + x, pair = row + (sx & ~1) * 2;
                Put(rgb, o, src[row + sx * 2], src[pair + 1], src[pair + 3]);
            }
        }
        return new BytePicture(rgb, r.W, r.H, 3);
    }

    /// <summary>NV12 (a Y plane, then interleaved U V at half resolution each way) to RGB, for <paramref name="rect"/>.</summary>
    public static BytePicture Nv12ToRgb(ReadOnlySpan<byte> src, int w, int h, PixelRect? rect = null)
    {
        var r = (rect ?? new PixelRect(0, 0, w, h)).ClampTo(w, h);
        var rgb = new byte[r.W * r.H * 3];
        int uv = w * h;
        for (int y = 0; y < r.H; y++)
        {
            int sy = r.Y + y, o = y * r.W * 3, uvRow = uv + sy / 2 * w;
            for (int x = 0; x < r.W; x++, o += 3)
            {
                int sx = r.X + x, c = uvRow + (sx & ~1);
                Put(rgb, o, src[sy * w + sx], src[c], src[c + 1]);
            }
        }
        return new BytePicture(rgb, r.W, r.H, 3);
    }

    /// <summary>A 1/8-scale grey picture (the mean luma of each 8×8 block) of a YUY2 or NV12 frame: Y is all it reads.</summary>
    public static BytePicture LumaThumbnail(ReadOnlySpan<byte> src, int w, int h, bool yuy2) =>
        BlockMeans(src, w, h, yuy2 ? 2 : 1, limitedRange: true);

    /// <summary>
    /// A 1/8-scale grey picture of a raw 8-bit frame (mono, or a Bayer mosaic): the mean of each 8×8 block,
    /// which takes in all the colours of a mosaic alike.
    /// </summary>
    public static BytePicture RawThumbnail(ReadOnlySpan<byte> src, int w, int h) => BlockMeans(src, w, h, 1, limitedRange: false);

    private static BytePicture BlockMeans(ReadOnlySpan<byte> src, int w, int h, int step, bool limitedRange)
    {
        int tw = (w + 7) / 8, th = (h + 7) / 8;
        var thumb = new byte[tw * th];
        for (int ty = 0; ty < th; ty++)
            for (int tx = 0; tx < tw; tx++)
            {
                int sum = 0, n = 0;
                for (int y = ty * 8; y < Math.Min(h, ty * 8 + 8); y++)
                    for (int x = tx * 8; x < Math.Min(w, tx * 8 + 8); x++, n++)
                        sum += src[(y * w + x) * step];
                double mean = sum / (double)n;
                // Limited range (16-235) to full.
                if (limitedRange) mean = (mean - 16) * 255 / 219;
                thumb[ty * tw + tx] = (byte)Math.Clamp((int)Math.Round(mean), 0, 255);
            }
        return new BytePicture(thumb, tw, th, 1);
    }

    /// <summary>A mono 8-bit frame as RGB (grey), for <paramref name="rect"/> (all when null).</summary>
    public static BytePicture MonoToRgb(ReadOnlySpan<byte> src, int w, int h, PixelRect? rect = null)
    {
        var r = (rect ?? new PixelRect(0, 0, w, h)).ClampTo(w, h);
        var rgb = new byte[r.W * r.H * 3];
        for (int y = 0; y < r.H; y++)
        {
            int row = (r.Y + y) * w + r.X, o = y * r.W * 3;
            for (int x = 0; x < r.W; x++, o += 3) rgb[o] = rgb[o + 1] = rgb[o + 2] = src[row + x];
        }
        return new BytePicture(rgb, r.W, r.H, 3);
    }

    /// <summary>
    /// A raw 8-bit Bayer mosaic to RGB at full size, for <paramref name="rect"/> (all when null): each pixel
    /// keeps its own colour and takes the other two from the nearest pixels of those colours (bilinear).
    /// At the frame's edges the mosaic is mirrored, which keeps each colour in its place.
    /// </summary>
    public static BytePicture BayerToRgb(ReadOnlySpan<byte> src, int w, int h, BayerPattern pattern, PixelRect? rect = null)
    {
        var r = (rect ?? new PixelRect(0, 0, w, h)).ClampTo(w, h);
        var rgb = new byte[r.W * r.H * 3];
        // The column and row of red within the 2×2 cell; blue is at the other column and row.
        int rx = pattern is BayerPattern.RGGB or BayerPattern.GBRG ? 0 : 1;
        int ry = pattern is BayerPattern.RGGB or BayerPattern.GRBG ? 0 : 1;
        for (int y = 0; y < r.H; y++)
        {
            int sy = r.Y + y, up = Mirror(sy - 1, h) * w, down = Mirror(sy + 1, h) * w, row = sy * w;
            bool redRow = (sy & 1) == ry;
            int o = y * r.W * 3;
            for (int x = 0; x < r.W; x++, o += 3)
            {
                int sx = r.X + x, left = Mirror(sx - 1, w), right = Mirror(sx + 1, w);
                bool redColumn = (sx & 1) == rx;
                int v = src[row + sx];
                int cross = (src[row + left] + src[row + right] + src[up + sx] + src[down + sx] + 2) >> 2;
                int corners = (src[up + left] + src[up + right] + src[down + left] + src[down + right] + 2) >> 2;
                int across = (src[row + left] + src[row + right] + 1) >> 1;
                int upDown = (src[up + sx] + src[down + sx] + 1) >> 1;
                (int red, int green, int blue) = (redRow, redColumn) switch
                {
                    (true, true) => (v, cross, corners),     // a red pixel
                    (false, false) => (corners, cross, v),   // a blue pixel
                    (true, false) => (across, v, upDown),    // green, between reds
                    _ => (upDown, v, across),                // green, between blues
                };
                rgb[o] = (byte)red;
                rgb[o + 1] = (byte)green;
                rgb[o + 2] = (byte)blue;
            }
        }
        return new BytePicture(rgb, r.W, r.H, 3);
    }

    /// <summary>A row or column index reflected back inside 0..n-1 (n ≥ 2), keeping its parity.</summary>
    private static int Mirror(int i, int n) => i < 0 ? -i : i >= n ? 2 * n - 2 - i : i;

    private static void Put(byte[] rgb, int o, int y, int u, int v)
    {
        float c = 1.164383f * (y - 16), d = u - 128, e = v - 128;
        rgb[o] = Clamp(c + 1.596027f * e);
        rgb[o + 1] = Clamp(c - 0.391762f * d - 0.812968f * e);
        rgb[o + 2] = Clamp(c + 2.017232f * d);
    }

    private static byte Clamp(float v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);
}
