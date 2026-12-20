using System.Buffers.Binary;

namespace OpenGoTo.Core.Weather;

/// <summary>One field of a GRIB2 file on a latitude/longitude grid: Ni × Nj values, row by row from (Lat1, Lon1).</summary>
public sealed record Grib2Field(
    int Category, int Number, int ProductTemplate, int ForecastHours, DateTime ReferenceUtc,
    int Ni, int Nj, double Lat1Deg, double Lon1Deg, double Lat2Deg, double Lon2Deg, float[] Values);

/// <summary>
/// Reads GRIB2 (WMO FM 92), only as far as NOAA's GFS files need: a regular latitude/longitude grid
/// (grid template 3.0), values packed simply (5.0) or by complex packing with spatial differencing (5.3),
/// and no bitmap. Anything else is skipped.
/// </summary>
public static class Grib2
{
    /// <summary>The fields in the file that it can read.</summary>
    public static IReadOnlyList<Grib2Field> Read(ReadOnlySpan<byte> file)
    {
        var fields = new List<Grib2Field>();
        int o = 0;
        while (o + 16 <= file.Length)
        {
            if (!file.Slice(o, 4).SequenceEqual("GRIB"u8)) throw new FormatException("Not a GRIB file.");
            if (file[o + 7] != 2) throw new FormatException("Not GRIB edition 2.");
            long length = (long)BinaryPrimitives.ReadUInt64BigEndian(file.Slice(o + 8, 8));
            if (length < 20 || o + length > file.Length) throw new FormatException("A GRIB message runs past the end of the file.");
            var message = file.Slice(o, (int)length);
            if (ReadMessage(message) is { } f) fields.Add(f);
            o += (int)length;
        }
        return fields;
    }

    private static Grib2Field? ReadMessage(ReadOnlySpan<byte> m)
    {
        // Sections 1 to 7, then "7777". (One field per message: what GFS files have.)
        int p = 16, s3 = -1, s4 = -1, s5 = -1, s6 = -1, s7 = -1, s1 = -1;
        while (p + 5 <= m.Length - 4)
        {
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(m.Slice(p, 4));
            if (len < 5 || p + len > m.Length) throw new FormatException("A GRIB section runs past its message.");
            switch (m[p + 4])
            {
                case 1: s1 = p; break;
                case 3: s3 = p; break;
                case 4: s4 = p; break;
                case 5: s5 = p; break;
                case 6: s6 = p; break;
                case 7: s7 = p; break;
            }
            p += len;
        }
        if (s1 < 0 || s3 < 0 || s4 < 0 || s5 < 0 || s7 < 0) return null;
        if (U16(m, s3 + 12) != 0) return null;                 // not a regular latitude/longitude grid
        if (s6 >= 0 && m[s6 + 5] != 255) return null;          // a bitmap: not needed for GFS
        int n = (int)U32(m, s5 + 5);
        int ni = (int)U32(m, s3 + 30), nj = (int)U32(m, s3 + 34);
        if ((long)ni * nj != n) return null;
        var reference = new DateTime(U16(m, s1 + 12), m[s1 + 14], m[s1 + 15], m[s1 + 16], m[s1 + 17], m[s1 + 18], DateTimeKind.Utc);
        int template = U16(m, s4 + 7);
        int hours = m[s4 + 17] == 1 ? (int)U32(m, s4 + 18) : -1; // forecast time in hours (unit 1)
        float[]? values = U16(m, s5 + 9) switch
        {
            0 => Simple(m, s5, s7, n),
            3 => Complex(m, s5, s7, n),
            _ => null,
        };
        if (values is null) return null;
        return new Grib2Field(m[s4 + 9], m[s4 + 10], template, hours, reference, ni, nj,
            SignedMagnitude(U32(m, s3 + 46), 32) * 1e-6, U32(m, s3 + 50) * 1e-6,
            SignedMagnitude(U32(m, s3 + 55), 32) * 1e-6, U32(m, s3 + 59) * 1e-6, values);
    }

    // Y = (R + X·2^E) / 10^D
    private static (float R, double E2, double D10) Scale(ReadOnlySpan<byte> m, int s5) =>
        (BinaryPrimitives.ReadSingleBigEndian(m.Slice(s5 + 11, 4)),
         Math.Pow(2, SignedMagnitude((ulong)U16(m, s5 + 15), 16)),
         Math.Pow(10, SignedMagnitude((ulong)U16(m, s5 + 17), 16)));

