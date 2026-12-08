using System.Buffers.Binary;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Endaxis.Hud.Desktop.Recording;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class BattleRecordingSessionTests
{
    private static readonly int RawHeaderSize = 8 + IntPtr.Size * 2;

    [AvaloniaFact]
    public void PlainMouseMotionAllocatesNothingAndKeepsOrderWithClicks()
    {
        var samples = new List<CaptureSample>();
        using var capture = new BattleInputCapture(new Window(), new Dictionary<int, string>
        {
            [1] = "Button0",
        }, samples.Add, error => throw error);
        var packet = RawPacket(0, 24);
        var body = packet.AsSpan(RawHeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(body[12..], 3);
        BinaryPrimitives.WriteInt32LittleEndian(body[16..], -2);
        capture.DecodeRawPacket(packet);

        var startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
            capture.DecodeRawPacket(packet);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - startBytes);
        Assert.Empty(samples);

        BinaryPrimitives.WriteUInt16LittleEndian(body, 1); // Absolute coordinates are ignored.
        capture.DecodeRawPacket(packet);
        BinaryPrimitives.WriteUInt16LittleEndian(body, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(body[4..], 1);
        capture.DecodeRawPacket(packet);
        Assert.Collection(samples,
            motion => Assert.Equal<CapturedChange>(
                [new("mouse", "DeltaX", 30_003), new("mouse", "DeltaY", -20_002)], motion.Changes),
            click => Assert.Equal<CapturedChange>(
                [new("mouse", "Button0", 1), new("mouse", "DeltaX", 3), new("mouse", "DeltaY", -2)], click.Changes));
        Assert.True(samples[0].TimeUs <= samples[1].TimeUs);
    }

    [AvaloniaFact]
    public void RawInputKeepsShortMouseTapsAndOnlyPublishesBoundKeyboardEdges()
    {
        var samples = new List<CaptureSample>();
        using var capture = new BattleInputCapture(new Window(), new Dictionary<int, string>
        {
            [1] = "Button0", ['R'] = "KeyR",
        }, samples.Add, error => throw error);
        var keyboard = RawPacket(1, 16);
        var keyBody = keyboard.AsSpan(RawHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(keyBody[6..], 'R');
        capture.DecodeRawPacket(keyboard.AsSpan(0, RawHeaderSize - 1));
        capture.DecodeRawPacket(keyboard.AsSpan(0, keyboard.Length - 1));
        capture.DecodeRawPacket(RawPacket(2, 24));
        Assert.Empty(samples);

        BinaryPrimitives.WriteUInt16LittleEndian(keyBody[6..], 'A');
        capture.DecodeRawPacket(keyboard);
        BinaryPrimitives.WriteUInt16LittleEndian(keyBody[6..], 'R');
        capture.DecodeRawPacket(keyboard);
        capture.DecodeRawPacket(keyboard);
        BinaryPrimitives.WriteUInt16LittleEndian(keyBody[2..], 1);
        capture.DecodeRawPacket(keyboard);

        var mouse = RawPacket(0, 24);
        BinaryPrimitives.WriteUInt16LittleEndian(mouse.AsSpan(RawHeaderSize + 4), 3);
        capture.DecodeRawPacket(mouse.AsSpan(0, mouse.Length - 1));
        capture.DecodeRawPacket(mouse);
        Assert.Equal(
            [
                new("keyboard", "KeyR", 1), new("keyboard", "KeyR", 0),
                new("mouse", "Button0", 1), new("mouse", "Button0", 0),
            ],
            samples.Select(sample => Assert.Single(sample.Changes)));
    }

    private static byte[] RawPacket(int type, int bodySize)
    {
        var packet = new byte[RawHeaderSize + bodySize];
        BinaryPrimitives.WriteInt32LittleEndian(packet, type);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), packet.Length);
        return packet;
    }

    [Fact]
    public void SavesACompatibleRecordingWithItsBindingsAndFocusBoundaries()
    {
        var folder = Directory.CreateTempSubdirectory("endaxis-recording-test-");
        try
        {
            var profile = new HudBindings([new("combo", "R", "RB")]).Recording;
            IReadOnlyDictionary<int, string>? keys = null;
            var recording = new BattleRecordingSession((keyMap, receive, _) =>
            {
                keys = keyMap;
                return new SampleCapture(receive);
            });

            Assert.True(recording.Start(folder.FullName, profile), recording.Error);
            Assert.Equal("KeyR", keys!['R']);
            Assert.False(keys.ContainsKey('E'));
            Assert.Empty(folder.GetFiles("*.record.json"));
            Assert.Single(folder.GetFiles("*.partial"));
            recording.Stop();
            recording.Stop();

            var saved = Assert.Single(folder.GetFiles("*.record.json"));
            Assert.Equal(saved.FullName, recording.LastSavedPath);
            Assert.Empty(folder.GetFiles("*.partial"));
            Assert.False(recording.IsRecording);
            using var doc = JsonDocument.Parse(File.ReadAllText(saved.FullName));
            var root = doc.RootElement;
            Assert.Equal("battleInputRecording", root.GetProperty("kind").GetString());
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.Equal(100_000, root.GetProperty("durationUs").GetInt64());
            Assert.Contains(root.GetProperty("bindings").EnumerateArray(), binding =>
                binding.GetProperty("action").GetString() == "combo" &&
                binding.GetProperty("controls")[0].GetProperty("code").GetString() == "KeyR");
            var samples = root.GetProperty("samples");
            Assert.Equal("lost", samples[0].GetProperty("focus").GetString());
            Assert.Equal("gained", samples[1].GetProperty("focus").GetString());
            Assert.Equal("KeyR", samples[2].GetProperty("changes")[0].GetProperty("code").GetString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void FailedCaptureKeepsThePartialFileAndLetsTheNextSessionStart()
    {
        var folder = Directory.CreateTempSubdirectory("endaxis-recording-failure-");
        try
        {
            Action<Exception>? fail = null;
            var recording = new BattleRecordingSession((_, receive, reportError) =>
            {
                fail = reportError;
                return new SampleCapture(receive);
            });
            Assert.True(recording.Start(folder.FullName, HudBindings.Default.Recording), recording.Error);
            fail!(new IOException("采集失败"));
            recording.Stop();
            Assert.Contains("采集失败", recording.Error);
            var partial = Assert.Single(folder.GetFiles("*.partial"));
            Assert.Contains(partial.FullName, recording.Error);
            Assert.Empty(folder.GetFiles("*.record.json"));
            Assert.True(recording.Start(folder.FullName, HudBindings.Default.Recording), recording.Error);
            recording.Stop();
            Assert.Null(recording.Error);
            Assert.Single(folder.GetFiles("*.record.json"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private sealed class SampleCapture(Action<CaptureSample> receive) : IRecordingCapture
    {
        public bool IsGameFocused => true;

        public void Start()
        {
            receive(new(0, CaptureSampleKind.Started, [], Focused: false));
            receive(new(1_000, CaptureSampleKind.FocusGained, []));
            receive(new(30_000, CaptureSampleKind.Sample, [new("keyboard", "KeyR", 1)]));
            receive(new(60_000, CaptureSampleKind.Sample, [new("keyboard", "KeyR", 0)]));
        }

        public void Dispose() => receive(new(100_000, CaptureSampleKind.Ended, []));
    }
}
