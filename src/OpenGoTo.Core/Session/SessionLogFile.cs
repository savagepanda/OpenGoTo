using System.Globalization;

namespace OpenGoTo.Core.Session;

/// <summary>
/// Keeps a telescope's log on disk as well as on screen, so that what happened before a restart can
/// still be read afterwards: one file a day, <c>logs/yyyy-MM-dd.log</c> in the telescope's folder.
/// Files older than <see cref="KeepDays"/> days are deleted when it opens. Writing never throws: a
/// full or read-only disk must not stop the telescope.
/// </summary>
public sealed class SessionLogFile
{
    /// <summary>How many days of logs are kept.</summary>
    public const int KeepDays = 30;

    private readonly Lock _sync = new();

    public SessionLogFile(string folder)
    {
        Folder = Path.Combine(folder, "logs");
        try
        {
            Directory.CreateDirectory(Folder);
            DeleteOld(DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The folder the log files are in.</summary>
    public string Folder { get; }

    /// <summary>The file for the day of <paramref name="time"/>.</summary>
    public string FileFor(DateTime time) =>
        Path.Combine(Folder, time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");

    /// <summary>Adds a line: the time, "ERROR" for errors, and the message (its line breaks kept on one line).</summary>
    public void Write(LogEntry entry)
    {
        string message = entry.Message.ReplaceLineEndings(" | ");
        string line = $"{entry.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}{(entry.IsError ? " ERROR" : "")} {message}{Environment.NewLine}";
        lock (_sync)
        {
            try
            {
                File.AppendAllText(FileFor(entry.Time), line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void DeleteOld(DateTime now)
    {
        string oldest = now.Date.AddDays(-KeepDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (string file in Directory.EnumerateFiles(Folder, "????-??-??.log"))
        {
            // The names sort as dates do.
            if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(file), oldest) < 0)
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
