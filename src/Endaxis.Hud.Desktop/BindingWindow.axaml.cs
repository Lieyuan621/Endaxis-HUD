using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Endaxis.Hud.Desktop.Recording;

namespace Endaxis.Hud.Desktop;

internal sealed partial class BindingWindow : Window
{
    private sealed record BindingCell(string Caption, string Id, bool Gamepad)
    {
        public Grid Panel { get; } = new()
        {
            ColumnDefinitions =
            {
                new(GridLength.Star),
                new(new GridLength(HudTheme.Get<double>("HudControlHeight"))),
            },
            ColumnSpacing = 8,
        };

        public List<string> Chords { get; } = [];
    }

    private sealed record Edit(BindingCell Cell, int Index, Button Button)
    {
        public BindingChordCapture Capture { get; } = new();
    }

    private static readonly Dictionary<int, BindingControl> KeyControls = Bindings.KeyboardControls
        .Select(key => (key.Value, new BindingControl("keyboard", key.Key)))
        .Concat(Bindings.MouseControls.Select(key => (key.Value, new BindingControl("mouse", key.Key))))
        .ToDictionary(key => key.Value, key => key.Item2);

    // Prefer shoulders and triggers as modifiers when several buttons arrive in the same sample.
    private static readonly (uint Bit, BindingControl Control)[] PadButtons = Bindings.GamepadButtonCodes
        .Select((code, index) => (Code: code, Index: index))
        .Where(button => button.Code is not null)
        .OrderBy(button => button.Index is 8 or 9 or 16 or 17 ? 0 : 1)
        .Select(button => (1u << button.Index, new BindingControl("gamepad", button.Code!)))
        .ToArray();
    private static readonly uint PadButtonMask = PadButtons.Aggregate(0u, (mask, button) => mask | button.Bit);

    private readonly List<(string Action, BindingCell Keyboard, BindingCell Gamepad)> rows = [];
    private readonly Func<WindowsControlState>? readController;
    private readonly DispatcherTimer controllerTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private Edit? edit;
    private HudBindings? draft;
    private uint? controllerSlot;
    private uint controllerButtons;
    private bool controllerReady;

    public event Action<bool>? KeyboardCaptureChanged;

