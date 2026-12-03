using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal readonly record struct PositionedCue(HudAction Action, double CenterX, bool IsPast, int Row = 0);
internal readonly record struct CueTick(int Seconds, double X, bool IsMajor);
internal sealed class CueFrame
{
    public List<PositionedCue> Cues { get; } = [];
    public List<HudAction> NextGroup { get; } = [];
    public List<CueTick> Ticks { get; } = [];
    public double GateX { get; set; }
    public int NextGroupCount { get; set; }
    public int RowCount { get; set; }
}

internal sealed class LegacyCueTimeline
{
    public const double IconSize = 52;
    private const double MaxScrollPixelsPerSecond = 220;
    private const int MaxVisibleCues = 96;
    private const int MaxCuesAtSameTime = 4;

    private readonly IReadOnlyList<HudAction> timed;
    private readonly IReadOnlyList<HudAction> practice;
    private readonly HudAction[][] actionsByTrack;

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
    }

    public CueFrame Project(HudPlaybackMode mode, long time, int practiceIndex, double width,
        bool staggered = false, double secondsAhead = 3, CueFrame? destination = null)
    {
        var frame = destination ?? new CueFrame();
        frame.Cues.Clear();
        frame.NextGroup.Clear();
        frame.Ticks.Clear();
        var gate = Math.Min(width * 0.3, Math.Max(IconSize * 1.8, width * 0.12));
        frame.GateX = gate;
        var minimum = IconSize / 2;
        var maximum = width + IconSize;
        if (mode == HudPlaybackMode.Practice)
        {
            var spacing = IconSize * 1.65;
            var first = Math.Max(0, practiceIndex + (int)Math.Ceiling((minimum - gate) / spacing));
            var after = Math.Min(practice.Count,
                practiceIndex + (int)Math.Floor((maximum - gate) / spacing) + 1);
            for (var i = first; i < after; i++)
                frame.Cues.Add(new(practice[i], gate + (i - practiceIndex) * spacing, i < practiceIndex));
            if (practiceIndex < practice.Count)
                frame.NextGroup.Add(practice[practiceIndex]);
            frame.NextGroupCount = frame.NextGroup.Count;
            frame.RowCount = 1;
            return frame;
        }

        var useTrackRows = staggered && actionsByTrack.Length != 0;
        var rowCount = useTrackRows ? actionsByTrack.Length : 1;
        var previewWidth = Math.Max(0, maximum - IconSize * 1.8 - gate);
        var minimumPreviewSeconds = Math.Clamp(secondsAhead, 1, 10);
        var rangeMs = Math.Max(minimumPreviewSeconds, previewWidth / MaxScrollPixelsPerSecond) * 1000;
        var pixelsPerMs = previewWidth / rangeMs;
        var nextIndex = LowerBound(timed, time - 20);
        var nextEnd = nextIndex < timed.Count ? LowerBound(timed, timed[nextIndex].StartMs + 1) : nextIndex;
        for (var i = nextIndex; i < Math.Min(nextEnd, nextIndex + MaxCuesAtSameTime); i++)
            frame.NextGroup.Add(timed[i]);
        frame.NextGroupCount = nextEnd - nextIndex;
        frame.RowCount = rowCount;
        if (pixelsPerMs == 0)
            return frame;

        var firstTick = (int)Math.Ceiling(time / 1000.0);
        var lastTick = (int)Math.Floor((time + rangeMs) / 1000);
        for (var second = firstTick; second <= lastTick; second++)
            frame.Ticks.Add(new(second, gate + (second * 1000L - time) * pixelsPerMs, second % 5 == 0));

        var visible = frame.Cues;
        if (useTrackRows)
        {
            for (var row = 0; row < rowCount; row++)
                AppendVisible(actionsByTrack[row], row);
        }
        else
        {
            AppendVisible(timed, 0);
        }
        return frame;

        void AppendVisible(IReadOnlyList<HudAction> actions, int row)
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
                    for (var member = i; member < Math.Min(groupEnd, i + MaxCuesAtSameTime) &&
                        visible.Count < limit; member++)
                        visible.Add(new(actions[member], x, cast.StartMs < time - 10, row));
                i = groupEnd;
            }
        }
    }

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
