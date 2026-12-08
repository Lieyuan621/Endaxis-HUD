using System.Text.Json;
using System.Text.Json.Serialization;

namespace Endaxis.Hud.Desktop.Recording;

internal sealed record BindingControl(
    string Device,
    string Code,
    double? PressPoint = null,
    double? ReleasePoint = null);

internal sealed record Binding(
    string Action,
    BindingControl[] Controls,
    BindingControl[]? Unless = null);

internal sealed record BindingProfile(int Version, Binding[] Bindings);

internal sealed record CompiledBindings(IReadOnlyDictionary<int, string> KeyMap, Binding[] Bindings);

internal static class Bindings
{
    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private static readonly Dictionary<string, int> Keyboard = CreateKeyboardMap();
    private static readonly Dictionary<string, int> Mouse = new()
    {
        ["Button0"] = 1, ["Button1"] = 4, ["Button2"] = 2, ["Button3"] = 5, ["Button4"] = 6,
    };
    private static readonly HashSet<string> Gamepad =
    [
        "A", "B", "X", "Y", "LeftStick", "RightStick", "Start", "Back", "LeftShoulder", "RightShoulder",
        "DpadLeft", "DpadRight", "DpadUp", "DpadDown", "LeftTrigger", "RightTrigger",
        "LeftX", "LeftY", "RightX", "RightY",
    ];

    private static Dictionary<string, int> CreateKeyboardMap()
    {
        Dictionary<string, int> keys = new()
        {
            ["Backspace"] = 8, ["Tab"] = 9, ["Enter"] = 13, ["Escape"] = 27, ["Space"] = 32,
            ["PageUp"] = 33, ["PageDown"] = 34, ["End"] = 35, ["Home"] = 36,
            ["ArrowLeft"] = 37, ["ArrowUp"] = 38, ["ArrowRight"] = 39, ["ArrowDown"] = 40,
            ["Insert"] = 45, ["Delete"] = 46, ["ShiftLeft"] = 160, ["ShiftRight"] = 161,
            ["ControlLeft"] = 162, ["ControlRight"] = 163, ["AltLeft"] = 164, ["AltRight"] = 165,
            ["Semicolon"] = 186, ["Equal"] = 187, ["Comma"] = 188, ["Minus"] = 189,
            ["Period"] = 190, ["Slash"] = 191, ["Backquote"] = 192, ["BracketLeft"] = 219,
            ["Backslash"] = 220, ["BracketRight"] = 221, ["Quote"] = 222,
        };
        for (char letter = 'A'; letter <= 'Z'; letter++) keys.Add("Key" + letter, letter);
        for (int digit = 0; digit <= 9; digit++) keys.Add("Digit" + digit, 48 + digit);
        for (int key = 1; key <= 24; key++) keys.Add("F" + key, 111 + key);
        return keys;
    }

    public static BindingProfile DefaultProfile()
    {
        List<Binding> bindings = [];
        void Bind(string action, string device, string[] codes, string[]? unless = null)
        {
            BindingControl Control(string code) => new(device, code);
            bindings.Add(new(action, codes.Select(Control).ToArray(), unless?.Select(Control).ToArray()));
        }

        Bind("attack", "mouse", ["Button0"]);
        Bind("dash", "mouse", ["Button2"]);
        Bind("cameraLock", "mouse", ["Button1"]);
        Bind("cameraLock", "gamepad", ["RightStick"]);
        Bind("combo", "keyboard", ["KeyE"]);
        // Q 在不同界面中可用于轮换主控或确认战技，录制保留这两个候选动作。
        Bind("switchNext", "keyboard", ["KeyQ"]);
        Bind("confirmSkill", "keyboard", ["KeyQ"]);
        Bind("switchNext", "gamepad", ["DpadLeft"], ["LeftShoulder"]);
        Bind("moveForward", "keyboard", ["KeyW"]);
        Bind("moveBack", "keyboard", ["KeyS"]);
        Bind("moveLeft", "keyboard", ["KeyA"]);
        Bind("moveRight", "keyboard", ["KeyD"]);
        Bind("jump", "keyboard", ["Space"]);
        Bind("dash", "keyboard", ["ShiftLeft"]);
        Bind("attack", "gamepad", ["X"], ["LeftShoulder"]);
        Bind("dash", "gamepad", ["B"], ["LeftShoulder"]);
        Bind("jump", "gamepad", ["A"], ["LeftShoulder"]);
        foreach (var action in new[] { "interact", "pickupAll" })
        {
            Bind(action, "keyboard", ["KeyF"]);
            Bind(action, "gamepad", ["Y"], ["LeftShoulder"]);
        }
        Bind("moveX", "gamepad", ["LeftX"]);
        Bind("moveY", "gamepad", ["LeftY"]);
        Bind("combo", "gamepad", ["RightShoulder"]);
        string[] skill = ["X", "Y", "B", "A"];
        string[] leader = ["DpadLeft", "DpadUp", "DpadRight", "DpadDown"];
        string[] alt = ["AltLeft", "AltRight"];
        for (int slot = 1; slot <= 4; slot++)
        {
            string digit = "Digit" + slot;
            Bind("slotSkill" + slot, "keyboard", [digit], alt);
            foreach (var modifier in alt) Bind("slotUltimate" + slot, "keyboard", [modifier, digit]);
            Bind("switch" + slot, "keyboard", ["F" + slot]);
            Bind("slotSkill" + slot, "gamepad", ["LeftShoulder", skill[slot - 1]]);
            Bind("switch" + slot, "gamepad", ["LeftShoulder", leader[slot - 1]]);
        }
        return new(1, bindings.ToArray());
    }

