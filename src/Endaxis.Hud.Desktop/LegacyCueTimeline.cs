using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal readonly record struct PositionedCue(HudAction Action, double CenterX, bool IsPast, int Row = 0,
    double RelativeScale = 1, int RepeatCount = 1, int MoreCount = 0, bool IsUpcoming = false,
    long? LastStartMs = null);
internal readonly record struct CueTick(int Seconds, double X, bool IsMajor);
internal sealed class CueFrame
{
    public List<PositionedCue> Cues { get; } = [];
    public List<HudAction> NextGroup { get; } = [];
    public List<CueTick> Ticks { get; } = [];
    public double GateX { get; set; }
    public int NextGroupCount { get; set; }
    public int RowCount { get; set; }
    public double Scale { get; set; } = 1;
}

internal sealed class LegacyCueTimeline
{
    public const double IconSize = 52;
    public const double CueWidth = 68;
    private const double GamepadHoldCueWidth = 104;
    private const double MaxScrollPixelsPerSecond = 220;
    private const int MaxVisibleCues = 96;
    private const int MaxCuesAtSameTime = 4;
    private const int SingleRowPreviewLength = 4;
    private const double PackedCueScale = 0.86;
    private const double PackedAttackScale = 0.68;
    private const double CueGap = 8;

    private readonly record struct SingleRowEntry(HudAction Action, long LastMs, int Count = 1);
    private sealed record SingleRowGroup(List<SingleRowEntry> Entries, double RightEdge);

    private readonly IReadOnlyList<HudAction> timed;
    private readonly IReadOnlyList<HudAction> practice;
    private readonly HudAction[][] actionsByTrack;
    private readonly Dictionary<long, HudAction> simultaneousRepresentatives;
    private readonly List<SingleRowGroup> singleRowGroups = [];
    private (double PixelsPerMs, double Scale, bool Gamepad) singleRowLayout;

    public LegacyCueTimeline(IReadOnlyList<HudAction> timed, IReadOnlyList<HudAction> practice,
        IReadOnlyList<HudTrack>? tracks = null)
    {
        var slotById = tracks?.ToDictionary(track => track.Id, track => track.Slot);
        this.timed = slotById is null ? timed : timed.OrderBy(action => action.StartMs)
            .ThenBy(action => slotById.GetValueOrDefault(action.TrackId)).ToArray();
        this.practice = practice;
        actionsByTrack = tracks?.OrderBy(track => track.Slot)
            .Select(track => timed.Where(action => action.TrackId == track.Id).ToArray())
            .ToArray() ?? [];
        simultaneousRepresentatives = this.timed.GroupBy(action => action.StartMs)
            .Where(group => group.Skip(1).Any())
            .ToDictionary(group => group.Key, group => group.FirstOrDefault(action => !IsNormalAttack(action)) ?? group.First());
    }

    public int GetRowCount(HudPlaybackMode mode, bool staggered) =>
        mode == HudPlaybackMode.Timed && staggered ? Math.Max(1, actionsByTrack.Length) : 1;

    internal static double GetCueWidth(HudAction action, bool gamepadKeycaps) =>
        gamepadKeycaps && action.Type == "ultimate" ? GamepadHoldCueWidth : CueWidth;

