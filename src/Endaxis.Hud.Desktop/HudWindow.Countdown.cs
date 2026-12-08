using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private CountdownReferenceStore? countdownStore;
    private CountdownReference? countdownReference;
    private CountdownTemplate? countdownTemplate;
    private CancellationTokenSource? countdownPicker;
    private CancellationTokenSource? countdownWatch;
    private string? countdownMessage;

    private void InitializeCountdown()
    {
        countdownStore = settingsStore?.CreateCountdownStore();
        CountdownSelectButton.Click += async (_, _) => await SelectCountdownRegion();
        CountdownClearButton.Click += (_, _) => ClearCountdownRegion();
        CountdownArmButton.Click += (_, _) =>
        {
            if (countdownWatch is not null)
                DisarmCountdown();
            else
                ArmCountdown();
        };
    }

    private void OpenCountdown()
    {
        if (windowsOverlay is null)
            return;
        Screens.Changed += CountdownScreensChanged;
        if (countdownStore?.Load() is { } stored)
        {
            SetCountdownReference(stored.Reference, stored.Template);
            if (stored.Reference.ResolveRegion(Screens.All) is null)
                countdownMessage = "原选区的显示器或显示设置已变更，请重新框选。";
        }
        CountdownSettings.IsVisible = true;
    }

    private void CloseCountdown()
    {
        if (windowsOverlay is not null)
            Screens.Changed -= CountdownScreensChanged;
        StopCountdownWatch();
        countdownPicker?.Cancel();
        SetCountdownReference(null, null);
    }

    private bool CanArmCountdown(HudPlaybackSnapshot? state) =>
        windowsOverlay is not null && !IsRecording && bindingWindow is null && countdownPicker is null && OpenButton.IsEnabled &&
        state is { Mode: HudPlaybackMode.Timed, IsPlaying: false } && player?.Plan.Actions.Count > 0;

    private void UpdateCountdownControls(HudPlaybackSnapshot? state)
    {
        if (windowsOverlay is null)
            return;
        var armed = countdownWatch is not null;
        var available = CanArmCountdown(state);
        CountdownSelectButton.IsEnabled = available && !armed;
        CountdownClearButton.IsEnabled = !armed && countdownPicker is null && countdownReference is not null;
        CountdownArmButton.IsEnabled = armed || (available && countdownReference is not null);
        CountdownArmButton.Content = armed ? "停止识别" : "开始识别";
        CountdownArmButton.Classes.Set("hud-selected", armed);
        CountdownSelectButton.Content = countdownReference is null ? "框选图样" : "重新框选";
        CountdownStatus.Text = IsRecording ? "录制中。停止录制后可开始识别。" : countdownMessage ?? (available
            ? countdownReference is null ? "框选游戏倒计时中会再次出现的固定图样。" : "选区已保存，可以开始识别。"
            : "打开有动作的提示包，并暂停在定时模式。");
        CountdownIndicator.Text = armed ? countdownMessage : null;
        CountdownIndicator.IsVisible = armed && !settingsExpanded;
    }

    private async Task SelectCountdownRegion()
    {
        if (!CanArmCountdown(player?.Snapshot()) || countdownWatch is not null)
            return;
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
        {
            ShowCountdownStatus("无法确定 HUD 所在的显示器。");
            return;
        }

        using var selection = new CancellationTokenSource();
        countdownPicker = selection;
        countdownMessage = null;
        var activate = ShowActivated;
        var location = WindowStartupLocation;
        var position = Position;
        try
        {
            Hide();
            var frame = await CountdownRegionPicker.PickAsync(screen, selection.Token);
            if (closed || selection.IsCancellationRequested || frame is null)
                return;
            if (CountdownTemplate.TryCreate(frame.Bgra) is not { } template)
            {
                countdownMessage = "选区图样的对比度太低，请框住清晰的倒计时图样。";
                return;
            }
            var reference = CountdownReference.Create(frame, template);
            if (reference.ResolveRegion(Screens.All) is null)
            {
                countdownMessage = "框选期间显示设置已变更，请重新框选。";
                return;
            }
            countdownStore?.Save(reference);
            SetCountdownReference(reference, template);
        }
        catch (OperationCanceledException) when (selection.IsCancellationRequested) { }
        catch (Exception error) when (IsCountdownError(error))
        {
            countdownMessage = $"无法保存倒计时选区：{error.Message}";
        }
        finally
        {
            countdownPicker = null;
            if (!closed)
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                try
                {
                    Position = position;
                    Show();
                }
                finally
                {
                    WindowStartupLocation = location;
                    ShowActivated = activate;
                }
                RenderPlayback();
            }
        }
    }

    private void SetCountdownReference(CountdownReference? reference, CountdownTemplate? template)
    {
        var oldPreview = (Bitmap?)CountdownPreview.Source;
        CountdownPreview.Source = template is null ? null : CreateCountdownPreview(template);
        oldPreview?.Dispose();
        CountdownPreviewBorder.IsVisible = template is not null;
        countdownReference = reference;
        countdownTemplate = template;
    }

    private static unsafe Bitmap CreateCountdownPreview(CountdownTemplate template)
    {
        var gray = template.Gray.Span;
        Span<byte> bgra = stackalloc byte[gray.Length * 4];
        for (var i = 0; i < gray.Length; i++)
        {
            var pixel = i * 4;
            bgra[pixel] = bgra[pixel + 1] = bgra[pixel + 2] = gray[i];
            bgra[pixel + 3] = 255;
        }
        fixed (byte* pointer = bgra)
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, (nint)pointer,
                new PixelSize(CountdownTemplate.Width, CountdownTemplate.Height), new Vector(96, 96),
                CountdownTemplate.Width * 4);
    }

    private void ClearCountdownRegion()
    {
        StopCountdownWatch();
        try
        {
            countdownStore?.Clear();
            SetCountdownReference(null, null);
            ShowCountdownStatus(null);
        }
        catch (Exception error) when (IsCountdownError(error))
        {
            ShowCountdownStatus($"无法清除倒计时选区：{error.Message}");
        }
    }

    private void ArmCountdown()
    {
        if (!CanArmCountdown(player?.Snapshot()) || countdownTemplate is not { } template)
            return;
        if (countdownReference?.ResolveRegion(Screens.All) is not { } region)
        {
            ShowCountdownStatus("原选区的显示器或显示设置已变更，请重新框选。");
            return;
        }
        var watch = new CancellationTokenSource();
        countdownWatch = watch;
        ShowCountdownStatus("正在检查游戏倒计时图样…");
        _ = WatchCountdown(template, region, watch);
    }

    private async Task WatchCountdown(CountdownTemplate template, PixelRect region, CancellationTokenSource watch)
    {
        try
        {
            var first = await CountdownMonitor.WaitForMatchAsync(
                () => template.Score(WindowsCountdownCapture.CapturePattern(region)),
                phase =>
                {
                    if (ReferenceEquals(countdownWatch, watch))
                        ShowCountdownStatus(phase switch
                        {
                            CountdownDetectionPhase.WaitingForClear => "图样已经出现，等待它消失…",
                            CountdownDetectionPhase.Confirming => "检测到图样，正在确认…",
                            _ => "正在等待游戏倒计时图样…",
                        });
                }, clock, watch.Token);

            if (!ReferenceEquals(countdownWatch, watch))
                return;
            countdownWatch = null;
            var elapsedMs = Math.Max(0, clock.GetElapsedTime(first).Ticks / TimeSpan.TicksPerMillisecond);
            var canStart = CanArmCountdown(player?.Snapshot()) &&
                countdownReference?.ResolveRegion(Screens.All) == region;
            if (canStart && player?.TryAutoStart(elapsedMs) == true)
            {
                hasStarted = true;
                ClearMatches();
                countdownMessage = "已识别游戏倒计时，自动开播。";
                SetNotice(countdownMessage);
            }
            else
            {
                countdownMessage = "播放或显示状态已变更，请重新开始识别。";
                SetNotice(countdownMessage);
            }
            RenderPlayback();
        }
        catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
        catch (Exception error) when (IsCountdownError(error))
        {
            if (ReferenceEquals(countdownWatch, watch))
            {
                countdownWatch = null;
                countdownMessage = $"倒计时识别已停止：{error.Message}";
                SetNotice(countdownMessage);
                RenderPlayback();
            }
        }
        finally
        {
            watch.Dispose();
        }
    }

    private void CountdownScreensChanged(object? sender, EventArgs e)
    {
        if (countdownPicker is not null)
        {
            countdownMessage = "框选期间显示设置已变更，请重新框选。";
            countdownPicker.Cancel();
        }
        if (countdownReference is null)
            return;
        var armed = countdownWatch is not null;
        StopCountdownWatch();
        var resolved = countdownReference.ResolveRegion(Screens.All) is not null;
        ShowCountdownStatus(!resolved ? "原选区的显示器或显示设置已变更，请重新框选。"
            : armed ? "显示设置已变更，请重新开始识别。" : countdownMessage);
        if (armed && countdownMessage is { } text)
        {
            SetNotice(text);
            RenderPlayback();
        }
    }

    private void DisarmCountdown()
    {
        StopCountdownWatch();
        ShowCountdownStatus(null);
    }

    private void StopCountdownWatch()
    {
        var current = countdownWatch;
        countdownWatch = null;
        current?.Cancel();
    }

    private void ShowCountdownStatus(string? message)
    {
        countdownMessage = message;
        UpdateCountdownControls(player?.Snapshot());
    }

    private static bool IsCountdownError(Exception error) =>
        error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException;
}
