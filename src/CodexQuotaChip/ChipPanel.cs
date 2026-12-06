using System.Globalization;
using System.Windows.Input;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Cursors = System.Windows.Input.Cursors;

namespace CodexQuotaChip;

// The right-click panel: a dark rounded card listing every account seen so far, each as a small
// chart, followed by the handful of settings this app has.
//
// Layout rules worth keeping:
//   * The card's own horizontal padding is 4px and every row insets itself by RowInset (12px).
//     That is deliberate: the scroll viewer clips its content at its own edge, so a hover plate
//     can only ever be drawn inside the viewport. With the inset on the rows, a row's plate
//     fills the viewport while its text still lands on the 5H column.
//   * The value column is measured from the widest text the panel will actually show, and the
//     reset column is a star column with a floor, so its right edge lands on the same edge the
//     sliding controls are aligned to.
public sealed class ChipPanel : Border
{
    private const double LabelWidth = 26;
    private const double BarWidth = 66;
    private const double MinValueWidth = 30;
    private const double MinResetWidth = 40;
    private const double RowInset = 12;
    private const double PlateHeight = 8;

    // 账号名右侧那个「悬停才出现的 ×」：直径、与名字的间距，都在这里。槽位按它算，见 BuildAccounts。
    private const double RemoveButtonSize = 14;
    private const double RemoveGap = 6;

    private static readonly FontFamily UiFont = new(TextDrawing.UiFont);

    private readonly StackPanel _rows = new();

    // The same class draws both layers: the card itself, and the settings layer that opens beside
    // it. The settings get a layer of their own so that unfolding them cannot resize - and so
    // cannot move - the card they were opened from.
    private readonly bool _settingsOnly;

    // What the last Fill was told, so the settings layer can rebuild itself without asking again.
    private IReadOnlyList<AccountRecord> _accounts = [];
    private string? _currentId;
    private Settings _settings = new();
    private bool _autostart;
    private readonly Action _refresh;
    private readonly Func<bool> _toggleAutostart;
    private readonly Func<bool> _toggleNotifications;
    private readonly Func<bool> _togglePlate;
    private readonly Action _openSettings;
    private readonly Action<int> _setRefreshSeconds;
    private readonly Action<string> _setDisplaySide;
    private readonly Action<string> _setLanguage;
    private readonly Action<string> _forgetAccount;
    private readonly Func<bool> _toggleShutdown;
    private readonly Action<int> _setShutdownIdle;
    private readonly Func<string> _shutdownStatus;
    private TextBlock? _shutdownText;
    private readonly Action _exit;

