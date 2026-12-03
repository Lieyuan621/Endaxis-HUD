using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private sealed record ResourceMeter(StackPanel Panel, TextBlock Label, ProgressBar Bar);
    private static readonly IBrush ActiveCueBrush = new SolidColorBrush(Color.FromRgb(255, 212, 82));
    private static readonly IBrush MeterShortBrush = new SolidColorBrush(Color.FromRgb(246, 113, 112));
    private readonly Dictionary<int, StackPanel> tickViews = [];
    private readonly Dictionary<string, ResourceMeter> energyViews = new(StringComparer.Ordinal);
    private ResourceMeter? skillPointView;
    private Dictionary<long, double?> timedCosts = [];
    private string? buffDisplayKey;
    private long? buffSampleTime;
    private double CurrentCueRowHeight = CueRowHeight;
    private ScaleTransform cueScale = new(1, 1);

    private void RenderTicks(IReadOnlyList<CueTick> ticks)
    {
        if (preferences.CompactMode)
            ticks = [];
        foreach (var view in tickViews.Values)
            view.IsVisible = false;
        foreach (var tick in ticks)
        {
            if (!tickViews.TryGetValue(tick.Seconds, out var view))
            {
                view = new StackPanel
                {
                    IsHitTestVisible = false,
                    Width = 34,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{tick.Seconds}s", FontSize = 9,
                            Foreground = tick.IsMajor ? Brushes.White : Brushes.LightGray,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new Border
                        {
                            Width = 1, Height = tick.IsMajor ? 6 : 3,
                            Background = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center,
                        },
                    },
                };
                tickViews.Add(tick.Seconds, view);
                CueStrip.Children.Add(view);
            }
            Canvas.SetLeft(view, tick.X - view.Width / 2);
            view.IsVisible = true;
        }
        foreach (var seconds in tickViews.Keys.Where(key => !tickViews[key].IsVisible).ToArray())
        {
            CueStrip.Children.Remove(tickViews[seconds]);
            tickViews.Remove(seconds);
        }
    }

    private void UpdateCueView(StackPanel view, PositionedCue cue, IReadOnlyList<HudAction> nextGroup, long now)
    {
        var id = cue.Action.Id;
        var confirmed = player?.IsConfirmed(id) == true;
        var isNext = nextGroup.Any(action => action.Id == id);
        var flashed = confirmationTimes.TryGetValue(id, out var confirmedAt) &&
            clock.GetElapsedTime(confirmedAt, now).TotalMilliseconds <= 420;
        var border = (Border)view.Children[0];
        border.BorderBrush = flashed || confirmed ? Brushes.PaleGreen : isNext ? ActiveCueBrush : ElementBrush(cue.Action);
        border.BorderThickness = new Thickness(flashed || isNext ? 2 : 1);
        var caption = (TextBlock)view.Children[1];
        caption.Text = Keycap(cue.Action);
        caption.Foreground = confirmed ? Brushes.PaleGreen : isNext ? ActiveCueBrush : Brushes.White;
    }

    private Control CreateCueEffects(HudAction action)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, HorizontalAlignment = HorizontalAlignment.Center };
        if (!preferences.ShowStatusEffects || action.StatusEffects is not { Count: > 0 } effects)
            return row;
        var descriptions = new List<string>();
        foreach (var effect in effects.Take(4))
        {
            descriptions.Add(effect.From is { Length: > 0 } source ? $"{source} → {effect.Result}" : effect.Result);
            if (effect.FromIcon is { } fromPath && GetIcon(fromPath) is { } fromImage)
                row.Children.Add(new Image { Width = 10, Height = 10, Source = fromImage });
            if (effect.Icon is { } path && GetIcon(path) is { } image)
                row.Children.Add(new Image { Width = 12, Height = 12, Source = image });
            else
                row.Children.Add(new TextBlock { Text = effect.Result, FontSize = 8, MaxWidth = 44 });
        }
        ToolTip.SetTip(row, string.Join("  ·  ", descriptions));
        return row;
    }

    private void BuildResourceViews()
    {
        if (package?.Plan.Resources is not { } resources)
            return;
        if (resources.SkillPoints is { } sp)
        {
            skillPointView = MakeMeter(sp.Max, 154);
            ResourceMeters.Children.Add(skillPointView.Panel);
        }
        foreach (var track in package.Plan.Tracks)
        {
            var energy = resources.UltimateEnergy?.FirstOrDefault(curve => curve.TrackId == track.Id);
            if (energy is null)
                continue;
            var meter = MakeMeter(energy.Max, 90);
            energyViews.Add(track.Id, meter);
            ResourceMeters.Children.Add(meter.Panel);
        }
    }

    private static ResourceMeter MakeMeter(double max, double width)
    {
        var label = new TextBlock { FontSize = 11 };
        var bar = new ProgressBar { MinHeight = 4, Height = 4, Maximum = max };
        return new(new StackPanel { Width = width, Margin = new Thickness(0, 0, 7, 0), Spacing = 3, Children = { label, bar } },
            label, bar);
    }

    private static IBrush ElementBrush(HudAction action) => action.Type switch
    {
        "comboSkill" or "ultimate" => ActiveCueBrush,
        "basicAttack" => Brushes.Gray,
        _ => action.Element switch
        {
            "heat" => Brushes.Coral,
            "electric" => Brushes.Plum,
            "cryo" => Brushes.LightSkyBlue,
            "nature" => Brushes.LightGreen,
            "physical" => Brushes.Silver,
            _ => Brushes.Transparent,
        },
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
        ResourcesPanel.IsVisible = skillPointView is not null || energyViews.Count > 0 ||
            resources.ComboWindows is { Count: > 0 } || resources.EnemyBuffs is { Count: > 0 };
        if (skillPointView is { } spMeter && resources.SkillPoints is { } sp)
        {
            var value = SampleResource(sp.Points, time, sp.Points.FirstOrDefault()?.Value ?? 0);
            var next = finished ? null : frame?.NextGroup.FirstOrDefault();
            var cost = preferences.Mode == HudPlaybackMode.Practice
                ? next?.SpCost : next is null ? null : timedCosts.GetValueOrDefault(next.StartMs);
            var shortOnPoints = cost is > 0 && value + 0.01 < cost;
            var details = cost is > 0 ? $"  下组 {cost:0.#}{(shortOnPoints ? " · 技力不足" : "")}" : "";
            spMeter.Label.Text = $"技力 {value:0.#}/{sp.Max:0.#}{details}";
            spMeter.Bar.Value = value;
            spMeter.Bar.Foreground = shortOnPoints ? MeterShortBrush : ActiveCueBrush;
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
                meter.Bar.Foreground = ready ? Brushes.PaleGreen : Brushes.LightSkyBlue;
            }
            if (comboWindow is null)
            {
                comboWindow = resources.ComboWindows?.FirstOrDefault(window =>
                    window.TrackId == track.Id && window.StartMs <= time && time < window.EndMs);
                if (comboWindow is not null)
                    comboTrack = track;
            }
        }
        ResourceState.Text = comboWindow is not null
            ? $"连携可用  ·  {comboTrack?.Name}  {(comboWindow.EndMs - time) / 1000.0:0.0}s"
            : "连携未开启";
        RenderEnemyBuffs(resources.EnemyBuffs ?? [], time);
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
        EnemyBuffs.Children.Add(new TextBlock { Text = "敌方状态", FontSize = 11, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var buff in active.Take(8))
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(0, 0, 6, 0) };
            if (buff.Icon is { } path && GetIcon(path) is { } graphic)
                chip.Children.Add(new Image { Width = 14, Height = 14, Source = graphic });
            var badge = buff.DisplayCount ?? (buff.MaxStackCount == 1 && buff.Layers <= 1 ? null : buff.Layers);
            chip.Children.Add(new TextBlock { Text = badge is { } n ? $"{buff.Name} ×{n}" : buff.Name, FontSize = 11 });
            EnemyBuffs.Children.Add(chip);
        }
        if (active.Length > 8)
            EnemyBuffs.Children.Add(new TextBlock { Text = $"+{active.Length - 8}", FontSize = 11 });
    }

    internal static bool IsBuffPhaseVisible(HudEnemyBuff buff, long time) =>
        buff.StartMs < buff.EndMs && buff.StartMs <= time &&
        (time < buff.EndMs || (time == buff.EndMs && buff.EndReason is not
            ("enabledChanged" or "stackChanged" or "modifierChanged" or "reapplied" or "targetChanged")));

    private void ClearResourceViews()
    {
        ResourceMeters.Children.Clear();
        EnemyBuffs.Children.Clear();
        EnemyBuffs.IsVisible = false;
        skillPointView = null;
        energyViews.Clear();
        buffDisplayKey = null;
        buffSampleTime = null;
    }
}
