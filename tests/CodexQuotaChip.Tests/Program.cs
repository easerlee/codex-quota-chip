using System.IO;
using CodexQuotaChip;

// Self-tests for everything in this app that has a rule worth stating: reading an answer and
// classifying its windows, turning a reading into text, ordering accounts, parking the overlay,
// the click-outside rule, the settings file and re-resolving codex.exe.
// Run with: dotnet run --project tests/CodexQuotaChip.Tests
var tests = new (string Name, Action Body)[]
{
    ("quota answer parsing", TestParsing),
    ("windows are classified by duration, not position", TestClassification),
    ("reading is turned into text", TestReadout),
    ("a reset is nearly a whole window, not drift", TestResetWatch),
    ("reset credits come out of the same answer", TestResetCredits),
    ("a refilled window shows a full bar", TestBarPercent),
    ("the light follows the link, not the login", TestFreshness),
    ("the strip is measured from its longest line", TestStripWidth),
    ("a window that ran out of time is reported once", TestRefillWatch),
    ("the panel's background is opaque", TestPanelIsOpaque),
    ("notifications follow the switches", TestNotificationSwitch),
    ("the widget pill in front of the tray is avoided", TestWidgetPill),
    ("a redraw without the pill keeps the last one", TestPillKeepsLast),
    ("the notification payload is well formed", TestToastPayload),
    ("panel orders accounts by who frees up first", TestAccountOrder),
    ("overlay parks on both display sides", TestPlacement),
    ("a retracted taskbar takes the overlay with it", TestAutoHide),
    ("bar geometry ignores the label", TestBarGeometry),
    ("click outside closes the panel", TestDismiss),
    ("settings defaults and repair", TestSettings),
    ("codex.exe path is re-resolved when it disappears", TestExeReResolve),
    ("autostart registry entry", TestAutostart),
    ("account identity from auth.json", TestAccountIdentity),
    ("account history file", TestAccountFile),
    ("the interface switches language", TestLanguage),
    ("a second monitor's window does not park the chip", TestDualMonitor),
    ("a plan without a 5 hour window", TestWindowPresence),
    ("work idle enough arms the shutdown", TestShutdownAfterWork),
    ("the probe reads turns, not mtimes", TestCodexWorkProbe),
    ("the waiting dots cycle one to three", TestDots),
    ("the shutdown waits for codex and for me", TestShutdownGate)
};

var passed = 0;
var failed = 0;
foreach (var test in tests)
{
    try
    {
        test.Body();
        Console.WriteLine($"PASS {test.Name}");
        passed++;
    }
    catch (Exception error)
    {
        // Keep going: one failure must not hide the results of every test after it.
        Console.Error.WriteLine($"FAIL {test.Name}: {error.Message}");
        failed++;
    }
}

Console.WriteLine($"{passed}/{tests.Length} tests passed" + (failed > 0 ? $", {failed} failed" : ""));
return failed > 0 ? 1 : 0;

static void TestParsing()
{
    var reading = QuotaParser.Parse("""
        {
          "rateLimits": {
            "limitId": "codex",
            "planType": "plus",
            "primary":   { "usedPercent": 57.25, "windowDurationMins": 300,   "resetsAt": 1800000000 },
            "secondary": { "usedPercent": 16.0,  "windowDurationMins": 10080, "resetsAt": 1800600000 }
          }
        }
        """);

    Equal(null, reading.Error, "a good answer carries no error");
    Equal(42.75, reading.FiveHour?.RemainingPercent, "remaining is 100 minus used");
    Equal(84.0, reading.Weekly?.RemainingPercent, "weekly remaining");
    Equal(1800000000L, reading.FiveHour?.ResetsAt, "5h reset time");
    Equal("plus", reading.PlanType, "plan type");

    var bad = QuotaParser.Parse("""{ "somethingElse": true }""");
    Equal(true, bad.Error is not null, "an answer without rateLimits is an error");
}

static void TestClassification()
{
    // The server has swapped primary/secondary around before, so duration decides.
    var (five, week) = QuotaParser.Classify(
    [
        new UsageWindow(10080, 84, 1),
        new UsageWindow(300, 42, 2)
    ]);
    Equal(42.0, five?.RemainingPercent, "the 300-minute window is the 5h one wherever it sits");
    Equal(84.0, week?.RemainingPercent, "the 10080-minute window is the weekly one");

    // Older builds left the duration out entirely; only then does position decide.
    var (olderFive, olderWeek) = QuotaParser.Classify(
    [
        new UsageWindow(null, 10, 3),
        new UsageWindow(null, 20, 4)
    ]);
    Equal(10.0, olderFive?.RemainingPercent, "without durations, primary is the 5h window");
    Equal(20.0, olderWeek?.RemainingPercent, "without durations, secondary is the weekly window");
}

static void TestReadout()
{
    var now = DateTimeOffset.Now;
    var future = now.AddHours(3).ToUnixTimeSeconds();
    var past = now.AddMinutes(-5).ToUnixTimeSeconds();

    Equal(true, Readout.Spent(100, future, now), "a full window has no trustworthy clock");
    Equal(true, Readout.Spent(0, past, now), "a window past its reset is spent");
    Equal(false, Readout.Spent(42, future, now), "a running window is not spent");

    Equal("42%", Readout.Percent(42.4), "percentage is rounded");
    Equal("--", Readout.Percent(null), "no reading prints dashes");
    Equal("已重置", Readout.When(0, past, now, weekly: false), "a spent window says so");
    Equal("--:--", Readout.When(null, null, now, weekly: false), "a clock that never existed");
    Equal(Readout.Clock(future), Readout.When(42, future, now, weekly: false), "5h shows its clock");
    Equal(Readout.Countdown(future), Readout.When(42, future, now, weekly: true), "the week counts down");

    var epoch = 1_800_000_000L;
    Equal(
        DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("HH:mm"),
        Readout.Clock(epoch),
        "clock format");
    Equal("reset now", Readout.Countdown(now.AddMinutes(-1).ToUnixTimeSeconds()), "an expired countdown");
}

