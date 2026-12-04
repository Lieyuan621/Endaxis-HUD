using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private const double KeycapFontSize = 13;
    private const double MinScaledKeycapFontSize = 11;
    private const double OperationKeycapHeight = 22;

    private sealed record CueView(StackPanel Root, ScaleTransform Scale, TranslateTransform Offset, Border Marker,
        TextBlock? ActionLabel, Border? Keycap, Border CountBadge)
    {
        public int AdditionalCount { get; set; }
    }
    private sealed record ResourceMeter(StackPanel Panel, TextBlock Label, ProgressBar Bar);
    private readonly IBrush activeCueBrush = HudTheme.Brush("HudAccentBrush");
    private readonly IBrush confirmedCueBrush = HudTheme.Brush("HudSuccessBrush");
    private readonly IBrush cueTextBrush = HudTheme.Brush("HudTextBrush");
    private readonly IBrush cuePanelBrush = HudTheme.Brush("HudPanelBrush");
    private readonly IBrush cueMutedBrush = HudTheme.Brush("HudMutedBrush");
    private readonly IBrush cueDividerBrush = HudTheme.Brush("HudDividerBrush");
    private readonly IBrush diveCueBrush = HudTheme.Brush("HudDiveAccentBrush");
    private readonly IBrush finisherCueBrush = HudTheme.Brush("HudFinisherAccentBrush");
    private readonly IBrush meterShortBrush = HudTheme.Brush("HudDangerBrush");
    private readonly IBrush meterFillBrush = HudTheme.Brush("HudMeterBrush");
    private readonly Dictionary<string, IBrush> elementBrushes = new(StringComparer.Ordinal)
    {
        ["heat"] = HudTheme.Brush("HudHeatBrush"),
        ["electric"] = HudTheme.Brush("HudElectricBrush"),
        ["cryo"] = HudTheme.Brush("HudCryoBrush"),
        ["nature"] = HudTheme.Brush("HudNatureBrush"),
        ["physical"] = HudTheme.Brush("HudPhysicalBrush"),
    };
    private readonly Dictionary<int, (StackPanel Root, TranslateTransform Offset)> tickViews = [];
    private readonly List<int> expiredTicks = [];
    private readonly Dictionary<string, ResourceMeter> energyViews = new(StringComparer.Ordinal);
    private ResourceMeter? skillPointView;
    private Dictionary<long, double?> timedCosts = [];
    private string? buffDisplayKey;
    private long? buffSampleTime;

    private void RenderTicks(IReadOnlyList<CueTick> ticks)
    {
        if (preferences.CompactMode)
            ticks = [];
        var first = ticks.Count == 0 ? int.MaxValue : ticks[0].Seconds;
        var last = ticks.Count == 0 ? int.MinValue : ticks[^1].Seconds;
        expiredTicks.Clear();
        foreach (var seconds in tickViews.Keys)
        {
            if (seconds < first || seconds > last)
                expiredTicks.Add(seconds);
        }
        foreach (var seconds in expiredTicks)
        {
            CueStrip.Children.Remove(tickViews[seconds].Root);
            tickViews.Remove(seconds);
        }
        foreach (var tick in ticks)
        {
            if (!tickViews.TryGetValue(tick.Seconds, out var view))
            {
                var offset = new TranslateTransform();
                var root = new StackPanel
                {
                    IsHitTestVisible = false,
                    Width = 34, RenderTransform = offset,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{tick.Seconds}s", Classes = { "hud-track-caption" },
                            Foreground = tick.IsMajor ? cueTextBrush : cueMutedBrush,
                        },
                        new Border
                        {
                            Width = 1, Height = tick.IsMajor ? 6 : 3,
                            Background = cueDividerBrush, HorizontalAlignment = HorizontalAlignment.Center,
                        },
                    },
                };
                view = (root, offset);
                tickViews.Add(tick.Seconds, view);
                CueStrip.Children.Add(root);
            }
            view.Offset.X = tick.X - view.Root.Width / 2;
        }
    }

    private CueView CreateCueView(HudAction action)
    {
        const double diameter = LegacyCueTimeline.IconSize;
        var icon = action.Icon is { } path ? GetIcon(path) : null;
        var avatar = FindTrack(action)?.Avatar is { } avatarPath ? GetIcon(avatarPath) : null;
        var actionFill = action.Type is "dive" or "finisher" ? ElementBrush(action) : null;
        var symbolBrush = action.Type == "dive" ? cuePanelBrush : cueTextBrush;
        var image = icon is not null && !ReferenceEquals(icon, avatar)
            ? new ImageBrush { Source = icon, Stretch = Stretch.Uniform } : null;
        var marker = new Border
        {
            Classes = { "hud-cue" },
            Width = diameter, Height = diameter, CornerRadius = new CornerRadius(diameter / 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = image is not null
                ? new Ellipse
                {
                    Fill = actionFill is null ? image : symbolBrush,
                    OpacityMask = actionFill is null ? null : image,
                }
                : new TextBlock
                {
                    Text = ActionSymbol(action), FontSize = 22, Foreground = symbolBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
        };
        if (actionFill is not null)
            marker.Background = actionFill;

        var emblem = new Grid
        {
            Width = diameter + 10, Height = diameter + 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { marker },
        };
        if (avatar is not null)
            emblem.Children.Add(new Ellipse
            {
                Classes = { "hud-cue-avatar" },
                Fill = new ImageBrush { Source = avatar, Stretch = Stretch.UniformToFill },
            });

        var countBadge = CreateCueBadge("");
        countBadge.Classes.Add("hud-cue-count");
        countBadge.HorizontalAlignment = HorizontalAlignment.Right;
        countBadge.VerticalAlignment = VerticalAlignment.Top;
        countBadge.IsVisible = false;
        emblem.Children.Add(countBadge);

        var scale = new ScaleTransform();
        var offset = new TranslateTransform();
        var root = new StackPanel
        {
            IsHitTestVisible = false, Width = LegacyCueTimeline.GetCueWidth(action, preferences.LabelIndex == 1),
            Spacing = 1,
            RenderTransformOrigin = RelativePoint.TopLeft,
            RenderTransform = new TransformGroup { Children = { scale, offset } },
            Children = { emblem },
        };
        TextBlock? actionLabel = null;
        Border? keycap = null;
        if (actionFill is null)
        {
            if (preferences.LabelIndex == 2)
            {
                actionLabel = new TextBlock { Classes = { "hud-track-caption" }, Text = action.ActionLabel ?? action.Name };
                root.Children.Add(actionLabel);
            }
            else if (OperationKeyLabel(action) is { } label)
            {
                keycap = CreateOperationKeycap(action, label);
                root.Children.Add(keycap);
            }
        }
        return new CueView(root, scale, offset, marker, actionLabel, keycap, countBadge);
    }

    private static Border CreateOperationKeycap(HudAction action, string label)
    {
        var keycap = CreateCueBadge(label);
        keycap.Classes.Add("hud-operation-keycap");
        keycap.MinWidth = 26;
        keycap.Height = OperationKeycapHeight;
        ((TextBlock)keycap.Child!).FontSize = KeycapFontSize;
        keycap.Classes.Set("hud-combo-keycap", action.Type == "comboSkill");
        keycap.Classes.Set("hud-switch-keycap", action.Type == "switch");
        return keycap;
    }

    private static Border CreateCueBadge(string label) =>
        new() { Classes = { "hud-keycap" }, Child = new TextBlock { Text = label } };

    private void UpdateCueView(CueView view, PositionedCue cue, bool isFocused, long now, double scale)
    {
        var scaleChanged = view.Scale.ScaleX != scale;
        if (scaleChanged)
            view.Scale.ScaleX = view.Scale.ScaleY = scale;
        if (view.Keycap is { } keycap)
        {
            if (scaleChanged)
                ((TextBlock)keycap.Child!).FontSize = Math.Max(KeycapFontSize, MinScaledKeycapFontSize / scale);
            keycap.Classes.Set("hud-keycap-ready", isFocused);
        }

        if (view.AdditionalCount != cue.AdditionalCount)
        {
            view.AdditionalCount = cue.AdditionalCount;
            view.CountBadge.IsVisible = cue.AdditionalCount > 0;
            ((TextBlock)view.CountBadge.Child!).Text = cue.AdditionalCount > 0 ? $"+{cue.AdditionalCount}" : "";
        }

        var id = cue.Action.Id;
        var confirmed = player?.IsConfirmed(id) == true;
        var flashed = confirmationTimes.TryGetValue(id, out var confirmedAt) &&
            clock.GetElapsedTime(confirmedAt, now).TotalMilliseconds <= 420;
        view.Marker.BorderBrush = flashed || confirmed ? confirmedCueBrush : isFocused ? activeCueBrush : ElementBrush(cue.Action);
        view.Marker.Classes.Set("hud-emphasis", flashed || isFocused);
        if (view.ActionLabel is { } label)
            label.Foreground = confirmed ? confirmedCueBrush : isFocused ? activeCueBrush : cueTextBrush;
    }

    private void BuildResourceViews()
    {
        if (package?.Plan.Resources is not { } resources)
            return;
        if (resources.SkillPoints is { } sp)
        {
            skillPointView = MakeMeter(sp.Max, 92);
            ResourceMeters.Children.Add(skillPointView.Panel);
        }
        foreach (var track in package.Plan.Tracks)
        {
            var energy = resources.UltimateEnergy?.FirstOrDefault(curve => curve.TrackId == track.Id);
            if (energy is null)
                continue;
            var meter = MakeMeter(energy.Max, 64);
            energyViews.Add(track.Id, meter);
            ResourceMeters.Children.Add(meter.Panel);
        }
        ResourceMeters.IsVisible = ResourceMeters.Children.Count > 0;
    }

    private static ResourceMeter MakeMeter(double max, double width)
    {
        var label = new TextBlock { Classes = { "hud-caption" } };
        var bar = new ProgressBar { Classes = { "hud-meter" }, Maximum = max };
        return new(new StackPanel { Width = width, Spacing = 3, Children = { label, bar } },
            label, bar);
    }

    private IBrush ElementBrush(HudAction action) => action.Type switch
    {
        "comboSkill" or "ultimate" => cueTextBrush,
        "basicAttack" => cueMutedBrush,
        "dive" => diveCueBrush,
        "finisher" => finisherCueBrush,
        _ => action.Element is { } element
            ? elementBrushes.GetValueOrDefault(element, cueDividerBrush)
            : cueDividerBrush,
    };

    private void BuildTimedCosts(IReadOnlyList<HudAction> visible)
    {
        timedCosts = visible.GroupBy(action => action.StartMs).ToDictionary(
            group => group.Key,
            group => group.Any(action => !action.SpCost.HasValue)
                ? (double?)null : group.Sum(action => action.SpCost!.Value));
    }

    private void RenderResources(long? position, CueFrame? frame, bool finished)
    {
        if (preferences.CompactMode || position is not { } time || package?.Plan.Resources is not { } resources)
        {
            ResourcesPanel.IsVisible = false;
            return;
        }
        if (skillPointView is { } spMeter && resources.SkillPoints is { } sp)
        {
            var value = SampleResource(sp.Points, time, sp.Points.FirstOrDefault()?.Value ?? 0);
            var next = finished ? null : frame?.NextGroup.FirstOrDefault();
            var cost = preferences.Mode == HudPlaybackMode.Practice
                ? next?.SpCost : next is null ? null : timedCosts.GetValueOrDefault(next.StartMs);
            var shortOnPoints = cost is > 0 && value + 0.01 < cost;
            spMeter.Label.Text = $"技力 {value:0.#}/{sp.Max:0.#}";
            spMeter.Bar.Value = value;
            spMeter.Bar.Foreground = shortOnPoints ? meterShortBrush : meterFillBrush;
            SkillPointStatus.Text = cost is > 0 ? $"下组 {cost:0.#}{(shortOnPoints ? " · 技力不足" : "")}" : null;
            SkillPointStatus.IsVisible = cost is > 0;
            SkillPointStatus.Classes.Set("hud-danger-text", shortOnPoints);
        }
        HudTrack? comboTrack = null;
        HudComboWindow? comboWindow = null;
        foreach (var track in package.Plan.Tracks.OrderBy(track => track.Slot))
        {
            if (energyViews.TryGetValue(track.Id, out var meter) &&
                resources.UltimateEnergy?.FirstOrDefault(curve => curve.TrackId == track.Id) is { } energy)
            {
                var value = SampleResource(energy.Points, time);
                var ready = value >= energy.Max;
                meter.Label.Text = $"{track.Name} {(ready ? "蓄满" : $"{value:0.#}/{energy.Max:0.#}")}";
                meter.Bar.Value = value;
                meter.Bar.Foreground = ready ? confirmedCueBrush : meterFillBrush;
            }
            if (comboWindow is null)
            {
                comboWindow = resources.ComboWindows?.FirstOrDefault(window =>
                    window.TrackId == track.Id && window.StartMs <= time && time < window.EndMs);
                if (comboWindow is not null)
                    comboTrack = track;
            }
        }
        RenderEnemyBuffs(resources.EnemyBuffs ?? [], time);
        ResourceState.IsVisible = comboWindow is not null;
        ResourceState.Text = comboWindow is null ? null
            : $"连携可用  ·  {comboTrack?.Name}  {(comboWindow.EndMs - time) / 1000.0:0.0}s";
        ResourcesPanel.IsVisible = skillPointView is not null || energyViews.Count > 0
            || ResourceState.IsVisible || EnemyBuffs.IsVisible;
    }

    private void RenderEnemyBuffs(IReadOnlyList<HudEnemyBuff> buffs, long time)
    {
        if (buffs.Count == 0)
            return;
        // The editor publishes 30 fps phases. Sample their nearest simulated frame.
        var frame = Math.Floor(time * 30 / 1000.0 + 0.5);
        time = (long)Math.Floor(frame * 1000 / 30 + 0.5);
        if (time == buffSampleTime)
            return;
        buffSampleTime = time;
        var active = buffs.Where(buff => IsBuffPhaseVisible(buff, time))
            .GroupBy(buff => buff.BuffId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(buff => buff.EndMs > time)
                .ThenByDescending(buff => buff.StartMs).ThenByDescending(buff => buff.StartSequence).First())
            .ToArray();
        var key = string.Join('|', active.Select(buff => buff.Id));
        if (key == buffDisplayKey)
            return;
        buffDisplayKey = key;
        EnemyBuffs.Children.Clear();
        EnemyBuffs.IsVisible = active.Length > 0;
        if (active.Length == 0)
            return;
        EnemyBuffs.Children.Add(new TextBlock
        {
            Text = "敌方状态", Classes = { "hud-caption", "hud-muted" }, Margin = new Thickness(0, 0, 6, 0),
        });
        foreach (var buff in active.Take(8))
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 6, 0) };
            if (buff.Icon is { } path && GetIcon(path) is { } graphic)
                chip.Children.Add(new Image { Width = 14, Height = 14, Source = graphic });
            var badge = buff.DisplayCount ?? (buff.MaxStackCount == 1 && buff.Layers <= 1 ? null : buff.Layers);
            chip.Children.Add(new TextBlock
                { Text = badge is { } n ? $"{buff.Name} ×{n}" : buff.Name, Classes = { "hud-caption" } });
            EnemyBuffs.Children.Add(chip);
        }
        if (active.Length > 8)
            EnemyBuffs.Children.Add(new TextBlock
                { Text = $"+{active.Length - 8}", Classes = { "hud-caption" } });
    }

    internal static bool IsBuffPhaseVisible(HudEnemyBuff buff, long time) =>
        buff.StartMs < buff.EndMs && buff.StartMs <= time &&
        (time < buff.EndMs || (time == buff.EndMs && buff.EndReason is not
            ("enabledChanged" or "stackChanged" or "modifierChanged" or "reapplied" or "targetChanged")));

    private void ClearResourceViews()
    {
        ResourceMeters.Children.Clear();
        SkillPointStatus.IsVisible = false;
        EnemyBuffs.Children.Clear();
        EnemyBuffs.IsVisible = false;
        skillPointView = null;
        energyViews.Clear();
        buffDisplayKey = null;
        buffSampleTime = null;
    }
}