    public static CompiledBindings Load(string filename)
    {
        if (!File.Exists(filename))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filename))!);
            string temporary = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var pretty = new JsonSerializerOptions(JsonOptions) { WriteIndented = true };
                File.WriteAllText(temporary, JsonSerializer.Serialize(DefaultProfile(), pretty) + "\n");
                try { File.Move(temporary, filename); }
                catch (IOException) when (File.Exists(filename)) { }
            }
            finally { File.Delete(temporary); }
        }
        try
        {
            var profile = JsonSerializer.Deserialize<BindingProfile>(File.ReadAllText(filename), JsonOptions);
            return Compile(profile ?? throw new InvalidDataException("Expected a binding profile."));
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            throw new InvalidDataException($"{filename}: {error.Message}", error);
        }
    }

    public static CompiledBindings Compile(BindingProfile profile)
    {
        if (profile.Version != 1 || profile.Bindings is null)
            throw new InvalidDataException("Expected version 1 and bindings[].");

        var keyMap = Mouse.ToDictionary(pair => pair.Value, pair => pair.Key);
        List<Binding> compiled = [];
        for (int index = 0; index < profile.Bindings.Length; index++)
        {
            var binding = profile.Bindings[index];
            string label = $"bindings[{index}]";
            if (binding is null || string.IsNullOrWhiteSpace(binding.Action) ||
                binding.Action.Trim() != binding.Action || binding.Controls is not { Length: > 0 })
                throw new InvalidDataException($"Invalid {label}.");

            bool axisAction = binding.Action is "moveX" or "moveY";
            bool buttonAction = IsButtonAction(binding.Action);
            HashSet<(string, string)> seen = [];
            void Validate(BindingControl control, bool required)
            {
                if (control is null || string.IsNullOrEmpty(control.Code))
                    throw new InvalidDataException($"Missing control in {label}.");
                var code = control.Code;
                bool impulse = code is "WheelX" or "WheelY" or "DeltaX" or "DeltaY";
                bool trigger = control.Device == "gamepad" && code is "LeftTrigger" or "RightTrigger";
                bool known = control.Device switch
                {
                    "keyboard" => Keyboard.ContainsKey(code),
                    "mouse" => Mouse.ContainsKey(code) || impulse,
                    "gamepad" => Gamepad.Contains(code),
                    _ => false,
                };
                bool asButton = buttonAction || (axisAction && (!required || !IsStickAxis(code)));
                if (!known || (asButton && (impulse || IsStickAxis(code))))
                    throw new InvalidDataException($"Invalid control {control.Device}/{code} in {label}.");
                if ((trigger && asButton) || control.PressPoint.HasValue || control.ReleasePoint.HasValue)
                {
                    if (!trigger || control.PressPoint is not (> 0 and <= 1) ||
                        control.ReleasePoint is not double release || !(release >= 0 && release <= control.PressPoint))
                        throw new InvalidDataException($"{label}: {code} requires 0 ≤ releasePoint ≤ pressPoint ≤ 1 and pressPoint > 0.");
                }
                if (!seen.Add((control.Device, code)))
                    throw new InvalidDataException($"Duplicate {control.Device}/{code} in {label}.");
                if (control.Device == "keyboard") keyMap[Keyboard[code]] = code;
            }

            foreach (var control in binding.Controls) Validate(control, true);
            foreach (var control in binding.Unless ?? []) Validate(control, false);
            if (axisAction && binding.Controls.Count(c => c.Device == "gamepad" && IsStickAxis(c.Code)) != 1)
                throw new InvalidDataException($"{label}: {binding.Action} requires one gamepad stick axis.");

            bool perPad = binding.Controls.Any(c => c.Device == "gamepad");
            for (int slot = 1; slot <= (perPad ? 4 : 1); slot++)
            {
                // 手柄组合检查同一手柄；键盘动作的手柄屏蔽键则检查所有手柄。
                var unless = binding.Unless?.SelectMany(c =>
                    !perPad && c.Device == "gamepad" ? Enumerable.Range(1, 4).Select(id => OnPad(c, id)) : [OnPad(c, slot)]
                ).ToArray();
                compiled.Add(new(binding.Action, binding.Controls.Select(c => OnPad(c, slot)).ToArray(), unless));
            }
        }
        return new(keyMap, compiled.ToArray());
    }

    private static bool IsStickAxis(string code) => code is "LeftX" or "LeftY" or "RightX" or "RightY";

    private static bool IsButtonAction(string action) =>
        action is "attack" or "dash" or "jump" or "combo" or "interact" or "pickupAll" or "cameraLock" or "switchNext" or "confirmSkill"
            or "moveForward" or "moveBack" or "moveLeft" or "moveRight" ||
        (action[^1] is >= '1' and <= '4' && action[..^1] is "switch" or "slotSkill" or "slotUltimate");

    private static BindingControl OnPad(BindingControl control, int slot) =>
        control.Device == "gamepad" ? control with { Device = "pad" + slot } : control;
}