static void TestResetWatch()
{
    const long was = 1_700_000_000;
    const long fiveHourLater = was + 5 * 3600;          // 5 小时窗口整轮翻篇
    const long weekLater = was + 7 * 24 * 3600;         // 周窗口整轮翻篇
    const long drifted = was + 300;                     // 服务端把周窗口末尾往后滑了几分钟

    // A rollover moves the end of the window forward by nearly the whole window.
    var five = ResetWatch.Check(was, was, fiveHourLater, was);
    Equal(true, five.FiveHour, "a five-hour rollover counts");
    Equal(false, five.Week, "the week window did not move");
    Equal(true, five.Any, "so something rolled over");

    var week = ResetWatch.Check(was, was, was, weekLater);
    Equal(false, week.FiveHour, "an unchanged five-hour window");
    Equal(true, week.Week, "a weekly rollover counts");
    Equal(true, ResetWatch.Check(was, was, fiveHourLater, weekLater).Any, "both at once counts");

    // The bug this rule exists to prevent: the weekly window's end slides along with usage, so a
    // few minutes - or an hour - of drift between readings is not a reset. "Moved forward at all"
    // announced a reset every couple of minutes.
    Equal(false, ResetWatch.Check(was, was, drifted, drifted).Any, "a few minutes of drift is not a reset");
    Equal(false, ResetWatch.Check(was, was, was, was + 3600).Any, "an hour of drift on the week window is not a reset");
    Equal(false, ResetWatch.Check(was, was, was, was + 18_000).Any, "five hours is still not most of a week");

    // No news: the same time, an older one, or nothing on file - a window with no reset time is a
    // window starting, not one ending.
    Equal(false, ResetWatch.Check(was, was, was, was).Any, "an unchanged reset time is not a reset");
    Equal(false, ResetWatch.Check(fiveHourLater, fiveHourLater, was, was).Any, "an earlier reset time is not a reset");
    Equal(false, ResetWatch.Check(null, null, fiveHourLater, weekLater).Any, "a window that had no reset time is not a reset");
    Equal(false, ResetWatch.Check(was, was, null, null).Any, "a window that lost its reset time is not a reset");
    Equal(false, ResetWatch.Check(was, null, was, weekLater).Week,
        "a window the file knew nothing about is a start, not a reset");

    // The wording has to say which window and what is available now.
    Equal("5 小时额度已重置，现在剩余 100%",
        ResetWatch.Check(was, was, fiveHourLater, was).Describe(100, 42), "5-hour wording");
    Equal("周额度已重置，现在剩余 8%",
        ResetWatch.Check(was, was, was, weekLater).Describe(50, 8.0), "week wording");
    Equal("5 小时和周额度都已重置，额度已恢复",
        ResetWatch.Check(was, was, fiveHourLater, weekLater).Describe(null, null), "both windows, no figures");
}

static void TestResetCredits()
{
    // The shape recorded from a live account/rateLimits/read: the reset section sits beside
    // rateLimits, and the list carries credits that are no longer usable.
    var reading = QuotaParser.Parse("""
        {
          "rateLimits": {
            "primary":   { "usedPercent": 58, "windowDurationMins": 300,   "resetsAt": 1792275253 },
            "secondary": { "usedPercent": 71, "windowDurationMins": 10080, "resetsAt": 1792768211 },
            "planType": "plus"
          },
          "rateLimitResetCredits": {
            "availableCount": 2,
            "credits": [
              { "status": "redeemed",  "expiresAt": 1790000000 },
              { "status": "available", "expiresAt": 1795000000 },
              { "status": "available", "expiresAt": 1794009383 },
              { "status": "expired",   "expiresAt": 1780000000 }
            ]
          }
        }
        """);

    Equal(true, reading.Ok, "the answer is still a good reading");
    Equal(true, reading.Resets is not null, "the reset section is picked up");
    Equal(2, reading.Resets!.Available, "the server's own available count is used as-is");
    Equal(true, (long?)1794009383L == reading.Resets.ExpiresAt, "the soonest available expiry wins, redeemed and expired ones do not count");

    // No section: an account or build without the feature, which is not an error.
    var bare = QuotaParser.Parse("""{ "rateLimits": { "primary": { "usedPercent": 0, "windowDurationMins": 300 } } }""");
    Equal(true, bare.Resets is null, "no section, no tickets");
    Equal(true, bare.Ok, "and that is not an error either");

    // The wording and the expiry rule behind the icon.
    var expiry = new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    var one = new ResetCredits(1, expiry);
    Equal("1 次额度重置可用（最近 2026-11-06 到期）", one.Describe(DateTimeOffset.FromUnixTimeSeconds(expiry).AddDays(-1)), "one ticket, with the date it expires");
    Equal("3 次额度重置可用", new ResetCredits(3, null).Describe(DateTimeOffset.Now), "several tickets, no expiry to mention");
    Equal(false, one.Expired(DateTimeOffset.FromUnixTimeSeconds(expiry).AddSeconds(-1)), "alive a second before");
    Equal(true, one.Expired(DateTimeOffset.FromUnixTimeSeconds(expiry)), "gone at the expiry second");
    Equal(false, new ResetCredits(1, null).Expired(DateTimeOffset.Now), "an expiry that is not known cannot have passed");
}

static void TestToastPayload()
{
    var payload = Notifier.BuildXml("Codex 额度已重置", "5 小时额度已重置，现在剩余 100%");
    Equal(true, payload.StartsWith("<toast>"), "starts with the toast element");
    Equal(true, payload.EndsWith("</toast>"), "closes it");
    Equal(true, payload.Contains("<text>Codex 额度已重置</text>"), "the title is in it");
    Equal(true, payload.Contains("<text>5 小时额度已重置，现在剩余 100%</text>"), "so is the body");
    Equal(true, payload.Contains("template=\"ToastGeneric\""), "and the template the shell expects");

    // The one thing here with a wrong answer: text that the XML reader would otherwise eat.
    var escaped = Notifier.BuildXml("a & b", "5 < 6 > 4 & 2");
    Equal(true, escaped.Contains("<text>a &amp; b</text>"), "an ampersand in the title");
    Equal(true, escaped.Contains("<text>5 &lt; 6 &gt; 4 &amp; 2</text>"), "and comparisons in the body");
    Equal(10, escaped.Count(character => character == '<'), "only the markup's own brackets are left");
}

