using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace OpenGoTo.Server;

/// <summary>
/// The server's own pages (Pages/*.html, *.js, *.css), the textures the sky draws with (Pages/textures) and its data (Pages/data),
/// embedded in the assembly.
/// </summary>
public static class EmbeddedPage
{
    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private static readonly ConcurrentDictionary<string, (byte[] Bytes, string ETag)> BinaryCache = new();

    // A page's name is what follows ".Pages." ("desk.js"); a texture's is "textures." and its file name, a data file's "data.".
    private static readonly Dictionary<string, string> Resources = typeof(EmbeddedPage).Assembly.GetManifestResourceNames()
        .ToDictionary(n => n[(n.IndexOf(".Pages.", StringComparison.Ordinal) + ".Pages.".Length)..], n => n, StringComparer.Ordinal);

    public static bool Exists(string fileName) => Resources.ContainsKey(fileName);

    public static string Get(string fileName) => Cache.GetOrAdd(fileName, name =>
    {
        using var reader = new StreamReader(typeof(EmbeddedPage).Assembly.GetManifestResourceStream(Resources[name])!);
        return reader.ReadToEnd();
    });

    /// <summary>A binary file's bytes and an entity tag made from them, so a browser can keep it between visits.</summary>
    public static (byte[] Bytes, string ETag) GetBytes(string fileName) => BinaryCache.GetOrAdd(fileName, name =>
    {
        using var stream = typeof(EmbeddedPage).Assembly.GetManifestResourceStream(Resources[name])!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        byte[] bytes = memory.ToArray();
        return (bytes, $"\"{Convert.ToHexString(SHA256.HashData(bytes), 0, 8)}\"");
    });
}