    public BindingWindow(HudBindingRow[] values, Action<HudBindings> save,
        Func<WindowsControlState>? readController = null)
    {
        this.readController = readController ?? (OperatingSystem.IsWindows() ? WindowsGameInput.ReadController : null);
        InitializeComponent();
        BindingTitleBar.PointerPressed += (_, e) =>
        {
            if ((e.Source == BindingTitleBar || e.Source == BindingTitle) && e.Pointer.IsPrimary &&
                e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        BindingClose.Click += (_, _) => Close();
        BindingReset.Click += (_, _) => LoadValues(HudBindings.Default.Rows);
        BindingCancel.Click += (_, _) => EndCapture();
        BindingClear.Click += (_, _) =>
        {
            if (edit is not { } current || current.Index == current.Cell.Chords.Count)
                return;
            EndCapture();
            current.Cell.Chords.RemoveAt(current.Index);
            RenderCell(current.Cell);
            ValidateDraft();
        };
        BindingSave.Click += (_, _) =>
        {
            if (edit is not null || draft is null)
                return;
            save(draft);
            Close();
        };
        AddHandler(KeyDownEvent, (_, e) => OnCaptureKey(e, pressed: true), RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => OnCaptureKey(e, pressed: false), RoutingStrategies.Tunnel);
        BindingCaptureArea.PointerPressed += OnCaptureMousePressed;
        BindingCaptureArea.PointerReleased += OnCaptureMouseReleased;
        Deactivated += (_, _) => EndCapture(restoreFocus: false);
        Closed += (_, _) => EndCapture(restoreFocus: false);
        controllerTimer.Tick += (_, _) => SampleControllerBinding();

        foreach (var (action, caption) in HudBindings.Actions)
        {
            var row = BindingRows.RowDefinitions.Count;
            BindingRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddColumn(new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center }, row, 0);
            var keyboard = new BindingCell(caption, "Keyboard-" + action, false);
            var gamepad = new BindingCell(caption, "Gamepad-" + action, true);
            AddColumn(keyboard.Panel, row, 2);
            AddColumn(gamepad.Panel, row, 4);
            rows.Add((action, keyboard, gamepad));
        }
        Grid.SetRowSpan(KeyboardColumnDivider, BindingRows.RowDefinitions.Count);
        Grid.SetRowSpan(GamepadColumnDivider, BindingRows.RowDefinitions.Count);
        LoadValues(values);
    }

    private void AddColumn(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        BindingRows.Children.Add(control);
    }

    private void LoadValues(HudBindingRow[] values)
    {
        EndCapture(restoreFocus: false);
        for (var i = 0; i < rows.Count; i++)
        {
            LoadCell(rows[i].Keyboard, values[i].Keyboard);
            LoadCell(rows[i].Gamepad, values[i].Gamepad);
        }
        ValidateDraft();
    }

    private void LoadCell(BindingCell cell, string label)
    {
        cell.Chords.Clear();
        cell.Chords.AddRange(label.Split(" / ", StringSplitOptions.RemoveEmptyEntries));
        RenderCell(cell);
    }

    private void RenderCell(BindingCell cell, int? focusIndex = null)
    {
        cell.Panel.Children.Clear();
        Button? focused = null;
        if (cell.Chords.Count == 0)
        {
            cell.Panel.Children.Add(new TextBlock
            {
                Text = "未绑定",
                Classes = { "hud-muted" },
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            var chords = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, ClipToBounds = true };
            cell.Panel.Children.Add(chords);
            for (var i = 0; i < cell.Chords.Count; i++)
            {
                var keycap = CreateBindingButton(cell, i, cell.Chords[i]);
                chords.Children.Add(keycap);
                if (focusIndex == i)
                    focused = keycap;
            }
        }

        if (cell.Chords.Count < HudBindings.MaxChords)
        {
            var add = CreateBindingButton(cell, cell.Chords.Count, null);
            Grid.SetColumn(add, 1);
            cell.Panel.Children.Add(add);
            if (focusIndex == cell.Chords.Count)
                focused = add;
        }
        focused?.Focus();
    }

    private Button CreateBindingButton(BindingCell cell, int index, string? chord)
    {
        var device = cell.Gamepad ? "手柄" : "键鼠";
        var description = chord is null ? $"添加{cell.Caption}的{device}键位" : $"修改{cell.Caption}的{device}键位 {chord}";
        var button = new Button { VerticalAlignment = VerticalAlignment.Top };
        if (chord is null)
        {
            button.Content = HudTheme.Icon("HudPlusIcon");
            button.Classes.Add("hud-icon-button");
            button.Classes.Add("hud-ghost");
        }
        else
        {
            button.Content = chord;
        }
        AutomationProperties.SetName(button, description);
        AutomationProperties.SetAutomationId(button, $"{cell.Id}-{(chord is null ? "add" : index)}");
        ToolTip.SetTip(button, description);
        button.Click += (_, _) => BeginCapture(cell, index, button);
        return button;
    }

    private void BeginCapture(BindingCell cell, int index, Button button)
    {
        EndCapture(restoreFocus: false);
        edit = new(cell, index, button);
        button.Classes.Add("hud-selected");
        BindingCaptureTitle.Text = $"{cell.Caption} · {(cell.Gamepad ? "手柄" : "键鼠")}";
        BindingClear.IsVisible = index < cell.Chords.Count;
        BindingCapturePanel.IsVisible = true;
        BindingSave.IsEnabled = false;
        BindingCaptureArea.Focus();
        if (!cell.Gamepad)
            KeyboardCaptureChanged?.Invoke(true);
        if (cell.Gamepad && readController is not null)
        {
            controllerSlot = null;
            controllerButtons = 0;
            controllerReady = false;
            SampleControllerBinding();
            controllerTimer.Start();
        }
        else
        {
            RefreshCaptureHint();
        }
    }

    private void EndCapture(bool restoreFocus = true)
    {
        if (edit is not { } current)
            return;
        edit = null;
        controllerTimer.Stop();
        BindingCapturePanel.IsVisible = false;
        current.Button.Classes.Remove("hud-selected");
        BindingSave.IsEnabled = draft is not null;
        if (!current.Cell.Gamepad)
            KeyboardCaptureChanged?.Invoke(false);
        if (restoreFocus)
            current.Button.Focus();
    }

    private void OnCaptureKey(KeyEventArgs e, bool pressed)
    {
        if (edit is not { Cell.Gamepad: false })
            return;

        e.Handled = true;
        if (KeyControls.TryGetValue(HudWindow.VirtualKey(e), out var control))
            ObserveControl(control, pressed);
        else if (pressed)
            BindingCaptureHint.Text = "暂不支持这个按键，请换一个。";
    }

    private void OnCaptureMousePressed(object? sender, PointerPressedEventArgs e)
    {
        if (edit is not { Cell.Gamepad: false } || e.Pointer.Type != PointerType.Mouse)
            return;
        var key = e.GetCurrentPoint(BindingCaptureArea).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => 1,
            PointerUpdateKind.RightButtonPressed => 2,
            PointerUpdateKind.MiddleButtonPressed => 4,
            PointerUpdateKind.XButton1Pressed => 5,
            PointerUpdateKind.XButton2Pressed => 6,
            _ => 0,
        };
        if (KeyControls.TryGetValue(key, out var control))
        {
            e.Handled = true;
            e.Pointer.Capture(BindingCaptureArea);
            ObserveControl(control, pressed: true);
        }
    }

    private void OnCaptureMouseReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != BindingCaptureArea)
            return;
        var key = e.InitialPressMouseButton switch
        {
            MouseButton.Left => 1,
            MouseButton.Right => 2,
            MouseButton.Middle => 4,
            MouseButton.XButton1 => 5,
            MouseButton.XButton2 => 6,
            _ => 0,
        };
        e.Handled = true;
        e.Pointer.Capture(null);
        if (KeyControls.TryGetValue(key, out var control))
            ObserveControl(control, pressed: false);
    }

    internal void SampleControllerBinding()
    {
        if (edit is not { Cell.Gamepad: true } current || readController is null)
            return;

        var state = readController();
        if (controllerSlot != state.ControllerSlot)
        {
            controllerSlot = state.ControllerSlot;
            controllerButtons = 0;
            controllerReady = false;
            current.Capture.Reset();
        }

        var previous = controllerButtons;
        controllerButtons = WindowsGameInput.PadControls(state, previous) & PadButtonMask;
        if (!controllerReady)
        {
            controllerReady = controllerSlot is not null && controllerButtons == 0;
            RefreshCaptureHint();
            return;
        }
        if (previous == controllerButtons)
            return;

        foreach (var (bit, control) in PadButtons)
            if ((previous & bit) != 0 && (controllerButtons & bit) == 0)
                ObserveControl(control, pressed: false);
        foreach (var (bit, control) in PadButtons)
            if ((previous & bit) == 0 && (controllerButtons & bit) != 0)
                ObserveControl(control, pressed: true);
    }

    private void ObserveControl(BindingControl control, bool pressed)
    {
        if (edit is not { } current)
            return;
        if (!current.Capture.Update(control, pressed))
        {
            RefreshCaptureHint();
            return;
        }

        var chord = HudBindings.FormatCapturedChord(current.Capture.Controls);
        EndCapture(restoreFocus: false);
        var chords = current.Cell.Chords;
        if (current.Capture.Controls.Count > HudBindings.MaxControlsPerChord)
        {
            current.Button.Focus();
            ShowError($"每组最多可绑定 {HudBindings.MaxControlsPerChord} 个键，请重新录入。");
            return;
        }
        var existingIndex = chords.IndexOf(chord);
        if (existingIndex >= 0 && existingIndex != current.Index)
        {
            current.Button.Focus();
            ShowError($"{current.Cell.Caption}已绑定 {chord}。");
            return;
        }

        if (current.Index == chords.Count)
            chords.Add(chord);
        else
            chords[current.Index] = chord;
        RenderCell(current.Cell, current.Index);
        ValidateDraft();
    }

    private void RefreshCaptureHint()
    {
        if (edit is not { } current)
            return;

        BindingCaptureHint.Text = current.Capture.Controls.Count switch
        {
            > HudBindings.MaxControlsPerChord => $"每组最多可绑定 {HudBindings.MaxControlsPerChord} 个键",
            > 0 => HudBindings.FormatCapturedChord(current.Capture.Controls).Replace("+", " + ") + "　·　松开后完成",
            _ when !current.Cell.Gamepad => "直接按键。绑定鼠标时，请在此区域按下鼠标键。",
            _ when readController is null => "此平台暂不支持手柄录入。",
            _ when controllerSlot is null => "未连接手柄，请连接 XInput 手柄。",
            _ when !controllerReady => "请先松开手柄按键。",
            _ => "请按手柄按键。录入组合键时，请先按住肩键或扳机。",
        };
    }

    private void ValidateDraft()
    {
        try
        {
            draft = new(rows.Select(row => new HudBindingRow(row.Action,
                string.Join(" / ", row.Keyboard.Chords), string.Join(" / ", row.Gamepad.Chords))).ToArray());
            BindingError.IsVisible = false;
        }
        catch (InvalidDataException error)
        {
            draft = null;
            ShowError(error.Message);
        }
        BindingSave.IsEnabled = draft is not null;
    }

    private void ShowError(string message)
    {
        BindingError.Text = message;
        BindingError.IsVisible = true;
    }
}

internal sealed class BindingChordCapture
{
    private readonly HashSet<BindingControl> held = [];
    private readonly List<BindingControl> controls = [];
    private bool releasing;

    public IReadOnlyList<BindingControl> Controls => controls;

    public bool Update(BindingControl control, bool pressed)
    {
        if (pressed)
        {
            if (held.Add(control) && !releasing && controls.Count <= HudBindings.MaxControlsPerChord)
                controls.Add(control);
            return false;
        }
        if (!held.Remove(control))
            return false;

        releasing = true;
        return held.Count == 0;
    }

    public void Reset()
    {
        held.Clear();
        controls.Clear();
        releasing = false;
    }
}
