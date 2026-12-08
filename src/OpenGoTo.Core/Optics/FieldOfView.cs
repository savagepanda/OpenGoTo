using OpenGoTo.Core.Astronomy;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Core.Optics;

/// <summary>
/// What the telescope's field takes in: how wide it is at a distance, and whether a direction on the
/// sky lies inside it. An eyepiece's field is a circle; a camera's is a rectangle, turned so that
/// <c>up</c> is its top.
/// </summary>
public static class FieldOfView
{
    /// <summary>How wide a field of <paramref name="fieldDeg"/> is at <paramref name="distance"/> (in the distance's units).</summary>
    public static double WidthAt(double distance, double fieldDeg) => 2 * distance * TanD(fieldDeg / 2);

    /// <summary>Whether <paramref name="direction"/> is inside a circular field of <paramref name="fieldDeg"/> centred on <paramref name="centre"/>.</summary>
    public static bool InCircle(Vec3 centre, Vec3 direction, double fieldDeg) =>
        AcosD(centre.Normalized().Dot(direction.Normalized())) <= fieldDeg / 2;

    /// <summary>
    /// Whether <paramref name="direction"/> is inside a <paramref name="widthDeg"/> by <paramref name="heightDeg"/>
    /// rectangle centred on <paramref name="centre"/>, with its top towards <paramref name="up"/>.
    /// The rectangle is flat on the sky as a camera sees it (a gnomonic projection).
    /// </summary>
    public static bool InRectangle(Vec3 centre, Vec3 up, Vec3 direction, double widthDeg, double heightDeg)
    {
        var c = centre.Normalized();
        var n = (up - c * up.Dot(c)).Normalized(); // up, square to the centre
        var e = n.Cross(c);
        var d = direction.Normalized();
        double z = d.Dot(c);
        if (z <= 0) return false;
        return Math.Abs(d.Dot(e) / z) <= TanD(widthDeg / 2) && Math.Abs(d.Dot(n) / z) <= TanD(heightDeg / 2);
    }
}
