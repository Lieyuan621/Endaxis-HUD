using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Endaxis.Hud.Desktop.Recording;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private readonly DispatcherTimer recordingTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private BattleRecordingSession? recorder;
    private RecordingWindow? recordingWindow;
    private string recordingDirectory = "";
    private bool choosingRecordingDirectory;

    private bool IsRecording => recorder?.IsRecording == true;

    private void InitializeRecording(BattleRecordingSession? session)
    {
        recorder = session;
        recordingDirectory = preferences.RecordingDirectory ?? settingsStore?.DefaultRecordingDirectory
            ?? Path.Combine(AppContext.BaseDirectory, "recordings");
        RecorderButton.Click += (_, _) => ShowRecorderWindow();
        recordingTimer.Tick += (_, _) =>
        {
            if (recorder?.HasFailed == true)
                StopRecording();
            else
                UpdateRecordingDisplay();
        };
    }

    private void OpenRecording()
    {
        if (windowsOverlay is not null)
            recorder ??= new((keys, receive, reportError) => new BattleInputCapture(this, keys, receive, reportError));
        RecorderButton.IsVisible = recorder is not null;
    }

    private void ShowRecorderWindow()
    {
        if (recorder is null)
            return;
        if (recordingWindow is not null)
        {
            recordingWindow.Activate();
            return;
        }

        var window = new RecordingWindow(windowsOverlay?.HasRecordingShortcut == true, ToggleRecording,
            ChooseRecordingDirectory);
        recordingWindow = window;
        window.Closed += (_, _) => recordingWindow = null;
        UpdateRecordingDisplay();
        window.Show(this);
    }

    private async Task ChooseRecordingDirectory()
    {
        if (recordingWindow is not { } window || choosingRecordingDirectory || IsRecording)
            return;

        choosingRecordingDirectory = true;
        UpdateRecordingDisplay();
        try
        {
            using var previous = Directory.Exists(recordingDirectory)
                ? await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(recordingDirectory)) : null;
            var folders = await window.StorageProvider.OpenFolderPickerAsync(new()
            {
                Title = "选择录制保存目录",
                SuggestedStartLocation = previous,
            });
            if (folders.Count == 0)
                return;
            using var selected = folders[0];
            if (!closed && ReferenceEquals(recordingWindow, window) && selected.TryGetLocalPath() is { } path)
            {
                recordingDirectory = path;
                preferences = preferences with { RecordingDirectory = path };
                settingsStore?.Save(preferences);
            }
        }
        catch (Exception error) when (BattleRecordingSession.IsExpectedError(error) || error is UriFormatException)
        {
            window.ShowDirectoryError(error.Message);
        }
        finally
        {
            choosingRecordingDirectory = false;
            UpdateRecordingDisplay();
        }
    }

    private void ToggleRecording()
    {
        if (recorder is null || closed)
            return;
        if (IsRecording)
        {
            StopRecording();
            return;
        }
        if (choosingRecordingDirectory || countdownPicker is not null || bindingWindow is not null || !OpenButton.IsEnabled)
            return;

        if (recorder.Start(recordingDirectory, bindings.Recording))
        {
            DisarmCountdown();
            if (player?.Snapshot().IsPlaying == true)
                player.Pause();
            ClearHeldInputs();
            OpenButton.IsEnabled = false;
            recordingTimer.Start();
        }
        else
        {
            SetNotice("录制失败，打开录制查看详情。");
        }
        UpdateRecordingDisplay();
        RenderPlayback();
    }

    private void StopRecording()
    {
        recordingTimer.Stop();
        recorder?.Stop();
        OpenButton.IsEnabled = true;
        UpdateRecordingDisplay();
        SetNotice(recorder?.LastSavedPath is not null ? "录制已保存。" : "录制失败，打开录制查看详情。");
        RenderPlayback();
    }

    private void UpdateRecordingDisplay()
    {
        var running = IsRecording;
        string? status = null;
        if (recorder is { IsRecording: true } current)
        {
            var elapsed = current.Elapsed;
            var focus = current.IsGameFocused ? "正在录制" : "等待终末地前台窗口";
            status = $"{focus} · {(int)elapsed.TotalMinutes:D2}:{elapsed.Seconds:D2} · {current.SampleCount:N0} 个采样";
        }

        RecorderButton.Classes.Set("hud-selected", running);
        RecordingIndicator.Text = status;
        RecordingIndicator.IsVisible = running;
        recordingWindow?.Update(recordingDirectory, running, choosingRecordingDirectory, status,
            recorder?.LastSavedPath, recorder?.Error);
    }

    private void CloseRecording()
    {
        recordingTimer.Stop();
        recorder?.Stop();
    }
}
