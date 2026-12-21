using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenGoTo.Tests;

/// <summary>
/// The server's routes for one telescope, as <c>opengoto-server</c> maps them: its pages, the browser
/// UI's API under api/desk/ and the phone API under api/, all behind the telescope's key.
/// </summary>
public sealed class ServerEndpointTests : IAsyncLifetime
{
    private readonly ServerHost _server = new();
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await _server.StartAsync();
        _http = _server.Client();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
    }

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        using var r = await _http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Posts and reads the answer, which must be JSON (not an empty reply).</summary>
    private async Task<JsonElement> PostAsync(string path, object? body = null)
    {
        using var r = await _http.PostAsJsonAsync(path, body ?? new { });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static (bool Ok, string Message) Result(JsonElement e) => (e.GetProperty("ok").GetBoolean(), e.GetProperty("message").GetString() ?? "");

    // --- event streams ----------------------------------------------------------------------------

    [Fact]
    public async Task Removing_the_telescope_ends_its_event_streams()
    {
        using var desk = await _http.GetAsync("api/desk/events", HttpCompletionOption.ResponseHeadersRead);
        using var phone = await _http.GetAsync("api/events", HttpCompletionOption.ResponseHeadersRead);
        var deskStream = await desk.Content.ReadAsStreamAsync();
        var phoneStream = await phone.Content.ReadAsStreamAsync();
        var buffer = new byte[64 * 1024];
        Assert.True(await deskStream.ReadAsync(buffer) > 0); // the first state
        Assert.True(await phoneStream.ReadAsync(buffer) > 0);

        Assert.True(await _server.Rigs.RemoveAsync(ServerHost.RigId));

        // Both end at once, rather than hanging until the browser gives up.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        foreach (var stream in new[] { deskStream, phoneStream })
            while (await stream.ReadAsync(buffer, timeout.Token) > 0) { }
    }

    // --- pages ------------------------------------------------------------------------------------

    [Fact]
    public async Task Serves_the_pages()
    {
        using var plain = new HttpClient { BaseAddress = _server.BaseAddress };
        using (var desk = await plain.GetAsync("r/main")) // redirected to r/main/
        {
            Assert.Equal(HttpStatusCode.OK, desk.StatusCode);
            Assert.EndsWith("/r/main/", desk.RequestMessage!.RequestUri!.AbsolutePath);
            Assert.Contains("assets/desk.js", await desk.Content.ReadAsStringAsync());
        }
        using (var js = await plain.GetAsync("r/main/assets/desk.js"))
        {
            Assert.Equal(HttpStatusCode.OK, js.StatusCode);
            Assert.Equal("text/javascript", js.Content.Headers.ContentType?.MediaType);
        }
        using (var phone = await plain.GetAsync("r/main/phone")) Assert.Equal(HttpStatusCode.OK, phone.StatusCode);
        using (var asset = await plain.GetAsync("r/main/assets/secrets.json")) Assert.Equal(HttpStatusCode.NotFound, asset.StatusCode);
        // The maps of the Sun, Moon and planets: images, with an entity tag so a browser asks only whether one has changed.
        string etag;
        using (var map = await plain.GetAsync("r/main/assets/textures/moon.jpg"))
        {
            Assert.Equal(HttpStatusCode.OK, map.StatusCode);
            Assert.Equal("image/jpeg", map.Content.Headers.ContentType?.MediaType);
            etag = map.Headers.ETag!.Tag;
        }
        using (var again = new HttpRequestMessage(HttpMethod.Get, "r/main/assets/textures/moon.jpg"))
        {
            again.Headers.IfNoneMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue(etag));
            using var r = await plain.SendAsync(again);
            Assert.Equal(HttpStatusCode.NotModified, r.StatusCode);
        }
        using (var ring = await plain.GetAsync("r/main/assets/textures/saturn-ring.png")) Assert.Equal("image/png", ring.Content.Headers.ContentType?.MediaType);
        using (var text = await plain.GetAsync("r/main/assets/textures.moon.jpg")) Assert.Equal(HttpStatusCode.NotFound, text.StatusCode);
        // The survey's galaxies, for the zoomed-out sky's cosmic web.
        using (var galaxies = await plain.GetAsync("r/main/assets/data/galaxies.bin"))
        {
            Assert.Equal(HttpStatusCode.OK, galaxies.StatusCode);
            Assert.Equal("application/octet-stream", galaxies.Content.Headers.ContentType?.MediaType);
            Assert.Equal("GXY1"u8.ToArray(), (await galaxies.Content.ReadAsByteArrayAsync())[..4]);
        }
        using (var page = await plain.GetAsync("r/main/assets/data/desk.js")) Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        using (var other = await plain.GetAsync("r/nobody/")) Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    // --- the key ----------------------------------------------------------------------------------

    [Fact]
    public async Task Desk_api_needs_the_key()
    {
        using var plain = _server.Client(withKey: false);
        using (var r = await plain.GetAsync("api/desk/state")) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await plain.PostAsJsonAsync("api/desk/follow/stop", new { })) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        using var wrong = new HttpClient { BaseAddress = _http.BaseAddress };
        wrong.DefaultRequestHeaders.Add("X-Key", "not-the-key");
        using (var r = await wrong.GetAsync("api/desk/state")) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        var state = await GetJsonAsync("api/desk/state");
        Assert.Equal("Main scope", state.GetProperty("name").GetString());
        Assert.False(state.GetProperty("telescope").GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task Unknown_telescope_is_not_found()
    {
        using var other = new HttpClient { BaseAddress = new Uri(_server.BaseAddress, "r/nobody/") };
        other.DefaultRequestHeaders.Add("X-Key", ServerHost.Key);
        using var r = await other.GetAsync("api/desk/state");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    // --- answers ----------------------------------------------------------------------------------

    [Fact]
    public async Task Stopping_a_follow_and_refreshing_satellites_answer()
    {
        // Both were once taken for RequestDelegates and answered with an empty 200.
        Assert.True(Result(await PostAsync("api/desk/follow/stop")).Ok);
        Assert.True(Result(await PostAsync("api/desk/satellites/refresh")).Ok);
    }

    [Fact]
    public async Task Solar_system_and_orbits_for_the_zoomed_out_views()
    {
        var system = await GetJsonAsync("api/desk/sky/system?utc=2026-12-08T04:00:00Z");
        Assert.Equal(9, system.GetProperty("bodies").GetArrayLength());
        var earth = system.GetProperty("earth").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        Assert.InRange(Math.Sqrt(earth.Sum(v => v * v)), 0.983, 1.017);
        var orbits = system.GetProperty("orbits");
        foreach (var name in new[] { "Earth", "Mercury", "Venus", "Mars", "Jupiter", "Saturn", "Uranus", "Neptune" })
            Assert.Equal(181 * 3, orbits.GetProperty(name).GetArrayLength());
        var jupiter = system.GetProperty("bodies").EnumerateArray().Single(b => b.GetProperty("body").GetString() == "Jupiter");
        Assert.Equal(71_492, jupiter.GetProperty("radiusKm").GetDouble());

        // Satellite downloads are off here, so there are no orbits, but the answer is well formed.
        var sats = await GetJsonAsync("api/desk/sky/orbits");
        Assert.Equal(JsonValueKind.Array, sats.GetProperty("satellites").ValueKind);

        var coast = await GetJsonAsync("api/desk/sky/coastlines");
        Assert.True(coast.GetProperty("lines").GetArrayLength() > 100);

        // Catalogue rows carry the distance and colour on the end.
        var vega = (await GetJsonAsync("api/desk/sky/catalog")).GetProperty("objects").EnumerateArray()
            .Single(r => r[1].GetString() == "Vega");
        Assert.Equal(11, vega.GetArrayLength());
        Assert.InRange(vega[8].GetDouble(), 24.5, 25.5);
    }

    [Fact]
    public async Task Bad_requests_say_why()
    {
        Assert.Equal((false, "Nothing to follow."), Result(await PostAsync("api/desk/follow", new { id = "" })));
        Assert.Equal((false, "Unknown object."), Result(await PostAsync("api/desk/goto-object", new { id = "no such thing" })));
        Assert.Equal((false, "Bad position."), Result(await PostAsync("api/desk/slew-to", new { raHours = 1.0, decDeg = 95.0 })));
        Assert.Equal((false, "Bad location."), Result(await PostAsync("api/desk/location", new { latitude = 100.0, longitude = 0.0 })));
    }

    [Fact]
    public async Task Sets_the_location()
    {
        Assert.True(Result(await PostAsync("api/desk/location", new { latitude = 51.5, longitude = -0.1 })).Ok);
        var site = (await GetJsonAsync("api/desk/state")).GetProperty("site");
        Assert.Equal(51.5, site.GetProperty("latitudeDeg").GetDouble(), 6);
        Assert.Equal(-0.1, site.GetProperty("longitudeDeg").GetDouble(), 6);
    }

    [Fact]
    public async Task Object_info_for_something_not_listed_says_so_without_asking_the_web()
    {
        // No satellites are downloaded here, so a satellite is unknown: answered at once, offline.
        var info = await GetJsonAsync("api/desk/object-info?id=sat:25544");
        Assert.False(info.GetProperty("found").GetBoolean());
        Assert.Equal("It is no longer listed.", info.GetProperty("message").GetString());

        var phone = await GetJsonAsync("api/object-info?id=ac:abcdef");
        Assert.Equal("It is no longer listed.", phone.GetProperty("message").GetString());
    }

    // --- the phone API on the same telescope --------------------------------------------------------

    [Fact]
    public async Task Phone_selection_shows_in_the_browser_ui()
    {
        Assert.True(Result(await PostAsync("api/select", new { id = "M 31" })).Ok);
        var selected = (await GetJsonAsync("api/desk/state")).GetProperty("selected");
        Assert.Equal("M 31", selected.GetProperty("id").GetString());
        Assert.Contains("Andromeda", selected.GetProperty("title").GetString());
    }
}

/// <summary>The planetary video routes: the live MJPEG stream and the stacked picture.</summary>
[Collection(VideoCollection.Name)]
public sealed class ServerVideoTests : IAsyncLifetime
{
    private readonly ServerHost _server = new();
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await _server.StartAsync();
        _http = _server.Client();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
    }

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        using var r = await _http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<bool> PostOkAsync(string path, object body)
    {
        using var r = await _http.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ok").GetBoolean();
    }

    [Fact]
    public async Task Planet_video_streams_as_mjpeg_and_gives_a_stacked_picture()
    {
        Assert.True(await PostOkAsync("api/desk/set", new { cameraMode = "Planets", cameraKind = "Video", videoDevice = "simulator", videoMode = "640x480-Yuy2-30", planetClipSec = 5 }));
        Assert.True(await PostOkAsync("api/desk/command", new { name = "startVideo" }));
        var video = (await GetJsonAsync("api/desk/state")).GetProperty("camera").GetProperty("video");
        Assert.True(video.GetProperty("connected").GetBoolean(), video.GetProperty("error").GetString());
        Assert.NotEmpty(video.GetProperty("modes").EnumerateArray());

        using (var plain = _server.Client(withKey: false))
        using (var r = await plain.GetAsync("api/desk/camera/live", HttpCompletionOption.ResponseHeadersRead))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await _http.GetAsync("api/desk/camera/planet")) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);

        // The live view: multipart, one JPEG after another.
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        using (var live = await _http.GetAsync("api/desk/camera/live", HttpCompletionOption.ResponseHeadersRead, cts.Token))
        {
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            Assert.Equal("multipart/x-mixed-replace", live.Content.Headers.ContentType?.MediaType);
            await using var body = await live.Content.ReadAsStreamAsync(cts.Token);
            var buffer = new byte[64 * 1024];
            var seen = new List<byte>();
            while (seen.Count < 4096)
            {
                int n = await body.ReadAsync(buffer, cts.Token);
                Assert.True(n > 0, "the stream ended");
                seen.AddRange(buffer.AsSpan(0, n).ToArray());
            }
            var text = System.Text.Encoding.ASCII.GetString(seen.ToArray(), 0, 200);
            Assert.StartsWith("--frame\r\nContent-Type: image/jpeg\r\nContent-Length: ", text);
            int start = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            Assert.Equal(0xFF, seen[start]);
            Assert.Equal(0xD8, seen[start + 1]);
        }

        // Record once the planet is found; the stacked picture comes as JPEG.
        var until = DateTime.UtcNow.AddSeconds(30);
        while ((await GetJsonAsync("api/desk/state")).GetProperty("camera").GetProperty("video").GetProperty("discPx").ValueKind == JsonValueKind.Null)
        {
            Assert.True(DateTime.UtcNow < until, "the planet wasn't found");
            await Task.Delay(200);
        }
        Assert.True(await PostOkAsync("api/desk/command", new { name = "recordPlanet" }));
        until = DateTime.UtcNow.AddSeconds(60);
        while (!(await GetJsonAsync("api/desk/state")).GetProperty("camera").GetProperty("video").GetProperty("hasPlanet").GetBoolean())
        {
            Assert.True(DateTime.UtcNow < until, "no stacked planet");
            await Task.Delay(250);
        }
        using (var r = await _http.GetAsync("api/desk/camera/planet"))
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("image/jpeg", r.Content.Headers.ContentType?.MediaType);
        }
        using (var r = await _http.GetAsync("api/desk/camera/planet.png"))
            Assert.Equal("image/png", r.Content.Headers.ContentType?.MediaType);
        Assert.True(await PostOkAsync("api/desk/command", new { name = "stopVideo" }));
    }
}
