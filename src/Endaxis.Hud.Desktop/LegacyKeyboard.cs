using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal enum LegacyKey
{
    Skill1, Skill2, Skill3, Skill4, Switch1, Switch2, Switch3, Switch4, Combo, Attack,
    Ultimate1, Ultimate2, Ultimate3, Ultimate4,
}

internal readonly record struct LegacyHudInput(HudInput Input, long Timestamp, bool? Pressed = null, long? PressedAt = null);

/// <summary>Maps skill taps, holds and direct ultimate shortcuts independently of the event source.</summary>
internal sealed class LegacyKeyboard(Action<LegacyHudInput> emit, long timestampFrequency = 1000)
{
    private readonly long hold = SkillHoldTicks(timestampFrequency);
    private readonly long?[] pressedAt = new long?[(int)LegacyKey.Ultimate4 + 1];
    private readonly bool[] ultimateEmitted = new bool[4];

    private static long SkillHoldTicks(long timestampFrequency) => (long)Math.Ceiling(timestampFrequency * 0.2);

    public (long Start, long End)? PendingSkillHold(int slot)
    {
        var index = slot - 1;
        return (uint)index < (uint)ultimateEmitted.Length && !ultimateEmitted[index] &&
            pressedAt[index] is { } start ? (start, start + hold) : null;
    }

    public void Set(LegacyKey key, bool pressed, long at)
    {
        var index = (int)key;
        if (pressed == pressedAt[index].HasValue)
            return;

        if (pressed)
        {
            pressedAt[index] = at;
            if (key is >= LegacyKey.Ultimate1 and <= LegacyKey.Ultimate4)
                emit(new(new(HudInputKind.Ultimate, index - (int)LegacyKey.Ultimate1 + 1), at));
            else if (key is >= LegacyKey.Switch1 and <= LegacyKey.Switch4)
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
            if (!ultimateEmitted[index])
                emit(new(new(HudInputKind.BattleSkill, index + 1), start));
            ultimateEmitted[index] = false;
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
        for (var slot = 0; slot < ultimateEmitted.Length; slot++)
        {
            if (ultimateEmitted[slot] || pressedAt[slot] is not { } press || at - press < hold)
                continue;
            ultimateEmitted[slot] = true;
            emit(new(new(HudInputKind.Ultimate, slot + 1), press + hold, PressedAt: press));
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
        var attack = pressedAt[(int)LegacyKey.Attack];
        Array.Clear(pressedAt);
        pressedAt[(int)LegacyKey.Attack] = attack;
        Array.Clear(ultimateEmitted);
    }
}
