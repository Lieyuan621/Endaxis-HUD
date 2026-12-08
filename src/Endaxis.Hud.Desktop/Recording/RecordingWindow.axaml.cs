using Avalonia.Controls;

namespace Endaxis.Hud.Desktop.Recording;

internal sealed partial class RecordingWindow : Window
{
    private string? directoryError;

    public RecordingWindow(bool hasShortcut, Action toggle, Func<Task> chooseDirectory)
    {
        InitializeComponent();
        RecordingTitleBar.PointerPressed += (_, e) =>
        {
            if ((e.Source == RecordingTitleBar || e.Source == RecordingTitle) && e.Pointer.IsPrimary &&
                e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        RecordingClose.Click += (_, _) => Close();
        RecordingShortcut.Text = hasShortcut ? "Ctrl+Alt+F10 开始或停止" : "快捷键不可用，请使用按钮";
        RecordingToggle.Click += (_, _) =>
        {
            directoryError = null;
            toggle();
        };
        RecordingChooseDirectory.Click += async (_, _) =>
        {
            directoryError = null;
            await chooseDirectory();
        };
    }

    public void ShowDirectoryError(string error) => directoryError = error;

    public void Update(string directory, bool running, bool choosingDirectory, string? status,
        string? lastSavedPath, string? error)
    {
        if (running)
            directoryError = null;
        RecordingDirectory.Text = directory;
        RecordingChooseDirectory.IsEnabled = !running && !choosingDirectory;
        RecordingToggle.IsEnabled = !choosingDirectory;
        RecordingToggle.Content = running ? "停止并保存" : "开始录制";
        var failure = error ?? directoryError;
        RecordingStatus.Text = status ?? (failure is not null
            ? error is not null ? "录制失败" : "无法选择保存目录"
            : lastSavedPath is not null ? "录制已保存" : "准备就绪");
        RecordingStatus.Classes.Set("hud-danger-text", failure is not null && !running);
        RecordingResult.Text = running ? null : failure ?? lastSavedPath;
        RecordingResult.IsVisible = !string.IsNullOrEmpty(RecordingResult.Text);
    }
}
