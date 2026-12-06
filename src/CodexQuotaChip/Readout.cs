using System.Globalization;

namespace CodexQuotaChip;

// How a reading is turned into the short strings the overlay and the panel show. All of it is
// pure so the rules can be tested without a window.
public static class Readout
{
    // 这个窗口到底存不存在。Pro 及更高的套餐没有 5 小时窗口，服务端就不发它：读数是 null，
    // 或者剩下一个刚好 100% 却没给重置时间的空壳（窗口只在第一次使用后才开始计时）。
    // 这两种都不能画成「满格」——满格读起来像还有很多额度，其实根本没这一项。
    public static bool HasWindow(double? remainingPercent, long? resetsAt) =>
        remainingPercent.HasValue && (resetsAt.HasValue || remainingPercent.Value < 99.5);

    // A window has no trustworthy clock when it is full (the server only starts the 5-hour
    // window when it is first used) or when its reset time has already passed.
    public static bool Spent(double? remainingPercent, long? resetsAt, DateTimeOffset now) =>
        (remainingPercent.HasValue && remainingPercent.Value >= 99.5) ||
        (resetsAt.HasValue && resetsAt.Value <= now.ToUnixTimeSeconds());

    public static string Percent(double? remainingPercent) =>
        remainingPercent.HasValue ? $"{Math.Round(remainingPercent.Value):0}%" : "--";

    // 没有窗口的读数是空壳：显示破折号，而不是 100%。
    public static string Percent(double? remainingPercent, long? resetsAt) =>
        HasWindow(remainingPercent, resetsAt) ? Percent(remainingPercent) : "--";

    // What the panel prints next to a percentage: the clock for 5H, the countdown for the week.
    public static string When(double? remainingPercent, long? resetsAt, DateTimeOffset now, bool weekly)
    {
        // 没有这个窗口（Pro 及更高的套餐没有 5H）：写破折号，不写「已重置」——那是两回事。
        if (!HasWindow(remainingPercent, resetsAt))
        {
            return weekly ? "reset --" : "--:--";
        }

        if (Spent(remainingPercent, resetsAt, now))
        {
            return Strings.ResetLabel;
        }

        if (!resetsAt.HasValue)
        {
            return weekly ? "reset --" : "--:--";
        }

        return weekly ? Countdown(resetsAt) : Clock(resetsAt);
    }

    public static string Clock(long? epochSeconds) =>
        epochSeconds.HasValue
            ? DateTimeOffset.FromUnixTimeSeconds(epochSeconds.Value).ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)
            : "--:--";

    public static string Countdown(long? epochSeconds)
    {
        if (!epochSeconds.HasValue)
        {
            return "reset --";
        }

        var span = TimeSpan.FromSeconds(epochSeconds.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (span.TotalSeconds <= 0)
        {
            return "reset now";
        }
        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }
        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }
        return $"{Math.Max(0, span.Minutes)}m";
    }

    // Row text size derived from the row height, so a taller or shorter taskbar stays balanced.
    public static double TextSize(double rowHeight) => Math.Clamp(rowHeight * 0.78, 8.5, 12.0);

    // 大块时间的粗粒度写法，和倒计时同一套：3h 12m / 47m。面板一秒刷一次，不需要秒。
    public static string Duration(TimeSpan span)
    {
        if (span <= TimeSpan.Zero)
        {
            return "0m";
        }

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }

        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }

        return $"{Math.Max(1, span.Minutes)}m";
    }

    public static string Compact(string message, int limit = 180)
    {
        var text = message.Trim();
        return text.Length <= limit ? text : text[..(limit - 3)] + "...";
    }
}
