using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal readonly record struct PositionedCue(HudAction Action, double CenterX, bool IsPast, int Row = 0,
    bool IsUpcoming = false);
internal readonly record struct CueTick(int Seconds, double X, bool IsMajor);
internal readonly record struct CueConnection(double Left, double Right);
internal sealed class CueFrame
{
    public List<PositionedCue> Cues { get; } = [];
    public List<HudAction> NextGroup { get; } = [];
    public List<CueTick> Ticks { get; } = [];
    public List<CueConnection> Connections { get; } = [];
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
    private const int CloseActionMilliseconds = 100;
    private const double CueGap = 8;

    private readonly record struct CuePlacement(double Center, double HalfWidth);

    private readonly IReadOnlyList<HudAction> timed;
    private readonly IReadOnlyList<HudAction> practice;
    private readonly HudAction[][] actionsByTrack;
    private readonly Dictionary<long, HudAction> simultaneousRepresentatives;
    private readonly Func<HudAction, bool, double> cueWidth;
    private readonly double keyboardPracticeWidth;
    private readonly double gamepadPracticeWidth;
    private readonly CuePlacement[] singleRowPlacements;
    private readonly List<(long Time, double Center)> singleRowAnchors = [];
    private (double PixelsPerMs, double Scale, bool Gamepad) singleRowLayout;

    public LegacyCueTimeline(IReadOnlyList<HudAction> timed, IReadOnlyList<HudAction> practice,
        IReadOnlyList<HudTrack>? tracks = null, Func<HudAction, bool, double>? cueWidth = null)
    {
        var slotById = tracks?.ToDictionary(track => track.Id, track => track.Slot);
        this.timed = slotById is null ? timed : timed.OrderBy(action => action.StartMs)
            .ThenBy(action => slotById.GetValueOrDefault(action.TrackId)).ToArray();
        this.practice = practice;
        this.cueWidth = cueWidth ?? GetCueWidth;
        keyboardPracticeWidth = Math.Max(IconSize * 1.65,
            practice.Select(action => this.cueWidth(action, false) + 4).DefaultIfEmpty().Max());
        gamepadPracticeWidth = Math.Max(GamepadHoldCueWidth + 4,
            practice.Select(action => this.cueWidth(action, true) + 4).DefaultIfEmpty().Max());
        singleRowPlacements = new CuePlacement[timed.Count];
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
        frame.Connections.Clear();
        var gate = Math.Min(width * 0.3, Math.Max(IconSize * 1.8, width * 0.12));
        frame.GateX = gate;
        frame.Scale = cueScale;
        frame.RowCount = GetRowCount(mode, staggered);
        var minimum = IconSize * cueScale / 2;
        var maximum = width + IconSize;
        if (mode == HudPlaybackMode.Practice)
        {
            var spacing = (gamepadKeycaps ? gamepadPracticeWidth : keyboardPracticeWidth) * cueScale;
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

        var scrollPosition = 0d;
        if (rowCount == 1)
        {
            UpdateSingleRowLayout(pixelsPerMs, frame.Scale, gamepadKeycaps);
            scrollPosition = GetSingleRowPosition(time, pixelsPerMs);
            AppendSingleRowCues(frame, time, nextTime, width, scrollPosition);
        }
        else
        {
            for (var row = 0; row < rowCount; row++)
                AppendVisible(actionsByTrack[row], row, frame.Cues);
        }

        var firstTick = (int)Math.Ceiling(time / 1000.0);
        var lastTick = (int)Math.Floor((time + rangeMs) / 1000);
        for (var second = firstTick; second <= lastTick; second++)
        {
            var tickTime = second * 1000L;
            var x = gate + (rowCount == 1
                ? GetSingleRowPosition(tickTime, pixelsPerMs) - scrollPosition
                : (tickTime - time) * pixelsPerMs);
            if (x > width)
                break;
            frame.Ticks.Add(new(second, x, second % 5 == 0));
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

    private void UpdateSingleRowLayout(double pixelsPerMs, double scale, bool gamepadKeycaps)
    {
        var layout = (pixelsPerMs, scale, gamepadKeycaps);
        if (singleRowLayout == layout)
            return;
        singleRowLayout = layout;
        singleRowAnchors.Clear();
        for (var i = 0; i < timed.Count; i++)
        {
            var action = timed[i];
            var halfWidth = cueWidth(action, gamepadKeycaps) * scale / 2;
            var center = action.StartMs * pixelsPerMs;
            if (i > 0)
            {
                var previous = singleRowPlacements[i - 1];
                var timeSpacing = (action.StartMs - timed[i - 1].StartMs) * pixelsPerMs;
                var minimumSpacing = previous.HalfWidth + halfWidth + CueGap * scale;
                center = previous.Center + Math.Max(timeSpacing, minimumSpacing);
            }
            singleRowPlacements[i] = new(center, halfWidth);

            // Close actions share a scroll anchor so the view does not try to cross a full icon
            // on every nearby frame. Matching and emphasis still use each action's timestamp.
            if (singleRowAnchors.Count == 0 || action.StartMs - singleRowAnchors[^1].Time > CloseActionMilliseconds)
                singleRowAnchors.Add((action.StartMs, center));
        }
    }

    private double GetSingleRowPosition(long time, double pixelsPerMs)
    {
        if (singleRowAnchors.Count == 0)
            return time * pixelsPerMs;
        var first = 0;
        var last = singleRowAnchors.Count;
        while (first < last)
        {
            var middle = first + (last - first) / 2;
            if (singleRowAnchors[middle].Time < time)
                first = middle + 1;
            else
                last = middle;
        }

        if (first == 0 || first == singleRowAnchors.Count)
        {
            var edge = singleRowAnchors[Math.Min(first, singleRowAnchors.Count - 1)];
            return edge.Center + (time - edge.Time) * pixelsPerMs;
        }

        var before = singleRowAnchors[first - 1];
        var after = singleRowAnchors[first];
        var fraction = (time - before.Time) / (double)(after.Time - before.Time);
        return before.Center + (after.Center - before.Center) * fraction;
    }

    private void AppendSingleRowCues(CueFrame frame, long time, long? nextTime, double width, double scrollPosition)
    {
        var offset = frame.GateX - scrollPosition;
        var iconRadius = IconSize * frame.Scale / 2;
        var first = 0;
        var last = singleRowPlacements.Length;
        while (first < last)
        {
            var middle = first + (last - first) / 2;
            var placement = singleRowPlacements[middle];
            if (offset + placement.Center + placement.HalfWidth < 0)
                first = middle + 1;
            else
                last = middle;
        }

        for (var i = first; i < timed.Count; i++)
        {
            var placement = singleRowPlacements[i];
            var center = offset + placement.Center;
            if (center - placement.HalfWidth > width)
                break;

            var action = timed[i];
            frame.Cues.Add(new(action, center, action.StartMs < time, IsUpcoming: action.StartMs == nextTime));
            if (i > first && action.StartMs - timed[i - 1].StartMs <= CloseActionMilliseconds)
                frame.Connections.Add(new(offset + singleRowPlacements[i - 1].Center + iconRadius, center - iconRadius));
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
