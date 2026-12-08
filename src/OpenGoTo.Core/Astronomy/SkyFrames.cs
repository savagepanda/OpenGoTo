using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Core.Astronomy;

/// <summary>
/// The frames the zoomed-out views use, as rotations of J2000 equatorial unit vectors (x towards RA 0h,
/// z towards the north celestial pole):
/// <list type="bullet">
/// <item>ecliptic: the plane of the Earth's orbit, for the solar system;</item>
/// <item>galactic: the plane of the Milky Way, x towards its centre (IAU 1958, as given for J2000);</item>
/// <item>supergalactic: the plane of the nearby galaxies (de Vaucouleurs), for the galaxies around ours.</item>
/// </list>
/// Each is a fixed rotation; its transpose takes vectors back.
/// </summary>
public static class SkyFrames
{
    /// <summary>The obliquity of the ecliptic at J2000 (degrees).</summary>
    public const double ObliquityJ2000Deg = 23.4392911;

    /// <summary>J2000 equatorial → J2000 ecliptic.</summary>
    public static readonly Mat3 EquatorialToEcliptic = new(
        new Vec3(1, 0, 0),
        new Vec3(0, CosD(ObliquityJ2000Deg), SinD(ObliquityJ2000Deg)),
        new Vec3(0, -SinD(ObliquityJ2000Deg), CosD(ObliquityJ2000Deg)));

    /// <summary>J2000 equatorial → galactic (Hipparcos introduction, vol. 1, §1.5.3).</summary>
    public static readonly Mat3 EquatorialToGalactic = new(
        new Vec3(-0.0548755604, -0.8734370902, -0.4838350155),
        new Vec3(0.4941094279, -0.4448296300, 0.7469822445),
        new Vec3(-0.8676661490, -0.1980763734, 0.4559837762));

    /// <summary>Galactic → supergalactic (Lahav et al. 2000): pole at l = 47.37°, b = 6.32°; zero at l = 137.37°, b = 0°.</summary>
    public static readonly Mat3 GalacticToSupergalactic = new(
        new Vec3(-0.7357425748, 0.6772612964, 0),
        new Vec3(-0.0745537783, -0.0809914713, 0.9939225904),
        new Vec3(0.6731453021, 0.7312711658, 0.1100812622));

    /// <summary>J2000 equatorial → supergalactic.</summary>
    public static readonly Mat3 EquatorialToSupergalactic = GalacticToSupergalactic * EquatorialToGalactic;

    /// <summary>The rotation that undoes <paramref name="m"/> (its transpose).</summary>
    public static Mat3 Inverse(Mat3 m) => new(
        new Vec3(m.R0.X, m.R1.X, m.R2.X),
        new Vec3(m.R0.Y, m.R1.Y, m.R2.Y),
        new Vec3(m.R0.Z, m.R1.Z, m.R2.Z));

    /// <summary>A unit vector from a longitude and latitude in any of these frames (degrees).</summary>
    public static Vec3 FromSpherical(double lonDeg, double latDeg) =>
        new(CosD(latDeg) * CosD(lonDeg), CosD(latDeg) * SinD(lonDeg), SinD(latDeg));

    /// <summary>Longitude (0-360°) and latitude of a vector in any of these frames.</summary>
    public static (double LonDeg, double LatDeg) ToSpherical(Vec3 v)
    {
        v = v.Normalized();
        return (Normalize360(Atan2D(v.Y, v.X)), AsinD(v.Z));
    }

    /// <summary>Galactic longitude and latitude of a J2000 position.</summary>
    public static (double L, double B) ToGalactic(EquatorialCoordinates j2000) =>
        ToSpherical(EquatorialToGalactic.Transform(SkyVectors.FromEquatorial(j2000)));

    /// <summary>Supergalactic longitude and latitude of a J2000 position.</summary>
    public static (double Sgl, double Sgb) ToSupergalactic(EquatorialCoordinates j2000) =>
        ToSpherical(EquatorialToSupergalactic.Transform(SkyVectors.FromEquatorial(j2000)));

    /// <summary>Ecliptic longitude and latitude (J2000) of a J2000 position.</summary>
    public static (double Lambda, double Beta) ToEcliptic(EquatorialCoordinates j2000) =>
        ToSpherical(EquatorialToEcliptic.Transform(SkyVectors.FromEquatorial(j2000)));
}
