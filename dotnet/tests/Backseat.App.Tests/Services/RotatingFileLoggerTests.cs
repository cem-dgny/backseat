using System.IO;
using System.Text;
using Backseat.App.Services;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class RotatingFileLoggerTests
{
    [Fact]
    public void Writes_formatted_utf8_no_bom_lines()
    {
        using var temp = new TempDirectory();
        var now = new DateTimeOffset(2026, 12, 17, 1, 2, 3, 456, TimeSpan.Zero);
        using (var logger = new RotatingFileLogger(temp.Root, now: () => now))
        {
            logger.Info("startup", "hello world");
        }

        byte[] bytes = File.ReadAllBytes(Path.Combine(temp.Root, "backseat.log"));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        string text = new UTF8Encoding(false).GetString(bytes);
        Assert.Contains("2026-12-17 01:02:03.456 [INFO] [startup] hello world", text);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rotates_before_exceeding_limit_and_keeps_five_backups()
    {
        using var temp = new TempDirectory();
        using (var logger = new RotatingFileLogger(temp.Root, maxBytes: 140, maxFiles: 5))
        {
            for (int index = 0; index < 14; index++)
            {
                logger.Info("rotate", $"line {index:00} {new string('x', 40)}");
            }
        }

        string main = Path.Combine(temp.Root, "backseat.log");
        Assert.True(File.Exists(main));
        Assert.True(File.Exists(Path.Combine(temp.Root, "backseat.1.log")));
        Assert.True(File.Exists(Path.Combine(temp.Root, "backseat.5.log")));
        Assert.False(File.Exists(Path.Combine(temp.Root, "backseat.6.log")));
        Assert.True(new FileInfo(main).Length <= 140);
        Assert.Contains("line 13", File.ReadAllText(main));
    }

    [Fact]
    public void Records_crash_to_crash_log_and_main_log()
    {
        using var temp = new TempDirectory();
        using (var logger = new RotatingFileLogger(temp.Root))
        {
            logger.RecordUnhandledException(new InvalidOperationException("boom"), "DispatcherUnhandledException");
        }

        string crash = File.ReadAllText(Path.Combine(temp.Root, "crash.log"));
        Assert.Contains("DispatcherUnhandledException", crash);
        Assert.Contains("System.InvalidOperationException: boom", crash);

        string main = File.ReadAllText(Path.Combine(temp.Root, "backseat.log"));
        Assert.Contains("[ERROR] [crash]", main);
        Assert.Contains("Unhandled exception in DispatcherUnhandledException", main);
    }

    [Fact]
    public void Redacts_registered_tokens_and_environment_token_forms()
    {
        using var temp = new TempDirectory();
        string token = new string('a', 64);
        using (var logger = new RotatingFileLogger(temp.Root))
        {
            logger.RegisterSecret(token);
            logger.Info(
                "memory",
                $"url=http://127.0.0.1:1234/?mem_token={token} BACKSEAT_MEM_TOKEN={token} X-Backseat-Mem-Token: {token} direct={token}");
            logger.Info("memory", "BACKSEAT_MEM_TOKEN=unregistered-secret");
            logger.RecordUnhandledException(new InvalidOperationException($"token {token}"), "test");
        }

        string main = File.ReadAllText(Path.Combine(temp.Root, "backseat.log"));
        string crash = File.ReadAllText(Path.Combine(temp.Root, "crash.log"));
        Assert.DoesNotContain(token, main);
        Assert.DoesNotContain("unregistered-secret", main);
        Assert.DoesNotContain(token, crash);
        Assert.Contains("[REDACTED]", main);
    }

    [Fact]
    public void TryCreate_returns_null_for_unusable_log_directory()
    {
        using var temp = new TempDirectory();
        string filePath = temp.WriteFile("not-a-directory", "x");

        RotatingFileLogger? logger = RotatingFileLogger.TryCreate(filePath, out Exception? error);

        Assert.Null(logger);
        Assert.NotNull(error);
        Assert.True(error is IOException or UnauthorizedAccessException);

        RotatingFileLogger? created = RotatingFileLogger.TryCreate(temp.Combine("logs"), out Exception? noError);
        using (created)
        {
            Assert.NotNull(created);
            Assert.Null(noError);
            Assert.True(Directory.Exists(temp.Combine("logs")));
        }
    }

    [Fact]
    public void Supports_ilogger_extensions_with_category_and_exceptions()
    {
        using var temp = new TempDirectory();
        using (var logger = new RotatingFileLogger(temp.Root))
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(
                logger,
                new InvalidOperationException("inner"),
                "warning message {Value}",
                42);
        }

        string main = File.ReadAllText(Path.Combine(temp.Root, "backseat.log"));
        Assert.Contains("[WARNING] [app] warning message 42", main);
        Assert.Contains("System.InvalidOperationException: inner", main);
    }
}
