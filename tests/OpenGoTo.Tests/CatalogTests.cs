using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Tests;

public class CatalogTests
{
    private static readonly ObjectCatalog Catalog = ObjectCatalog.LoadEmbedded();

    [Fact]
    public void ContainsAllMessierObjects()
    {
        for (int i = 1; i <= 110; i++)
            Assert.NotNull(Catalog.Find($"M {i}"));
    }

    [Theory]
    [InlineData("m31", "M 31")]
    [InlineData("M031", "M 31")]
    [InlineData("ngc 224", "M 31")]
    [InlineData("Andromeda Galaxy", "M 31")]
    [InlineData("sirius", "HR 2491")]
    [InlineData("Polaris", "HR 424")]
    [InlineData("jupiter", "Jupiter")]
    [InlineData("NGC 7000", "NGC 7000")]
    [InlineData("C 20", "NGC 7000")]
    [InlineData("c80", "NGC 5139")]
    [InlineData("C 14", "C 14")]
    [InlineData("Thuban", "HR 5291")]
    [InlineData("Alcor", "HR 5062")]
    [InlineData("zeta UMa", "HR 5054")]
    [InlineData("Mizar B", "HR 5055")]
    [InlineData("80 UMa", "HR 5062")]
    [InlineData("Abell 39", "Abell 39")]
    [InlineData("PN A66 39", "Abell 39")]
    [InlineData("Medusa Nebula", "Abell 21")]
    [InlineData("Sh2-274", "Abell 21")]
    [InlineData("Abell 37", "IC 972")]
    [InlineData("Sh2-281", "M 42")]
    [InlineData("sh2 155", "C 9")]
    [InlineData("Sh2-1", "Sh2-1")]
    [InlineData("Barnard's Loop", "Sh2-276")]
    public void Find(string query, string expectedId)
    {
        Assert.Equal(expectedId, Catalog.Find(query)?.Id);
    }

    [Fact]
    public void ContainsAllCaldwellObjects()
    {
        for (int i = 1; i <= 109; i++)
            Assert.NotNull(Catalog.Find($"C {i}"));
    }

    [Fact]
    public void ContainsTheAbellPlanetaryNebulaeAndTheSharplessRegions()
    {
        // Abell's 86 less the five found not to be planetary nebulae.
        int[] notPn = [11, 17, 32, 76, 85];
        for (int i = 1; i <= 86; i++)
            Assert.Equal(!notPn.Contains(i), Catalog.Find($"Abell {i}") is { Kind: ObjectKind.PlanetaryNebula });
        for (int i = 1; i <= 313; i++)
            Assert.NotNull(Catalog.Find($"Sh2-{i}"));
        // A region that is an NGC object is that object, not a second entry.
        Assert.Null(Catalog.Objects.FirstOrDefault(o => o.Id == "Sh2-117"));
    }

    [Fact]
    public void ContainsTheNakedEyeStars()
    {
        var stars = Catalog.Objects.OfType<FixedObject>().Where(o => o.Kind == ObjectKind.Star && o.Id.StartsWith("HR ", StringComparison.Ordinal)).ToList();
        Assert.InRange(stars.Count, 8000, 9000);
        Assert.All(stars, s => Assert.True(s.Magnitude <= 6.5));
        // Every star has a constellation, also the ones the Bright Star Catalogue gives no name.
        Assert.All(stars, s => Assert.Equal(3, s.Constellation.Length));
        Assert.Equal("Lyr", ((FixedObject)Catalog.Find("HR 7003")!).Constellation);
    }

    [Fact]
    public void Search_ExactMatchFirst()
    {
        Assert.Equal("M 1", Catalog.Search("M1")[0].Id);
        Assert.Equal("M 13", Catalog.Search("m 13")[0].Id);
        Assert.Contains(Catalog.Search("orion"), o => o.Id == "M 42");
    }

    [Fact]
    public void SiriusCoordinates()
    {
        var sirius = (FixedObject)Catalog.Find("Sirius")!;
        Assert.Equal(6.7525, sirius.J2000.RaHours, 3);
        Assert.Equal(-16.716, sirius.J2000.DecDeg, 2);
        Assert.Equal(-1.46, sirius.Magnitude!.Value, 2);
    }

    [Fact]
    public void Planner_ReturnsOnlyObjectsAboveLimit_SortedByAltitude()
    {
        var site = new ObserverLocation(40, -75);
        var utc = new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc); // evening in the eastern US
        var list = TonightPlanner.GetVisible(Catalog, site, utc, new PlannerOptions { MinAltitudeDeg = 25, MagnitudeLimit = 9 });

        Assert.NotEmpty(list);
        Assert.All(list, v => Assert.True(v.Horizontal.AltDeg >= 25));
        Assert.All(list, v => Assert.True(v.Magnitude <= 9));
        for (int i = 1; i < list.Count; i++)
            Assert.True(list[i - 1].Horizontal.AltDeg >= list[i].Horizontal.AltDeg);

