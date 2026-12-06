using System.Globalization;

namespace CodexQuotaChip;

// How a reading is turned into the short strings the overlay and the panel show. All of it is
// pure so the rules can be tested without a window.
public static class Readout
{
    // 这个窗口到底有没有读数。Pro 及更高的套餐没有 5 小时窗口：读数要么是 null，要么是
    // 「100% 但没有重置时间」的空壳（服务端只在第一次使用时才开始这个窗口的计时）。
    public static bool HasWindow(double? remainingPercent, long? resetsAt) =>
        remainingPercent.HasValue && (resetsAt.HasValue || remainingPercent.Value < 99.5);

    // 没有这一项时画成什么：满格。这是「不受这条限制」的意思，不是「还有很多额度」。
    public const double Unlimited = 100.0;

    // A window has no trustworthy clock when it is full (the server only starts the 5-hour
    // window when it is first used) or when its reset time has already passed.
    public static bool Spent(double? remainingPercent, long? resetsAt, DateTimeOffset now) =>
        (remainingPercent.HasValue && remainingPercent.Value >= 99.5) ||
        (resetsAt.HasValue && resetsAt.Value <= now.ToUnixTimeSeconds());

    public static string Percent(double? remainingPercent) =>
        remainingPercent.HasValue ? $"{Math.Round(remainingPercent.Value):0}%" : "--";

    // 显示用的百分比。windowless：这个套餐根本没有这一项（Pro 没有 5H）→ 写满格。
    // 没有读数（取数失败）时仍写破折号，那是「不知道」，跟「不受限制」是两回事。
    public static string DisplayPercent(double? remainingPercent, long? resetsAt, bool windowless) =>
        windowless ? Percent(Unlimited) : Percent(remainingPercent);

    // 画条用的百分比：windowless 画满；没有读数画空；其余按读数来（刚重置的窗口也是满的）。
    public static double BarRemaining(double? remainingPercent, long? resetsAt, DateTimeOffset now, bool windowless) =>
        windowless ? Unlimited
        : !remainingPercent.HasValue ? 0.0
        : Spent(remainingPercent, resetsAt, now) ? Unlimited
        : Math.Clamp(remainingPercent.Value, 0.0, 100.0);

    // What the panel prints next to a percentage: the clock for 5H, the countdown for the week.
    public static string When(double? remainingPercent, long? resetsAt, DateTimeOffset now, bool weekly)
    {
        // 没有这个窗口（Pro 的 5H）：没有时钟可写，留空由调用方决定，这里给破折号。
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
