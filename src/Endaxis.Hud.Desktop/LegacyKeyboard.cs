using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal enum LegacyKey { Skill1, Skill2, Skill3, Skill4, Switch1, Switch2, Switch3, Switch4, Combo, Attack }

internal readonly record struct LegacyHudInput(HudInput Input, long Timestamp, bool? Pressed = null)
{
    public long GetPressTimestamp(long timestampFrequency) => Input.Kind == HudInputKind.Ultimate
        ? Timestamp - LegacyKeyboard.SkillHoldTicks(timestampFrequency)
        : Timestamp;
}

/// <summary>The game's original short-press/long-press mapping, independent of event source.</summary>
internal sealed class LegacyKeyboard(Action<LegacyHudInput> emit, long timestampFrequency = 1000)
{
    private readonly long hold = SkillHoldTicks(timestampFrequency);
    private readonly long?[] pressedAt = new long?[10];
    private readonly bool[] longPress = new bool[4];

    internal static long SkillHoldTicks(long timestampFrequency) => (long)Math.Ceiling(timestampFrequency * 0.2);

    public void Set(LegacyKey key, bool pressed, long at)
    {
        var index = (int)key;
        if (pressed == pressedAt[index].HasValue)
            return;

        if (pressed)
        {
            pressedAt[index] = at;
            if (key is >= LegacyKey.Switch1 and <= LegacyKey.Switch4)
                emit(new(new(HudInputKind.Switch, index - (int)LegacyKey.Switch1 + 1), at));
            else if (key == LegacyKey.Combo)
                emit(new(new(HudInputKind.ComboSkill), at));
            else if (key == LegacyKey.Attack)
                emit(new(new(HudInputKind.Attack), at, true));
            return;
        }

        if (key <= LegacyKey.Skill4)
        {
            Tick(at);
            var start = pressedAt[index]!.Value;
            pressedAt[index] = null;
            if (!longPress[index])
                emit(new(new(HudInputKind.BattleSkill, index + 1), start));
            longPress[index] = false;
        }
        else
        {
            pressedAt[index] = null;
            if (key == LegacyKey.Attack)
                emit(new(new(HudInputKind.Attack), at, false));
        }
    }

    public void Tick(long at)
    {
        for (var slot = 0; slot < longPress.Length; slot++)
        {
            if (longPress[slot] || pressedAt[slot] is not { } press || at - press < hold)
                continue;
            longPress[slot] = true;
            emit(new(new(HudInputKind.Ultimate, slot + 1), press + hold));
        }
    }

    public void Reset(long? at = null)
    {
        if (at is { } time && pressedAt[(int)LegacyKey.Attack] is not null)
            emit(new(new(HudInputKind.Attack), time, false));
        pressedAt[(int)LegacyKey.Attack] = null;
        ResetKeys();
    }

    public void ResetKeys()
    {
        Array.Clear(pressedAt, 0, (int)LegacyKey.Attack);
        Array.Clear(longPress);
    }
}
