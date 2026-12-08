using System.Globalization;
using Kitara.App.Logging;
using Microsoft.Extensions.Logging;

namespace Kitara.App.Tests;

public sealed class LoggingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-log-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Writes_to_one_file_per_day_named_after_the_date()
    {
        using (KitaraLogging logging = KitaraLogging.Start(_folder, levelVariable: null))
        {
            logging.LoggerFactory.CreateLogger("Test").LogInformation("hello from the test");
        }

        string file = Assert.Single(Directory.GetFiles(_folder));
        Assert.Equal($"kitara-{DateTime.Now:yyyy-MM-dd}.log", Path.GetFileName(file));
        Assert.Contains("hello from the test", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Removes_log_files_older_than_fourteen_days_and_keeps_the_rest()
    {
        Directory.CreateDirectory(_folder);
        DateTime today = DateTime.Now.Date;
        string Dated(int daysAgo) => $"kitara-{today.AddDays(-daysAgo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log";
        foreach (string name in new[] { Dated(1), Dated(14), Dated(15), Dated(400), "notes.txt", "kitara-not-a-date.log" })
        {
            File.WriteAllText(Path.Combine(_folder, name), "old");
        }

        using (KitaraLogging.Start(_folder, levelVariable: null))
        {
        }

        string[] left = Directory.GetFiles(_folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;
        Assert.Equal(new[] { Dated(14), Dated(1), "kitara-not-a-date.log", "notes.txt" }.Order(StringComparer.Ordinal), left);
    }

    [Fact]
    public void Logs_at_information_and_above_by_default()
    {
        string text = LogOneOfEach(levelVariable: null);

        Assert.DoesNotContain("a debug line", text, StringComparison.Ordinal);
        Assert.Contains("an information line", text, StringComparison.Ordinal);
        Assert.Contains("a warning line", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Debug")]
    [InlineData("debug")]
    [InlineData("Trace")]
    public void Kitara_log_level_raises_the_level(string levelVariable)
    {
        string text = LogOneOfEach(levelVariable);

        Assert.Contains("a debug line", text, StringComparison.Ordinal);
        Assert.Contains("an information line", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unrecognised_kitara_log_level_falls_back_to_information_and_says_so()
    {
        string text = LogOneOfEach("loud");

        Assert.DoesNotContain("a debug line", text, StringComparison.Ordinal);
        Assert.Contains("an information line", text, StringComparison.Ordinal);
        Assert.Contains("KITARA_LOG_LEVEL", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unhandled_exception_is_in_the_file_before_the_process_ends()
    {
        KitaraLogging logging = KitaraLogging.Start(_folder, levelVariable: null);
        try
        {
            logging.LogUnhandledException(new InvalidOperationException("boom on a worker thread"), isTerminating: true);

            // No Dispose before reading: a terminating exception must already be on disk.
            string text = ReadShared(Assert.Single(Directory.GetFiles(_folder)));
            Assert.Contains("boom on a worker thread", text, StringComparison.Ordinal);
            Assert.Contains(nameof(InvalidOperationException), text, StringComparison.Ordinal);
        }
        finally
        {
            logging.Dispose();
        }
    }

    private string LogOneOfEach(string? levelVariable)
    {
        using (KitaraLogging logging = KitaraLogging.Start(_folder, levelVariable))
        {
            ILogger logger = logging.LoggerFactory.CreateLogger("Test");
            logger.LogDebug("a debug line");
            logger.LogInformation("an information line");
            logger.LogWarning("a warning line");
        }

        return File.ReadAllText(Assert.Single(Directory.GetFiles(_folder)));
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
