using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Endaxis.Hud.Core;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private const double HitDuration = 420;
    private const double PracticeMissHoldDuration = 80;
    private const double PracticeMissFadeDuration = 220;
    private const double PracticeSlideDuration = 170;
    private const double CueLayoutTransitionDuration = 200;
    private const double SettingsDuration = 220;
    private readonly ScaleTransform settingsScale = new();
    private readonly ScaleTransform clockScale = new();
    private readonly TranslateTransform actionOffset = new();
    private readonly Color practiceMissColor = HudTheme.Get<Color>("HudPracticeMissColor");
    private bool settingsExpanded;
    private MotionTween? settingsTween;
    private double settingsProgress;
    private (double Height, long StartedAt, bool FadeReadout)? cueLayoutTransition;
    private long? lastHitAt;
    private (string ActionId, long StartedAt)? practiceMiss;
    private long? actionChangedAt;
    private long? countdownBeatAt;
    private long countdownBeat;
    private int? displayedPracticeIndex;

    private readonly record struct MotionTween(double From, double To, long StartedAt);

    private void InitializeMotion()
    {
        SettingsMotionHost.LayoutTransform = settingsScale;
        ClockValue.RenderTransform = clockScale;
        ActionReadout.RenderTransform = actionOffset;
    }

    private void SetSettingsExpanded(bool expanded, bool animate = true)
    {
        settingsExpanded = expanded;
        SettingsButton.Classes.Set("hud-selected", expanded);
        SettingsMotionHost.IsHitTestVisible = expanded;
        var target = expanded ? 1d : 0d;
        settingsTween = animate && settingsProgress != target
            ? new(settingsProgress, target, clock.GetTimestamp()) : null;
        ShowSettingsProgress(settingsTween.HasValue ? settingsProgress : target);
    }

    private void ShowSettingsProgress(double progress)
    {
        settingsProgress = progress;
        SettingsMotionHost.IsVisible = settingsExpanded || progress > 0;
        SettingsMotionHost.Opacity = progress;
        settingsScale.ScaleY = Math.Max(0.001, progress);
    }

    private void BeginCueLayoutTransition(bool fadeReadout = false)
    {
        EndCueResize();
        cueLayoutTransition = (CueStrip.Height, clock.GetTimestamp(), fadeReadout);
        if (fadeReadout)
        {
            countdownBeatAt = null;
            clockScale.ScaleX = clockScale.ScaleY = 1;
        }
        else
        {
            ClockReadout.Opacity = CompactCueReadout.Opacity = 1;
        }
    }

    private void EndCueLayoutTransition()
    {
        cueLayoutTransition = null;
        ClockReadout.Opacity = CompactCueReadout.Opacity = 1;
    }

    private double UpdateCueLayoutTransition(double targetHeight, long now)
    {
        if (cueLayoutTransition is { } transition)
        {
            var progress = MotionProgress(transition.StartedAt, now, CueLayoutTransitionDuration);
            if (progress < 1)
            {
                var eased = EaseOut(progress);
                CueStrip.Height = Lerp(transition.Height, targetHeight, eased);
                var opacity = Lerp(0.55, 1, eased);
                if (transition.FadeReadout)
                    ClockReadout.Opacity = CompactCueReadout.Opacity = opacity;
                return opacity;
            }
            EndCueLayoutTransition();
        }
        CueStrip.Height = targetHeight;
        return 1;
    }

    private bool RenderMotion(long now, bool actionChanged, long waitRemaining)
    {
        if (actionChanged)
            actionChangedAt = PlaybackSummary.IsVisible ? now : null;

        var second = (waitRemaining + 999) / 1000;
        if (countdownBeat != second)
        {
            countdownBeat = second;
            countdownBeatAt = second > 0 && PlaybackSummary.IsVisible && cueLayoutTransition?.FadeReadout != true
                ? now : null;
        }

        if (settingsTween is { } tween)
        {
            var progress = MotionProgress(tween.StartedAt, now, SettingsDuration);
            ShowSettingsProgress(Lerp(tween.From, tween.To, EaseOut(progress)));
            if (progress >= 1)
                settingsTween = null;
        }

        if (actionChanged || actionChangedAt.HasValue)
        {
            var progress = MotionProgress(actionChangedAt, now, 180);
            SetReadoutEntrance(EaseOut(progress));
            if (progress >= 1)
                actionChangedAt = null;
        }

        if (countdownBeatAt.HasValue || second == 0 && clockScale.ScaleX != 1)
        {
            var progress = MotionProgress(countdownBeatAt, now, 260);
            clockScale.ScaleX = clockScale.ScaleY = PopScale(progress, 0.13);
            if (progress >= 1)
                countdownBeatAt = null;
        }

        if (lastHitAt.HasValue)
        {
            var progress = MotionProgress(lastHitAt, now, HitDuration);
            HitGlow.Opacity = 0.74 * (1 - progress) * (1 - progress);
            Canvas.SetLeft(HitGlow, playbackFrame.GateX - HitGlow.Width / 2);
            HitGlow.Height = CueStrip.Height;
            if (progress >= 1)
                lastHitAt = null;
        }
        else if (HitGlow.Opacity > 0)
        {
            HitGlow.Opacity = 0;
        }

        return settingsTween.HasValue || lastHitAt.HasValue ||
            (PlaybackSummary.IsVisible && (actionChangedAt.HasValue || countdownBeatAt.HasValue));
    }

    private void SetReadoutEntrance(double eased)
    {
        ActionReadout.Opacity = Lerp(0.5, 1, eased);
        OperatorAvatar.Opacity = ActionIcon.Opacity = Lerp(0.65, 1, eased);
        actionOffset.X = Lerp(8, 0, eased);
    }

    private bool MoveCue(CueView view, double target, bool practice, bool changedStep, long now)
    {
        if (!practice || view.PracticeTarget is null)
        {
            view.PracticeTarget = practice ? target : null;
            view.PracticeTween = null;
            view.Offset.X = target;
            return false;
        }

        if (view.PracticeTarget != target)
        {
            view.PracticeTarget = target;
            view.PracticeTween = changedStep ? new(view.Offset.X, target, now) : null;
            if (!changedStep)
                view.Offset.X = target;
        }
        if (view.PracticeTween is not { } tween)
            return false;

        var progress = MotionProgress(tween.StartedAt, now, PracticeSlideDuration);
        view.Offset.X = Lerp(tween.From, tween.To, EaseOut(progress));
        if (progress >= 1)
            view.PracticeTween = null;
        return progress < 1;
    }

    private bool AnimateHit(CueView view, double hitProgress)
    {
        var pop = PopScale(hitProgress, 0.18);
        if (view.MarkerScale.ScaleX != pop)
        {
            view.MarkerScale.ScaleX = view.MarkerScale.ScaleY = pop;
            if (view.Keycap?.RenderTransform is ScaleTransform keycapScale)
                keycapScale.ScaleX = keycapScale.ScaleY = Lerp(1, pop, 0.7);
        }

        if (hitProgress < 1)
        {
            if (view.HitRing is null)
            {
                view.HitRing = new Ellipse
                {
                    Classes = { "hud-hit-ring" },
                    RenderTransform = new ScaleTransform(),
                };
                view.Emblem.Children.Insert(0, view.HitRing);
            }
            var rippleScale = (ScaleTransform)view.HitRing.RenderTransform!;
            rippleScale.ScaleX = rippleScale.ScaleY = Lerp(0.88, 1.55, EaseOut(hitProgress));
            view.HitRing.Opacity = 0.9 * (1 - hitProgress) * (1 - hitProgress);
        }
        else if (view.HitRing is { } ring)
        {
            view.Emblem.Children.Remove(ring);
            view.HitRing = null;
        }

        return hitProgress < 1;
    }

    private bool AnimatePracticeMiss(CueView view, string actionId, bool practiceTarget, long now)
    {
        var indicator = view.Keycap ?? view.Marker;
        if (practiceTarget && practiceMiss is { } miss && miss.ActionId == actionId)
        {
            var elapsed = clock.GetElapsedTime(miss.StartedAt, now).TotalMilliseconds;
            var fade = Math.Clamp((elapsed - PracticeMissHoldDuration) / PracticeMissFadeDuration, 0, 1);
            if (fade < 1)
            {
                var alpha = (byte)Math.Round(Lerp(practiceMissColor.A, 0, fade));
                indicator.BoxShadow = new(new BoxShadow
                {
                    Spread = 2,
                    Color = Color.FromArgb(alpha, practiceMissColor.R, practiceMissColor.G, practiceMissColor.B),
                });
                return true;
            }
            practiceMiss = null;
        }
        if (indicator.BoxShadow.Count != 0)
            indicator.ClearValue(Border.BoxShadowProperty);
        return false;
    }

    private (long Start, long End)? PendingUltimateHold(HudAction? action)
    {
        if (action is not { Type: "ultimate" } || FindTrack(action) is not { Slot: >= 1 and <= 4 } track)
            return null;

        var fromKeyboard = keyboard.PendingSkillHold(track.Slot);
        var fromController = controller.PendingSkillHold(track.Slot);
        if (fromKeyboard is { } key && fromController is { } pad)
            return key.End <= pad.End ? key : pad;
        return fromKeyboard ?? fromController;
    }

    private double? CueHoldProgress(HudAction action, HudPlaybackSnapshot? snapshot, bool practiceTarget, long now)
    {
        if (snapshot is not { IsPlaying: true, WaitRemainingMs: 0 } state ||
            (state.Mode == HudPlaybackMode.Practice && !practiceTarget) ||
            PendingUltimateHold(action) is not { } hold || player?.IsConfirmed(action.Id) == true)
            return null;

        var remaining = Math.Max(0, clock.GetElapsedTime(now, hold.End).TotalMilliseconds);
        if (state.Mode == HudPlaybackMode.Timed &&
            Math.Abs(action.StartMs - (state.PositionMs + remaining)) > Math.Round(preferences.InputTolerance * 1000))
            return null;
        return Math.Clamp((double)(now - hold.Start) / (hold.End - hold.Start), 0, 0.999);
    }

    private bool RenderHoldRing(CueView view, double? progress)
    {
        if (progress is not > 0)
        {
            if (view.HoldRing is { } ring)
            {
                view.Emblem.Children.Remove(ring);
                view.HoldRing = null;
            }
            return progress.HasValue;
        }

        const double diameter = LegacyCueTimeline.IconSize + 8;
        const double center = diameter / 2;
        const double radius = LegacyCueTimeline.IconSize / 2 + 2;
        if (view.HoldRing is null)
        {
            view.HoldRing = new ShapePath
            {
                Classes = { "hud-hold-progress" },
                Width = diameter, Height = diameter, Margin = new Thickness(0, -4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Stroke = activeCueBrush, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            view.Emblem.Children.Add(view.HoldRing);
        }
        var angle = progress.Value * Math.Tau;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(center, center - radius), isFilled: false);
            context.ArcTo(new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle)),
                new Size(radius, radius), 0, progress.Value > 0.5, SweepDirection.Clockwise, true);
            context.EndFigure(isClosed: false);
        }
        view.HoldRing.Data = geometry;
        return true;
    }

    private void ClearHitMotion()
    {
        lastHitAt = null;
        foreach (var view in cueViews.Values)
            view.HitStartedAt = null;
    }

    private double MotionProgress(long? startedAt, long now, double duration) =>
        startedAt is { } start ? Math.Clamp(clock.GetElapsedTime(start, now).TotalMilliseconds / duration, 0, 1) : 1;

    private static double EaseOut(double progress)
    {
        var remaining = 1 - progress;
        return 1 - remaining * remaining * remaining;
    }

    private static double Lerp(double from, double to, double progress) => from + (to - from) * progress;

    private static double PopScale(double progress, double amount)
    {
        if (progress >= 1)
            return 1;
        if (progress < 0.19)
            return Lerp(1 - amount * 0.6, 1 + amount, EaseOut(progress / 0.19));

        var tail = (progress - 0.19) / 0.81;
        return 1 + amount * Math.Cos(tail * Math.PI * 2.2) * (1 - tail) * (1 - tail);
    }
}