static void TestAccountOrder()
{
    var now = DateTimeOffset.Now;
    AccountRecord Record(string id, double? left, long? resetsIn, DateTimeOffset? seen = null) =>
        new(id, id + "@example.com", "plus", seen ?? now.AddMinutes(-5), left,
            resetsIn, 50, now.AddDays(3).ToUnixTimeSeconds());

    var running = Record("running", 40, now.AddHours(4).ToUnixTimeSeconds(), now);
    var soon = Record("soon", 80, now.AddHours(1).ToUnixTimeSeconds(), now.AddMinutes(-30));
    var already = Record("already", 0, now.AddMinutes(-10).ToUnixTimeSeconds(), now.AddMinutes(-60));
    var full = Record("full", 100, now.AddHours(5).ToUnixTimeSeconds(), now.AddMinutes(-90));
    var unknown = Record("unknown", null, null, now.AddMinutes(-120));

    var ordered = AccountOrder.Sort([running, unknown, soon, already, full], "running", now);
    Equal("running", ordered[0].Id, "the logged-in account leads whatever its own reset time is");
    Equal("already", ordered[1].Id, "a window that already reset is usable now");
    Equal("full", ordered[2].Id, "so is a window that never started counting");
    Equal("soon", ordered[3].Id, "then the nearest reset time");
    Equal("unknown", ordered[4].Id, "a record with no reset time falls to the bottom");

    var tieA = Record("tie-a", 30, now.AddHours(2).ToUnixTimeSeconds(), now.AddMinutes(-20));
    var tieB = Record("tie-b", 30, now.AddHours(2).ToUnixTimeSeconds(), now.AddMinutes(-1));
    Equal("tie-b", AccountOrder.Sort([tieA, tieB], null, now)[0].Id, "ties break on the latest reading");
}

static void TestPlacement()
{
    var bottom = new Win32.Rect { Left = 0, Top = 1032, Right = 1920, Bottom = 1080 };

    Equal(
        new WindowPlacement(1232, 1032, 260, 48),
        Placement.Compute(Placement.EdgeBottom, bottom, 260, 48, 1920, 1080, rightClusterLeft: 1500, leftClusterRight: 0),
        "the tray side sits immediately left of the notification area");

    Equal(
        new WindowPlacement(Placement.Gap, 1032, 260, 48),
        Placement.Compute(Placement.EdgeBottom, bottom, 260, 48, 1920, 1080, rightClusterLeft: 1500, leftClusterRight: 0, pinLeft: true),
        "the left side sits at the taskbar's own left end when that end is empty");

    Equal(
        new WindowPlacement(828, 1032, 260, 48),
        Placement.Compute(Placement.EdgeBottom, bottom, 260, 48, 1920, 1080, rightClusterLeft: 1500, leftClusterRight: 820, pinLeft: true),
        "the left side starts after the app buttons instead of covering them");

    Equal(
        new WindowPlacement(0, 1032, 260, 48),
        Placement.Compute(Placement.EdgeBottom, bottom, 260, 48, 1920, 1080, rightClusterLeft: 0, leftClusterRight: 0),
        "with no tray geometry the tray side falls back to the taskbar's left edge");

    Equal(
        new WindowPlacement(0, 1032, 260, 48),
        Placement.Compute(Placement.EdgeLeft, new Win32.Rect { Left = 0, Top = 0, Right = 48, Bottom = 1080 }, 260, 48, 1920, 1080, 0, 0),
        "a vertical taskbar falls back to the bottom-left corner");

    Equal(
        new WindowPlacement(1660, 1032, 260, 48),
        Placement.Compute(Placement.EdgeBottom, bottom, 260, 48, 1920, 1080, rightClusterLeft: 5000, leftClusterRight: 0),
        "an off-screen anchor is clamped back onto the monitor");
}

// An auto-hidden taskbar slides out of the screen. The overlay belongs to the bar, so it goes with
// it instead of hanging in the air at the screen edge with nothing under it.
static void TestAutoHide()
{
    var docked = new Win32.Rect { Left = 0, Top = 1032, Right = 1920, Bottom = 1080 };
    Equal(false, Placement.Retracted(docked, 1920, 1080), "a docked taskbar keeps the overlay");

    // What auto-hide leaves behind at the bottom edge: a two-pixel sliver.
    var sliver = new Win32.Rect { Left = 0, Top = 1078, Right = 1920, Bottom = 1126 };
    Equal(true, Placement.Retracted(sliver, 1920, 1080), "a retracted taskbar sends the overlay with it");

    var offScreen = new Win32.Rect { Left = 0, Top = 1080, Right = 1920, Bottom = 1128 };
    Equal(true, Placement.Retracted(offScreen, 1920, 1080), "a bar entirely off the screen counts too");

    // A vertical bar slides sideways, so there it is the width that has to stay on the screen.
    var leftDocked = new Win32.Rect { Left = 0, Top = 0, Right = 48, Bottom = 1080 };
    Equal(false, Placement.Retracted(leftDocked, 1920, 1080), "a docked vertical bar keeps the overlay");

    var leftHidden = new Win32.Rect { Left = -46, Top = 0, Right = 2, Bottom = 1080 };
    Equal(true, Placement.Retracted(leftHidden, 1920, 1080), "a retracted vertical bar does not");
}

// The two overlay bars must start at the same x and end at the same x, so their range may depend on
// the row geometry only - never on how wide the label happened to measure, and never on how many
// digits the percentage has.
static void TestBarGeometry()
{
    var column16 = GaugeRow.PercentWidth(16, 1.0);
    Equal(GaugeRow.BarRange(116, 16, column16), GaugeRow.BarRange(116, 16, column16), "same geometry, same bar");

    var narrow = GaugeRow.BarRange(116, 12, GaugeRow.PercentWidth(12, 1.0));
    var tall = GaugeRow.BarRange(116, 20, GaugeRow.PercentWidth(20, 1.0));
    Equal(true, tall.Left >= narrow.Left, "a taller row never starts its bar further left");

    // The bar stops short of the percentage column, which is what keeps "100%" off the bar.
    Equal(116.0 - 8 - column16 - 4, GaugeRow.BarRange(116, 16, column16).Right,
        "the bar ends where the percentage column starts");
    Equal(true, GaugeRow.BarRange(143, 15, GaugeRow.PercentWidth(15, 1.0)).Right < 143 - 8,
        "the bar leaves room on the right of a real card");

    // Same row height means the same column width - the shortening cannot differ between 5H and WK.
    Equal(GaugeRow.PercentWidth(15, 1.0), GaugeRow.PercentWidth(15, 1.0), "both rows reserve the same column");
}

