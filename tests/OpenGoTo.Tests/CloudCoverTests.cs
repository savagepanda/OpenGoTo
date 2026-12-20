using System.Buffers.Binary;
using OpenGoTo.Core.Weather;

namespace OpenGoTo.Tests;

public class CloudCoverTests
{
    private static readonly DateTime Run = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Grib2_ReadsComplexPackingWithSecondOrderDifferences()
    {
        var x = new long[] { 3, -2, 7, 7, 8, 120, 0, 0, 0, 0, 0, 55, 54, 53, 1000, 999, 4, 4, 4, 4, 4, 9, 2, 6 };
        var field = Assert.Single(Grib2.Read(Message(x, 4, 6, complexOrder: 2)));
        Assert.Equal((4, 6, 3, 6, 1), (field.Ni, field.Nj, field.ForecastHours, field.Category, field.Number));
        Assert.Equal(Run, field.ReferenceUtc);
        Assert.Equal(90, field.Lat1Deg, 6);
        Assert.Equal(-90, field.Lat2Deg, 6);
        Assert.Equal(x.Select(v => (1.5 + v) / 10), field.Values.Select(v => (double)v), new Near(1e-5));
    }

    [Fact]
    public void Grib2_ReadsFirstOrderDifferencesAndSimplePacking()
    {
        var x = new long[] { 10, 12, 11, 40, 0, 5 };
        Assert.Equal(x.Select(v => (1.5 + v) / 10), Assert.Single(Grib2.Read(Message(x, 3, 2, complexOrder: 1))).Values.Select(v => (double)v), new Near(1e-5));
        Assert.Equal(x.Select(v => (1.5 + v) / 10), Assert.Single(Grib2.Read(Message(x, 3, 2, complexOrder: 0))).Values.Select(v => (double)v), new Near(1e-5));
    }

    [Fact]
    public void Grib2_ReadsEveryMessage()
    {
        var file = Message([1, 2, 3, 4], 2, 2, 2).Concat(Message([5, 6, 7, 8], 2, 2, 0)).ToArray();
        Assert.Equal(2, Grib2.Read(file).Count);
        Assert.Throws<FormatException>(() => Grib2.Read("<html>Request for Future Data</html>"u8));
    }

