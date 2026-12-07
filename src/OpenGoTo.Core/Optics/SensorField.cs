namespace OpenGoTo.Core.Optics;

/// <summary>How much sky a camera sees through the telescope, and how much one of its (binned) pixels covers.</summary>
/// <param name="WidthDeg">The field's width.</param>
/// <param name="HeightDeg">The field's height.</param>
/// <param name="ArcsecPerPx">One output pixel (after binning).</param>
public sealed record SensorField(double WidthDeg, double HeightDeg, double ArcsecPerPx)
{
    /// <summary>"0.50° × 0.28°, 0.93″/px".</summary>
    public string Text => $"{EyepieceView.FieldText(WidthDeg)} × {EyepieceView.FieldText(HeightDeg)}, {ArcsecPerPx:0.00}″/px";

    /// <summary>The field, or null when the pixel size or the focal length isn't known.</summary>
    /// <param name="sensorW">The sensor's width in its own pixels (before any binning).</param>
    /// <param name="pixelUm">The sensor's pixel size (µm).</param>
    /// <param name="bin">The size of one output pixel, in sensor pixels.</param>
    /// <param name="focalMm">The telescope's focal length.</param>
    /// <param name="reducer">The reducer's factor (0.63 for an f/6.3 reducer on an f/10 SCT); 1 for none.</param>
    public static SensorField? Of(int sensorW, int sensorH, double? pixelUm, int bin, double focalMm, double reducer)
    {
        if (pixelUm is not > 0 || focalMm <= 0 || sensorW <= 0 || sensorH <= 0) return null;
        double f = focalMm * (reducer > 0 ? reducer : 1);
        double w = sensorW * pixelUm.Value / 1000, h = sensorH * pixelUm.Value / 1000;
        double Deg(double mm) => 2 * Math.Atan(mm / 2 / f) * 180 / Math.PI;
        return new SensorField(Deg(w), Deg(h), 206.265 * pixelUm.Value * Math.Max(1, bin) / f);
    }

    /// <summary>The pixel size to use: the one the person set (when above 0), else the driver's.</summary>
    public static double? EffectivePixelUm(double overrideUm, double? driverUm) => overrideUm > 0 ? overrideUm : driverUm;
}
