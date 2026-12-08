using OpenGoTo.Core.Astronomy;

namespace OpenGoTo.Tests;

public class SkyFramesTests
{
    private static EquatorialCoordinates Eq(double raDeg, double decDeg) => new(raDeg / 15, decDeg);

    [Fact]
    public void Galactic_PoleAndCentreLandWhereTheyShould()
    {
        // The north galactic pole.
        Assert.Equal(90, SkyFrames.ToGalactic(Eq(192.85948, 27.12825)).B, 4);
        // The galactic centre's defined direction is l = 0, b = 0.
        var (l, b) = SkyFrames.ToGalactic(Eq(266.40500, -28.93617));
        Assert.Equal(0, AstroMath.Normalize180(l), 3);
        Assert.Equal(0, b, 3);
        // Sgr A*, the black hole at the centre: l = 359.944°, b = -0.046°.
        (l, b) = SkyFrames.ToGalactic(Eq(266.41684, -29.00781));
        Assert.Equal(359.944, l, 2);
        Assert.Equal(-0.046, b, 2);
        // The north celestial pole is at l = 122.932°, b = 27.128°.
        (l, b) = SkyFrames.ToGalactic(Eq(0, 90));
        Assert.Equal(122.932, l, 2);
        Assert.Equal(27.128, b, 2);
    }

    [Fact]
    public void Supergalactic_PoleAndZeroPoint()
    {
        var pole = SkyFrames.GalacticToSupergalactic.Transform(SkyFrames.FromSpherical(47.37, 6.32));
        Assert.Equal(90, SkyFrames.ToSpherical(pole).LatDeg, 3);
        var zero = SkyFrames.ToSpherical(SkyFrames.GalacticToSupergalactic.Transform(SkyFrames.FromSpherical(137.37, 0)));
        Assert.Equal(0, AstroMath.Normalize180(zero.LonDeg), 3);
        Assert.Equal(0, zero.LatDeg, 3);
        // The Virgo cluster's centre (M 87) is near SGL 103°, SGB -2°.
        var (sgl, sgb) = SkyFrames.ToSupergalactic(Eq(187.70593, 12.39112));
        Assert.InRange(sgl, 101, 105);
        Assert.InRange(sgb, -4, 0);
    }

    [Fact]
    public void Ecliptic_EquinoxAndSolstice()
    {
        var (lambda, beta) = SkyFrames.ToEcliptic(Eq(0, 0));
        Assert.Equal(0, lambda, 9);
        Assert.Equal(0, beta, 9);
        // The June solstice point: RA 6h, Dec +23.44° is λ = 90°, β = 0.
        (lambda, beta) = SkyFrames.ToEcliptic(Eq(90, SkyFrames.ObliquityJ2000Deg));
        Assert.Equal(90, lambda, 6);
        Assert.Equal(0, beta, 6);
        // The north ecliptic pole is at RA 18h, Dec +66.56°.
        Assert.Equal(90, SkyFrames.ToEcliptic(Eq(270, 90 - SkyFrames.ObliquityJ2000Deg)).Beta, 6);
    }

    [Fact]
    public void Rotations_AreOrthonormalAndTheirTransposeUndoesThem()
    {
        var v = SkyFrames.FromSpherical(33, -12);
        foreach (var m in new[] { SkyFrames.EquatorialToEcliptic, SkyFrames.EquatorialToGalactic, SkyFrames.GalacticToSupergalactic, SkyFrames.EquatorialToSupergalactic })
        {
            Assert.Equal(1, m.Transform(v).Length, 8);
            var back = SkyFrames.Inverse(m).Transform(m.Transform(v));
            Assert.Equal(0, (back - v).Length, 8);
            // Rows of unit length, square to each other, and right-handed.
            Assert.Equal(1, m.R0.Length, 8);
            Assert.Equal(0, m.R0.Dot(m.R1), 8);
            Assert.Equal(0, (m.R0.Cross(m.R1) - m.R2).Length, 7);
        }
    }
}
