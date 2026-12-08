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
using Endaxis.Hud.Desktop.Recording;
using SkiaSharp;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow : Window
{
    private const int MaxCachedIconSize = 256;
    private const double CueTopInset = 14;
    private const double CueFadeDistanceMs = 4200;
    private static readonly TimeSpan ReadoutInterval = TimeSpan.FromMilliseconds(32);
    private static readonly FilePickerFileType HudFiles = new("Endaxis HUD 提示包")
    {
        Patterns = ["*.endaxis-hud"],
    };

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer inputTimer = new() { Interval = TimeSpan.FromMilliseconds(8) };
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly TimeProvider clock;
    private readonly Dictionary<string, Bitmap?> icons = new(StringComparer.Ordinal);
    private readonly CueFrame playbackFrame = new();
    private readonly Dictionary<string, CueView> cueViews = new(StringComparer.Ordinal);
    private readonly HashSet<string> visibleCueIds = new(StringComparer.Ordinal);
    private readonly List<string> expiredCueIds = [];
    private readonly List<Border> cueDividers = [];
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
    private long? lastReadoutUpdate;
    private bool opened;
    private bool closed;

    public HudWindow() : this(TimeProvider.System) { }

    internal HudWindow(TimeProvider clock, HudDesktopPreferencesStore? settingsStore = null,
        BattleRecordingSession? recording = null)
    {
        this.clock = clock;
        this.settingsStore = settingsStore;
        keyboard = new LegacyKeyboard(ApplyInput, clock.TimestampFrequency);
        controller = new LegacyKeyboard(ApplyInput, clock.TimestampFrequency);
        InitializeComponent();
        InitializeSettings();
        InitializeBindings();
        InitializeMotion();
        InitializeCountdown();
        InitializeRecording(recording);
        timer.Tick += (_, _) => RenderPlayback(refreshImmediately: false);
        inputTimer.Tick += (_, _) =>
        {
            var now = clock.GetTimestamp();
            if (player?.Snapshot() is { IsPlaying: true } state)
            {
                if (windowsGameInput is not null)
                    windowsGameInput.Sample(keyboard, controller, now,
                        useBackgroundKeyboard: !IsActive || !SettingsMotionHost.IsVisible ||
                        FocusManager?.GetFocusedElement() is not TextBox);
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
                    if (!timer.IsEnabled && state.Mode == HudPlaybackMode.Practice &&
                        PendingUltimateHold(state.NextAction) is not null)
                        timer.Start();
                }
            }
        };
        noticeTimer.Tick += (_, _) =>
        {
            noticeTimer.Stop();
            notice = null;
            RenderPlayback();
        };
        CueStrip.SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Width != e.NewSize.Width)
                RenderPlayback();
        };
        CueStrip.PointerPressed += OnAttackPressed;
        CueStrip.PointerReleased += OnAttackReleased;
        CueStrip.PointerCaptureLost += (_, _) =>
        {
            if (windowsGameInput is null)
                ReleaseLocalMouse();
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
        PlaybackModes.SelectionChanged += (_, _) => SelectPlaybackMode();
        AddHandler(KeyDownEvent, OnHudKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnHudKeyUp, RoutingStrategies.Tunnel);
        Activated += (_, _) => ClearKeyboardInputs();
        Deactivated += (_, _) => ClearKeyboardInputs();
        Opened += (_, _) =>
        {
            if (opened)
                return;
            opened = true;
            Screens.Changed += OnPlaybackScreensChanged;
            SchedulePlaybackPlacement();
            windowsOverlay = WindowsOverlay.Attach(
                this, ToggleClickThrough, TogglePlayback, ResetPlayback, AdjustPlayback, ReloadPackage, ToggleRecording);
            if (windowsOverlay is not null)
            {
                windowsGameInput = new WindowsGameInput(bindings);
                toolbar = new HudControlToolbar(this, TogglePlayback, AdjustPlayback, ResetPlayback,
                    ToggleClickThrough, Close, ToggleSettingsPanel);
            }
            LockButton.IsVisible = windowsOverlay is not null;
            OpenRecording();
            OpenCountdown();
            UpdateShortcutStatus();
            RenderPlayback();
        };
        Closing += (_, _) =>
        {
            CloseRecording();
            Screens.Changed -= OnPlaybackScreensChanged;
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
            placementTimer.Stop();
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
            EndCueLayoutTransition();
            var firstPackage = package is null;
            package = next;
            player = nextPlayer;
            if (firstPackage)
                ShowPlaybackWorkspace();
            RefreshCueTimeline();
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
        if (IsRecording || bindingWindow is not null)
            return;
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
        if (IsRecording || countdownPicker is not null || bindingWindow is not null || player is not { } current)
            return;
        DisarmCountdown();
        notice = null;
        command(current);
        RenderPlayback();
    }

    private void SelectPlaybackMode()
    {
        var mode = (HudPlaybackMode)PlaybackModes.SelectedIndex;
        if (mode is not (HudPlaybackMode.Timed or HudPlaybackMode.Practice) || mode == preferences.Mode)
            return;

        ExecutePlayback(current =>
        {
            current.SetMode(mode);
            preferences = preferences with { Mode = mode };
            settingsStore?.Save(preferences);
            hasStarted = false;
            ClearMatches();
            BeginCueLayoutTransition(fadeReadout: true);
        });
        PlaybackModes.SelectedIndex = (int)preferences.Mode;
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
        if (IsRecording || countdownPicker is not null || bindingWindow is not null || packagePath is not { } path)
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
        if (package is null || countdownPicker is not null || windowsOverlay is not { } native)
            return;
        if (!native.ToggleClickThrough())
        {
            notice = "无法切换鼠标穿透。";
        }
        else
        {
            notice = null;
            ClearKeyboardInputs();
            UpdateHeaderControlsVisibility();
            if (native.IsClickThrough)
            {
                SetSettingsExpanded(false, animate: false);
                SetNotice("悬停显示控制栏" + (native.HasLockShortcut ? "  ·  Ctrl+Alt+O 恢复操作" : "") +
                    (native.HasPlaybackShortcut ? "  ·  Ctrl+Alt+Space 播放／暂停" : ""));
            }
            toolbar?.SetLocked(native.IsClickThrough);
        }
        RenderPlayback();
    }

    private void OnHudKeyDown(object? sender, KeyEventArgs e) => UpdateKey(e, true);
    private void OnHudKeyUp(object? sender, KeyEventArgs e) => UpdateKey(e, false);

    private void UpdateKey(KeyEventArgs e, bool pressed)
    {
        if (SettingsMotionHost.IsVisible && e.Source is TextBox)
        {
            if (pressed)
                ClearKeyboardInputs();
            return;
        }
        var key = VirtualKey(e);
        if (player?.Snapshot() is not { IsPlaying: true, WaitRemainingMs: 0 } || !IsMappedKey(key))
            return;

        e.Handled = true;
        if (windowsGameInput is null)
            UpdateLocalControl(key, pressed, e.KeyModifiers);
    }

    private void OnAttackPressed(object? sender, PointerPressedEventArgs e)
    {
        if (windowsGameInput is not null || player?.Snapshot() is not { IsPlaying: true, WaitRemainingMs: 0 })
            return;
        var key = e.GetCurrentPoint(this).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => 1,
            PointerUpdateKind.MiddleButtonPressed => 4,
            PointerUpdateKind.RightButtonPressed => 2,
            PointerUpdateKind.XButton1Pressed => 5,
            PointerUpdateKind.XButton2Pressed => 6,
            _ => 0,
        };
        if (!IsMappedKey(key))
            return;
        e.Pointer.Capture(CueStrip);
        UpdateLocalControl(key, pressed: true, e.KeyModifiers);
    }

    private void OnAttackReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (windowsGameInput is not null)
            return;
        var key = e.InitialPressMouseButton switch
        {
            MouseButton.Left => 1,
            MouseButton.Middle => 4,
            MouseButton.Right => 2,
            MouseButton.XButton1 => 5,
            MouseButton.XButton2 => 6,
            _ => 0,
        };
        if (IsMappedKey(key))
            UpdateLocalControl(key, pressed: false, e.KeyModifiers);
        if ((localKeys & localMouseMask) == 0 && e.Pointer.Captured == CueStrip)
            e.Pointer.Capture(null);
    }

    private void ApplyInput(LegacyHudInput input)
    {
        if (player is not { } current)
            return;
        var match = input.Pressed is { } pressed
            ? current.SetAttackHeld(pressed, input.Timestamp)
            : current.Match(input.Input, input.Timestamp, input.PressedAt);
        if (match is not null)
            Confirm(match);
        else if (preferences.Mode == HudPlaybackMode.Practice && input.Pressed != false &&
            current.Snapshot() is { IsPlaying: true, NextAction: { } expected })
        {
            practiceMiss = (expected.Id, clock.GetTimestamp());
            if (!closed && !timer.IsEnabled)
                timer.Start();
        }
    }

    private void ClearKeyboardInputs()
    {
        ResetLocalControls();
        windowsGameInput?.ResetKeyboard();
    }

    private void Confirm(HudAction? action)
    {
        if (action is null)
            return;
        practiceMiss = null;
        var now = clock.GetTimestamp();
        lastHitAt = now;
        if (cueViews.TryGetValue(action.Id, out var view))
            view.HitStartedAt = now;
        if (!closed && !timer.IsEnabled)
            timer.Start();
    }

    private void ClearHeldInputs()
    {
        practiceMiss = null;
        keyboard.Reset();
        ResetLocalControls();
        controller.Reset();
        windowsGameInput?.Reset();
        player?.SetAttackHeld(false);
    }

    private void ClearMatches()
    {
        ClearHeldInputs();
        ClearHitMotion();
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
        cueTimeline = new LegacyCueTimeline(visible, current.PracticeSequence, current.Plan.Tracks, OperationCueWidth);
        BuildTimedCosts(visible);
    }

    internal void RenderPlayback(bool refreshImmediately = true)
    {
        if (closed)
            return;
        var snapshot = player?.Snapshot();
        var mode = snapshot?.Mode ?? HudPlaybackMode.Timed;
        CueFrame? cueFrame = null;
        var rowHeight = 0;
        if (snapshot is { } state && player is { } current && cueTimeline is { } timeline)
        {
            var staggered = preferences.LayoutIndex == 1;
            var standardHeight = UnscaledCueRowHeight;
            rowHeight = HudCueSizing.GetRowHeight(preferences.CueRowHeight, standardHeight, playbackWorkAreaHeight,
                timeline.GetRowCount(mode, staggered));
            var scale = Math.Min(1.25, rowHeight / (double)standardHeight);
            cueFrame = timeline.Project(mode, state.PositionMs, current.PracticeIndex, CueStrip.Bounds.Width,
                staggered, preferences.SecondsAhead, playbackFrame, scale, gamepadKeycaps: preferences.LabelIndex == 1);
        }
        var action = snapshot?.IsFinished == true ? null : cueFrame?.NextGroup.FirstOrDefault();
        var actionChanged = !ReferenceEquals(action, shownAction);
        if (actionChanged)
        {
            shownAction = action;
            var track = action is null ? null : FindTrack(action);
            OperatorName.Text = track is null ? "" : $"{track.Slot}  {track.Name}";
            SetImage(OperatorAvatar, track?.Avatar);
            var actionIcon = action?.Icon;
            SetImage(ActionIcon, actionIcon == track?.Avatar ? null : actionIcon);
        }

        var now = clock.GetTimestamp();
        var ticking = snapshot is { IsPlaying: true };
        var playbackStateChanged = inputTimer.IsEnabled != ticking;
        if (refreshImmediately || playbackStateChanged)
            UpdatePlaybackControls(mode, snapshot);
        if (refreshImmediately || actionChanged || playbackStateChanged || lastReadoutUpdate is not { } previous ||
            clock.GetElapsedTime(previous, now) >= ReadoutInterval)
        {
            UpdatePlaybackReadout(mode, snapshot, action);
            RenderResources(snapshot?.PositionMs, cueFrame, snapshot?.IsFinished == true);
            lastReadoutUpdate = now;
        }
        var cuesAnimating = RenderCueStrip(cueFrame, snapshot, rowHeight, now,
            refreshImmediately || actionChanged || playbackStateChanged);
        var uiAnimating = RenderMotion(now, actionChanged, snapshot?.WaitRemainingMs ?? 0);

        if (ticking)
            windowsGameInput?.Start(clock);
        else
            windowsGameInput?.Stop();
        var needsFrame = (ticking && mode == HudPlaybackMode.Timed) || cuesAnimating || uiAnimating;
        if (timer.IsEnabled != needsFrame)
        {
            if (needsFrame)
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

    private void UpdatePlaybackReadout(HudPlaybackMode mode, HudPlaybackSnapshot? snapshot, HudAction? action)
    {
        ActionName.Text = action?.Name ?? (snapshot?.IsFinished == true ? "已完成" : "暂无提示");
        var waiting = snapshot?.WaitRemainingMs > 0;
        ClockValue.Text = mode == HudPlaybackMode.Practice && player is { } practice
            ? $"{Math.Min(practice.PracticeIndex + 1, practice.PracticeSequence.Count)}/{practice.PracticeSequence.Count}"
            : waiting ? $"{snapshot!.Value.WaitRemainingMs / 1000.0:0.0}s"
            : action is not null ? $"{Math.Max(0, action.StartMs - snapshot!.Value.PositionMs) / 1000.0:0.0}s" : "—";
        ClockLabel.Text = waiting ? "开播倒计时" : mode == HudPlaybackMode.Practice ? "练习进度" : "距下一组";
        var compact = CompactPlaybackSummary.IsVisible;
        var key = action is not null && (mode == HudPlaybackMode.Practice || compact)
            ? OperationKeyLabel(action)
            : null;
        if (compact)
        {
            CompactCueClock.Text = waiting ? $"开播 {ClockValue.Text}" : ClockValue.Text;
            CompactCueKey.Text = key;
            CompactCueKey.IsVisible = !string.IsNullOrEmpty(key);
            CompactCueAction.Text = ActionName.Text;
        }
        if (snapshot is not { } state || player is not { } playback)
        {
            TimelineStatus.Text = null;
            return;
        }

        var phase = PlaybackStatus(state);
        if (mode == HudPlaybackMode.Practice)
        {
            TimelineStatus.Text = string.IsNullOrEmpty(key) ? phase : $"{phase} · 按 {key}";
        }
        else
        {
            TimelineStatus.Text = $"{phase} · {FormatPlanTime(state.PositionMs)} / {FormatPlanTime(playback.PlaybackEndMs)}";
        }
    }

    private void UpdatePlaybackControls(HudPlaybackMode mode, HudPlaybackSnapshot? snapshot)
    {
        PlanName.Text = package?.Plan.Name ?? "Endaxis HUD";
        PlayButton.Content = snapshot?.IsPlaying == true ? "暂停" : "播放";
        CueLayout.IsEnabled = mode == HudPlaybackMode.Timed;
        var canPlay = player is not null && !IsRecording && bindingWindow is null;
        EditBindingsButton.IsEnabled = !IsRecording;
        PlayButton.IsEnabled = ResetButton.IsEnabled = PlaybackModes.IsEnabled = canPlay;
        BackButton.IsEnabled = ForwardButton.IsEnabled = canPlay;
        LockButton.IsEnabled = windowsOverlay is not null;
        toolbar?.UpdatePlayback(canPlay, snapshot?.IsPlaying == true);
        Feedback.Text = notice ?? (mode == HudPlaybackMode.Practice && !hasStarted
            ? "按当前提示推进练习。"
            : null);
        Feedback.IsVisible = !string.IsNullOrEmpty(Feedback.Text);
        UpdateCountdownControls(snapshot);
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

    private bool RenderCueStrip(CueFrame? frame, HudPlaybackSnapshot? snapshot, int rowHeight, long now, bool refreshDetails)
    {
        var group = snapshot?.IsFinished == true ? null : frame?.NextGroup;
        if (refreshDetails)
        {
            RelatedActions.IsVisible = group is { Count: > 1 } && !preferences.CompactMode;
            if (RelatedActions.IsVisible && frame is not null && group is not null)
            {
                var labels = group.Skip(1).Select(RelatedActionLabel);
                var hidden = frame.NextGroupCount - group.Count;
                var text = string.Join("  ·  ", labels);
                RelatedActions.Text = hidden > 0 ? $"同一时刻  ·  {text}  ·  另有 {hidden} 项" : $"同一时刻  ·  {text}";
            }
            else
            {
                RelatedActions.Text = "";
            }
        }
        if (frame is null)
            return false;
        var practiceIndex = snapshot?.Mode == HudPlaybackMode.Practice ? player?.PracticeIndex : null;
        var changedStep = displayedPracticeIndex.HasValue && displayedPracticeIndex != practiceIndex;
        displayedPracticeIndex = practiceIndex;
        var targetHeight = frame.RowCount * rowHeight;
        var layoutOpacity = UpdateCueLayoutTransition(targetHeight, now);
        var animating = cueLayoutTransition.HasValue;
        CueGate.Height = targetHeight;
        UpdateCueHeightControls(rowHeight);
        LayoutCueDividers(frame.RowCount - 1, rowHeight);
        Canvas.SetLeft(CueGate, frame.GateX);
        if (CompactPlaybackSummary.IsVisible)
        {
            var left = Math.Max(8, frame.GateX - 16);
            Canvas.SetLeft(CompactCueReadout, left);
            CompactCueReadout.Width = Math.Min(340, Math.Max(0, CueStrip.Bounds.Width - left - 8));
        }
        var timedPosition = snapshot is { Mode: HudPlaybackMode.Timed } timed ? (long?)timed.PositionMs : null;
        CueGate.IsVisible = timedPosition.HasValue;
        CueGate.Opacity = layoutOpacity;
        RenderTicks(frame.Ticks, layoutOpacity);
        RenderCueConnections(frame, layoutOpacity);
        visibleCueIds.Clear();
        for (var index = 0; index < frame.Cues.Count; index++)
        {
            var cue = frame.Cues[index];
            var isBasic = LegacyCueTimeline.IsNormalAttack(cue.Action);
            var iconRadius = LegacyCueTimeline.IconSize * frame.Scale / 2;
            var remainingMs = timedPosition is { } position ? cue.Action.StartMs - position : 0;
            var practiceTarget = practiceIndex.HasValue && group?.Contains(cue.Action) == true;
            double cueOpacity;
            if (cue.IsPast)
            {
                cueOpacity = Math.Clamp(
                    (cue.CenterX - iconRadius) / Math.Max(1, frame.GateX - iconRadius) * 1.15, 0.1, 1);
                if (timedPosition.HasValue && frame.RowCount == 1 && cue.CenterX > frame.GateX)
                    cueOpacity = Math.Min(cueOpacity, Lerp(1, 0.45, Math.Clamp(-remainingMs / 180.0, 0, 1)));
            }
            else
            {
                var distance = Math.Clamp(remainingMs / CueFadeDistanceMs, 0, 1);
                var fade = distance * distance * (3 - 2 * distance);
                cueOpacity = Lerp(1, isBasic ? 0.26 : 0.42, fade);
            }

            visibleCueIds.Add(cue.Action.Id);
            if (!cueViews.TryGetValue(cue.Action.Id, out var view))
            {
                view = CreateCueView(cue.Action);
                cueViews.Add(cue.Action.Id, view);
                CueStrip.Children.Add(view.Root);
            }
            view.Root.ZIndex = (isBasic ? 0 : frame.Cues.Count) + frame.Cues.Count - index;
            animating |= MoveCue(view, cue.CenterX - view.Root.Width * frame.Scale / 2,
                practiceIndex.HasValue, changedStep, now);
            Canvas.SetTop(view.Root, CueTopInset * frame.Scale + cue.Row * rowHeight);
            view.Root.Opacity = layoutOpacity * cueOpacity;
            animating |= UpdateCueView(view, cue, practiceTarget, now, frame.Scale);
            animating |= RenderHoldRing(view, CueHoldProgress(cue.Action, snapshot, practiceTarget, now));
        }
        expiredCueIds.Clear();
        foreach (var id in cueViews.Keys)
        {
            if (!visibleCueIds.Contains(id))
                expiredCueIds.Add(id);
        }
        foreach (var id in expiredCueIds)
        {
            CueStrip.Children.Remove(cueViews[id].Root);
            cueViews.Remove(id);
        }
        return animating;
    }

    private void LayoutCueDividers(int count, double rowHeight)
    {
        while (cueDividers.Count < count)
        {
            var divider = new Border { Classes = { "hud-cue-divider" } };
            CueStrip.Children.Insert(cueDividers.Count, divider);
            cueDividers.Add(divider);
        }
        for (var i = 0; i < cueDividers.Count; i++)
        {
            var divider = cueDividers[i];
            divider.IsVisible = i < count;
            if (divider.IsVisible)
            {
                divider.Width = CueStrip.Bounds.Width;
                Canvas.SetTop(divider, (i + 1) * rowHeight);
            }
        }
    }

    private string RelatedActionLabel(HudAction action)
    {
        var label = preferences.LabelIndex == 2 ? action.ActionLabel : OperationKeyLabel(action);
        return string.IsNullOrEmpty(label) || label == action.Name ? action.Name : $"{label}  {action.Name}";
    }

    private string? OperationKeyLabel(HudAction action) => OperationKeyLabel(action, preferences.LabelIndex == 1);

    private string? OperationKeyLabel(HudAction action, bool gamepad)
    {
        if (action.Type == "comboSkill")
            return bindings.PrimaryLabel("combo", gamepad);
        if (action.Type == "basicAttack")
        {
            var attack = bindings.PrimaryLabel("attack", gamepad);
            return attack == HudBindings.Default.PrimaryLabel("attack", gamepad) ? null : attack;
        }
        if (FindTrack(action) is not { Slot: >= 1 and <= 4 } track)
            return null;

        var slot = track.Slot;
        return action.Type switch
        {
            "battleSkill" => bindings.PrimaryLabel($"slotSkill{slot}", gamepad),
            "ultimate" => bindings.UltimateLabel(slot, gamepad),
            "switch" => bindings.PrimaryLabel($"switch{slot}", gamepad),
            _ => null,
        };
    }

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
        if (max <= MaxCachedIconSize)
            return CopyBitmap(decoded);

        var width = Math.Max(1, info.Width * MaxCachedIconSize / max);
        var height = Math.Max(1, info.Height * MaxCachedIconSize / max);
        using var scaled = decoded.Resize(new SKImageInfo(width, height, info.ColorType, info.AlphaType),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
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
            CueStrip.Children.Remove(cue.Root);
        cueViews.Clear();
    }
}