    private static float[] Simple(ReadOnlySpan<byte> m, int s5, int s7, int n)
    {
        var (r, e2, d10) = Scale(m, s5);
        int bits = m[s5 + 19];
        var values = new float[n];
        var reader = new BitReader(m[(s7 + 5)..]);
        for (int i = 0; i < n; i++) values[i] = (float)((r + reader.Read(bits) * e2) / d10);
        return values;
    }

    /// <summary>Data representation template 5.3: groups of values, each with its own reference and width, of differences of order 1 or 2.</summary>
    private static float[]? Complex(ReadOnlySpan<byte> m, int s5, int s7, int n)
    {
        var (r, e2, d10) = Scale(m, s5);
        int refBits = m[s5 + 19];
        if (m[s5 + 21] != 1 || m[s5 + 22] != 0) return null;  // other group splitting, or missing values
        int groups = (int)U32(m, s5 + 31);
        int widthRef = m[s5 + 35], widthBits = m[s5 + 36];
        int lengthRef = (int)U32(m, s5 + 37), lengthIncrement = m[s5 + 41];
        int lastLength = (int)U32(m, s5 + 42), lengthBits = m[s5 + 46];
        int order = m[s5 + 47], extra = m[s5 + 48];
        if (order is not (1 or 2) || extra is < 1 or > 4) return null;

        var data = m[(s7 + 5)..];
        int q = 0;
        Span<long> first = stackalloc long[2];
        for (int i = 0; i < order; i++, q += extra) first[i] = SignedMagnitude(ReadUnsigned(data.Slice(q, extra)), extra * 8);
        long minimum = SignedMagnitude(ReadUnsigned(data.Slice(q, extra)), extra * 8);
        q += extra;

        var reader = new BitReader(data[q..]);
        var refs = new long[groups];
        var widths = new int[groups];
        var lengths = new int[groups];
        for (int g = 0; g < groups; g++) refs[g] = reader.Read(refBits);
        reader.Align();
        for (int g = 0; g < groups; g++) widths[g] = widthRef + (int)reader.Read(widthBits);
        reader.Align();
        long total = 0;
        for (int g = 0; g < groups; g++) { lengths[g] = lengthRef + lengthIncrement * (int)reader.Read(lengthBits); }
        reader.Align();
        if (groups > 0) lengths[^1] = lastLength;
        foreach (int l in lengths) total += l;
        if (total != n) throw new FormatException("The GRIB groups don't add up to the grid.");

        var x = new long[n];
        int k = 0;
        for (int g = 0; g < groups; g++)
            for (int i = 0; i < lengths[g]; i++)
                x[k++] = refs[g] + (widths[g] == 0 ? 0 : reader.Read(widths[g]));

        // Undo the differencing: the first `order` values are given; the rest are differences, less their minimum.
        for (int i = 0; i < order && i < n; i++) x[i] = first[i];
        for (int i = order; i < n; i++) x[i] += minimum;
        if (order == 2) for (int i = 2; i < n; i++) x[i] += 2 * x[i - 1] - x[i - 2];
        else for (int i = 1; i < n; i++) x[i] += x[i - 1];

        var values = new float[n];
        for (int i = 0; i < n; i++) values[i] = (float)((r + x[i] * e2) / d10);
        return values;
    }

    private static int U16(ReadOnlySpan<byte> m, int at) => BinaryPrimitives.ReadUInt16BigEndian(m.Slice(at, 2));
    private static uint U32(ReadOnlySpan<byte> m, int at) => BinaryPrimitives.ReadUInt32BigEndian(m.Slice(at, 4));
    private static ulong ReadUnsigned(ReadOnlySpan<byte> b) { ulong v = 0; foreach (byte x in b) v = (v << 8) | x; return v; }

    /// <summary>GRIB's signed numbers: the top bit is the sign, the rest the magnitude.</summary>
    private static long SignedMagnitude(ulong v, int bits)
    {
        ulong sign = 1UL << (bits - 1);
        return (v & sign) != 0 ? -(long)(v & (sign - 1)) : (long)v;
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private long _bit;

        public long Read(int bits)
        {
            long v = 0;
            for (int i = 0; i < bits; i++, _bit++)
            {
                int b = _data[(int)(_bit >> 3)];
                v = (v << 1) | (long)((b >> (7 - (int)(_bit & 7))) & 1);
            }
            return v;
        }

        public void Align() => _bit = (_bit + 7) & ~7L;
    }
}
