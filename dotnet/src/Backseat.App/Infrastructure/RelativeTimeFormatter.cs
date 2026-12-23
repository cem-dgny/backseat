using System.Globalization;

namespace Backseat.App.Infrastructure;

public static class RelativeTimeFormatter
{
    public static string FormatClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            return "0:00";
        }

        long totalSeconds = (long)Math.Floor(Math.Min(seconds, int.MaxValue));
        long minutes = totalSeconds / 60;
        long remainder = totalSeconds % 60;
        return $"{minutes}:{remainder:00}";
    }

    public static string FormatRelative(string? isoTimestamp, DateTimeOffset? now = null, bool useYesterday = false)
    {
        if (!TryParseTimestamp(isoTimestamp, out DateTimeOffset timestamp))
        {
            return string.Empty;
        }

        return FormatRelative(timestamp, now ?? DateTimeOffset.UtcNow, useYesterday);
    }

    public static string FormatRelative(DateTimeOffset timestamp, DateTimeOffset now, bool useYesterday = false)
    {
        TimeSpan diff = now - timestamp;
        if (diff < TimeSpan.Zero)
        {
            diff = TimeSpan.Zero;
        }

        if (diff.TotalSeconds < 60)
        {
            return "just now";
        }

        if (diff.TotalMinutes < 60)
        {
            return $"{(int)Math.Floor(diff.TotalMinutes)}m ago";
        }

        if (diff.TotalHours < 24)
        {
            return $"{(int)Math.Floor(diff.TotalHours)}h ago";
        }

        int days = (int)Math.Floor(diff.TotalDays);
        if (useYesterday && days == 1)
        {
            return "yesterday";
        }

        return $"{days}d ago";
    }

    public static string FormatTimestamp(string? isoTimestamp)
    {
        if (!TryParseTimestamp(isoTimestamp, out DateTimeOffset timestamp))
        {
            return string.Empty;
        }

        return timestamp.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static bool TryParseTimestamp(string? value, out DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            timestamp = default;
            return false;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out timestamp);
    }

    public static string ErrorText(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return string.IsNullOrWhiteSpace(exception.Message) ? exception.ToString() : exception.Message;
    }
}
