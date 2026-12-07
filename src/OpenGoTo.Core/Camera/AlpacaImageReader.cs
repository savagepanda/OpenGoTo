using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace OpenGoTo.Core.Camera;

/// <summary>
/// Reads an Alpaca camera's ImageArray as JSON (Value[x][y], or Value[x][y][plane] for colour the camera
/// made) straight into rows of ushort. The ASCOM client library mixes up the order of three-plane images, so
/// colour pictures from Alpaca cameras are read with this instead.
/// </summary>
public static class AlpacaImageReader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private static int _transaction;

    public static async Task<(ushort[] Data, int W, int H, bool Rgb)> ReadAsync(string host, int port, int device, CancellationToken ct)
    {
        var url = $"http://{host}:{port}/api/v1/camera/{device}/imagearray?ClientID=1&ClientTransactionID={Interlocked.Increment(ref _transaction)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return Parse(bytes);
    }

    /// <summary>Parses an Alpaca ImageArray JSON answer.</summary>
    public static (ushort[] Data, int W, int H, bool Rgb) Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        int error = 0;
        string message = "";
        List<ushort>? values = null;
        int w = 0, h = 0, planes = 1, rank = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1) continue;
            string name = reader.GetString() ?? "";
            reader.Read();
            switch (name)
            {
                case "ErrorNumber": error = reader.GetInt32(); break;
                case "ErrorMessage": message = reader.GetString() ?? ""; break;
                case "Value" when reader.TokenType == JsonTokenType.StartArray:
                {
                    // Walk the nested arrays, counting each level's length the first time round.
                    values = new List<ushort>(1 << 20);
                    int baseDepth = reader.CurrentDepth;
                    var counts = new int[4];
                    var firstDone = new bool[4];
                    while (reader.Read() && !(reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == baseDepth))
                    {
                        int level = reader.CurrentDepth - baseDepth; // 1 = x, 2 = y, 3 = plane
                        switch (reader.TokenType)
                        {
                            case JsonTokenType.StartArray:
                                if (level < 4 && !firstDone[level - 1]) counts[level - 1]++;
                                rank = Math.Max(rank, level + 1);
                                break;
                            case JsonTokenType.EndArray:
                                if (level >= 1 && level < 4) firstDone[level] = true;
                                break;
                            case JsonTokenType.Number:
                                if (level < 4 && !firstDone[level - 1]) counts[level - 1]++;
                                values.Add((ushort)Math.Clamp(reader.GetDouble(), 0, 65535));
                                break;
                        }
                    }
                    w = counts[0];
                    h = counts[1];
                    planes = rank == 3 ? counts[2] : 1;
                    break;
                }
                default:
                    reader.Skip();
                    break;
            }
        }
        if (error != 0) throw new InvalidOperationException(message.Length > 0 ? message : $"The camera reported error {error}.");
        if (values is null || w == 0 || h == 0 || values.Count != w * h * planes)
            throw new InvalidDataException("The camera's picture couldn't be read.");

        // JSON order is x, then y, then plane; ours is plane, then rows.
        int n = w * h, outPlanes = rank == 3 ? 3 : 1;
        var data = new ushort[outPlanes * n];
        int k = 0;
        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
                for (int p = 0; p < planes; p++, k++)
                    if (p < outPlanes) data[p * n + y * w + x] = values[k];
        return (data, w, h, rank == 3);
    }
}
