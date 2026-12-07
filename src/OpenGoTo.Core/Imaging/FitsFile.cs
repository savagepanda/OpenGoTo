using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenGoTo.Core.Imaging;

/// <summary>
/// FITS, the astronomers' image format (what Siril and every other astronomy program read): 32-bit float
/// pixels, one plane or three (NAXIS3 = 3 for colour), with a header of 80-character cards, all in
/// 2880-byte blocks.
/// </summary>
public static class FitsFile
{
    private const int Block = 2880;

    /// <summary>Header values: a string, a bool, or a number (written as FITS writes each).</summary>
    public static byte[] Write(RgbImage img, IEnumerable<(string Key, object Value, string Comment)>? cards = null)
    {
        var header = new List<string>
        {
            Card("SIMPLE", true, "a standard FITS file"),
            Card("BITPIX", -32, "32-bit floating point"),
            Card("NAXIS", img.Channels == 3 ? 3 : 2, ""),
            Card("NAXIS1", img.W, "width"),
            Card("NAXIS2", img.H, "height"),
        };
        if (img.Channels == 3) header.Add(Card("NAXIS3", 3, "R, G, B"));
        header.Add(Card("BZERO", 0.0, ""));
        header.Add(Card("BSCALE", 1.0, ""));
        header.Add(Card("ROWORDER", "TOP-DOWN", "the first row is the top of the picture"));
        foreach (var (key, value, comment) in cards ?? []) header.Add(Card(key, value, comment));
        header.Add("END".PadRight(80));

        var ms = new MemoryStream();
        var text = Encoding.ASCII.GetBytes(string.Concat(header));
        ms.Write(text);
        Pad(ms, (byte)' ');

        // FITS stores the bottom row first by convention; ROWORDER says ours is top-down, which Siril honours,
        // but write bottom-up anyway so programs that ignore ROWORDER still show it the right way up.
        var buf = new byte[4];
        foreach (var plane in img.Planes)
            for (int y = img.H - 1; y >= 0; y--)
                for (int x = 0; x < img.W; x++)
                {
                    BinaryPrimitives.WriteSingleBigEndian(buf, plane[y * img.W + x]);
                    ms.Write(buf);
                }
        Pad(ms, 0);
        return ms.ToArray();
    }

    /// <summary>Reads a float FITS file this class wrote (one plane or three), and its header values as text.</summary>
    public static (RgbImage Image, Dictionary<string, string> Header) Read(byte[] bytes)
    {
        var header = new Dictionary<string, string>();
        int pos = 0;
        while (true)
        {
            if (pos + 80 > bytes.Length) throw new InvalidDataException("The FITS header has no END.");
            string card = Encoding.ASCII.GetString(bytes, pos, 80);
            pos += 80;
            string key = card[..8].Trim();
            if (key == "END") break;
            if (card.Length > 9 && card[8] == '=')
            {
                string value = card[10..];
                int slash = value.StartsWith('\'') ? value.IndexOf('/', value.IndexOf('\'', 1) + 1) : value.IndexOf('/');
                if (slash >= 0) value = value[..slash];
                header[key] = value.Trim().Trim('\'').Trim();
            }
        }
        pos = (pos + Block - 1) / Block * Block;
        if (header.GetValueOrDefault("BITPIX") != "-32") throw new InvalidDataException("Only 32-bit float FITS files can be read.");
        int w = int.Parse(header["NAXIS1"], CultureInfo.InvariantCulture), h = int.Parse(header["NAXIS2"], CultureInfo.InvariantCulture);
        int channels = header.GetValueOrDefault("NAXIS") == "3" ? int.Parse(header["NAXIS3"], CultureInfo.InvariantCulture) : 1;
        if (pos + (long)w * h * channels * 4 > bytes.Length) throw new InvalidDataException("The FITS file is cut short.");
        var img = new RgbImage(w, h, channels);
        foreach (var plane in img.Planes)
            for (int y = h - 1; y >= 0; y--)
                for (int x = 0; x < w; x++, pos += 4)
                    plane[y * w + x] = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(pos, 4));
        return (img, header);
    }

    private static void Pad(MemoryStream ms, byte fill)
    {
        while (ms.Length % Block != 0) ms.WriteByte(fill);
    }

    public static string Card(string key, object value, string comment)
    {
        string v = value switch
        {
            bool b => (b ? "T" : "F").PadLeft(20),
            int i => i.ToString(CultureInfo.InvariantCulture).PadLeft(20),
            long l => l.ToString(CultureInfo.InvariantCulture).PadLeft(20),
            double d => d.ToString("0.0#########E+00", CultureInfo.InvariantCulture).PadLeft(20),
            float f => ((double)f).ToString("0.0######E+00", CultureInfo.InvariantCulture).PadLeft(20),
            DateTime t => $"'{t.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fff}'".PadRight(20),
            _ => $"'{Clean(value.ToString() ?? "").Replace("'", "''")}'".PadRight(20),
        };
        string card = $"{key.ToUpperInvariant(),-8}= {v}";
        if (comment.Length > 0) card += " / " + Clean(comment);
        return card.Length > 80 ? card[..80] : card.PadRight(80);
    }

    /// <summary>FITS headers are plain printable ASCII.</summary>
    private static string Clean(string s) => new(s.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray());
}