    public CueFrame Project(HudPlaybackMode mode, long time, int practiceIndex, double width,
        bool staggered = false, double secondsAhead = 3, CueFrame? destination = null, double cueScale = 1,
        bool gamepadKeycaps = false)
    {
        var frame = destination ?? new CueFrame();
        frame.Cues.Clear();
        frame.NextGroup.Clear();
        frame.Ticks.Clear();
        var gate = Math.Min(width * 0.3, Math.Max(IconSize * 1.8, width * 0.12));
        frame.GateX = gate;
        frame.Scale = cueScale;
        frame.RowCount = GetRowCount(mode, staggered);
        var minimum = IconSize * cueScale / 2;
        var maximum = width + IconSize;
        if (mode == HudPlaybackMode.Practice)
        {
            var spacing = (gamepadKeycaps ? GamepadHoldCueWidth + 4 : IconSize * 1.65) * cueScale;
            var first = Math.Max(0, practiceIndex + (int)Math.Ceiling((minimum - gate) / spacing));
            var after = Math.Min(practice.Count,
                practiceIndex + (int)Math.Floor((maximum - gate) / spacing) + 1);
            for (var i = first; i < after; i++)
                frame.Cues.Add(new(practice[i], gate + (i - practiceIndex) * spacing, i < practiceIndex));
            if (practiceIndex < practice.Count)
                frame.NextGroup.Add(practice[practiceIndex]);
            frame.NextGroupCount = frame.NextGroup.Count;
            return frame;
        }

        var rowCount = frame.RowCount;
        var previewWidth = Math.Max(0, maximum - IconSize * 1.8 - gate);
        var minimumPreviewSeconds = Math.Clamp(secondsAhead, 1, 10);
        var rangeMs = Math.Max(minimumPreviewSeconds, previewWidth / MaxScrollPixelsPerSecond) * 1000;
        var pixelsPerMs = previewWidth / rangeMs;
        var nextIndex = LowerBound(timed, rowCount == 1 ? time : time - 20);
        long? nextTime = nextIndex < timed.Count ? timed[nextIndex].StartMs : null;
        var nextEnd = nextTime is { } upcoming ? LowerBound(timed, upcoming + 1) : nextIndex;
        HudAction? representative = null;
        if (rowCount == 1 && nextTime is { } groupTime &&
            simultaneousRepresentatives.TryGetValue(groupTime, out representative))
            frame.NextGroup.Add(representative);
        for (var i = nextIndex; i < nextEnd && frame.NextGroup.Count < MaxCuesAtSameTime; i++)
        {
            if (!ReferenceEquals(timed[i], representative))
                frame.NextGroup.Add(timed[i]);
        }
        frame.NextGroupCount = nextEnd - nextIndex;
        if (pixelsPerMs == 0)
            return frame;

        var firstTick = (int)Math.Ceiling(time / 1000.0);
        var lastTick = (int)Math.Floor((time + rangeMs) / 1000);
        for (var second = firstTick; second <= lastTick; second++)
            frame.Ticks.Add(new(second, gate + (second * 1000L - time) * pixelsPerMs, second % 5 == 0));

        if (rowCount == 1)
        {
            AppendSingleRowCues(frame, time, nextTime, width, pixelsPerMs, gamepadKeycaps);
        }
        else
        {
            for (var row = 0; row < rowCount; row++)
                AppendVisible(actionsByTrack[row], row, frame.Cues);
        }
        return frame;

        void AppendVisible(IReadOnlyList<HudAction> actions, int row, List<PositionedCue> visible)
        {
            var start = LowerBound(actions, time + (long)Math.Floor((minimum - gate) / pixelsPerMs));
            var limit = visible.Count + MaxVisibleCues / rowCount;
            for (var i = start; i < actions.Count && visible.Count < limit;)
            {
                var cast = actions[i];
                var x = gate + (cast.StartMs - time) * pixelsPerMs;
                if (x > maximum)
                    break;
                var groupEnd = LowerBound(actions, cast.StartMs + 1);
                if (x >= minimum)
                {
                    for (var member = i; member < Math.Min(groupEnd, i + MaxCuesAtSameTime) &&
                        visible.Count < limit; member++)
                        visible.Add(new(actions[member], x, cast.StartMs < time - 10, row));
                }
                i = groupEnd;
            }
        }
    }

