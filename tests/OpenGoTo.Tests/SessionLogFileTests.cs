using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

public class SessionLogFileTests
{
    private static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "opengoto-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void Writes_one_line_per_entry_into_the_days_file()
    {
        string folder = NewFolder();
        try
        {
            var log = new SessionLogFile(folder);
            var day = new DateTime(2026, 12, 19, 21, 5, 7);
            log.Write(new LogEntry(day, "Connecting...", false));
            log.Write(new LogEntry(day.AddSeconds(15), "Connection failed: no answer\nTry again.", true));

            string file = Path.Combine(folder, "logs", "2026-12-19.log");
            Assert.Equal(file, log.FileFor(day));
            var lines = File.ReadAllLines(file);
            Assert.Equal(["21:05:07 Connecting...", "21:05:22 ERROR Connection failed: no answer | Try again."], lines);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Deletes_logs_older_than_it_keeps_and_leaves_other_files()
    {
        string folder = NewFolder();
        try
        {
            string logs = Path.Combine(folder, "logs");
            Directory.CreateDirectory(logs);
            string old = Path.Combine(logs, DateTime.Now.Date.AddDays(-SessionLogFile.KeepDays - 1).ToString("yyyy-MM-dd") + ".log");
            string recent = Path.Combine(logs, DateTime.Now.Date.AddDays(-2).ToString("yyyy-MM-dd") + ".log");
            string other = Path.Combine(logs, "notes.txt");
            foreach (var f in new[] { old, recent, other }) File.WriteAllText(f, "x");

            _ = new SessionLogFile(folder);

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(other));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
