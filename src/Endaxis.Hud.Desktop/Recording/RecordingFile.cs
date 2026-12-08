using System.Text.Json;

namespace Endaxis.Hud.Desktop.Recording;

internal enum CaptureSampleKind { Started, Sample, FocusGained, FocusLost, Ended }

internal sealed record CapturedChange(string Device, string Code, double Value);

internal sealed record CaptureSample(long TimeUs, CaptureSampleKind Kind, IReadOnlyList<CapturedChange> Changes,
    IReadOnlyList<string>? Connected = null, IReadOnlyList<string>? Disconnected = null, bool Focused = true);

/// <summary>逐个写入 V1 采样，正常结束并刷盘后才发布 JSON 文件。</summary>
internal sealed class RecordingFile : IDisposable
{
    private static readonly string[] Devices = ["keyboard", "mouse", "pad1", "pad2", "pad3", "pad4"];
    private readonly FileStream stream;
    private readonly Utf8JsonWriter writer;
    private bool started, finished, disposed;
    private long previousUs;
    public int SampleCount { get; private set; }
    public string FilePath { get; }
    public string PartialPath => FilePath + ".partial";
    public bool IsSaved { get; private set; }

    public RecordingFile(string directory, Binding[] bindings)
    {
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, $"Endaxis_Input_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.record.json");
        stream = new FileStream(PartialPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        writer = new Utf8JsonWriter(stream);
        try
        {
            writer.WriteStartObject();
            writer.WriteString("kind", "battleInputRecording");
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("devices");
            foreach (string id in Devices)
            {
                writer.WriteStartObject();
                writer.WriteString("id", id);
                writer.WriteString("kind", id.StartsWith("pad", StringComparison.Ordinal) ? "gamepad" : id);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WritePropertyName("bindings");
            JsonSerializer.Serialize(writer, bindings, Bindings.JsonOptions);
        }
        catch { Dispose(); throw; }
    }

    public void Append(CaptureSample sample)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (finished || sample.TimeUs < previousUs)
            throw new InvalidDataException("录制采样顺序异常。");
        foreach (var change in sample.Changes)
            if (!double.IsFinite(change.Value)) throw new InvalidDataException("输入值必须为有限数值。");
        previousUs = sample.TimeUs;
        if (sample.Kind == CaptureSampleKind.Started)
        {
            if (started) throw new InvalidDataException("重复的录制起点。");
            WriteChanges("initial", sample.Changes);
            writer.WriteStartArray("samples");
            started = true;
            // V1 将声明的设备视为在线，首个采样补齐起点的可用性。
            if (!sample.Focused || sample.Disconnected is { Count: > 0 })
                WriteSample(new(0, sample.Focused ? CaptureSampleKind.Sample : CaptureSampleKind.FocusLost,
                    [], Disconnected: sample.Disconnected));
            return;
        }
        if (!started) throw new InvalidDataException("录制缺少起始状态。");
        if (sample.Kind != CaptureSampleKind.Ended)
        {
            WriteSample(sample);
            return;
        }
        finished = true;
        writer.WriteEndArray();
        writer.WriteNumber("durationUs", sample.TimeUs);
        writer.WriteEndObject();
        writer.Flush();
        stream.Flush(flushToDisk: true);
        Dispose();
        File.Move(PartialPath, FilePath);
        IsSaved = true;
    }

    private void WriteChanges(string property, IReadOnlyList<CapturedChange> changes)
    {
        writer.WriteStartArray(property);
        foreach (var change in changes)
        {
            writer.WriteStartObject();
            writer.WriteString("device", change.Device);
            writer.WriteString("code", change.Code);
            writer.WriteNumber("value", change.Value);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private void WriteDeviceIds(string property, IReadOnlyList<string>? devices)
    {
        if (devices is not { Count: > 0 }) return;
        writer.WriteStartArray(property);
        foreach (string id in devices) writer.WriteStringValue(id);
        writer.WriteEndArray();
    }

    private void WriteSample(CaptureSample sample)
    {
        writer.WriteStartObject();
        writer.WriteNumber("timeUs", sample.TimeUs);
        WriteChanges("changes", sample.Changes);
        if (sample.Kind == CaptureSampleKind.FocusGained) writer.WriteString("focus", "gained");
        if (sample.Kind == CaptureSampleKind.FocusLost) writer.WriteString("focus", "lost");
        WriteDeviceIds("connected", sample.Connected);
        WriteDeviceIds("disconnected", sample.Disconnected);
        writer.WriteEndObject();
        if (++SampleCount % 256 == 0) writer.Flush();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { writer.Dispose(); }
        finally { stream.Dispose(); }
    }
}