        // Polaris is circumpolar at latitude 40.
        var polaris = list.Single(v => v.Object.Name == "Polaris");
        Assert.Null(polaris.HoursUntilBelowLimit);
        // M 31 is high in the early evening in December.
        Assert.Contains(list, v => v.Object.Id == "M 31");
        // Of the catalogue's thousands of stars, only the bright ones.
        Assert.All(list, v => Assert.False(v.Object.Kind == ObjectKind.Star && v.Object.Id.StartsWith("HR ", StringComparison.Ordinal)
                                           && v.Magnitude > TonightPlanner.BrightStarLimit));
    }

    [Fact]
    public void Planner_MessierOnlyFilter()
    {
        var list = TonightPlanner.GetVisible(Catalog, new ObserverLocation(40, -75),
            new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc),
            new PlannerOptions { MinAltitudeDeg = 0, MagnitudeLimit = 20, MessierOnly = true });
        Assert.All(list, v => Assert.True(v.Object.IsMessier));
        Assert.InRange(list.Count, 20, 110);
    }

    [Fact]
    public void Constellations_AllEightyEightWithFigures()
    {
        var all = Constellations.All;
        // 88 constellations; Serpens is one constellation with two labels (Caput and Cauda).
        Assert.Equal(88, all.Count);
        Assert.Equal(2, all.Single(c => c.Abbreviation == "Ser").Labels.Count);
        Assert.All(all, c => Assert.NotEmpty(c.Lines));

        // Orion's figure runs through Betelgeuse (RA 5h55m, Dec +7.4).
        var orion = all.Single(c => c.Abbreviation == "Ori");
        Assert.Equal("Orion", orion.Name);
        Assert.Contains(orion.Lines.SelectMany(l => l),
            p => Math.Abs(p.RaHours - 5.919) < 0.01 && Math.Abs(p.DecDeg - 7.407) < 0.05);
        Assert.All(all.SelectMany(c => c.Lines).SelectMany(l => l), p =>
        {
            Assert.InRange(p.RaHours, 0, 24);
            Assert.InRange(p.DecDeg, -90, 90);
        });
    }

    [Theory]
    [InlineData("Sirius", 8.5, 8.7)]
    [InlineData("Vega", 24.5, 25.5)]
    [InlineData("Polaris", 400, 460)]
    public void Stars_HaveTheirHipparcosDistance(string name, double minLy, double maxLy)
    {
        var star = Assert.IsType<FixedObject>(Catalog.Find(name));
        Assert.InRange(star.DistanceLy!.Value, minLy, maxLy);
    }

    [Theory]
    [InlineData("M 31", 2.4e6, 2.6e6)]          // Andromeda
    [InlineData("M 13", 22_000, 26_000)]        // Hercules globular (Harris 2010)
    [InlineData("Hyades", 145, 160)]
    [InlineData("Large Magellanic Cloud", 155_000, 168_000)]
    public void DeepSky_HasDistances(string name, double minLy, double maxLy)
    {
        var o = Assert.IsType<FixedObject>(Catalog.Find(name));
        Assert.InRange(o.DistanceLy!.Value, minLy, maxLy);
    }

    [Fact]
    public void EveryMessierObject_HasADistance()
    {
        for (int i = 1; i <= 110; i++)
            Assert.True(((FixedObject)Catalog.Find($"M {i}")!).DistanceLy > 0, $"M {i}");
    }

    [Fact]
    public void Stars_HaveColours_AndMostHaveDistances()
    {
        var stars = Catalog.Objects.OfType<FixedObject>().Where(o => o.Kind == ObjectKind.Star).ToList();
        Assert.True(stars.Count(s => s.DistanceLy is not null) > stars.Count * 0.85);
        Assert.InRange(((FixedObject)Catalog.Find("Betelgeuse")!).ColorIndex!.Value, 1.7, 1.9); // red
        Assert.InRange(((FixedObject)Catalog.Find("Rigel")!).ColorIndex!.Value, -0.1, 0.0);     // blue-white
        // Too far for Hipparcos to measure well: no distance rather than a wrong one.
        Assert.Contains(stars, s => s.DistanceLy is null);
    }

    [Fact]
    public void Load_ReadsDistanceAndColour_AndEmptyIsNull()
    {
        var csv = "Id;Name;Kind;RaHours;DecDeg;Mag;Const;Aliases;SizeArcmin;DistLy;BV\n" +
                  "HR 1;One;Star;1;2;5.0;And;;;120;0.45\n" +
                  "HR 2;Two;Star;1;2;5.0;And;;;;\n" +
                  "M 1;Old;Nebula;1;2;8.4;Tau;;6\n"; // a row from before the new columns
        var catalog = ObjectCatalog.Load(new StringReader(csv));
        var one = (FixedObject)catalog.Find("One")!;
        Assert.Equal((120.0, 0.45), (one.DistanceLy, one.ColorIndex));
        var two = (FixedObject)catalog.Find("Two")!;
        Assert.Equal((null, null), (two.DistanceLy, two.ColorIndex));
        Assert.Null(((FixedObject)catalog.Find("M 1")!).DistanceLy);
    }

    [Fact]
    public void Load_ReadsGalaxyShapes()
    {
        var m31 = (FixedObject)ObjectCatalog.LoadEmbedded().Find("M 31")!;
        Assert.Equal((177.83, 69.66, 35.0), (m31.SizeArcmin, m31.MinorArcmin, m31.PositionAngleDeg));
        var csv = "Id;Name;Kind;RaHours;DecDeg;Mag;Const;Aliases;SizeArcmin;DistLy;BV;MinorArcmin;PosAngle\n" +
                  "G 1;Edge;Galaxy;1;2;9.0;And;;10;;;2;0\n" +
                  "G 2;Old;Galaxy;1;2;9.0;And;;10\n"; // no shape: the columns left off
        var catalog = ObjectCatalog.Load(new StringReader(csv));
        var edge = (FixedObject)catalog.Find("Edge")!;
        Assert.Equal((2.0, 0.0), (edge.MinorArcmin, edge.PositionAngleDeg));
        var old = (FixedObject)catalog.Find("Old")!;
        Assert.Equal((null, null), (old.MinorArcmin, old.PositionAngleDeg));
    }
}