    private void AppendSingleRowCues(CueFrame frame, long time, long? nextTime, double width,
        double pixelsPerMs, bool gamepadKeycaps)
    {
        // Reserve space for labels as well as the circles, including long controller chords.
        var spacing = ((gamepadKeycaps ? GamepadHoldCueWidth : CueWidth * PackedCueScale) + CueGap) * frame.Scale;
        var layout = (pixelsPerMs, frame.Scale, gamepadKeycaps);
        if (singleRowLayout != layout)
        {
            singleRowLayout = layout;
            BuildSingleRowGroups(pixelsPerMs, frame.Scale, spacing, gamepadKeycaps);
        }

        var origin = frame.GateX - time * pixelsPerMs;
        var first = 0;
        var last = singleRowGroups.Count;
        while (first < last)
        {
            var middle = first + (last - first) / 2;
            if (origin + singleRowGroups[middle].RightEdge < 0)
                first = middle + 1;
            else
                last = middle;
        }

        for (var i = first; i < singleRowGroups.Count && frame.Cues.Count < MaxVisibleCues; i++)
        {
            var entries = singleRowGroups[i].Entries;
            var x = frame.GateX + (entries[0].Action.StartMs - time) * pixelsPerMs;
            if (x > width + GamepadHoldCueWidth * frame.Scale / 2)
                break;

            // Very dense groups use a fixed preview space. Show the next entries there as earlier ones pass.
            var previewStart = 0;
            var lastPreviewStart = Math.Max(0, entries.Count - SingleRowPreviewLength);
            while (previewStart < lastPreviewStart)
            {
                var middle = previewStart + (lastPreviewStart - previewStart) / 2;
                if (entries[middle].LastMs < time)
                    previewStart = middle + 1;
                else
                    lastPreviewStart = middle;
            }
            var previewEnd = Math.Min(entries.Count, previewStart + SingleRowPreviewLength);
            for (var j = previewStart; j < previewEnd && frame.Cues.Count < MaxVisibleCues; j++)
            {
                var entry = entries[j];
                var relativeScale = entries.Count == 1 ? 1 : IsNormalAttack(entry.Action) ? PackedAttackScale : PackedCueScale;
                var center = x + (j - previewStart) * spacing;
                var halfWidth = GetCueWidth(entry.Action, gamepadKeycaps) * relativeScale * frame.Scale / 2;
                if (center + halfWidth < 0 || center - halfWidth > width)
                    continue;
                frame.Cues.Add(new(entry.Action, center, entry.LastMs < time, RelativeScale: relativeScale,
                    RepeatCount: entry.Count, MoreCount: j == previewEnd - 1 ? entries.Count - previewEnd : 0,
                    IsUpcoming: nextTime is { } upcoming && entry.Action.StartMs <= upcoming && upcoming <= entry.LastMs,
                    LastStartMs: entry.LastMs));
            }
        }
    }

    private void BuildSingleRowGroups(double pixelsPerMs, double scale, double spacing, bool gamepadKeycaps)
    {
        singleRowGroups.Clear();
        for (var first = 0; first < timed.Count;)
        {
            var anchor = timed[first];
            var entries = new List<SingleRowEntry> { new(anchor, anchor.StartMs) };
            var anchorX = anchor.StartMs * pixelsPerMs;
            var anchorRadius = GetCueWidth(anchor, gamepadKeycaps) * scale / 2;
            var rightExtent = anchorRadius;
            var end = first + 1;
            for (; end < timed.Count; end++)
            {
                var action = timed[end];
                var radius = GetCueWidth(action, gamepadKeycaps) * scale / 2;
                if (action.StartMs * pixelsPerMs - anchorX >= rightExtent + CueGap * scale + radius)
                    break;

                var previous = entries[^1];
                if (IsNormalAttack(action) && IsNormalAttack(previous.Action) && previous.Action.TrackId == action.TrackId)
                {
                    entries[^1] = previous with { LastMs = action.StartMs, Count = previous.Count + 1 };
                }
                else
                {
                    entries.Add(new(action, action.StartMs));
                    // Keep enough space even if a later entry with a wider label enters the preview.
                    rightExtent = Math.Max(anchorRadius, (Math.Min(entries.Count, SingleRowPreviewLength) - 0.5) * spacing);
                }
            }
            singleRowGroups.Add(new(entries, anchorX + rightExtent));
            first = end;
        }
    }

    internal static bool IsNormalAttack(HudAction action) => action.Type == "basicAttack" && !action.HeavyAttack;

    private static int LowerBound(IReadOnlyList<HudAction> source, long time)
    {
        var left = 0;
        var right = source.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (source[middle].StartMs < time)
                left = middle + 1;
            else
                right = middle;
        }
        return left;
    }
}
