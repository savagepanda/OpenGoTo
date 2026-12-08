using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Optics;
using OpenGoTo.Core.Satellites;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

public class OpticsTests
{
    // An 8-inch f/10 SCT with a typical set of eyepieces.
    private static readonly TelescopeOptics C8 = new(203, 2032,
        [new(32, 52), new(25, 50), new(12, 60), new(6, 82, "Nagler")]);

    [Fact]
    public void ParseList_ReadsFocalLengthFieldAndName()
    {
        var list = Eyepiece.ParseList("25 mm 50° Plössl, 9 52\n6mm 82deg; junk, 200", out var problems);
        Assert.Equal([new Eyepiece(25, 50, "Plössl"), new Eyepiece(9, 52), new Eyepiece(6, 82)], list);
        Assert.Equal(["junk", "200"], problems);
        Assert.Equal(new Eyepiece(40, Eyepiece.DefaultApparentFieldDeg), Eyepiece.ParseList("40", out _).Single());
        Assert.Equal("25 mm 50° Plössl, 9 mm 52°", Eyepiece.FormatList(list.Take(2)));
    }

    [Fact]
    public void View_GivesMagnificationFieldAndExitPupil()
    {
        var v = C8.View(new Eyepiece(25, 50));
        Assert.Equal(81.28, v.Magnification, 0.01);
        Assert.Equal(50 / 81.28, v.TrueFieldDeg, 1e-3);
        Assert.Equal(2.5, v.ExitPupilMm, 0.01);
        Assert.Equal(350, C8.MaxUsefulMagnification);
    }

    [Fact]
    public void ForObject_FitsTheObjectAndSuitsItsKind()
    {
        // The Ring Nebula is small and bright: the 12 mm (169×, exit pupil 1.2 mm).
        Assert.Equal(12, EyepieceAdvisor.ForObject(C8, ObjectKind.PlanetaryNebula, 1.27).Best!.Eyepiece.FocalLengthMm);
        // Jupiter: as much power as is useful, the 6 mm (339×).
        Assert.Equal(6, EyepieceAdvisor.ForObject(C8, ObjectKind.Planet, 0.75).Best!.Eyepiece.FocalLengthMm);
        // A star: the lowest power, to centre it.
        Assert.Equal(32, EyepieceAdvisor.ForObject(C8, ObjectKind.Star, null).Best!.Eyepiece.FocalLengthMm);
        // A 40′ open cluster only fits the 32 mm's 49′ field.
        Assert.Equal(32, EyepieceAdvisor.ForObject(C8, ObjectKind.OpenCluster, 38).Best!.Eyepiece.FocalLengthMm);
        // M 31 is bigger than any field: the widest, and say so.
        var m31 = EyepieceAdvisor.ForObject(C8, ObjectKind.Galaxy, 177.8);
        Assert.Equal(32, m31.Best!.Eyepiece.FocalLengthMm);
        Assert.Contains("wider than this field", m31.Text);
    }

    [Fact]
    public void ForObject_WarnsAboutTheSunAndAsksForEyepieces()
    {
        var sun = EyepieceAdvisor.ForObject(C8, ObjectKind.Sun, 32);
        Assert.Null(sun.Best);
        Assert.Contains("solar filter", sun.Text);
        Assert.Equal(EyepieceAdvisor.NoEyepieces, EyepieceAdvisor.ForObject(C8 with { Eyepieces = [] }, ObjectKind.Galaxy, 3).Text);
    }

    [Fact]
    public void ForMover_FindsWideThenGoesAsHighAsTheFieldAllows()
    {
        // The ISS 420 km up, moving 0.9°/s: it needs about 0.5° of field, so the 25 mm (0.62°), not the 12 mm (0.35°).
        var iss = EyepieceAdvisor.ForMover(C8, 109, 420, 0.9, aircraft: false);
        Assert.Equal(25, iss.Best!.Eyepiece.FocalLengthMm);
        Assert.StartsWith("Find it with the 32 mm", iss.Text);
        Assert.Contains("54″ across", iss.Text);

        // An airliner 10 km away at 0.5°/s needs more than the widest field.
        var plane = EyepieceAdvisor.ForMover(C8, 35.8, 10, 0.5, aircraft: true);
        Assert.Equal(32, plane.Best!.Eyepiece.FocalLengthMm);
        Assert.StartsWith("Hard to keep in view", plane.Text);
    }