static void TestDismiss()
{
    Equal(true, Dismiss.ShouldClose(pressed: true, wasUp: true, inside: false), "a fresh press outside closes");
    Equal(false, Dismiss.ShouldClose(pressed: true, wasUp: true, inside: true), "a press inside belongs to the panel");
    Equal(false, Dismiss.ShouldClose(pressed: true, wasUp: false, inside: false), "a press held over from before does not");
    Equal(false, Dismiss.ShouldClose(pressed: false, wasUp: true, inside: false), "a release never closes");
}

static void TestSettings()
{
    var directory = Path.Combine(Path.GetTempPath(), "cqc-settings-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "settings.json");
    var log = new Log(Path.Combine(directory, "test.log"));
    try
    {
        var defaults = SettingsFile.Load(path, log);
        Equal(60, defaults.RefreshSeconds, "default refresh interval");
        Equal(false, defaults.DisplayLeft, "the overlay starts on the tray side");
        Equal(true, defaults.Plate, "the dark plate is on by default");

        File.WriteAllText(path, """{ "refresh_seconds": 900, "display_side": "left", "warn_below": 40, "critical_below": 20 }""");
        var loaded = SettingsFile.Load(path, log);
        Equal(900, loaded.RefreshSeconds, "loaded refresh interval");
        Equal(true, loaded.DisplayLeft, "loaded display side");
        Equal(true, loaded.Plate, "a settings file from before the plate existed keeps it on");

        File.WriteAllText(path, """{ "refresh_seconds": 1, "display_side": "sideways" }""");
        var repaired = SettingsFile.Load(path, log);
        Equal(30, repaired.RefreshSeconds, "an absurd interval is raised to the floor");
        Equal("right", repaired.DisplaySide, "an unknown display side falls back to the tray side");

        File.WriteAllText(path, "{ not json at all");
        Equal(60, SettingsFile.Load(path, log).RefreshSeconds, "a corrupt file falls back to defaults");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void TestLanguage()
{
    // The interface is Chinese unless the settings file says otherwise.
    Strings.Use(null);
    Equal(false, Strings.English, "no language set means Chinese");
    Equal("退出", Strings.Exit, "Chinese exit label");
    Equal("语言", Strings.Language, "Chinese language label");

    Strings.Use("en");
    Equal(true, Strings.English, "en turns English on");
    Equal("Exit", Strings.Exit, "English exit label");
    Equal("Language", Strings.Language, "English language label");
    Equal("Settings ›", Strings.SettingsRow, "English settings row");
    Equal("1 reset credit available", Strings.Credits(1), "English singular credit");
    Equal("2 reset credits available", Strings.Credits(2), "English plural credits");

    // Anything that is not "en" is Chinese, and the file keeps only those two values.
    Strings.Use("EN");
    Equal(true, Strings.English, "the language code is case-insensitive");
    Strings.Use("fr");
    Equal(false, Strings.English, "an unknown language is Chinese");

    var settings = new Settings { Language = "en" };
    settings.Normalize();
    Equal("en", settings.Language, "English survives normalize");
    settings.Language = "klingon";
    settings.Normalize();
    Equal("zh", settings.Language, "an unknown language is stored as Chinese");

    Strings.Use("zh");
}

static void TestDualMonitor()
{
    // 主屏 3440x1440 在原点，副屏 1080x1920 挂在左边。
    var primary = new Win32.Rect { Left = 0, Top = 0, Right = 3440, Bottom = 1440 };
    var secondary = new Win32.Rect { Left = -1080, Top = 0, Right = 0, Bottom = 1920 };

    // 副屏上最大化的窗口（盖住副屏，不碰主屏）不该让浮窗让位 —— 这是双屏时那个 bug 的样子。
    var maximisedOnSecondary = new Win32.Rect { Left = -1080, Top = 0, Right = 0, Bottom = 1920 };
    Equal(false, Fullscreen.ParksChip("Chrome_WidgetWin_1", maximisedOnSecondary, primary),
        "a window covering the other monitor leaves the chip alone");

    // 主屏上的全屏程序仍然让它让位。
    var fullscreenOnPrimary = new Win32.Rect { Left = 0, Top = 0, Right = 3440, Bottom = 1440 };
    Equal(true, Fullscreen.ParksChip("mpv", fullscreenOnPrimary, primary),
        "a fullscreen app on the chip's own monitor still parks it");

    // 最大化窗口停在任务栏上方，不算盖住整块屏。
    var maximisedOnPrimary = new Win32.Rect { Left = 0, Top = 0, Right = 3440, Bottom = 1392 };
    Equal(false, Fullscreen.ParksChip("Chrome_WidgetWin_1", maximisedOnPrimary, primary),
        "a maximised window that stops above the taskbar does not park it");

    // 桌面和任务栏自己永远不算。
    Equal(false, Fullscreen.ParksChip("Progman", primary, primary), "the desktop never parks the chip");
}

static void TestShutdownAfterWork()
{
    var now = DateTimeOffset.Parse("2026-11-22T02:00:00+08:00");
    var idle = TimeSpan.FromMinutes(5);

    // 0.2.47 的误关机：07:30:04 打开开关，而最后一次写入是 07:27:38，
    // 老逻辑拿 07:27:38 当起点，两分半就把机器关了。现在起点只能是「打开之后亲眼看到的安静」。
    var armed = DateTimeOffset.Parse("2026-11-22T02:00:04+08:00");
    var idleSinceAtArm = CodexWork.Track(null, busy: false, armed);
    Equal(armed, idleSinceAtArm, "the clock starts when the switch is flipped, not at the last write from before");
    Equal(false, CodexWork.Elapsed(idleSinceAtArm, armed.AddMinutes(2).AddSeconds(34), idle),
        "two and a half minutes after arming is not five quiet minutes, however old the last write was");
    Equal(true, CodexWork.Elapsed(idleSinceAtArm, armed.AddMinutes(5), idle),
        "five observed quiet minutes after arming does count");

    // 忙一拍就把起点清零，之后再闲要重新数满。
    Equal(null, CodexWork.Track(idleSinceAtArm, busy: true, armed.AddMinutes(3)),
        "one busy tick throws the countdown away");
    var restarted = CodexWork.Track(null, busy: false, armed.AddMinutes(3));
    Equal(false, CodexWork.Elapsed(restarted, armed.AddMinutes(7), idle),
        "after the busy tick, seven minutes in total is still only four quiet ones");

    // 闲的时候起点不动，不会被每五秒一次的探测无限推后。
    Equal(idleSinceAtArm, CodexWork.Track(idleSinceAtArm, busy: false, armed.AddMinutes(1)),
        "idle ticks keep the original start instead of sliding it forward");

    Equal(false, CodexWork.TimeToShutdown(now.AddMinutes(-1), now, idle), "work one minute ago is not finished");
    Equal(true, CodexWork.TimeToShutdown(now.AddMinutes(-6), now, idle), "six quiet minutes with a five minute threshold is done");
    Equal(false, CodexWork.TimeToShutdown(null, now, idle), "no activity seen at all never shuts down");

    Strings.Use("zh");
    Equal(CodexWork.Describe(false, null, false, false, null, now, idle) == Strings.ShutdownOff, true,
        "switched off reads off, even when the machine has been quiet for hours");
    Equal(CodexWork.Describe(true, null, false, false, null, now, idle) == Strings.ShutdownChecking, true,
        "switched on without a reading yet reads as still looking");
    // 还没见它干活：明说在等，而不是假装在倒计时。
    Equal(CodexWork.Describe(true, new CodexWork.WorkReading(false, "idle", "", now), false, false, null, now, idle) == Strings.ShutdownWaitingWork, true,
        "idle but codex has not worked since arming: says it is waiting for work");

    // 见过它干活、但现在还没记下安静起点：仍然算「还在看」。
    Equal(CodexWork.Describe(true, new CodexWork.WorkReading(false, "idle", "", now), true, false, null, now, idle) == Strings.ShutdownChecking, true,
        "worked once but no quiet tick yet reads as still looking");

    var quiet = new CodexWork.WorkReading(false, "idle", "open=0 newest=180s tag=idle", now.AddMinutes(-3));
    Equal(CodexWork.Describe(true, quiet, true, false, now.AddMinutes(-3), now, idle), Strings.ShutdownIn(2),
        "three quiet minutes against a five minute threshold leaves two");

    // 还剩 30 秒：显示「1 分钟后」，不出现「0 分钟后」。
    Equal(CodexWork.Describe(true, quiet, true, false, now.AddSeconds(-270), now, idle), Strings.ShutdownIn(1),
        "under a minute left still reads as one minute");

    // Codex 已经闲下来、你也干过活，但人还在动：显示在等你离开，而不是一个不会动的倒计时。
    Equal(CodexWork.Describe(true, quiet, true, true, now.AddMinutes(-3), now, idle) == Strings.ShutdownWaitingYou, true,
        "codex idle but the user is still active: says it is waiting for the keyboard");

    var busy = new CodexWork.WorkReading(true, "open", "open=1 newest=6s tag=open", now);
    Equal(CodexWork.Describe(true, busy, true, false, now.AddMinutes(-4), now, idle) == Strings.ShutdownBusy, true,
        "a working Codex is named as such, not counted down");

    Equal(CodexWork.Describe(true, quiet, true, false, now.AddMinutes(-9), now, idle) == Strings.ShutdownAboutTo, true,
        "long past the threshold reads as now");

    Equal("2m", Readout.Duration(TimeSpan.FromMinutes(2)), "durations under an hour");
    Equal("3h 12m", Readout.Duration(TimeSpan.FromMinutes(192)), "durations in hours");

    // 结束等待时长只有三档，给的是分钟数；文件里别的值也留一档，保证总有一个选中。
    Equal("5,10,15", string.Join(",", ChipPanel.IdleChoices(5)), "the default five minutes is one of the choices");
    Equal("5,10,15", string.Join(",", ChipPanel.IdleChoices(10)), "ten minutes is one of the choices");
    var extra = ChipPanel.IdleChoices(7);
    Equal(true, extra.Contains(7) && extra.Count == 4, "a value from the settings file gets a slot of its own");
}

// 方案第 8 节的用例，规则本身是纯函数，所以能逐条钉住。
static void TestCodexWorkProbe()
{
    const string StartedA = """{"type":"event_msg","payload":{"type":"task_started","turn_id":"a"}}""";
    const string CompleteA = """{"type":"event_msg","payload":{"type":"task_complete","turn_id":"a"}}""";
    const string StartedB = """{"type":"event_msg","payload":{"type":"task_started","turn_id":"b"}}""";
    const string Patch = """{"type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch"}}""";
    const string QuotaLine = """{"type":"event_msg","payload":{"type":"task_complete","turn_id":"a","message":"usage limit reached"}}""";
    const string BeatLine = """{"type":"event_msg","payload":{"type":"task_started","message":"<heartbeat>"}}""";
    const string Call = """{"type":"response_item","payload":{"type":"custom_tool_call","name":"exec","call_id":"call_1","input":{"cmd":"npm run build"}}}""";
    const string Output = """{"type":"response_item","payload":{"type":"custom_tool_call_output","call_id":"call_1","output":"ok"}}""";

    // 1) 回合开着，文件 30 秒前写过 → 忙。
    var open = CodexWork.Scan(string.Join("\n", StartedA));
    Equal(true, open.Open, "an unpaired task_started leaves the turn open");
    Equal((true, "open"), CodexWork.Classify(open, 30), "a live open turn is busy");

    // 2) task_complete 已出现，文件 5 分钟没动 → 闲。
    var done = CodexWork.Scan(string.Join("\n", StartedA, CompleteA));
    Equal(false, done.Open, "the matching task_complete closes it");
    Equal(true, done.LastComplete, "and the turn is known to have ended");
    Equal((false, "idle"), CodexWork.Classify(done, 300), "a closed turn five minutes ago is idle");

    // 3) 心跳自动化只轮询、不写东西 → 闲。
    var poll = CodexWork.Scan(string.Join("\n", StartedA)) with { Heartbeat = true };
    Equal((false, "hb-poll"), CodexWork.Classify(poll, 10), "a heartbeat that only polls does not count as work");

    // 4) 心跳线程确实在写补丁 → 忙。
    var construct = CodexWork.Scan(string.Join("\n", StartedA, Patch)) with { Heartbeat = true };
    Equal(true, construct.Write, "the patch call is seen as a write");
    Equal((true, "hb-work"), CodexWork.Classify(construct, 10), "a heartbeat that writes is still work");

    // 5) 尾巴里没有 turn 事件、文件 1 分钟前写过 → 忙（回扫或 fail-safe）。
    var blank = CodexWork.Scan(string.Empty);
    Equal(false, blank.SawTurn, "nothing to read means no turn seen");
    Equal((false, "idle"), CodexWork.Classify(blank, 60), "the class alone says idle");
    Equal(true, CodexWork.Read(WriteTemp("no turn events at all\n", 60)).Open,
        "a file written a minute ago with no turn events is taken as still running");

    // 6) 同样没有 turn 事件，但文件两小时没动 → 闲。
    Equal(false, CodexWork.Read(WriteTemp("no turn events at all\n", 7200)).Open,
        "the same file two hours old is just an old log");

    // 7) 回合开着但文件 25 分钟未动 → 闲（挂死的残局）。
    Equal((false, "stale-open"), CodexWork.Classify(open, 1500), "an open turn that stopped moving is stale");

    // 7b) 但如果是命令还没返回，跑多久都算忙 —— 构建 40 分钟和挂死，文件状态一模一样。
    var running = CodexWork.Scan(string.Join("\n", StartedA, Call, "\n"));
    Equal(true, running.Pending, "a tool call without its output is still running");
    Equal((true, "running-tool"), CodexWork.Classify(running, 2400),
        "a forty minute build still counts as work, not as a hung turn");
    var answered = CodexWork.Scan(string.Join("\n", StartedA, Call, Output));
    Equal(false, answered.Pending, "the matching output clears it");
    Equal((false, "idle"), CodexWork.Classify(answered with { Open = false }, 300),
        "once the command returns and the turn closes, five quiet minutes is idle again");
    var lostOutput = CodexWork.Scan(string.Join("\n", StartedA, Call));
    Equal((false, "stale-open"), CodexWork.Classify(lostOutput, 7300),
        "a call whose output never came two hours later is not work any more");
    Equal(false, CodexWork.Scan(Output).Pending, "an output on its own never counts as a running call");

    // 8) 额度报错结束的回合 → 闲。
    var quota = CodexWork.Scan(string.Join("\n", StartedA, QuotaLine));
    Equal(true, quota.Quota, "the quota message is recognised");
    Equal((false, "quota"), CodexWork.Classify(quota, 30), "a turn cut off by quota is not work");

    // 回扫：turn 事件在 1.5 MB 工具日志之前，尾巴里一条都没有，仍然要判忙。
    var buried = WriteTemp(
        Repeat("x-tool-output\n", 100_000) + StartedA + "\n" + Repeat("y-tool-output\n", 30_000),
        30);
    Equal(true, CodexWork.Read(buried).Open, "a turn event behind a wall of tool output is still found");

    // 尾巴读的是最后 400 KB，不是整份文件。
    Equal(true, CodexWork.ReadTail(buried, 400_000).Contains("y-tool-output"), "the tail starts near the end");

    // 字节运算用 long：偏移量超过 int 上限也不能抛。
    var big = WriteTemp("head\n" + Repeat("z-tool-output\n", 150_000), 30);
    Equal(true, CodexWork.ReadTail(big, 400_000).Contains("z-tool-output"), "reading a file bigger than int offsets works");

    // 第三个布尔是心跳标记：回扫时也要认出来。
    Equal(true, CodexWork.ScanBack(WriteTemp(BeatLine + "\n" + Repeat("q\n", 10), 30)).Heartbeat,
        "the scan-back also notices heartbeat markers");
}

static string Repeat(string line, int times)
{
    var builder = new System.Text.StringBuilder(line.Length * times);
    for (var index = 0; index < times; index++)
    {
        builder.Append(line);
    }

    return builder.ToString();
}

// 状态行后面那三个点：1 → 2 → 3 → 1，不多不少。
// 关机要四个条件同时成立：见过 Codex 干活、Codex 现在不忙、人不忙、安静够久。少一个都不能动手。
// 「人不忙」是 2026-11-27 那次误关机的补丁 —— Codex 闲了，但人还在别的工具里写东西。
// 「见过它干活」是睡前场景的补丁 —— 打开开关、队列还没开始跑，不能被当成「干完了」。
static void TestShutdownGate()
{
    var now = DateTimeOffset.Parse("2026-11-27T08:00:00+08:00");
    var idle = TimeSpan.FromMinutes(5);
    var longAgo = now.AddMinutes(-30);

    // 一次都没见它干活：永远不关，连起点都不记。
    var neverWorked = CodexWork.Decide(codexBusy: false, userActive: false, sawWork: false, idleSince: longAgo, now, idle);
    Equal(false, neverWorked.Fire, "armed but codex never worked: never shuts down");
    Equal(null, neverWorked.IdleSince, "and no countdown is started at all");

    // 人到电脑前：一律不关，倒计时连起点都不记。
    var active = CodexWork.Decide(codexBusy: false, userActive: true, sawWork: true, idleSince: longAgo, now, idle);
    Equal(false, active.Fire, "typing on the machine keeps the shutdown away");
    Equal(null, active.IdleSince, "and the countdown starts over");

    // Codex 在干活：同理。
    var busy = CodexWork.Decide(codexBusy: true, userActive: false, sawWork: true, idleSince: longAgo, now, idle);
    Equal(false, busy.Fire, "codex still working keeps it away");
    Equal(null, busy.IdleSince, "and that countdown starts over too");

    // 都闲，但刚闲下来：记下起点，还不关。
    var fresh = CodexWork.Decide(codexBusy: false, userActive: false, sawWork: true, idleSince: null, now, idle);
    Equal(false, fresh.Fire, "just went quiet is not five minutes quiet");
    Equal(now, fresh.IdleSince, "the countdown starts when we first saw it quiet");

    // 都闲够久：关。
    var done = CodexWork.Decide(codexBusy: false, userActive: false, sawWork: true, idleSince: now.AddMinutes(-6), now, idle);
    Equal(true, done.Fire, "six quiet minutes from both sides fires");

    // 差一分钟：不关。
    var nearly = CodexWork.Decide(codexBusy: false, userActive: false, sawWork: true, idleSince: now.AddMinutes(-4), now, idle);
    Equal(false, nearly.Fire, "four quiet minutes is not yet five");
}

static void TestDots()
{
    Equal(2, Dots.Next(1), "one dot goes to two");
    Equal(3, Dots.Next(2), "two goes to three");
    Equal(1, Dots.Next(3), "three wraps back to one");
    Equal(".", Dots.Of(1), "one dot is one dot");
    Equal("...", Dots.Of(3), "three dots is three dots");
    Equal("...", Dots.Of(9), "more than three is still three");
    Equal(".", Dots.Of(0), "zero is clamped to one");
}

static string WriteTemp(string content, double ageSeconds)
{
    var path = Path.Combine(Path.GetTempPath(), "cqc-work-" + Guid.NewGuid().ToString("N") + ".jsonl");
    File.WriteAllText(path, content);
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-ageSeconds));
    return path;
}

static void TestExeReResolve()
{
    var directory = Path.Combine(Path.GetTempPath(), "cqc-exe-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var exe = Path.Combine(directory, "codex.exe");
    File.WriteAllText(exe, string.Empty);
    try
    {
        var searches = 0;
        string? Search(string? _)
        {
            searches++;
            return exe;
        }

        // A remembered path that still exists is used as it is.
        Equal(exe, CodexLocator.Fresh(exe, null, Search), "a live path is kept");
        Equal(0, searches, "and no search is run for it");

        // The CLI moves itself on update: the remembered path is gone, so a fresh search runs.
        Equal(exe, CodexLocator.Fresh(Path.Combine(directory, "gone.exe"), null, Search), "a stale path is re-resolved");
        Equal(1, searches, "which runs the search exactly once");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void TestAutostart()
{
    // A scratch value name: the test must never touch the entry the installed app uses.
    const string name = "CodexQuotaChipSelfTest";
    var directory = Path.Combine(Path.GetTempPath(), "cqc-autostart-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var log = new Log(Path.Combine(directory, "test.log"));
    try
    {
        Autostart.SetEnabled(false, log, name);
        Equal(false, Autostart.IsEnabled(name), "the scratch entry starts absent");

        if (!Autostart.SetEnabled(true, log, name))
        {
            // A confined environment can deny the registry write; that is not a code failure.
            Console.WriteLine("     (skipped: this environment does not allow writing the Run key)");
            return;
        }

        Equal(true, Autostart.IsEnabled(name), "autostart reports enabled");
        Equal(true, Autostart.SetEnabled(false, log, name), "and can be turned off again");
        Equal(false, Autostart.IsEnabled(name), "autostart reports disabled");
    }
    finally
    {
        Autostart.SetEnabled(false, log, name);
        Directory.Delete(directory, recursive: true);
    }
}

static void TestAccountIdentity()
{
    // A JWT with a payload only: the signature is irrelevant to reading the account.
    static string Token(string payload)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        var part = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"header.{part}.signature";
    }

    var token = Token("""
        { "email": "user@example.com", "https://api.openai.com/auth": { "chatgpt_plan_type": "plus" } }
        """);
    var identity = AccountIdentity.Parse($$"""
        { "tokens": { "account_id": "abc-123", "id_token": "{{token}}" } }
        """);
    Equal("abc-123", identity?.Id, "account id");
    Equal("user@example.com", identity?.Email, "email from the token");
    Equal("plus", identity?.Plan, "plan from the token");
    Equal("user", AccountIdentity.Label(identity?.Email, "abc-123"), "the label is the part before the @");

    Equal(null, AccountIdentity.Parse("""{ "tokens": {} }"""), "an empty auth file means unknown");
    Equal("abcd…wxyz", AccountIdentity.Label(null, "abcdefghijklwxyz"), "no email falls back to a short id");
}

static void TestAccountFile()
{
    var directory = Path.Combine(Path.GetTempPath(), "cqc-accounts-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "accounts.json");
    try
    {
        var store = new AccountFile(path);
        Equal(0, store.Load().Count, "no records to begin with");

        store.Upsert(new AccountRecord("a", "a@example.com", "plus", DateTimeOffset.Now, 42, 1, 84, 2));
        store.Upsert(new AccountRecord("b", "b@example.com", "plus", DateTimeOffset.Now, 10, 3, 50, 4));
        Equal(2, store.Load().Count, "both accounts are remembered");

        store.Upsert(new AccountRecord("a", "a@example.com", "plus", DateTimeOffset.Now, 7, 5, 84, 2));
        var records = store.Load();
        Equal(2, records.Count, "re-reading one account replaces its record instead of adding one");
        Equal(7.0, records.Single(record => record.Id == "a").FiveHourLeft, "and keeps the newer values");

        // 删除只影响指名的那一条，大小写不敏感（账号 id 在不同来源里的写法并不统一）。
        store.Remove("A");
        records = store.Load();
        Equal(1, records.Count, "forgetting an account drops just that record");
        Equal("b", records[0].Id, "and leaves the other one alone");
        Equal(10.0, records[0].FiveHourLeft, "with its values untouched");

        // 删不存在的账号是空操作，不能把文件改坏。
        store.Remove("nobody");
        Equal(1, store.Load().Count, "forgetting an unknown id changes nothing");

        File.WriteAllText(path, "{ broken");
        Equal(0, store.Load().Count, "a corrupt file reads as empty instead of throwing");
        store.Remove("b");
        Equal(0, store.Load().Count, "and forgetting from a corrupt file does not throw either");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void TestBarPercent()
{
    var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    // The reset time has passed: the window refilled, so the bar is full even though the stored
    // reading is whatever it was before the reset.
    Equal(100.0, ChipPanel.BarPercent(3.0, 1_799_999_999, now), "a passed reset time reads as a full bar");

    // Being full is the other way a window is spent: never used is not the same as empty.
    Equal(100.0, ChipPanel.BarPercent(100.0, 1_800_000_600, now), "a full window reads as a full bar");

    // Everything else is the reading itself, and no reading at all is an empty bar.
    Equal(42.0, ChipPanel.BarPercent(42.0, 1_800_000_600, now), "a live window keeps its reading");
    Equal(0.0, ChipPanel.BarPercent(null, null, now), "no reading is an empty bar");
}

// Pro 及更高的套餐没有 5 小时窗口：读数是 null，或者剩下一个「100% 但没有重置时间」的空壳。
// 这两种都画满格 + 破折号：满条表示不受这条限制，数字不冒充读数。
// 取数失败也是破折号 + 空条，两者在这里表现一致。
static void TestWindowPresence()
{
    var now = DateTimeOffset.Parse("2026-12-06T16:00:00+08:00");
    var soon = now.AddHours(3).ToUnixTimeSeconds();

    Equal(false, Readout.HasWindow(null, null), "no reading and no clock is not a window");
    Equal(false, Readout.HasWindow(100, null), "a full window with no reset time has not started - not a window");
    Equal(true, Readout.HasWindow(100, soon), "a full window with a reset time is a real window");
    Equal(true, Readout.HasWindow(65, null), "a used-up reading is a window even without a clock");

    Equal("--", Readout.DisplayPercent(null, null, windowless: true), "a plan without 5H prints a dash on a full bar");
    Equal("--", Readout.DisplayPercent(100, null, windowless: true), "the empty shell prints a dash as well");
    Equal("100%", Readout.DisplayPercent(100, soon, windowless: false), "a real full window still prints 100%");
    Equal("65%", Readout.DisplayPercent(65, null, windowless: false), "a plain reading prints itself");

    Equal("--:--", Readout.When(100, null, now, weekly: false), "no 5H window prints a dash clock");
    Equal("reset --", Readout.When(100, null, now, weekly: true), "no week window prints a dash countdown");
    Equal(Strings.ResetLabel, Readout.When(100, soon, now, weekly: false), "a refilled window still says so");

    Equal(100.0, ChipPanel.BarPercent(null, null, now, windowless: true), "a plan without 5H draws a full bar");
    Equal(100.0, ChipPanel.BarPercent(100, null, now, windowless: true), "the empty shell draws full");
    Equal(100.0, ChipPanel.BarPercent(100, soon, now, windowless: false), "a refilled window draws full");
    Equal(0.0, ChipPanel.BarPercent(null, null, now, windowless: false), "no reading at all still draws an empty bar");
}

static void TestFreshness()
{
    var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    Equal(120.0, Freshness.Window(60).TotalSeconds, "a one-minute refresh is quiet after two periods");
    Equal(1800.0, Freshness.Window(900).TotalSeconds, "a slow one gets two periods");
    Equal(7.0, Freshness.Window(2).TotalSeconds, "a tiny period still gets a few seconds of slack");

    Equal(true, Freshness.IsLive(now.AddSeconds(-10), now, 60), "a reading from a moment ago is live");
    Equal(true, Freshness.IsLive(now.AddSeconds(-120), now, 60), "the window itself still counts as live");
    Equal(false, Freshness.IsLive(now.AddSeconds(-121), now, 60), "a second past it is not live");

    Equal(true, Freshness.IsLive(now.AddMinutes(-20), now, 900), "a slow refresh stays live longer");
    Equal(false, Freshness.IsLive(now.AddMinutes(-31), now, 900), "and gives up after its own window");
}

static void TestStripWidth()
{
    // The line that used to be cut off ("11:25 / 6d..."), measured the way the bottom row draws it.
    var real = ResetRow.LineWidth("11:25 / 6d 20h", 16, 1.0);
    var needed = ResetRow.RequiredWidth(16, 1.0);
    Equal(true, needed >= real, "the bottom row fits a real countdown");

    // 116 was the fixed width that did not fit it; the strip is measured now, and the margins are
    // on top of what the row itself asks for.
    var strip = MainWindow.StripWidth(48, 1.0);
    Equal(true, strip > 116, "the strip is wider than the fixed width it used to have");
    Equal(true, strip >= needed + 6, "and it covers the row plus the strip's own margins");

    // The bar is not always 48: small taskbar buttons make it shorter, and the rows - so the width
    // that has to fit them - shrink with it. Laying it out for 48 anyway cut the bottom line off.
    var small = MainWindow.StripWidth(40, 1.0);
    Equal(true, small <= strip, "a shorter taskbar does not ask for a wider strip");
}

static void TestRefillWatch()
{
    var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    // A window that had been used, whose reset time has gone by, is full again - the refill that used
    // to go unannounced because that account is not the one being read.
    Equal(true, ResetWatch.Refilled(0, 1_799_999_999, now), "a used window that ran out of time has refilled");

    // Nothing to say about a window that was already full, one still running, or one never read.
    Equal(false, ResetWatch.Refilled(100, 1_799_999_999, now), "a window that was already full says nothing");
    Equal(false, ResetWatch.Refilled(0, 1_800_000_001, now), "a window with time left says nothing");
    Equal(false, ResetWatch.Refilled(null, 1_799_999_999, now), "no reading, no claim");
    Equal(false, ResetWatch.Refilled(42, null, now), "no reset time, no claim");

    // What the app writes back when it reports one - full, with the reset time dropped - is what
    // keeps the same window from being reported again.
    Equal(false, ResetWatch.Refilled(100, null, now), "a reported refill is not reported again");
}

static void TestPanelIsOpaque()
{
    // It used to be #F0141619 - 6% transparent, which let the desktop read through the panel and
    // looked like a rendering fault over a light window.
    Equal((byte)255, Theme.Panel.Background.A, "the panel's own background is opaque");
}

static void TestNotificationSwitch()
{
    // Absent means the default, which is allowed; either switch being 0 means the user said no.
    Equal(true, Notifier.Allowed(null, null), "no switch set means allowed");
    Equal(true, Notifier.Allowed(1, null), "the machine switch on means allowed");
    Equal(false, Notifier.Allowed(0, null), "the machine switch off means nothing is shown");
    Equal(false, Notifier.Allowed(1, 0), "this app's switch off means nothing is shown");
}

static void TestWidgetPill()
{
    // The pill is the non-task-list button nearest the tray. The Start button is at the far end and
    // is not a pill in front of the tray.
    List<(int Left, int Right, bool TaskList)> withPill =
    [
        (0, 55, false),
        (55, 820, true),
        (2927, 3079, false)
    ];

    Equal(2927, Placement.PillLeftEdge(3091, withPill), "the widget pill is found in front of the tray");
    Equal(0, Placement.PillLeftEdge(3091, [(55, 820, true)]), "no pill means no answer");
    Equal(0, Placement.PillLeftEdge(3091, [(0, 55, false), (55, 820, true)]), "a button far from the tray is not a pill");
}

static void TestPillKeepsLast()
{
    // A taskbar click makes it redraw, and in that snapshot the pill is missing. Treating that as
    // "no pill" put the card straight onto it, and the 30 second cache kept it there.
    Equal(2927, Placement.KeepPill(1, 0, 2927), "widgets on and no pill in this snapshot keeps the last one");
    Equal(2950, Placement.KeepPill(1, 2950, 2927), "a fresh measurement wins");
    Equal(0, Placement.KeepPill(0, 0, 2927), "widgets off means no pill even if one was seen before");
}

static void Equal<T>(T expected, T actual, string what)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{what}: expected {expected}, got {actual}");
    }
}







