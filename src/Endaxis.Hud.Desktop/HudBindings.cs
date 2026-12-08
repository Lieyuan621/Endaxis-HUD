using Endaxis.Hud.Desktop.Recording;

namespace Endaxis.Hud.Desktop;

internal sealed record HudBindingRow(string Action, string Keyboard, string Gamepad);

internal readonly record struct InputChord(LegacyKey Action, UInt128 Required, UInt128 Blocked, UInt128 Main);

internal sealed class HudBindings
{
    internal const int MaxChords = 4;
    internal const int MaxControlsPerChord = 4;
    internal static readonly (string Action, string Caption)[] Actions =
    [
        ("attack", "普攻"), ("combo", "连携"),
        ("slotSkill1", "战技 1"), ("slotSkill2", "战技 2"), ("slotSkill3", "战技 3"), ("slotSkill4", "战技 4"),
        ("slotUltimate1", "终结技 1"), ("slotUltimate2", "终结技 2"), ("slotUltimate3", "终结技 3"), ("slotUltimate4", "终结技 4"),
        ("switch1", "切换至槽位 1"), ("switch2", "切换至槽位 2"), ("switch3", "切换至槽位 3"), ("switch4", "切换至槽位 4"),
        ("switchNext", "轮换主控"), ("confirmSkill", "确认技能"), ("dash", "闪避"), ("jump", "跳跃"),
        ("moveForward", "向前移动"), ("moveBack", "向后移动"), ("moveLeft", "向左移动"), ("moveRight", "向右移动"),
        ("interact", "场景交互"), ("pickupAll", "全部拾取"), ("cameraLock", "镜头锁定"),
    ];

    private static readonly Dictionary<string, string> PadLabels = new()
    {
        ["LeftShoulder"] = "LB", ["RightShoulder"] = "RB", ["LeftTrigger"] = "LT", ["RightTrigger"] = "RT",
        ["LeftStick"] = "L3", ["RightStick"] = "R3",
        ["DpadLeft"] = "←", ["DpadUp"] = "↑", ["DpadRight"] = "→", ["DpadDown"] = "↓",
    };
    private static readonly string[] MouseLabels = ["鼠标左键", "鼠标中键", "鼠标右键", "鼠标侧键1", "鼠标侧键2"];
    private static readonly string[][] ModifierFamilies =
    [
        ["ControlLeft", "ControlRight"], ["ShiftLeft", "ShiftRight"], ["AltLeft", "AltRight"],
    ];
    private static readonly string[] ModifierLabels = ["Ctrl", "Shift", "Alt"];
    private static readonly Dictionary<int, int> KeyboardIndexes = Bindings.KeyboardControls.Values
        .Concat(Bindings.MouseControls.Values).Distinct().Select((key, index) => (key, index))
        .ToDictionary(entry => entry.key, entry => entry.index);
    private static readonly Binding[] DefaultBindings = Bindings.CreateDefaults();
    private static readonly Dictionary<string, HudBindingRow> Defaults = Actions.ToDictionary(action => action.Action,
        action => new HudBindingRow(action.Action, DefaultLabel(action.Action, false), DefaultLabel(action.Action, true)));
    internal static HudBindings Default { get; } = new();
    private readonly UInt128 polledKeys;

    public HudBindings(IReadOnlyList<HudBindingRow>? overrides = null)
    {
        var edited = new Dictionary<string, HudBindingRow>(StringComparer.Ordinal);
        foreach (var row in overrides ?? [])
        {
            if (row is null || string.IsNullOrEmpty(row.Action) || !Defaults.ContainsKey(row.Action) ||
                !edited.TryAdd(row.Action, row))
                throw new InvalidDataException("键位配置包含未知或重复的动作。");
        }

        var rules = new List<Binding>();
        var labels = new Dictionary<string, HudBindingRow>(StringComparer.Ordinal);
        foreach (var (action, caption) in Actions)
        {
            var row = edited.GetValueOrDefault(action, Defaults[action]);
            labels.Add(action, new(action, AddChords(action, caption, row.Keyboard, false, rules),
                AddChords(action, caption, row.Gamepad, true, rules)));
        }
        CheckDuplicateChords(rules);
        var digital = rules.Select(binding => AddExclusions(binding, rules));
        Recording = Bindings.Compile(digital.Concat(
            DefaultBindings.Where(binding => binding.Action is "moveX" or "moveY")).ToArray());
        Rows = Actions.Select(action => labels[action.Action]).ToArray();
        this.labels = labels;

        var practice = Recording.Bindings.Where(binding => PracticeAction(binding.Action) is not null).ToArray();
        Keyboard = MakeChords(practice, "keyboard");
        Gamepad = MakeChords(practice, "pad1");
        polledKeys = Keyboard.Aggregate(UInt128.Zero, (keys, chord) => keys | chord.Required | chord.Blocked);
        PolledControls = KeyboardIndexes.Where(entry => (polledKeys & (UInt128.One << entry.Value)) != 0)
            .Select(entry => (entry.Key, UInt128.One << entry.Value)).ToArray();
    }

