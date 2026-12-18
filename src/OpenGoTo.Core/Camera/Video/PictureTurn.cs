using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera.Video;

/// <summary>
/// How the camera's picture is turned for the eye: in 90° steps clockwise, and mirrored left to right (a
/// diagonal mirrors the view). For a camera that sits awkwardly in the focuser, as its cable lies.
/// </summary>
/// <param name="Degrees">0, 90, 180 or 270, clockwise.</param>
/// <param name="Mirror">Whether it is flipped left to right, before turning.</param>
/// <param name="Flip">Whether it is flipped top to bottom, before turning.</param>
public readonly record struct PictureTurn(int Degrees, bool Mirror, bool Flip = false)
{
    /// <summary>Whether the picture is left as the camera sends it.</summary>
    public bool IsNone => Degrees == 0 && !Mirror && !Flip;

    /// <summary>The nearest of 0, 90, 180 and 270.</summary>
    public static int Normalize(int degrees) => ((int)Math.Round(degrees / 90.0) * 90 % 360 + 360) % 360;

    /// <summary>The picture turned (a new one; the same one when there is nothing to do).</summary>
    public BytePicture Apply(BytePicture p)
    {
        if (IsNone) return p;
        int w = p.W, h = p.H, ch = p.Channels;
        bool sideways = Degrees is 90 or 270;
        int ow = sideways ? h : w, oh = sideways ? w : h;
        var src = p.Pixels;
        var dst = new byte[ow * oh * ch];
        for (int oy = 0; oy < oh; oy++)
            for (int ox = 0; ox < ow; ox++)
            {
                // Where this picture pixel comes from in the camera's frame.
                var (x, y) = Degrees switch
                {
                    90 => (oy, h - 1 - ox),
                    180 => (w - 1 - ox, h - 1 - oy),
                    270 => (w - 1 - oy, ox),
                    _ => (ox, oy),
                };
                if (Mirror) x = w - 1 - x;
                if (Flip) y = h - 1 - y;
                int s = (y * w + x) * ch, d = (oy * ow + ox) * ch;
                for (int c = 0; c < ch; c++) dst[d + c] = src[s + c];
            }
        return new BytePicture(dst, ow, oh, ch);
    }
}
