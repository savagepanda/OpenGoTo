using OpenGoTo.Core.Imaging;

namespace OpenGoTo.Core.Camera;

/// <summary>What a camera is: its sensor and what it allows.</summary>
/// <param name="W">The sensor's width in pixels (unbinned).</param>
/// <param name="H">The sensor's height.</param>
/// <param name="PixelUm">The pixel size (µm); null when the driver doesn't say.</param>
/// <param name="MaxAdu">The largest pixel value it gives (255 for an 8-bit camera).</param>
/// <param name="MaxHardwareBin">The largest binning the camera does itself (1 when none).</param>
/// <param name="ExposureMinSec">The shortest exposure it takes.</param>
/// <param name="ExposureMaxSec">The longest.</param>
public sealed record CameraInfo(
    string Name, int W, int H, double? PixelUm, PixelLayout Layout, BayerPattern Bayer, int MaxAdu,
    int GainMin, int GainMax, int GainDefault, int MaxHardwareBin, double ExposureMinSec, double ExposureMaxSec)
{
    public string LayoutText => Layout switch
    {
        PixelLayout.Mosaic => $"colour sensor (raw {Bayer})",
        PixelLayout.Mono => "monochrome",
        _ => "colour made by the camera",
    };

    public double ClampExposure(double seconds) => Math.Clamp(seconds, ExposureMinSec, Math.Max(ExposureMinSec, ExposureMaxSec));
    public int ClampGain(int gain) => Math.Clamp(gain, GainMin, Math.Max(GainMin, GainMax));
}

/// <summary>A camera that takes single exposures: for live stacking.</summary>
public interface ICamera : IAsyncDisposable
{
    string Description { get; }

    /// <summary>Known once connected.</summary>
    CameraInfo Info { get; }

    Task ConnectAsync(CancellationToken ct);

    /// <summary>
    /// Takes one exposure and reads it out. <paramref name="hardwareBin"/> is the camera's own binning
    /// (1 for none). Cancelling aborts the exposure.
    /// </summary>
    Task<RawFrame> ExposeAsync(double seconds, int gain, int hardwareBin, CancellationToken ct);
}