    public ChipPanel(
        Action refresh,
        Func<bool> toggleAutostart,
        Func<bool> toggleNotifications,
        Func<bool> togglePlate,
        Action<int> setRefreshSeconds,
        Action<string> setDisplaySide,
        Action<string> setLanguage,
        Action<string> forgetAccount,
        Func<bool> toggleShutdown,
        Action<int> setShutdownIdle,
        Func<string> shutdownStatus,
        Action openSettings,
        Action exit,
        bool settingsOnly = false)
    {
        _forgetAccount = forgetAccount;
        _toggleShutdown = toggleShutdown;
        _setShutdownIdle = setShutdownIdle;
        _shutdownStatus = shutdownStatus;
        _settingsOnly = settingsOnly;
        _refresh = refresh;
        _toggleAutostart = toggleAutostart;
        _toggleNotifications = toggleNotifications;
        _togglePlate = togglePlate;
        _setRefreshSeconds = setRefreshSeconds;
        _setDisplaySide = setDisplaySide;
        _setLanguage = setLanguage;
        _openSettings = openSettings;
        _exit = exit;

        Background = new SolidColorBrush(Theme.Panel.Background);
        BorderBrush = new SolidColorBrush(Theme.Panel.Outline);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(4, 12, 4, 12);
        // No drop shadow: it darkened the desktop around the rounded corners, which reads as a
        // grey block behind the card rather than as a transparent corner.
        // The panel grows with the number of accounts, so keep it on screen and let it scroll.
        MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 80);
        Child = new ScrollViewer
        {
            Content = _rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    // Rebuilt on every open, so numbers and switch states are never stale. Opening always lands on
    // the top page: the second level is for settings, not for staring at.
    public void Fill(IReadOnlyList<AccountRecord> accounts, string? currentId, Settings settings, bool autostart)
    {
        _accounts = accounts;
        _currentId = currentId;
        _settings = settings;
        _autostart = autostart;
        if (_settingsOnly)
        {
            BuildSettings();
            return;
        }

        BuildAccounts();
    }

    // Accounts first, then the two things worth reaching for. Everything that is a setting lives
    // in the column on the right.
    private void BuildAccounts()
    {
        _rows.Children.Clear();

        var now = DateTimeOffset.Now;
        var ordered = AccountOrder.Sort(_accounts, _currentId, now);
        if (ordered.Count == 0)
        {
            var empty = Caption(Strings.NoAccounts, Theme.Panel.Dim, 12);
            // 英文那句更长，让它自己换行，别撑出面板。
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(RowInset, 0, RowInset, 0);
            _rows.Children.Add(empty);
        }

        var valueWidth = MeasureColumn(ordered, now, MinValueWidth, 13, (remaining, resetsAt, at, _) => ValueText(remaining, resetsAt, at));
        var resetWidth = MeasureColumn(ordered, now, MinResetWidth, 12, (remaining, resetsAt, at, weekly) => ResetText(remaining, resetsAt, at, weekly));

        var first = true;
        // 一个账号是一整块（名字行 + 5H + WK + 到期日）。鼠标进到这一块里任意位置，名字行最右边的
        // × 才现形 —— 只认名字那一行的话，用户得先把鼠标精确移上去才知道有得点。
        // × 用 Visibility.Hidden 占着位置：占位就不改变行宽，鼠标进出时面板不会抖动；Hidden 的
        // 元素不参与命中测试，所以没悬停时它既看不见也点不到。当前登录账号不给 × —— 它的记录
        // 下一轮刷新就会写回来，删了等于没删。
        foreach (var account in ordered)
        {
            if (!first)
            {
                _rows.Children.Add(Divider());
            }

            first = false;
            var current = AccountOrder.IsCurrent(account, _currentId);
            var remove = current ? null : RemoveButton(() => _forgetAccount(account.Id));

            var block = new StackPanel { Background = Brushes.Transparent };
            block.Children.Add(AccountHead(
                AccountIdentity.Label(account.Email, account.Id),
                current,
                Freshness.IsLive(account.LastSeenAt, now, _settings.RefreshSeconds),
                new ResetCredits(account.ResetCredits ?? 0, account.ResetCreditsExpireAt),
                now,
                remove));
            block.Children.Add(Metric("5H", account.FiveHourLeft, account.FiveHourResetsAt, now, _settings, weekly: false, valueWidth, resetWidth, windowless: account.FiveHourLeft is null && account.WeekLeft is not null));
            block.Children.Add(Metric("WK", account.WeekLeft, account.WeekResetsAt, now, _settings, weekly: true, valueWidth, resetWidth, windowless: false));
            block.Children.Add(ExpiryRow(account.PlanUntil));

            if (remove is not null)
            {
                block.MouseEnter += (_, _) => remove.Visibility = Visibility.Visible;
                block.MouseLeave += (_, _) => remove.Visibility = Visibility.Hidden;
            }

            _rows.Children.Add(block);
        }

        _rows.Children.Add(Divider());
        _rows.Children.Add(CommandRow(Strings.RefreshNow, _refresh));
        // 工作结束后关机放在一级：它是「现在要不要关机」的决定，不是偏好设置。
        _rows.Children.Add(SwitchRow(Strings.ShutdownRow, _settings.ShutdownAfterWork, _toggleShutdown));
        if (_settings.ShutdownAfterWork)
        {
            _rows.Children.Add(ShutdownStatusRow());
        }
        _rows.Children.Add(CommandRow(Strings.SettingsRow, _openSettings));
        _rows.Children.Add(StarRow());
        _rows.Children.Add(Divider());
        _rows.Children.Add(CommandRow(Strings.Exit, _exit, danger: true));
    }

    private const string RepoUrl = "https://github.com/easerlee/codex-quota-chip";

    // 设置下面这一行：左边 `GitHub ★` 点开仓库，右边固定写版本号。字号、颜色、行内边距都和上面
    // 那几行命令一致，所以行高一样；版本号固定在这一行右下角，位置不随面板内容变。
    private static UIElement StarRow()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var link = Caption("GitHub ★", Theme.Panel.Text, 12.5);
        link.Cursor = Cursors.Hand;
        link.VerticalAlignment = VerticalAlignment.Center;
        link.ToolTip = RepoUrl;
        link.MouseLeftButtonUp += (_, _) => OpenRepo();
        Grid.SetColumn(link, 0);
        grid.Children.Add(link);

        var version = typeof(ChipPanel).Assembly.GetName().Version;
        var stamp = Caption(version is null ? "dev" : $"v{version.ToString(3)}", Theme.Panel.Dim, 10.5);
        stamp.VerticalAlignment = VerticalAlignment.Center;
        stamp.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(stamp, 1);
        grid.Children.Add(stamp);

        // 和 CommandRow 同一个内边距，行高才与上下几行齐平。
        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(RowInset, PlateHeight, RowInset, PlateHeight),
            Background = Brushes.Transparent,
            Child = grid
        };
        row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Theme.Panel.Hover);
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        return row;
    }

    private static void OpenRepo()
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(RepoUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No default browser, no link. There is nothing useful to report from here.
        }
    }

    private void BuildSettings()
    {
        _rows.Children.Clear();
        _rows.Children.Add(SettingRow(Strings.RefreshInterval, IntervalPicker(_settings.RefreshSeconds)));
        // 工作结束后关机的「安静多久算干完」：和刷新间隔同一个三档开关，默认 5 分钟。
        _rows.Children.Add(SettingRow(Strings.ShutdownIdle, IdlePicker(_settings.ShutdownIdleMinutes)));
        _rows.Children.Add(SettingRow(Strings.DisplaySide, new Segmented(
            [Strings.SideLeft, Strings.SideRight], _settings.DisplayLeft ? 0 : 1, index => _setDisplaySide(index == 0 ? "left" : "right"))));
        // The plate the overlay draws under itself: same idea as this panel's own background.
        _rows.Children.Add(SwitchRow(Strings.Plate, _settings.Plate, _togglePlate));
        _rows.Children.Add(AutostartRow(_autostart));
        _rows.Children.Add(SwitchRow(Strings.NotifyOnReset, _settings.NotifyOnReset, _toggleNotifications));
        // 语言放在最后一行：改它会把两层面板整个重建，所以不夹在中间。
        _rows.Children.Add(SettingRow(Strings.Language, new Segmented(
            ["中", "EN"], _settings.English ? 1 : 0, index => _setLanguage(index == 0 ? "zh" : "en"))));
    }

    private UIElement ShutdownStatusRow()
    {
        var status = Caption(_shutdownStatus(), Theme.Panel.Ok, 10.5);
        status.TextAlignment = TextAlignment.Left;
        status.HorizontalAlignment = HorizontalAlignment.Left;
        // 面板开着时倒计时不是死的：主窗口每探一次就把这行改一次，不用整块重建 —— 重建会把账号行
        // 上的悬停状态一起清掉。
        _shutdownText = status;
        var row = new Border
        {
            // 左内边距和命令行走同一个值，四个字的起点就和「刷新当前账号数据」「设置」对齐。
            Padding = new Thickness(RowInset, 0, RowInset, 4),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = status
        };
        // 点一下 = 取消。取消就是把开关关掉，下一拍就不再看它了。
        row.MouseLeftButtonUp += (_, _) => _toggleShutdown();
        return row;
    }

    // 下一拍有新结论时只改这一行的字，不动整个面板。
    public void RefreshShutdownStatus(string text)
    {
        if (_shutdownText is not null)
        {
            _shutdownText.Text = text;
        }
    }

    private Segmented IntervalPicker(int currentSeconds)
    {
        var offered = OfferedIntervals(currentSeconds);
        var labels = offered.Select(seconds => (seconds / 60).ToString()).ToList();
        return new Segmented(labels, offered.IndexOf(currentSeconds), index => _setRefreshSeconds(offered[index]));
    }

    // 1/5/15 minutes, plus whatever is active right now if it came from somewhere else (an
    // edited settings file), so a choice is always highlighted.
    private static List<int> OfferedIntervals(int currentSeconds)
    {
        var offered = new List<int> { 60, 300, 900 };
        if (currentSeconds > 0 && !offered.Contains(currentSeconds))
        {
            offered.Add(currentSeconds);
            offered.Sort();
        }

        return offered;
    }

    // 结束等待时长：5 / 10 / 15 分钟，从分钟数直接成档。文件里的值不在其中时加进来，保证总有一个选中。
    public static List<int> IdleChoices(int currentMinutes)
    {
        var offered = new List<int> { 5, 10, 15 };
        if (currentMinutes > 0 && !offered.Contains(currentMinutes))
        {
            offered.Add(currentMinutes);
            offered.Sort();
        }

        return offered;
    }

    private Segmented IdlePicker(int currentMinutes)
    {
        var offered = IdleChoices(currentMinutes);
        return new Segmented(offered.Select(minutes => minutes.ToString(CultureInfo.InvariantCulture)).ToList(),
            offered.IndexOf(currentMinutes), index => _setShutdownIdle(offered[index]));
    }

    // Sits right after the name of the account that is logged in now, so the rows under it read as
    // "these numbers belong to the live one".
    public static string CurrentMarker => Strings.Current;

    // 每个账号最后一行：订阅到期日（年月日）。只有「这个账号当时是登录状态」才读得到，所以历史账号
    // 在它再次被读到之前显示破折号 —— 不编日期。
    private static UIElement ExpiryRow(long? planUntil)
    {
        var row = Caption(Strings.Expiry(planUntil), Theme.Panel.Dim, 10.5);
        row.Margin = new Thickness(RowInset, 1, RowInset, 6);
        return row;
    }

    // The account name, with that account's reset tickets sitting on the right-hand edge of the
    // row - the same edge the metrics' reset column ends on. A right-aligned strip grows leftwards,
    // so a second ticket lands to the left of the first.
    // remove 不为空时，这一行最右边留一个圆圈 × 的位置（悬停由外层整块控制显隐）。最右边的意思
    // 是和下面 5H/WK 那列时间文字的右边缘对齐 —— 三行共用同一条右边线，看着才是一栏。
    private Grid AccountHead(string name, bool current, bool live, ResetCredits resets, DateTimeOffset now, FrameworkElement? remove)
    {
        var row = new Grid { Margin = new Thickness(RowInset, 6, RowInset, 4) };
        // 圆点、账号名、× 三样东西的纵向中线要对齐：行高先定死，再让每个孩子都居中。
        // 不定行高时，三者各自以「别的孩子撑出来的高度」为准，字号一换就容易看出歪。
        row.MinHeight = 18;
        // 透明而不是「没有背景」：没有背景的 Grid 在空白处不参与命中测试，鼠标停在名字与重置券
        // 之间那一截就收不到 MouseEnter，× 也就不会出现。
        row.Background = Brushes.Transparent;
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            // The link, not the login: green while the app is still hearing from this account,
            // grey once its reading has gone quiet - which is also how a revoked token shows up.
            // Which account is logged in is the marker's job, further right on this row.
            Fill = new SolidColorBrush(live ? Theme.Panel.Ok : Theme.Panel.Idle)
        });

        var label = Caption(name, Theme.Panel.Text, 13);
        label.FontWeight = FontWeights.SemiBold;
        label.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(label);

        if (current)
        {
            // Small and grey: a marker on the name, not a second name competing with it.
            var marker = Caption(CurrentMarker, Theme.Panel.Dim, 11);
            marker.VerticalAlignment = VerticalAlignment.Center;
            marker.Margin = new Thickness(5, 0, 0, 0);
            head.Children.Add(marker);
        }

        Grid.SetColumn(head, 0);
        head.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(head);

        // An expired ticket is one the server no longer counts, so it is not drawn either.
        if (resets.Available > 0 && !resets.Expired(now))
        {
            var tickets = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            for (var index = 0; index < resets.Available; index++)
            {
                tickets.Children.Add(new Image
                {
                    Source = ResetTicket.Value,
                    // The asset is 16x10; drawing it at any other size only softens it.
                    Width = 16,
                    Height = 10,
                    Margin = new Thickness(3, 0, 0, 0),
                    ToolTip = resets.Describe(now)
                });
            }

            // 有 × 时，重置券让出最右那一格，靠 × 的左边摆；两种元素挤在同一格会叠在一起。
            Grid.SetColumn(tickets, 1);
            tickets.Margin = new Thickness(0, 0, remove is null ? 0 : RemoveButtonSize + RemoveGap, 0);
            row.Children.Add(tickets);
        }

        if (remove is not null)
        {
            // 单独一列、宽度固定，隐藏时也占着：于是 × 出现与否，这一行和整块面板的宽度都不变。
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RemoveButtonSize) });
            remove.VerticalAlignment = VerticalAlignment.Center;
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
        }

        return row;
    }

    // 圆圈 ×：平时 Visibility.Hidden（占位、不画、不接鼠标），鼠标进到这个账号整块才显形。
    // 点下去直接删记录，不弹确认 —— 这是自己的历史数据，账号重新登录时还会再记下来。
    private FrameworkElement RemoveButton(Action forget)
    {
        var button = new Grid
        {
            Width = RemoveButtonSize,
            Height = RemoveButtonSize,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Hidden,
            ToolTip = Strings.ForgetAccount
        };
        button.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Stroke = new SolidColorBrush(Theme.Panel.Dim),
            StrokeThickness = 1,
            Fill = Brushes.Transparent
        });
        button.Children.Add(new TextBlock
        {
            Text = "×",
            FontFamily = UiFont,
            FontSize = 9,
            Foreground = new SolidColorBrush(Theme.Panel.Dim),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            // 字形本身偏上一点，往下推 1px 才在圆圈里居中。
            Margin = new Thickness(0, -1, 0, 0)
        });

        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            forget();
        };

        return button;
    }

    // The ticket comes out of the assembly's resources (see the csproj), so a pack URI, loaded
    // once, frozen so it can be reused by every row.
    private static readonly Lazy<BitmapImage> ResetTicket = new(() =>
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Assets/reset-credit.png", UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    });

    private static UIElement Metric(
        string label,
        double? remaining,
        long? resetsAt,
        DateTimeOffset now,
        Settings settings,
        bool weekly,
        double valueWidth,
        double resetWidth,
        bool windowless = false)
    {
        // 套餐没有这一项（Pro 没有 5H）：满格绿条 + 100%，和浮窗上一致。
        var spent = !windowless && Readout.Spent(remaining, resetsAt, now);
        var color = windowless ? Theme.Panel.Ok : Theme.Panel.ForRemaining(remaining, settings);

        var row = new Grid { Margin = new Thickness(RowInset, 2, RowInset, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BarWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(valueWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelText = Caption(label, Theme.Panel.Dim, 12);
        labelText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(labelText, 0);
        row.Children.Add(labelText);

        // A spent window has just refilled, so its bar is full: "已重置" is a label, not an empty
        // chart. A full window is a good window, so it keeps the full-window green.
        var bar = Bar(BarPercent(remaining, resetsAt, now, windowless), spent ? Theme.Panel.Ok : color);
        Grid.SetColumn(bar, 1);
        row.Children.Add(bar);

        var value = Caption(ValueText(remaining, resetsAt, now, windowless), spent ? Theme.Panel.Dim : color, 13);
        value.FontWeight = FontWeights.SemiBold;
        value.VerticalAlignment = VerticalAlignment.Center;
        value.TextAlignment = TextAlignment.Left;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(value, 2);
        row.Children.Add(value);

        var reset = Caption(ResetText(remaining, resetsAt, now, weekly, windowless), Theme.Panel.Dim, 12);
        reset.VerticalAlignment = VerticalAlignment.Center;
        // Right-aligned, so every reset time ends on the same edge as the sliding controls.
        reset.HorizontalAlignment = HorizontalAlignment.Right;
        reset.TextAlignment = TextAlignment.Right;
        reset.TextTrimming = TextTrimming.CharacterEllipsis;
        reset.MinWidth = resetWidth;
        Grid.SetColumn(reset, 3);
        row.Children.Add(reset);

        return row;
    }

    // 没有这一项（Pro 的 5H）按满格显示：表示不受这条限制，而不是「没有数据」。
    private static string ValueText(double? remaining, long? resetsAt, DateTimeOffset now, bool windowless = false) =>
        windowless || !Readout.HasWindow(remaining, resetsAt) ? Readout.Percent(Readout.Unlimited)
        : Readout.Spent(remaining, resetsAt, now) ? Strings.ResetLabel
        : Readout.Percent(remaining);

    private static string ResetText(double? remaining, long? resetsAt, DateTimeOffset now, bool weekly, bool windowless = false) =>
        windowless || !Readout.HasWindow(remaining, resetsAt) ? string.Empty
        : Readout.Spent(remaining, resetsAt, now) ? string.Empty
        : Readout.When(remaining, resetsAt, now, weekly);

    // 没有这一项（Pro 的 5H）画满条绿色：那代表不受限制。
    public static double BarPercent(double? remaining, long? resetsAt, DateTimeOffset now, bool windowless = false) =>
        windowless ? Readout.Unlimited : Readout.BarRemaining(remaining, resetsAt, now, windowless: false);

    // The widest text this panel will show in a column, so the column hugs its content instead
    // of leaving a gap. The same picker feeds the renderer, so the two cannot disagree.
    private static double MeasureColumn(
        IReadOnlyList<AccountRecord> accounts,
        DateTimeOffset now,
        double minimum,
        double size,
        Func<double?, long?, DateTimeOffset, bool, string> pick)
    {
        var brush = new SolidColorBrush(Theme.Panel.Text);
        var widest = minimum;
        foreach (var account in accounts)
        {
            foreach (var text in new[]
                     {
                         pick(account.FiveHourLeft, account.FiveHourResetsAt, now, false),
                         pick(account.WeekLeft, account.WeekResetsAt, now, true)
                     })
            {
                if (text.Length > 0)
                {
                    widest = Math.Max(widest, TextDrawing.Format(text, size, FontWeights.SemiBold, brush, 1.0).Width + 2);
                }
            }
        }

        return Math.Ceiling(widest);
    }

    private static UIElement Bar(double percent, Color color)
    {
        var track = new Border
        {
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Theme.Panel.Track)
        };

        // Star-sized columns give an exact proportional fill without any measuring.
        var fillHost = new Grid();
        fillHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(percent, 0, 100), GridUnitType.Star) });
        fillHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(100 - percent, 0, 100), GridUnitType.Star) });
        var fill = new Border
        {
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(color)
        };
        Grid.SetColumn(fill, 0);
        fillHost.Children.Add(fill);

        var host = new Grid
        {
            Width = BarWidth - 10,
            Height = 7,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        host.Children.Add(track);
        host.Children.Add(fillHost);
        return host;
    }

    // 刷新间隔 and 显示位置 share one shape: the label in the 5H column, the sliding control
    // flush right on the same edge as the reset time column above it.
    private static UIElement SettingRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new Thickness(RowInset, 9, RowInset, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth + BarWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var text = Caption(label, Theme.Panel.Text, 12.5);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    // A command row: the whole row is clickable and highlights on hover. The plate is the row's
    // own background, which spans the viewport, so the text keeps a RowInset margin inside it.
    private static UIElement CommandRow(string text, Action action, bool danger = false)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(RowInset, PlateHeight, RowInset, PlateHeight),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = Caption(text, danger ? Theme.Panel.Fail : Theme.Panel.Text, 12.5)
        };
        row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Theme.Panel.Hover);
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => action();
        return row;
    }

    // The autostart row keeps the label column of the rows above but ends in a switch, with no
    // hover plate: the switch itself is the affordance. The switch takes the state the registry
    // ended up in, not the intent of the click, and the panel stays open so it is seen moving.
    private UIElement AutostartRow(bool autostart) =>
        SwitchRow(Strings.Autostart, autostart, _toggleAutostart);

    private static UIElement SwitchRow(string text, bool on, Func<bool> toggle)
    {
        var control = new Switch(on);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth + BarWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var label = Caption(text, Theme.Panel.Text, 12.5);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);

        var host = new Border
        {
            Padding = new Thickness(RowInset, PlateHeight, RowInset, PlateHeight),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = row
        };
        host.MouseLeftButtonUp += (_, _) => control.Show(toggle());
        return host;
    }

    private static UIElement Divider() => new Border
    {
        Height = 1,
        Margin = new Thickness(RowInset, 8, RowInset, 8),
        Background = new SolidColorBrush(Theme.Panel.Outline)
    };

    private static TextBlock Caption(string text, Color color, double size) => new()
    {
        Text = text,
        FontFamily = UiFont,
        FontSize = size,
        Foreground = new SolidColorBrush(color)
    };
}


