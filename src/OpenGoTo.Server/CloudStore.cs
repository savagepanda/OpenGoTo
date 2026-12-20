using System.Collections.Concurrent;
using System.Globalization;
using OpenGoTo.Core.Weather;

namespace OpenGoTo.Server;

/// <summary>
/// The world's cloud cover for the Earth seen from space (GfsClouds), one grid per 3 hours, kept on disk in the
/// OpenGoTo cache folder for a few days so the time slider can go back over them in the field. Downloads one at a
/// time; a run that isn't out yet is asked for again after a while, not on every request.
/// </summary>
public sealed class CloudStore
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(4);
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _downloads = new(1);
    private readonly ConcurrentDictionary<(DateTime, int), DateTime> _retryAfter = new();
    private DateTime _prunedAt;

    /// <summary>One for the server: every telescope sees the same sky.</summary>
    public static CloudStore Shared { get; } = new();

    public CloudStore()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(OpenGoTo.Core.AppInfo.UserAgent);
    }

    public static string Folder { get; } = Path.Combine(OpenGoTo.Core.AppFolders.Local, "clouds");

    /// <summary>A grid of cloud cover (GfsClouds.Decode) and the model run it comes from.</summary>
    public sealed record Frame(DateTime ValidUtc, DateTime RunUtc, int Hour, byte[] Cover);

    /// <summary>The cover at `valid` (a 3-hour step), from disk or, if `download`, from NOMADS; null if there is none.</summary>
    public async Task<Frame?> GetAsync(DateTime valid, bool download, CancellationToken ct)
    {
        valid = GfsClouds.Step(valid);
        var now = DateTime.UtcNow;
        var runs = GfsClouds.Runs(valid, now).ToList();
        // On disk already, from the best run there is? (An older run on disk serves until a newer one comes.)
        foreach (var (run, hour) in runs)
            if (await ReadAsync(run, hour, ct) is { } bytes)
            {
                if (run == runs[0].Run || !download || IsWaiting(runs[0])) return new Frame(valid, run, hour, bytes);
                break;
            }
        if (!download) return null;

        await _downloads.WaitAsync(ct);
        try
        {
            foreach (var (run, hour) in runs)
            {
                if (await ReadAsync(run, hour, ct) is { } cached) return new Frame(valid, run, hour, cached);
                if (IsWaiting((run, hour))) continue;
                try
                {
                    using var response = await _http.GetAsync(GfsClouds.Url(run, hour), ct);
                    if (!response.IsSuccessStatusCode) { _retryAfter[(run, hour)] = now.AddMinutes(20); continue; }
                    var bytes = GfsClouds.Decode(await response.Content.ReadAsByteArrayAsync(ct));
                    await WriteAsync(run, hour, bytes, ct);
                    return new Frame(valid, run, hour, bytes);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException or IOException or UnauthorizedAccessException)
                {
                    if (ct.IsCancellationRequested) throw;
                    _retryAfter[(run, hour)] = now.AddMinutes(5);
                }
            }
            // Nothing new to be had: an older run on disk beats none.
            foreach (var (run, hour) in runs)
                if (await ReadAsync(run, hour, ct) is { } bytes) return new Frame(valid, run, hour, bytes);
            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private bool IsWaiting((DateTime, int) key) => _retryAfter.TryGetValue(key, out var t) && DateTime.UtcNow < t;

    private static string PathOf(DateTime run, int hour) =>
        Path.Combine(Folder, string.Create(CultureInfo.InvariantCulture, $"gfs-{run:yyyyMMddHH}-f{hour:000}.bin"));

    private static async Task<byte[]?> ReadAsync(DateTime run, int hour, CancellationToken ct)
    {
        string path = PathOf(run, hour);
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = await File.ReadAllBytesAsync(path, ct);
            return bytes.Length == GfsClouds.Width * GfsClouds.Height ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task WriteAsync(DateTime run, int hour, byte[] bytes, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        string path = PathOf(run, hour), temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        File.Move(temp, path, overwrite: true);
        if (DateTime.UtcNow - _prunedAt < TimeSpan.FromHours(6)) return;
        _prunedAt = DateTime.UtcNow;
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles("gfs-*"))
            if (DateTime.UtcNow - file.LastWriteTimeUtc > KeepFor)
                try { file.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