    private readonly Dictionary<string, HudBindingRow> labels;
    public HudBindingRow[] Rows { get; }
    public CompiledBindings Recording { get; }
    public InputChord[] Keyboard { get; }
    public InputChord[] Gamepad { get; }
    public (int VirtualKey, UInt128 Bit)[] PolledControls { get; }

    public UInt128 KeyboardBit(int virtualKey) => KeyboardIndexes.TryGetValue(virtualKey, out var index)
        ? UInt128.One << index : UInt128.Zero;
    public bool UsesKey(int virtualKey) => (polledKeys & KeyboardBit(virtualKey)) != 0;
    private static UInt128 GamepadBit(string code)
    {
        var index = Array.IndexOf(Bindings.GamepadButtonCodes, code);
        return index < 0 ? UInt128.Zero : UInt128.One << index;
    }

    public string? Label(string action, bool gamepad)
    {
        var row = labels.GetValueOrDefault(action);
        var label = gamepad ? row?.Gamepad : row?.Keyboard;
        return label is { Length: > 0 } ? label : null;
    }

    public string? PrimaryLabel(string action, bool gamepad) => FirstChord(Label(action, gamepad));

    public string? UltimateLabel(int slot, bool gamepad)
    {
        var action = $"slotUltimate{slot}";
        var direct = Label(action, gamepad);
        var held = PrimaryLabel($"slotSkill{slot}", gamepad);
        var defaultRow = Defaults[action];
        var defaultDirect = gamepad ? defaultRow.Gamepad : defaultRow.Keyboard;
        return direct is not null && direct != defaultDirect ? FirstChord(direct)
            : held is not null ? $"{held} (Hold)" : FirstChord(direct);
    }

    private static string? FirstChord(string? label)
    {
        var separator = label?.IndexOf(" / ", StringComparison.Ordinal) ?? -1;
        return separator < 0 ? label : label![..separator];
    }

    private static string DefaultLabel(string action, bool gamepad) =>
        string.Join(" / ", DefaultBindings.Where(binding => binding.Action == action &&
            (binding.Controls[^1].Device == "gamepad") == gamepad)
            .Select(binding => string.Join("+", binding.Controls.Select(control =>
                FormatControl(control, genericModifier: binding.Controls.Length > 1)))).Distinct());

