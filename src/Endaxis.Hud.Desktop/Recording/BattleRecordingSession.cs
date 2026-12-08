using System.ComponentModel;
using System.Diagnostics;

namespace Endaxis.Hud.Desktop.Recording;

internal interface IRecordingCapture : IDisposable
{
    bool IsGameFocused { get; }
    void Start();
}

internal sealed class BattleRecordingSession(
    Func<IReadOnlyDictionary<int, string>, Action<CaptureSample>, Action<Exception>, IRecordingCapture> createCapture)
{
    private readonly Stopwatch elapsed = new();
    private IRecordingCapture? capture;
    private RecordingFile? file;
    private Exception? fault;

    public bool IsRecording => capture is not null;
    public bool HasFailed => fault is not null;
    public bool IsGameFocused => capture?.IsGameFocused == true;
    public TimeSpan Elapsed => elapsed.Elapsed;
    public int SampleCount => file?.SampleCount ?? 0;
    public string? LastSavedPath { get; private set; }
    public string? Error { get; private set; }

    public bool Start(string directory)
    {
        if (IsRecording)
            return false;

        Error = null;
        LastSavedPath = null;
        try
        {
            var profile = Bindings.Load(Path.Combine(directory, "bindings.json"));
            file = new RecordingFile(directory, profile.Bindings);
            capture = createCapture(profile.KeyMap, Receive, OnFault);
            capture.Start();
            if (HasFailed)
            {
                Stop();
                return false;
            }
            elapsed.Restart();
            return true;
        }
        catch (Exception error) when (IsExpectedError(error))
        {
            OnFault(error);
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        if (capture is null && file is null && !HasFailed)
            return;

        elapsed.Stop();
        try { capture?.Dispose(); }
        catch (Exception error) when (IsExpectedError(error)) { OnFault(error); }
        finally { capture = null; }

        try { file?.Dispose(); }
        catch (Exception error) when (IsExpectedError(error)) { OnFault(error); }

        if (file?.IsSaved == true && !HasFailed)
            LastSavedPath = file.FilePath;
        else
        {
            Error = fault?.Message ?? "录制未能保存。";
            if (file is not null && File.Exists(file.PartialPath))
                Error += $"{Environment.NewLine}未完成的文件：{file.PartialPath}";
        }
        file = null;
        fault = null;
    }

    private void Receive(CaptureSample sample)
    {
        if (file is null || HasFailed)
            return;
        try { file.Append(sample); }
        catch (Exception error) when (IsExpectedError(error)) { OnFault(error); }
    }

    private void OnFault(Exception error) => fault ??= error;

    internal static bool IsExpectedError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or Win32Exception or ArgumentException or NotSupportedException
        or DllNotFoundException or EntryPointNotFoundException;
}