    [Fact]
    public void GfsClouds_PastTimesComeFromTheRunJustBefore()
    {
        var now = new DateTime(2026, 12, 20, 23, 30, 0, DateTimeKind.Utc);
        // 21:00: from the 18 UTC run, 3 hours on; then older runs, in case it is late.
        Assert.Equal([(Run.AddHours(6), 3), (Run, 9), (Run.AddHours(-6), 15)], GfsClouds.Runs(now.AddMinutes(-150), now).Take(3).ToList());
        // 00:00: the 18 UTC run, 6 hours on.
        Assert.Equal((Run.AddHours(6), 6), GfsClouds.Runs(new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc), now).First());
        // Tomorrow 09:00: the latest run that should be out (18 UTC; 00 UTC isn't yet).
        Assert.Equal((Run.AddHours(6), 15), GfsClouds.Runs(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc), now).First());
    }

    [Fact]
    public void GfsClouds_StepsAndUrl()
    {
        var t = new DateTime(2026, 12, 20, 22, 10, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 20, 21, 0, 0, DateTimeKind.Utc), GfsClouds.Step(t));
        Assert.Equal(new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc), GfsClouds.Step(t, up: true));
        string url = GfsClouds.Url(Run, 9).ToString();
        Assert.Contains("dir=%2Fgfs.20261220%2F12%2Fatmos", url);
        Assert.Contains("file=gfs.t12z.pgrb2full.0p50.f009", url);
        Assert.Contains("var_TCDC=on", url);
    }

    private sealed class Near(double tolerance) : IEqualityComparer<double>
    {
        public bool Equals(double a, double b) => Math.Abs(a - b) <= tolerance;
        public int GetHashCode(double v) => 0;
    }

    // --- a GRIB2 message: grid 3.0 (north to south), product 4.0 (cloud cover, 3 hours on), Y = (1.5 + X) / 10 ---

    private static byte[] Message(long[] x, int ni, int nj, int complexOrder)
    {
        var s1 = new byte[21]; s1[4] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(s1.AsSpan(12), (ushort)Run.Year);
        s1[14] = (byte)Run.Month; s1[15] = (byte)Run.Day; s1[16] = (byte)Run.Hour;
        var s3 = new byte[72]; s3[4] = 3;
        BinaryPrimitives.WriteUInt32BigEndian(s3.AsSpan(6), (uint)x.Length);
        BinaryPrimitives.WriteUInt32BigEndian(s3.AsSpan(30), (uint)ni);
        BinaryPrimitives.WriteUInt32BigEndian(s3.AsSpan(34), (uint)nj);
        BinaryPrimitives.WriteUInt32BigEndian(s3.AsSpan(46), 90_000_000);
        BinaryPrimitives.WriteUInt32BigEndian(s3.AsSpan(55), 0x8000_0000u | 90_000_000);
        var s4 = new byte[34]; s4[4] = 4; s4[9] = 6; s4[10] = 1; s4[17] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(s4.AsSpan(18), 3);
        var s6 = new byte[] { 0, 0, 0, 6, 6, 255 };
        byte[] s5, data;
        if (complexOrder == 0)
        {
            s5 = new byte[21];
            Common(s5, 0, x.Length, 8);
            var w = new BitWriter();
            foreach (long v in x) w.Write(v, 8);
            data = w.ToArray();
        }
        else (s5, data) = Complex(x, complexOrder);
        var s7 = new byte[5 + data.Length]; s7[4] = 7; data.CopyTo(s7, 5);
        var sections = new[] { s1, s3, s4, s5, s6, s7 };
        foreach (var s in sections) BinaryPrimitives.WriteUInt32BigEndian(s, (uint)s.Length);
        var all = new List<byte>();
        all.AddRange("GRIB"u8.ToArray()); all.AddRange(new byte[] { 0, 0, 0, 2 }); all.AddRange(new byte[8]);
        foreach (var s in sections) all.AddRange(s);
        all.AddRange("7777"u8.ToArray());
        var bytes = all.ToArray();
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8), (ulong)bytes.Length);
        return bytes;
    }

    private static void Common(byte[] s5, int template, int n, int bits)
    {
        s5[4] = 5;
        BinaryPrimitives.WriteUInt32BigEndian(s5.AsSpan(5), (uint)n);
        BinaryPrimitives.WriteUInt16BigEndian(s5.AsSpan(9), (ushort)template);
        BinaryPrimitives.WriteSingleBigEndian(s5.AsSpan(11), 1.5f);
        BinaryPrimitives.WriteUInt16BigEndian(s5.AsSpan(17), 1);   // D = 1
        s5[19] = (byte)bits;
    }

    /// <summary>Template 5.3: differences, less their minimum, in groups of up to 5 with their own reference and width.</summary>
    private static (byte[] S5, byte[] Data) Complex(long[] x, int order)
    {
        int n = x.Length;
        var d = new long[n];
        for (int i = order; i < n; i++) d[i] = order == 2 ? x[i] - 2 * x[i - 1] + x[i - 2] : x[i] - x[i - 1];
        long min = d.Skip(order).Min();
        var v = d.Select((e, i) => i < order ? 0 : e - min).ToArray();
        var groups = v.Chunk(5).ToArray();
        var refs = groups.Select(g => g.Min()).ToArray();
        var widths = groups.Select((g, i) => g.Max() - refs[i] is var span and > 0 ? (int)Math.Ceiling(Math.Log2(span + 1)) : 0).ToArray();
        var s5 = new byte[49];
        Common(s5, 3, n, 12);
        s5[21] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(s5.AsSpan(31), (uint)groups.Length);
        s5[36] = 4;                                                         // width bits (width reference 0)
        BinaryPrimitives.WriteUInt32BigEndian(s5.AsSpan(37), 1);            // length reference 1, increment 1
        s5[41] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(s5.AsSpan(42), (uint)groups[^1].Length);
        s5[46] = 3;                                                         // length bits
        s5[47] = (byte)order; s5[48] = 2;

        var w = new BitWriter();
        void Signed(long value) => w.Write(value < 0 ? 0x8000 | -value : value, 16);
        for (int i = 0; i < order; i++) Signed(x[i]);
        Signed(min);
        foreach (long r in refs) w.Write(r, 12);
        w.Align();
        foreach (int wd in widths) w.Write(wd, 4);
        w.Align();
        foreach (var g in groups) w.Write(g.Length - 1, 3);
        w.Align();
        for (int g = 0; g < groups.Length; g++)
            foreach (long e in groups[g]) if (widths[g] > 0) w.Write(e - refs[g], widths[g]);
        return (s5, w.ToArray());
    }

    private sealed class BitWriter
    {
        private readonly List<bool> _bits = [];
        public void Write(long value, int bits) { for (int i = bits - 1; i >= 0; i--) _bits.Add(((value >> i) & 1) != 0); }
        public void Align() { while (_bits.Count % 8 != 0) _bits.Add(false); }
        public byte[] ToArray()
        {
            Align();
            var bytes = new byte[_bits.Count / 8];
            for (int i = 0; i < _bits.Count; i++) if (_bits[i]) bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            return bytes;
        }
    }
}
