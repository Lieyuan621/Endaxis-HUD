using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Endaxis.Hud.Core;
using SkiaSharp;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow : Window
{
    private const int ThumbnailSize = 72;
    private const double CueRowHeight = 72;
    private static readonly FilePickerFileType HudFiles = new("Endaxis HUD 提示包")
    {
        Patterns = ["*.endaxis-hud"],
    };

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer inputTimer = new() { Interval = TimeSpan.FromMilliseconds(8) };
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly TimeProvider clock;
    private readonly Dictionary<string, Bitmap?> icons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StackPanel> cueViews = new(StringComparer.Ordinal);
    private readonly List<Border> cueAxes = [];
    private readonly Dictionary<string, long> confirmationTimes = new(StringComparer.Ordinal);
    private readonly LegacyKeyboard keyboard;
    private readonly LegacyKeyboard controller;
    private HudPackage? package;
    private HudPlayer? player;
    private HudAction? shownAction;
    private LegacyCueTimeline? cueTimeline;
    private WindowsOverlay? windowsOverlay;
    private WindowsGameInput? windowsGameInput;
    private HudControlToolbar? toolbar;
    private string? packagePath;
    private string? notice;
    private bool hasStarted;
    private bool opened;
    private bool closed;

    public HudWindow() : this(TimeProvider.System) { }

    internal HudWindow(TimeProvider clock, HudDesktopPreferencesStore? settingsStore = null)
    {
        this.clock = clock;
        this.settingsStore = settingsStore;
        keyboard = new LegacyKeyboard(ApplyInput, clock.TimestampFrequency);
        controller = new LegacyKeyboard(ApplyInput, clock.TimestampFrequency);
        InitializeComponent();
        InitializeSettings();
        InitializeCountdown();
        timer.Tick += (_, _) => RenderPlayback();
        inputTimer.Tick += (_, _) =>
        {
            var now = clock.GetTimestamp();
            if (player?.Snapshot() is { IsPlaying: true } state)
            {
                if (windowsGameInput is not null)
                    windowsGameInput.Sample(keyboard, controller, now, useBackgroundKeyboard: !IsActive);
                else
                    keyboard.Tick(now);
                if (state.WaitRemainingMs > 0)
                {
                    keyboard.Reset();
                    controller.Reset();
                }
                else
                {
                    Confirm(player.SampleHeldAttack());
                }
            }
        };
        noticeTimer.Tick += (_, _) =>
        {
            noticeTimer.Stop();
            notice = null;
            RenderPlayback();
        };
        CueStrip.SizeChanged += (_, _) => RenderPlayback();
        SizeChanged += (_, _) =>
        {
            if (manualSize)
                RenderPlayback();
        };
        CueStrip.PointerPressed += OnAttackPressed;
        CueStrip.PointerReleased += OnAttackReleased;
        CueStrip.PointerCaptureLost += (_, _) =>
        {
            if (windowsGameInput is null)
                keyboard.Set(LegacyKey.Attack, false, clock.GetTimestamp());
        };
        DragHandle.PointerPressed += (_, e) =>
        {
            if ((e.Source == DragHandle || e.Source == PlanName) && e.Pointer.IsPrimary &&
                e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        OpenButton.Click += async (_, _) => await OpenPackage();
        CloseButton.Click += (_, _) => Close();
        PlayButton.Click += (_, _) => TogglePlayback();
        BackButton.Click += (_, _) => AdjustPlayback(-250);
        ForwardButton.Click += (_, _) => AdjustPlayback(250);
        LockButton.Click += (_, _) => ToggleClickThrough();
        ResetButton.Click += (_, _) => ResetPlayback();
        ModeButton.Click += (_, _) => ExecutePlayback(current =>
        {
            var mode = current.Snapshot().Mode == HudPlaybackMode.Timed
                ? HudPlaybackMode.Practice : HudPlaybackMode.Timed;
            current.SetMode(mode);
            preferences = preferences with { Mode = mode };
            settingsStore?.Save(preferences);
            hasStarted = false;
            ClearMatches();
        });
        AddHandler(KeyDownEvent, OnHudKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnHudKeyUp, RoutingStrategies.Tunnel);
        Activated += (_, _) => ClearKeyboardInputs();
        Deactivated += (_, _) => ClearKeyboardInputs();
        Opened += (_, _) =>
        {
            if (opened)
                return;
            opened = true;
            windowsOverlay = WindowsOverlay.Attach(
                this, ToggleClickThrough, TogglePlayback, ResetPlayback, AdjustPlayback, ReloadPackage, Close);
            if (windowsOverlay is not null)
            {
                windowsGameInput = new WindowsGameInput();
                toolbar = new HudControlToolbar(this, TogglePlayback, AdjustPlayback, ResetPlayback,
                    ToggleClickThrough, Close, ToggleSettingsPanel);
            }
            LockButton.IsVisible = windowsOverlay is not null;
            OpenCountdown();
            UpdateShortcutStatus();
            RenderPlayback();
        };
        Closing += (_, _) =>
        {
            CloseCountdown();
            SaveWindowSettings();
            toolbar?.Dispose();
            windowsOverlay?.Dispose();
        };
        Closed += (_, _) =>
        {
            closed = true;
            windowsGameInput?.Stop();
            timer.Stop();
            inputTimer.Stop();
            noticeTimer.Stop();
            ClearImages();
        };
        RenderPlayback();
    }

    public void LoadPath(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (TryLoad(stream))
                packagePath = path;
        }
        catch (Exception error) when (IsFileError(error))
        {
            ReportFileError(error);
        }
    }

    public bool TryLoad(Stream stream)
    {
        try
        {
            var next = HudPackage.Read(stream);
            var nextPlayer = new HudPlayer(next, clock, PlaybackOptions());
            nextPlayer.SetMode(preferences.Mode);
            DisarmCountdown();
            package = next;
            player = nextPlayer;
            RefreshCueTimeline();
            CueStrip.IsVisible = true;
            shownAction = null;
            hasStarted = false;
            ClearMatches();
            notice = null;
            ClearImages();
            BuildResourceViews();
            RenderPlayback();
            return true;
        }
        catch (Exception error) when (IsFileError(error))
        {
            ReportFileError(error);
            return false;
        }
    }

    private async Task OpenPackage()
    {
        OpenButton.IsEnabled = false;
        DisarmCountdown();
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开 Endaxis HUD 提示包",
                FileTypeFilter = [HudFiles],
            });
            if (files.Count == 0)
                return;
            await using var stream = await files[0].OpenReadAsync();
            if (TryLoad(stream))
                packagePath = files[0].TryGetLocalPath();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ReportFileError(error);
        }
        finally
        {
            OpenButton.IsEnabled = true;
            UpdateCountdownControls(player?.Snapshot());
        }
    }

    private static bool IsFileError(Exception error) =>
        error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException;

    private void ReportFileError(Exception error)
    {
        notice = $"无法读取提示包：{error.Message}";
        RenderPlayback();
    }

    private void ExecutePlayback(Action<HudPlayer> command)
    {
        if (countdownPicker is not null || player is not { } current)
            return;
        DisarmCountdown();
        notice = null;
        command(current);
        RenderPlayback();
    }

    private void TogglePlayback() => ExecutePlayback(current =>
    {
        if (current.Snapshot().IsPlaying)
        {
            current.Pause();
            ClearHeldInputs();
            SetNotice(current.Snapshot().WaitRemainingMs > 0 ? "已暂停开播倒计时" : "已暂停");
        }
        else
        {
            if (current.Snapshot().IsFinished)
                ClearMatches();
            if (!current.Play())
                SetNotice("这个方案没有可播放的操作。");
            else
            {
                hasStarted = true;
                SetNotice(current.Snapshot().WaitRemainingMs > 0 ? "等待开播" : "正在播放");
            }
        }
    });

    private void ResetPlayback() => ExecutePlayback(current =>
    {
        current.Reset();
        hasStarted = false;
        ClearMatches();
        SetNotice("已回到开头");
    });

    private void ReloadPackage()
    {
        if (countdownPicker is not null || packagePath is not { } path)
            return;
        DisarmCountdown();
        LoadPath(path);
    }

    private void AdjustPlayback(long delta) => ExecutePlayback(current =>
    {
        current.Adjust(delta);
        hasStarted = true;
        ClearMatches();
        var state = current.Snapshot();
        SetNotice(state.IsFinished ? "已到末尾" : state.Mode == HudPlaybackMode.Practice
            ? delta < 0 ? "上一步" : "下一步"
            : delta < 0 ? "已后退 0.25 秒" : "已前进 0.25 秒");
    });

    private void ToggleClickThrough()
    {
        if (countdownPicker is not null || windowsOverlay is not { } native)
            return;
        if (!native.ToggleClickThrough())
        {
            notice = "无法切换鼠标穿透。";
        }
        else
        {
            notice = null;
            ClearKeyboardInputs();
            ControlsPanel.IsVisible = CloseButton.IsVisible = !native.IsClickThrough;
            ResizeGrip.IsVisible = !native.IsClickThrough;
            if (native.IsClickThrough)
                SettingsPanel.IsVisible = false;
            toolbar?.SetLocked(native.IsClickThrough);
        }
        RenderPlayback();
    }

    private void OnHudKeyDown(object? sender, KeyEventArgs e) => UpdateKey(e, true);
    private void OnHudKeyUp(object? sender, KeyEventArgs e) => UpdateKey(e, false);

    private void UpdateKey(KeyEventArgs e, bool pressed)
    {
        if (SettingsPanel.IsVisible && e.Source is TextBox)
        {
            if (pressed)
                ClearKeyboardInputs();
            return;
        }
        if (pressed && e.KeyModifiers != KeyModifiers.None)
            return;
        var key = e.Key switch
        {
            >= Key.D1 and <= Key.D4 => LegacyKey.Skill1 + (e.Key - Key.D1),
            >= Key.F1 and <= Key.F4 => LegacyKey.Switch1 + (e.Key - Key.F1),
            Key.E => LegacyKey.Combo,
            _ => (LegacyKey?)null,
        };
        if (key is null || player?.Snapshot() is not { IsPlaying: true, WaitRemainingMs: 0 })
            return;
        e.Handled = true;
        keyboard.Set(key.Value, pressed, clock.GetTimestamp());
        RenderPlayback();
    }

    private void OnAttackPressed(object? sender, PointerPressedEventArgs e)
    {
        if (windowsGameInput is not null || player?.Snapshot() is not { IsPlaying: true, WaitRemainingMs: 0 } ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Pointer.Capture(CueStrip);
        keyboard.Set(LegacyKey.Attack, true, clock.GetTimestamp());
        RenderPlayback();
    }

    private void OnAttackReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (windowsGameInput is not null || e.InitialPressMouseButton != MouseButton.Left)
            return;
        keyboard.Set(LegacyKey.Attack, false, clock.GetTimestamp());
        e.Pointer.Capture(null);
        RenderPlayback();
    }

    private void ApplyInput(LegacyHudInput input)
    {
        if (player is not { } current)
            return;
        Confirm(input.Pressed is { } pressed
            ? current.SetAttackHeld(pressed, input.Timestamp)
            : current.Match(input.Input, input.Timestamp, input.GetPressTimestamp(clock.TimestampFrequency)));
    }

    private void ClearKeyboardInputs()
    {
        keyboard.ResetKeys();
        windowsGameInput?.ResetKeyboard();
    }

    private void Confirm(HudAction? action)
    {
        if (action is not null)
            confirmationTimes[action.Id] = clock.GetTimestamp();
    }

    private void ClearHeldInputs()
    {
        keyboard.Reset();
        controller.Reset();
        windowsGameInput?.Reset();
        player?.SetAttackHeld(false);
    }

    private void ClearMatches()
    {
        ClearHeldInputs();
        confirmationTimes.Clear();
    }

    private void SetNotice(string text)
    {
        notice = text;
        noticeTimer.Stop();
        noticeTimer.Start();
    }

    private void RefreshCueTimeline()
    {
        if (player is not { } current)
            return;
        var visible = preferences.ShowBasic ? current.TimedSequence : current.TimedSequence
            .Where(action => action.HeavyAttack || action.Type is "battleSkill" or "comboSkill" or "ultimate" or "switch")
            .ToArray();
        cueTimeline = new LegacyCueTimeline(visible, current.PracticeSequence, current.Plan.Tracks);
        BuildTimedCosts(visible);
    }

    internal void RenderPlayback()
    {
        if (closed)
            return;
        var snapshot = player?.Snapshot();
        var mode = snapshot?.Mode ?? HudPlaybackMode.Timed;
        var cueFrame = snapshot is { } state && player is { } current
            ? cueTimeline?.Project(mode, state.PositionMs, current.PracticeIndex, CueStrip.Bounds.Width,
                staggered: preferences.LayoutIndex == 1, secondsAhead: preferences.SecondsAhead, scale: cueScale.ScaleX)
            : null;
        var action = snapshot?.IsFinished == true ? null : cueFrame?.NextGroup.FirstOrDefault();
        if (!ReferenceEquals(action, shownAction))
        {
            shownAction = action;
            var track = action is null ? null : FindTrack(action);
            OperatorName.Text = track is null ? "" : $"{track.Slot}  {track.Name}";
            SetImage(OperatorAvatar, track?.Avatar);
            ActionIcon.Source = action is null ? null : CueIcon(action);
            ActionIcon.IsVisible = ActionIcon.Source is not null;
        }

        PlanName.Text = package?.Plan.Name ?? "Endaxis HUD";
        ActionName.Text = action?.Name ?? (snapshot?.IsFinished == true ? "已完成"
            : package is null ? "打开一个提示包" : "暂无提示");
        var waiting = snapshot?.WaitRemainingMs > 0;
        ClockValue.Text = mode == HudPlaybackMode.Practice && player is { } practice
            ? $"{Math.Min(practice.PracticeIndex + 1, practice.PracticeSequence.Count)}/{practice.PracticeSequence.Count}"
            : waiting ? $"{snapshot!.Value.WaitRemainingMs / 1000.0:0.0}s"
            : action is not null ? $"{Math.Max(0, action.StartMs - snapshot!.Value.PositionMs) / 1000.0:0.0}s" : "—";
        ClockLabel.Text = waiting ? "开播倒计时" : mode == HudPlaybackMode.Practice ? "练习进度" : "距下一组";
        TimelineStatus.Text = snapshot is { } currentState && player is { } playback
            ? $"{PlaybackStatus(currentState)}  ·  {FormatPlanTime(currentState.PositionMs)} / {FormatPlanTime(playback.PlaybackEndMs)}"
            : "";
        PlayButton.Content = snapshot?.IsPlaying == true ? "暂停" : "播放";
        ModeButton.Content = mode == HudPlaybackMode.Timed ? "定时" : "练习";
        CueLayout.IsEnabled = mode == HudPlaybackMode.Timed;
        PlayButton.IsEnabled = ResetButton.IsEnabled = ModeButton.IsEnabled = player is not null;
        BackButton.IsEnabled = ForwardButton.IsEnabled = player is not null;
        LockButton.IsEnabled = windowsOverlay is not null;
        toolbar?.UpdatePlayback(player is not null, snapshot?.IsPlaying == true);
        Feedback.Text = notice ?? PlaybackFeedback(mode);
        UpdateCountdownControls(snapshot);
        RenderCueStrip(cueFrame, snapshot);
        RenderResources(snapshot?.PositionMs, cueFrame, snapshot?.IsFinished == true);

        var ticking = snapshot is { IsPlaying: true };
        if (ticking)
            windowsGameInput?.Start(clock);
        else
            windowsGameInput?.Stop();
        if (timer.IsEnabled != ticking)
        {
            if (ticking)
                timer.Start();
            else
                timer.Stop();
        }
        if (inputTimer.IsEnabled != ticking)
        {
            if (ticking)
                inputTimer.Start();
            else
                inputTimer.Stop();
        }
    }

    private string PlaybackStatus(HudPlaybackSnapshot state) =>
        state.IsFinished ? "完成" : state.WaitRemainingMs > 0
            ? state.IsPlaying ? "等待开播" : hasStarted ? "已暂停等待" : "就绪"
            : state.IsPlaying ? "播放中" : hasStarted ? "已暂停" : "就绪";

    private static string FormatPlanTime(long timeMs)
    {
        var tenths = (long)Math.Round(Math.Abs(timeMs) / 100.0, MidpointRounding.AwayFromZero);
        return $"{(timeMs < 0 ? "-" : "")}{tenths / 600}:{(tenths % 600) / 10:00}.{tenths % 10}";
    }

    private void RenderCueStrip(CueFrame? frame, HudPlaybackSnapshot? snapshot)
    {
        var group = snapshot?.IsFinished == true ? [] : frame?.NextGroup ?? [];
        RelatedActions.IsVisible = frame is not null && !preferences.CompactMode;
        if (group.Count > 1 && frame is not null)
        {
            var labels = group.Skip(1).Select(action => $"{Keycap(action)}  {action.Name}");
            var hidden = frame.NextGroupCount - group.Count;
            var text = string.Join("  ·  ", labels);
            RelatedActions.Text = hidden > 0 ? $"同一时刻  ·  {text}  ·  另有 {hidden} 项" : $"同一时刻  ·  {text}";
        }
        else
        {
            RelatedActions.Text = "";
        }
        if (frame is null)
            return;
        SetCueRows(frame.RowCount);
        Canvas.SetLeft(CueGate, frame.GateX);
        CueGate.IsVisible = snapshot?.Mode == HudPlaybackMode.Timed;
        RenderTicks(frame.Ticks);
        var now = clock.GetTimestamp();
        var shown = new HashSet<string>(frame.Cues.Select(cue => cue.Action.Id), StringComparer.Ordinal);
        foreach (var id in cueViews.Keys.Where(id => !shown.Contains(id)).ToArray())
        {
            CueStrip.Children.Remove(cueViews[id]);
            cueViews.Remove(id);
        }
        for (var index = 0; index < frame.Cues.Count; index++)
        {
            var cue = frame.Cues[index];
            if (!cueViews.TryGetValue(cue.Action.Id, out var view))
            {
                view = CreateCueView(cue.Action);
                cueViews.Add(cue.Action.Id, view);
                CueStrip.Children.Add(view);
            }
            var isBasic = cue.Action.Type == "basicAttack" && !cue.Action.HeavyAttack;
            view.ZIndex = (isBasic ? 0 : frame.Cues.Count) + frame.Cues.Count - index;
            Canvas.SetLeft(view, cue.CenterX - view.Width / 2);
            view.RenderTransform = cueScale;
            Canvas.SetTop(view, 15 * cueScale.ScaleX + cue.Row * CurrentCueRowHeight);
            view.Opacity = cue.IsPast
                ? Math.Clamp((cue.CenterX - LegacyCueTimeline.IconSize / 2) /
                    Math.Max(1, frame.GateX - LegacyCueTimeline.IconSize / 2) * 1.15, 0.1, 1)
                : 1;
            UpdateCueView(view, cue, group, now);
        }
    }

    private void SetCueRows(int rows)
    {
        var rowHeight = preferences.ShowStatusEffects ? CueRowHeight + 16 : CueRowHeight;
        var targetHeight = rows * rowHeight;
        if (manualSize && Bounds.Height > 0)
        {
            var chromeHeight = HudContent.Children.Where(child => child != CueStrip && child.IsVisible)
                .Sum(child => child.Bounds.Height + child.Margin.Top + child.Margin.Bottom);
            chromeHeight += CueStrip.Margin.Top + CueStrip.Margin.Bottom +
                HudSurface.Margin.Top + HudSurface.Margin.Bottom +
                HudSurface.BorderThickness.Top + HudSurface.BorderThickness.Bottom;
            MinHeight = Math.Max(140, chromeHeight + rows * 52);
            targetHeight = Math.Max(rows * 52, Bounds.Height - chromeHeight);
        }
        CueStrip.Height = targetHeight;
        CurrentCueRowHeight = targetHeight / rows;
        var scale = Math.Clamp(CurrentCueRowHeight / rowHeight, 0.55, 1.75);
        if (scale != cueScale.ScaleX)
            cueScale = new ScaleTransform(scale, scale);
        CueGate.Height = targetHeight - 6;
        for (var row = cueAxes.Count; row < rows; row++)
        {
            var axis = new Border { Height = 1, Background = Brushes.DimGray, Opacity = 0.5, IsHitTestVisible = false };
            CueStrip.Children.Insert(0, axis);
            cueAxes.Add(axis);
        }
        for (var row = 0; row < cueAxes.Count; row++)
        {
            var axis = cueAxes[row];
            axis.IsVisible = row < rows;
            axis.Width = CueStrip.Bounds.Width;
            Canvas.SetTop(axis, row * CurrentCueRowHeight + (15 + LegacyCueTimeline.IconSize / 2) * scale);
        }
    }

    private StackPanel CreateCueView(HudAction action)
    {
        var icon = CueIcon(action);
        var symbol = icon is not null
            ? (Control)new Image { Source = icon, Width = LegacyCueTimeline.IconSize, Height = LegacyCueTimeline.IconSize }
            : new TextBlock
            {
                Text = ActionSymbol(action),
                HorizontalAlignment = HorizontalAlignment.Center,
                Height = LegacyCueTimeline.IconSize,
                FontSize = 16
            };
        var insetPath = action.Type switch
        {
            "comboSkill" => action.Icon,
            "battleSkill" or "ultimate" or "basicAttack" => FindTrack(action)?.Avatar,
            _ => null,
        };
        if (insetPath is { } path && GetIcon(path) is { } inset && !ReferenceEquals(inset, icon))
        {
            symbol = new Grid
            {
                Width = 40,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    symbol,
                    new Image
                    {
                        Source = inset, Width = 14, Height = 14,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Bottom,
                    },
                },
            };
        }
        return new StackPanel
        {
            IsHitTestVisible = false,
            Width = 58,
            Spacing = 3,
            RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            Children =
            {
                new Border { Child = symbol, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) },
                new TextBlock { Text = Keycap(action), FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Center },
                CreateCueEffects(action),
            },
        };
    }

    private Bitmap? CueIcon(HudAction action)
    {
        if (action.Type != "comboSkill" && action.Icon is { } path && GetIcon(path) is { } icon)
            return icon;
        return FindTrack(action)?.Avatar is { } avatar ? GetIcon(avatar) : null;
    }

    private string Keycap(HudAction action)
    {
        var slot = FindTrack(action)?.Slot ?? 0;
        return CueLabels.SelectedIndex switch
        {
            1 => ControllerKeycap(action, slot),
            2 => action.ActionLabel ?? action.Name,
            _ => KeyboardKeycap(action, slot),
        };
    }

    private static string ControllerKeycap(HudAction action, int slot)
    {
        var skill = slot switch { 1 => "X", 2 => "Y", 3 => "B", 4 => "A", _ => "" };
        var direction = slot switch { 1 => "←", 2 => "↑", 3 => "→", 4 => "↓", _ => "" };
        return action.Type switch
        {
            "battleSkill" => $"LB+{skill}",
            "comboSkill" => "RB",
            "ultimate" => $"LB+{skill} 长按",
            "switch" => $"LB+{direction}",
            "basicAttack" or "dive" or "finisher" => "X",
            _ => action.Name,
        };
    }

    private static string KeyboardKeycap(HudAction action, int slot) =>
        action.Type switch
        {
            "battleSkill" => slot.ToString(),
            "comboSkill" => "E",
            "ultimate" => $"{slot} 长按",
            "switch" => $"F{slot}",
            "basicAttack" or "dive" or "finisher" => "鼠标左键",
            _ => action.Name,
        };
    private static string ActionSymbol(HudAction action) => action.Type switch
    {
        "battleSkill" => "技",
        "comboSkill" => "连",
        "ultimate" => "终",
        "switch" => "换",
        "basicAttack" => "攻",
        "dive" => "落",
        "finisher" => "决",
        _ => "·",
    };

    internal static double SampleResource(IReadOnlyList<HudResourcePoint> points, long time, double fallback = 0)
    {
        var left = 0;
        var right = points.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (points[middle].TimeMs <= time)
                left = middle + 1;
            else
                right = middle;
        }
        return left > 0 ? points[left - 1].Value : fallback;
    }

    private string PlaybackFeedback(HudPlaybackMode mode)
    {
        if (windowsOverlay is { IsClickThrough: true } native)
            return "悬停显示控制栏" + (native.HasLockShortcut ? "  ·  Ctrl+Alt+O 恢复操作" : "") +
                (native.HasPlaybackShortcut ? "  ·  Ctrl+Alt+Space 播放／暂停" : "");
        if (mode == HudPlaybackMode.Practice)
            return "1–4 战技／长按终结  ·  E 连携  ·  F1–F4 切人  ·  鼠标左键普攻";
        if (windowsOverlay is { UnavailableShortcuts.Count: > 0 } overlay)
            return $"快捷键不可用：{string.Join("、", overlay.UnavailableShortcuts)}";
        return package is null ? "从 Endaxis 导出方案后在这里打开。" : "定时播放";
    }

    private HudTrack? FindTrack(HudAction action) =>
        package?.Plan.Tracks.FirstOrDefault(track => track.Id == action.TrackId);

    private void SetImage(Image target, string? source)
    {
        target.Source = source is null ? null : GetIcon(source);
        target.IsVisible = target.Source is not null;
    }

    private Bitmap? GetIcon(string source)
    {
        if (icons.TryGetValue(source, out var cached))
            return cached;
        Bitmap? bitmap = null;
        if (package?.FindAsset(source) is { } bytes)
        {
            try
            {
                bitmap = DecodeIcon(bytes);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
            {
                // 图标可选。坏图不会中断当前操作的文字提示。
            }
        }
        return icons[source] = bitmap;
    }

    private static Bitmap? DecodeIcon(ReadOnlyMemory<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        using var wrapped = new SKManagedStream(stream, disposeManagedStream: false);
        using var codec = SKCodec.Create(wrapped);
        if (codec is null || codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096)
            return null;

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = SKBitmap.Decode(codec, info);
        if (decoded is null)
            return null;
        var max = Math.Max(info.Width, info.Height);
        if (max <= ThumbnailSize)
            return CopyBitmap(decoded);

        var width = Math.Max(1, info.Width * ThumbnailSize / max);
        var height = Math.Max(1, info.Height * ThumbnailSize / max);
        using var scaled = decoded.Resize(new SKImageInfo(width, height, info.ColorType, info.AlphaType),
            new SKSamplingOptions(SKFilterMode.Linear));
        return scaled is null ? null : CopyBitmap(scaled);
    }

    private static Bitmap CopyBitmap(SKBitmap source) =>
        new(PixelFormat.Bgra8888, AlphaFormat.Premul, source.GetPixels(),
            new PixelSize(source.Width, source.Height), new Vector(96, 96), source.RowBytes);

    private void ClearImages()
    {
        ClearCueViews();
        ClearResourceViews();
        SetImage(OperatorAvatar, null);
        SetImage(ActionIcon, null);
        OperatorName.Text = "";
        foreach (var bitmap in icons.Values)
            bitmap?.Dispose();
        icons.Clear();
    }

    private void ClearCueViews()
    {
        foreach (var cue in cueViews.Values)
            CueStrip.Children.Remove(cue);
        cueViews.Clear();
    }
}