    [Fact]
    public void Sizes_ComeFromTheCatalogueAndTheSolarSystem()
    {
        var catalog = ObjectCatalog.LoadEmbedded();
        Assert.Equal(177.83, catalog.Find("M 31")!.GetSizeArcmin(DateTime.UtcNow)!.Value, 0.01);
        Assert.Null(catalog.Find("Vega")!.GetSizeArcmin(DateTime.UtcNow));
        var when = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc); // Jupiter near opposition
        Assert.InRange(catalog.Find("Moon")!.GetSizeArcmin(when)!.Value, 29, 34);
        Assert.InRange(catalog.Find("Jupiter")!.GetSizeArcmin(when)!.Value * 60, 44, 48);
    }

    [Fact]
    public void Sizes_OfSatellitesAndAircraft()
    {
        Assert.Equal(109, SatelliteMagnitudes.SizeFor(null, 25544, "ISS (ZARYA)"));
        Assert.Null(SatelliteMagnitudes.SizeFor(null, 1, "SOMESAT"));
        Assert.Equal(35.8, AircraftSizes.WingspanM("A320"));
        Assert.Equal(35.9, AircraftSizes.WingspanM("B38M"));
        Assert.Equal(64.8, AircraftSizes.WingspanM("b77w"));
        Assert.Equal(11.0, AircraftSizes.WingspanM("C172")); // not the C-17
        Assert.Null(AircraftSizes.WingspanM("ZZZZ"));
        Assert.Null(AircraftSizes.WingspanM(null));
    }

    [Fact]
    public void FieldOfView_WidthAtADistance()
    {
        // A 1° field at M31's distance (2.5 million light-years) is about 43,600 light-years across.
        Assert.InRange(FieldOfView.WidthAt(2.5e6, 1), 43_500, 43_700);
        Assert.Equal(0, FieldOfView.WidthAt(0, 1));
    }

    [Fact]
    public void FieldOfView_CircleHoldsWhatIsWithinHalfItsWidth()
    {
        var centre = SkyVectors.FromHorizontal(new HorizontalCoordinates(45, 120));
        Assert.True(FieldOfView.InCircle(centre, SkyVectors.FromHorizontal(new HorizontalCoordinates(45.49, 120)), 1));
        Assert.False(FieldOfView.InCircle(centre, SkyVectors.FromHorizontal(new HorizontalCoordinates(45.51, 120)), 1));
        Assert.False(FieldOfView.InCircle(centre, centre * -1, 1));
    }

    [Fact]
    public void FieldOfView_RectangleHoldsItsCornersButNotPastItsEdges()
    {
        // A 1° × 0.5° camera frame pointing at the horizon due north (Y), its top towards the zenith (Z).
        var centre = new Vec3(0, 1, 0);
        var up = new Vec3(0, 0, 1);
        Vec3 At(double xDeg, double yDeg) => new(AstroMath.TanD(xDeg), 1, AstroMath.TanD(yDeg));
        foreach (var (x, y) in new[] { (0.49, 0.24), (-0.49, 0.24), (0.49, -0.24), (-0.49, -0.24), (0.0, 0.0) })
            Assert.True(FieldOfView.InRectangle(centre, up, At(x, y), 1, 0.5), $"{x}, {y}");
        foreach (var (x, y) in new[] { (0.51, 0.0), (-0.51, 0.0), (0.0, 0.26), (0.0, -0.26) })
            Assert.False(FieldOfView.InRectangle(centre, up, At(x, y), 1, 0.5), $"{x}, {y}");
        // Turned a quarter turn (its top towards the west), the wide side is now up and down.
        Assert.True(FieldOfView.InRectangle(centre, new Vec3(-1, 0, 0), At(0, 0.45), 1, 0.5));
        Assert.False(FieldOfView.InRectangle(centre, new Vec3(-1, 0, 0), At(0.45, 0), 1, 0.5));
        Assert.False(FieldOfView.InRectangle(centre, up, centre * -1, 1, 0.5));
    }

    [Fact]
    public async Task Session_FieldIsTheEyepieceInUseElseTheSuggestedOne()
    {
        using var context = new SessionContext();
        var settings = new AppSettings
        {
            ReadOnly = true, FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
            WeatherEnabled = false, SatellitesEnabled = false, LocationConfirmed = true,
            ApertureMm = 203, TelescopeFocalLengthMm = 2032,
            Eyepieces = [new(32, 52), new(25, 50, "Plössl"), new(12, 60), new(6, 82, "Nagler")],
        };
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() =>
            {
                // Nothing selected and nothing chosen: the widest field.
                session.SelectedObject = null;
                Assert.Equal("", session.EyepieceInUse);
                Assert.Equal(32, session.FieldEyepiece!.Eyepiece.FocalLengthMm);

                // The Ring Nebula selected: the 12 mm suggested for it.
                session.SelectObject(session.Catalog.Find("M 57")!);
                Assert.Equal(12, session.SuggestedEyepiece!.Eyepiece.FocalLengthMm);
                Assert.Equal(12, session.FieldEyepiece!.Eyepiece.FocalLengthMm);

                // Chosen by hand: that one, whatever is selected.
                session.EyepieceInUse = "25 mm Plössl";
                Assert.Equal("25 mm Plössl", session.EyepieceInUse);
                Assert.Equal(50 / (2032 / 25.0), session.FieldEyepiece!.TrueFieldDeg, 1e-9);

                // Taken out of the list: back to the suggested one.
                session.EyepiecesText = "32 52, 12 60, 6 82 Nagler";
                Assert.Equal("", session.EyepieceInUse);
                Assert.Equal(12, session.FieldEyepiece!.Eyepiece.FocalLengthMm);

                // No eyepieces: no field.
                session.EyepiecesText = "";
                Assert.Null(session.FieldEyepiece);
                return true;
            });
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}