    private static string AddChords(string action, string caption, string? input, bool gamepad, List<Binding> rules)
    {
        List<string> labels = [];
        foreach (var chord in (input ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = chord.Split('+', StringSplitOptions.TrimEntries);
            if (pieces.Length > MaxControlsPerChord || labels.Count >= MaxChords)
                throw new InvalidDataException($"{caption}最多支持四个组合，每个组合最多四个键。");
            List<BindingControl[]> options = [[]];
            foreach (var token in pieces)
            {
                var choices = ParseToken(token, gamepad, caption);
                options = options.SelectMany(previous => choices.Select(control => previous.Append(control).ToArray())).ToList();
            }
            var label = string.Join("+", options[0].Select((control, index) =>
                FormatControl(control, genericModifier: !gamepad && IsGenericModifier(pieces[index]))));
            if (labels.Contains(label))
                continue;
            labels.Add(label);
            rules.AddRange(options.Select(controls => new Binding(action, controls)));
        }
        return string.Join(" / ", labels);
    }

    private static bool IsGenericModifier(string token) =>
        ModifierLabels.Contains(token, StringComparer.OrdinalIgnoreCase);

    private static BindingControl[] ParseToken(string token, bool gamepad, string caption)
    {
        if (gamepad)
        {
            var code = Bindings.GamepadButtonCodes.FirstOrDefault(candidate => candidate is not null &&
                (token.Equals(candidate, StringComparison.OrdinalIgnoreCase) ||
                 token.Equals(PadLabels.GetValueOrDefault(candidate), StringComparison.OrdinalIgnoreCase)));
            if (code is not null)
                return [code is "LeftTrigger" or "RightTrigger"
                    ? new("gamepad", code, Bindings.TriggerPressPoint, Bindings.TriggerReleasePoint)
                    : new("gamepad", code)];
        }
        else
        {
            var family = Array.FindIndex(ModifierLabels, label => label.Equals(token, StringComparison.OrdinalIgnoreCase));
            if (family >= 0)
                return ModifierFamilies[family].Select(code => new BindingControl("keyboard", code)).ToArray();
            var mouse = Bindings.MouseControls.Keys.FirstOrDefault(code =>
                token.Equals(code, StringComparison.OrdinalIgnoreCase) || token == MouseLabel(code));
            if (mouse is not null)
                return [new("mouse", mouse)];
            var key = Bindings.KeyboardControls.Keys.FirstOrDefault(code =>
                token.Equals(code, StringComparison.OrdinalIgnoreCase) ||
                token.Equals(KeyLabel(code, genericModifier: false), StringComparison.OrdinalIgnoreCase));
            if (key is not null)
                return [new("keyboard", key)];
        }
        throw new InvalidDataException($"{caption}有无法识别的键位「{token}」。");
    }

    private static string FormatControl(BindingControl control, bool genericModifier) =>
        control.Device switch
        {
            "mouse" => MouseLabel(control.Code),
            "gamepad" => PadLabels.GetValueOrDefault(control.Code, control.Code),
            _ => KeyLabel(control.Code, genericModifier),
        };

    internal static string FormatCapturedChord(IReadOnlyList<BindingControl> controls) =>
        string.Join("+", controls.Select(control => FormatControl(control, genericModifier:
            controls.Count > 1 && control.Device == "keyboard" && ModifierFamilies.Any(family =>
                family.Contains(control.Code) && controls.Count(key => family.Contains(key.Code)) == 1))));

    private static string MouseLabel(string code) => MouseLabels[code[^1] - '0'];

    private static string KeyLabel(string code, bool genericModifier)
    {
        if (code.StartsWith("Key", StringComparison.Ordinal) || code.StartsWith("Digit", StringComparison.Ordinal))
            return code[^1].ToString();
        for (var family = 0; family < ModifierFamilies.Length; family++)
        {
            var side = Array.IndexOf(ModifierFamilies[family], code);
            if (side >= 0)
                return (genericModifier ? "" : side == 0 ? "L" : "R") + ModifierLabels[family];
        }
        return code;
    }

    private static void CheckDuplicateChords(List<Binding> rules)
    {
        var used = new Dictionary<string, string>();
        foreach (var rule in rules.Where(rule => PracticeAction(rule.Action) is not null))
        {
            var chord = string.Join("+", rule.Controls.Select(control => control.Device + "/" + control.Code).Order());
            if (!used.TryAdd(chord, rule.Action) && used[chord] != rule.Action)
            {
                var existing = Actions.First(action => action.Action == used[chord]).Caption;
                var conflicting = Actions.First(action => action.Action == rule.Action).Caption;
                throw new InvalidDataException($"{existing}和{conflicting}使用了相同的组合键。");
            }
        }
    }

    private static Binding AddExclusions(Binding binding, List<Binding> rules)
    {
        var controls = binding.Controls;
        var main = controls[^1];
        var blocked = rules.Where(other => other.Controls[^1] == main && controls.All(other.Controls.Contains) &&
                other.Controls.Length > controls.Length)
            .SelectMany(other => other.Controls.Except(controls)).ToHashSet();
        if (main.Device == "keyboard" && PracticeAction(binding.Action) is not null)
        {
            foreach (var family in ModifierFamilies.Where(family => !controls.Any(control => family.Contains(control.Code))))
                blocked.UnionWith(family.Select(code => new BindingControl("keyboard", code)));
        }
        // Alternatives for left and right modifiers must remain interchangeable.
        blocked.RemoveWhere(control => ModifierFamilies.Any(family => family.Contains(control.Code) &&
            controls.Any(required => family.Contains(required.Code))));
        return binding with { Unless = blocked.Count == 0 ? null : blocked.ToArray() };
    }

    private static LegacyKey? PracticeAction(string action) => action switch
    {
        "attack" => LegacyKey.Attack,
        "combo" => LegacyKey.Combo,
        _ when action[^1] is >= '1' and <= '4' => action[..^1] switch
        {
            "slotSkill" => LegacyKey.Skill1 + (action[^1] - '1'),
            "slotUltimate" => LegacyKey.Ultimate1 + (action[^1] - '1'),
            "switch" => LegacyKey.Switch1 + (action[^1] - '1'),
            _ => null,
        },
        _ => null,
    };

    private InputChord[] MakeChords(Binding[] rules, string device)
    {
        var gamepad = device == "pad1";
        UInt128 Bit(BindingControl control) => gamepad
            ? control.Device == device ? GamepadBit(control.Code) : UInt128.Zero
            : control.Device == "keyboard" ? KeyboardBit(Bindings.KeyboardControls[control.Code])
            : control.Device == "mouse" ? KeyboardBit(Bindings.MouseControls[control.Code]) : UInt128.Zero;
        UInt128 Mask(IEnumerable<BindingControl> controls) =>
            controls.Aggregate(UInt128.Zero, (mask, control) => mask | Bit(control));

        return rules.Where(rule => Bit(rule.Controls[^1]) != UInt128.Zero)
            .Select(rule => new InputChord(PracticeAction(rule.Action)!.Value,
                Mask(rule.Controls), Mask(rule.Unless ?? []), Bit(rule.Controls[^1])))
            .ToArray();
    }
}

internal sealed class ChordTracker(InputChord[] chords)
{
    private readonly bool[] active = new bool[chords.Length];
    private UInt128 previous;

    public void Reset(UInt128 down)
    {
        Array.Clear(active);
        previous = down;
    }

    public int Update(UInt128 down)
    {
        var pressed = down & ~previous;
        previous = down;
        var actions = 0;
        for (var i = 0; i < chords.Length; i++)
        {
            var chord = chords[i];
            var eligible = (down & chord.Required) == chord.Required && (down & chord.Blocked) == 0;
            if ((pressed & chord.Main) != 0)
                active[i] = eligible;
            else if ((down & chord.Main) == 0 || (!eligible && chord.Action > LegacyKey.Skill4))
                active[i] = false;
            if (active[i])
                actions |= 1 << (int)chord.Action;
        }
        return actions;
    }
}
