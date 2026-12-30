using System.Text.Json.Serialization;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.Config;

public enum InputBindKind
{
    None = 0,
    Keyboard = 1,
    MouseButton = 2
}

public enum MouseButtonId
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 3,
    XButton1 = 4,
    XButton2 = 5
}

public enum BindableAction
{
    // 主控移动（键盘）
    MoveUp,
    MoveDown,
    MoveLeft,
    MoveRight,

    // 主控手柄动作（支持键盘或鼠标按键）
    ButtonA,
    ButtonX,
    ButtonB,
    ButtonBAlt,
    ButtonY,
    RightShoulder,
    LeftShoulder,
    RightTrigger,
    LeftTrigger,
    RightThumb,
    LeftThumb,
    Start,

    // 单人切控热键（键盘）
    SwitchPlayer,
    LockAndSwitch,
    ToggleSync,
    ClearLocks,
    ToggleFollow,
    SummonTeammate,

    // 单人副手微操（键盘）
    SecondaryMoveUp,
    SecondaryMoveDown,
    SecondaryMoveLeft,
    SecondaryMoveRight,
    SecondaryA,
    SecondaryX,
    SecondaryB,
    SecondaryY,
    SecondaryRB,
    SecondaryRT,
    SecondaryLT
}

public readonly record struct BindableActionMeta(
    BindableAction Action,
    string DisplayName,
    string ShortLabel,
    bool AllowsMouse);

/// <summary>
/// 单个可持久化按键绑定（硬件 ScanCode+Extended 或鼠标按键）。
/// </summary>
public sealed class InputBind : IEquatable<InputBind>
{
    public InputBindKind Kind { get; set; } = InputBindKind.None;
    public uint ScanCode { get; set; }
    public bool IsExtended { get; set; }
    public MouseButtonId MouseButton { get; set; } = MouseButtonId.None;

    [JsonIgnore]
    public bool IsEmpty => Kind == InputBindKind.None
        || (Kind == InputBindKind.Keyboard && ScanCode == 0)
        || (Kind == InputBindKind.MouseButton && MouseButton == MouseButtonId.None);

    public static InputBind Empty => new();

    public static InputBind FromKey(ScanKey key) => new()
    {
        Kind = InputBindKind.Keyboard,
        ScanCode = key.ScanCode & 0xFF,
        IsExtended = key.IsExtended,
        MouseButton = MouseButtonId.None
    };

    public static InputBind FromMouse(MouseButtonId button) => new()
    {
        Kind = InputBindKind.MouseButton,
        ScanCode = 0,
        IsExtended = false,
        MouseButton = button
    };

    public ScanKey ToScanKey() => new(ScanCode & 0xFF, IsExtended);

    public bool MatchesKey(ScanKey key) =>
        Kind == InputBindKind.Keyboard
        && (ScanCode & 0xFF) == (key.ScanCode & 0xFF)
        && IsExtended == key.IsExtended;

    public bool MatchesMouse(MouseButtonId button) =>
        Kind == InputBindKind.MouseButton && MouseButton == button;

    public InputBind Clone() => new()
    {
        Kind = Kind,
        ScanCode = ScanCode,
        IsExtended = IsExtended,
        MouseButton = MouseButton
    };

    public string ToDisplayName() => Kind switch
    {
        InputBindKind.Keyboard => KeyBindingNames.FormatScanKey(ToScanKey(), compact: false),
        InputBindKind.MouseButton => KeyBindingNames.FormatMouseButton(MouseButton, compact: false),
        _ => "未设置"
    };

    public string ToCompactName() => Kind switch
    {
        InputBindKind.Keyboard => KeyBindingNames.FormatScanKey(ToScanKey(), compact: true),
        InputBindKind.MouseButton => KeyBindingNames.FormatMouseButton(MouseButton, compact: true),
        _ => "-"
    };

    public bool Equals(InputBind? other)
    {
        if (other is null) return false;
        if (Kind != other.Kind) return false;
        return Kind switch
        {
            InputBindKind.Keyboard => (ScanCode & 0xFF) == (other.ScanCode & 0xFF) && IsExtended == other.IsExtended,
            InputBindKind.MouseButton => MouseButton == other.MouseButton,
            _ => true
        };
    }

    public override bool Equals(object? obj) => Equals(obj as InputBind);

    public override int GetHashCode() => Kind switch
    {
        InputBindKind.Keyboard => HashCode.Combine(Kind, ScanCode & 0xFF, IsExtended),
        InputBindKind.MouseButton => HashCode.Combine(Kind, MouseButton),
        _ => 0
    };
}

/// <summary>
/// 硬件扫描码与鼠标按键的可读中文/紧凑名称表。
/// </summary>
public static class KeyBindingNames
{
    public static bool IsReservedSystemKey(ScanKey key)
    {
        uint sc = key.ScanCode & 0xFF;
        if (sc == 0) return true;
        if (key == ScanKey.Esc || key == ScanKey.F10 || key == ScanKey.F12 || key == ScanKey.LeftAlt)
            return true;
        // Left Win (0x5B ext), Right Win (0x5C ext), Pause/Break (0x45 non-ext / 0xE1), PrintScreen (0x37 ext)
        if (key.IsExtended && (sc == 0x5B || sc == 0x5C || sc == 0x37))
            return true;
        return false;
    }

    public static string FormatMouseButton(MouseButtonId button, bool compact) => button switch
    {
        MouseButtonId.Left => compact ? "左键" : "鼠标左键",
        MouseButtonId.Right => compact ? "右键" : "鼠标右键",
        MouseButtonId.Middle => compact ? "中键" : "鼠标中键",
        MouseButtonId.XButton1 => compact ? "侧键1" : "鼠标侧键 1",
        MouseButtonId.XButton2 => compact ? "侧键2" : "鼠标侧键 2",
        _ => "-"
    };

    public static string FormatScanKey(ScanKey key, bool compact)
    {
        uint sc = key.ScanCode & 0xFF;
        if (key.IsExtended)
        {
            return sc switch
            {
                0x1C => compact ? "Num↵" : "Num Enter",
                0x1D => compact ? "右Ctrl" : "右 Ctrl",
                0x35 => "Num /",
                0x38 => compact ? "右Alt" : "右 Alt",
                0x47 => "Home",
                0x48 => "↑",
                0x49 => "PgUp",
                0x4B => "←",
                0x4D => "→",
                0x4F => "End",
                0x50 => "↓",
                0x51 => "PgDn",
                0x52 => "Ins",
                0x53 => compact ? "Del" : "Delete",
                0x5B => "Win",
                0x5C => "右 Win",
                0x5D => "Menu",
                _ => $"E0-{sc:X2}"
            };
        }

        return sc switch
        {
            0x01 => "Esc",
            0x02 => "1",
            0x03 => "2",
            0x04 => "3",
            0x05 => "4",
            0x06 => "5",
            0x07 => "6",
            0x08 => "7",
            0x09 => "8",
            0x0A => "9",
            0x0B => "0",
            0x0C => "-",
            0x0D => "=",
            0x0E => compact ? "Bksp" : "Backspace",
            0x0F => "Tab",
            0x10 => "Q",
            0x11 => "W",
            0x12 => "E",
            0x13 => "R",
            0x14 => "T",
            0x15 => "Y",
            0x16 => "U",
            0x17 => "I",
            0x18 => "O",
            0x19 => "P",
            0x1A => "[",
            0x1B => "]",
            0x1C => "回车",
            0x1D => compact ? "Ctrl" : "左 Ctrl",
            0x1E => "A",
            0x1F => "S",
            0x20 => "D",
            0x21 => "F",
            0x22 => "G",
            0x23 => "H",
            0x24 => "J",
            0x25 => "K",
            0x26 => "L",
            0x27 => ";",
            0x28 => "'",
            0x29 => "~",
            0x2A => compact ? "Shift" : "左 Shift",
            0x2B => "\\",
            0x2C => "Z",
            0x2D => "X",
            0x2E => "C",
            0x2F => "V",
            0x30 => "B",
            0x31 => "N",
            0x32 => "M",
            0x33 => ",",
            0x34 => ".",
            0x35 => "/",
            0x36 => compact ? "右Shift" : "右 Shift",
            0x37 => "Num *",
            0x38 => compact ? "左Alt" : "左 Alt",
            0x39 => "空格",
            0x3A => "Caps",
            0x3B => "F1",
            0x3C => "F2",
            0x3D => "F3",
            0x3E => "F4",
            0x3F => "F5",
            0x40 => "F6",
            0x41 => "F7",
            0x42 => "F8",
            0x43 => "F9",
            0x44 => "F10",
            0x45 => "NumLock",
            0x46 => "ScrLk",
            0x47 => "Num 7",
            0x48 => "Num 8",
            0x49 => "Num 9",
            0x4A => "Num -",
            0x4B => "Num 4",
            0x4C => "Num 5",
            0x4D => "Num 6",
            0x4E => "Num +",
            0x4F => "Num 1",
            0x50 => "Num 2",
            0x51 => "Num 3",
            0x52 => "Num 0",
            0x53 => "Num .",
            0x57 => "F11",
            0x58 => "F12",
            _ => $"SC-{sc:X2}"
        };
    }
}

/// <summary>
/// 全部可自定义键位映射配置（默认与原版 100% 一致，支持一键恢复默认与冲突自动互换）。
/// </summary>
public sealed class KeyBindingsConfig
{
    public static readonly KeyBindingsConfig Default = CreateDefault();

    private static readonly Dictionary<BindableAction, BindableActionMeta> ActionMetas = new()
    {
        [BindableAction.MoveUp] = new(BindableAction.MoveUp, "向上移动 (LS ↑)", "向上", false),
        [BindableAction.MoveDown] = new(BindableAction.MoveDown, "向下移动 (LS ↓)", "向下", false),
        [BindableAction.MoveLeft] = new(BindableAction.MoveLeft, "向左移动 (LS ←)", "向左", false),
        [BindableAction.MoveRight] = new(BindableAction.MoveRight, "向右移动 (LS →)", "向右", false),

        [BindableAction.ButtonA] = new(BindableAction.ButtonA, "跳跃 / 确认 (A)", "跳跃 A", true),
        [BindableAction.ButtonX] = new(BindableAction.ButtonX, "冲刺 / 闪避 (X)", "冲刺 X", true),
        [BindableAction.ButtonB] = new(BindableAction.ButtonB, "蹲砸 / 取消 (B)", "蹲砸 B", true),
        [BindableAction.ButtonBAlt] = new(BindableAction.ButtonBAlt, "蹲砸备用键 (B)", "取消 B", true),
        [BindableAction.ButtonY] = new(BindableAction.ButtonY, "互动 / 机关 (Y)", "互动 Y", true),
        [BindableAction.RightShoulder] = new(BindableAction.RightShoulder, "绳索抓钩 (RB)", "抓钩 RB", true),
        [BindableAction.LeftShoulder] = new(BindableAction.LeftShoulder, "辅助技能 (LB)", "技能 LB", true),
        [BindableAction.RightTrigger] = new(BindableAction.RightTrigger, "章节主能力 (RT)", "主技 RT", true),
        [BindableAction.LeftTrigger] = new(BindableAction.LeftTrigger, "瞄准 / 副能力 (LT)", "瞄准 LT", true),
        [BindableAction.RightThumb] = new(BindableAction.RightThumb, "查找队友 (R3)", "找人 R3", true),
        [BindableAction.LeftThumb] = new(BindableAction.LeftThumb, "快跑 (L3)", "快跑 L3", true),
        [BindableAction.Start] = new(BindableAction.Start, "暂停菜单 (Start)", "暂停", true),

        [BindableAction.SwitchPlayer] = new(BindableAction.SwitchPlayer, "瞬切角色 (P1↔P2)", "瞬切", false),
        [BindableAction.LockAndSwitch] = new(BindableAction.LockAndSwitch, "锁键并切人", "锁切", false),
        [BindableAction.ToggleSync] = new(BindableAction.ToggleSync, "开关双人同步", "同步", false),
        [BindableAction.ClearLocks] = new(BindableAction.ClearLocks, "一键清空锁键", "清锁", false),
        [BindableAction.ToggleFollow] = new(BindableAction.ToggleFollow, "贴身跟随开关", "跟随", false),
        [BindableAction.SummonTeammate] = new(BindableAction.SummonTeammate, "一键拉队友", "拉队友", false),

        [BindableAction.SecondaryMoveUp] = new(BindableAction.SecondaryMoveUp, "副手向上移动", "副↑", false),
        [BindableAction.SecondaryMoveDown] = new(BindableAction.SecondaryMoveDown, "副手向下移动", "副↓", false),
        [BindableAction.SecondaryMoveLeft] = new(BindableAction.SecondaryMoveLeft, "副手向左移动", "副←", false),
        [BindableAction.SecondaryMoveRight] = new(BindableAction.SecondaryMoveRight, "副手向右移动", "副→", false),
        [BindableAction.SecondaryA] = new(BindableAction.SecondaryA, "副手跳跃 (A)", "副A", false),
        [BindableAction.SecondaryX] = new(BindableAction.SecondaryX, "副手冲刺 (X)", "副X", false),
        [BindableAction.SecondaryB] = new(BindableAction.SecondaryB, "副手蹲砸 (B)", "副B", false),
        [BindableAction.SecondaryY] = new(BindableAction.SecondaryY, "副手互动 (Y)", "副Y", false),
        [BindableAction.SecondaryRB] = new(BindableAction.SecondaryRB, "副手抓钩 (RB)", "副RB", false),
        [BindableAction.SecondaryRT] = new(BindableAction.SecondaryRT, "副手主能力 (RT)", "副RT", false),
        [BindableAction.SecondaryLT] = new(BindableAction.SecondaryLT, "副手副能力 (LT)", "副LT", false)
    };

    // 主控移动
    public InputBind MoveUp { get; set; } = InputBind.FromKey(ScanKey.W);
    public InputBind MoveDown { get; set; } = InputBind.FromKey(ScanKey.S);
    public InputBind MoveLeft { get; set; } = InputBind.FromKey(ScanKey.A);
    public InputBind MoveRight { get; set; } = InputBind.FromKey(ScanKey.D);

    // 主控手柄动作
    public InputBind ButtonA { get; set; } = InputBind.FromKey(ScanKey.Space);
    public InputBind ButtonX { get; set; } = InputBind.FromKey(ScanKey.LeftShift);
    public InputBind ButtonB { get; set; } = InputBind.FromKey(ScanKey.LeftCtrl);
    public InputBind ButtonBAlt { get; set; } = InputBind.FromKey(ScanKey.Q);
    public InputBind ButtonY { get; set; } = InputBind.FromKey(ScanKey.E);
    public InputBind RightShoulder { get; set; } = InputBind.FromKey(ScanKey.F);
    public InputBind LeftShoulder { get; set; } = InputBind.FromKey(ScanKey.G);
    public InputBind RightTrigger { get; set; } = InputBind.FromMouse(MouseButtonId.Left);
    public InputBind LeftTrigger { get; set; } = InputBind.FromMouse(MouseButtonId.Right);
    public InputBind RightThumb { get; set; } = InputBind.FromMouse(MouseButtonId.Middle);
    public InputBind LeftThumb { get; set; } = InputBind.FromKey(ScanKey.CapsLock);
    public InputBind Start { get; set; } = InputBind.FromKey(ScanKey.P);

    // 单人切控热键
    public InputBind SwitchPlayer { get; set; } = InputBind.FromKey(ScanKey.Tab);
    public InputBind LockAndSwitch { get; set; } = InputBind.FromKey(ScanKey.C);
    public InputBind ToggleSync { get; set; } = InputBind.FromKey(ScanKey.Grave);
    public InputBind ClearLocks { get; set; } = InputBind.FromKey(ScanKey.R);
    public InputBind ToggleFollow { get; set; } = InputBind.FromKey(ScanKey.F2);
    public InputBind SummonTeammate { get; set; } = InputBind.FromKey(ScanKey.F3);

    // 单人副手微操
    public InputBind SecondaryMoveUp { get; set; } = InputBind.FromKey(ScanKey.ArrowUp);
    public InputBind SecondaryMoveDown { get; set; } = InputBind.FromKey(ScanKey.ArrowDown);
    public InputBind SecondaryMoveLeft { get; set; } = InputBind.FromKey(ScanKey.ArrowLeft);
    public InputBind SecondaryMoveRight { get; set; } = InputBind.FromKey(ScanKey.ArrowRight);
    public InputBind SecondaryA { get; set; } = InputBind.FromKey(ScanKey.Num0);
    public InputBind SecondaryX { get; set; } = InputBind.FromKey(ScanKey.RightShift);
    public InputBind SecondaryB { get; set; } = InputBind.FromKey(ScanKey.RightCtrl);
    public InputBind SecondaryY { get; set; } = InputBind.FromKey(ScanKey.Delete);
    public InputBind SecondaryRB { get; set; } = InputBind.FromKey(ScanKey.End);
    public InputBind SecondaryRT { get; set; } = InputBind.FromKey(ScanKey.NumPlus);
    public InputBind SecondaryLT { get; set; } = InputBind.FromKey(ScanKey.NumEnter);

    public static KeyBindingsConfig CreateDefault() => new();

    public static BindableActionMeta GetMeta(BindableAction action) => ActionMetas[action];

    public InputBind Get(BindableAction action) => action switch
    {
        BindableAction.MoveUp => MoveUp,
        BindableAction.MoveDown => MoveDown,
        BindableAction.MoveLeft => MoveLeft,
        BindableAction.MoveRight => MoveRight,
        BindableAction.ButtonA => ButtonA,
        BindableAction.ButtonX => ButtonX,
        BindableAction.ButtonB => ButtonB,
        BindableAction.ButtonBAlt => ButtonBAlt,
        BindableAction.ButtonY => ButtonY,
        BindableAction.RightShoulder => RightShoulder,
        BindableAction.LeftShoulder => LeftShoulder,
        BindableAction.RightTrigger => RightTrigger,
        BindableAction.LeftTrigger => LeftTrigger,
        BindableAction.RightThumb => RightThumb,
        BindableAction.LeftThumb => LeftThumb,
        BindableAction.Start => Start,
        BindableAction.SwitchPlayer => SwitchPlayer,
        BindableAction.LockAndSwitch => LockAndSwitch,
        BindableAction.ToggleSync => ToggleSync,
        BindableAction.ClearLocks => ClearLocks,
        BindableAction.ToggleFollow => ToggleFollow,
        BindableAction.SummonTeammate => SummonTeammate,
        BindableAction.SecondaryMoveUp => SecondaryMoveUp,
        BindableAction.SecondaryMoveDown => SecondaryMoveDown,
        BindableAction.SecondaryMoveLeft => SecondaryMoveLeft,
        BindableAction.SecondaryMoveRight => SecondaryMoveRight,
        BindableAction.SecondaryA => SecondaryA,
        BindableAction.SecondaryX => SecondaryX,
        BindableAction.SecondaryB => SecondaryB,
        BindableAction.SecondaryY => SecondaryY,
        BindableAction.SecondaryRB => SecondaryRB,
        BindableAction.SecondaryRT => SecondaryRT,
        BindableAction.SecondaryLT => SecondaryLT,
        _ => InputBind.Empty
    };

    private void SetRaw(BindableAction action, InputBind value)
    {
        switch (action)
        {
            case BindableAction.MoveUp: MoveUp = value; break;
            case BindableAction.MoveDown: MoveDown = value; break;
            case BindableAction.MoveLeft: MoveLeft = value; break;
            case BindableAction.MoveRight: MoveRight = value; break;
            case BindableAction.ButtonA: ButtonA = value; break;
            case BindableAction.ButtonX: ButtonX = value; break;
            case BindableAction.ButtonB: ButtonB = value; break;
            case BindableAction.ButtonBAlt: ButtonBAlt = value; break;
            case BindableAction.ButtonY: ButtonY = value; break;
            case BindableAction.RightShoulder: RightShoulder = value; break;
            case BindableAction.LeftShoulder: LeftShoulder = value; break;
            case BindableAction.RightTrigger: RightTrigger = value; break;
            case BindableAction.LeftTrigger: LeftTrigger = value; break;
            case BindableAction.RightThumb: RightThumb = value; break;
            case BindableAction.LeftThumb: LeftThumb = value; break;
            case BindableAction.Start: Start = value; break;
            case BindableAction.SwitchPlayer: SwitchPlayer = value; break;
            case BindableAction.LockAndSwitch: LockAndSwitch = value; break;
            case BindableAction.ToggleSync: ToggleSync = value; break;
            case BindableAction.ClearLocks: ClearLocks = value; break;
            case BindableAction.ToggleFollow: ToggleFollow = value; break;
            case BindableAction.SummonTeammate: SummonTeammate = value; break;
            case BindableAction.SecondaryMoveUp: SecondaryMoveUp = value; break;
            case BindableAction.SecondaryMoveDown: SecondaryMoveDown = value; break;
            case BindableAction.SecondaryMoveLeft: SecondaryMoveLeft = value; break;
            case BindableAction.SecondaryMoveRight: SecondaryMoveRight = value; break;
            case BindableAction.SecondaryA: SecondaryA = value; break;
            case BindableAction.SecondaryX: SecondaryX = value; break;
            case BindableAction.SecondaryB: SecondaryB = value; break;
            case BindableAction.SecondaryY: SecondaryY = value; break;
            case BindableAction.SecondaryRB: SecondaryRB = value; break;
            case BindableAction.SecondaryRT: SecondaryRT = value; break;
            case BindableAction.SecondaryLT: SecondaryLT = value; break;
        }
    }

    public void ResetToDefaults()
    {
        foreach (BindableAction action in Enum.GetValues<BindableAction>())
        {
            SetRaw(action, Default.Get(action).Clone());
        }
    }

    public void Normalize()
    {
        foreach (BindableAction action in Enum.GetValues<BindableAction>())
        {
            var cur = Get(action);
            var meta = GetMeta(action);
            bool invalid = cur is null
                || cur.IsEmpty
                || (cur.Kind == InputBindKind.Keyboard && KeyBindingNames.IsReservedSystemKey(cur.ToScanKey()))
                || (cur.Kind == InputBindKind.MouseButton && !meta.AllowsMouse);

            if (invalid)
            {
                SetRaw(action, Default.Get(action).Clone());
            }
            else if (cur!.Kind == InputBindKind.Keyboard)
            {
                cur.ScanCode &= 0xFF;
            }
        }
    }

    public KeyBindingsConfig Clone()
    {
        var copy = new KeyBindingsConfig();
        foreach (BindableAction action in Enum.GetValues<BindableAction>())
        {
            copy.SetRaw(action, Get(action).Clone());
        }
        return copy;
    }

    public bool IsCustomized(BindableAction action) => !Get(action).Equals(Default.Get(action));

    public int CountCustomized()
    {
        int count = 0;
        foreach (BindableAction action in Enum.GetValues<BindableAction>())
        {
            if (IsCustomized(action)) count++;
        }
        return count;
    }

    /// <summary>
    /// 应用新的键位绑定；若目标按键已被其他动作占用则自动安全互换，防止重复冲突或锁死。
    /// </summary>
    public bool TryApplyBinding(
        BindableAction target,
        InputBind candidate,
        out string message,
        out BindableAction? swappedWith)
    {
        swappedWith = null;
        var targetMeta = GetMeta(target);

        if (candidate is null || candidate.IsEmpty)
        {
            message = "未检测到有效按键。";
            return false;
        }

        if (candidate.Kind == InputBindKind.Keyboard && KeyBindingNames.IsReservedSystemKey(candidate.ToScanKey()))
        {
            message = $"{candidate.ToDisplayName()} 为系统保留热键，请改按其他按键（Esc 取消）。";
            return false;
        }

        if (candidate.Kind == InputBindKind.MouseButton && !targetMeta.AllowsMouse)
        {
            message = $"「{targetMeta.ShortLabel}」仅支持键盘按键，请按键盘键（Esc 取消）。";
            return false;
        }

        var oldBind = Get(target).Clone();
        if (oldBind.Equals(candidate))
        {
            message = $"「{targetMeta.ShortLabel}」保持为 {candidate.ToDisplayName()}。";
            return true;
        }

        // 检查是否与其他动作冲突
        foreach (BindableAction other in Enum.GetValues<BindableAction>())
        {
            if (other == target) continue;
            if (!Get(other).Equals(candidate)) continue;

            var otherMeta = GetMeta(other);
            if (oldBind.Kind == InputBindKind.MouseButton && !otherMeta.AllowsMouse)
            {
                message = $"{candidate.ToDisplayName()} 已被「{otherMeta.ShortLabel}」占用且无法互换鼠标键，请先修改「{otherMeta.ShortLabel}」。";
                return false;
            }

            SetRaw(target, candidate.Clone());
            SetRaw(other, oldBind);
            swappedWith = other;
            message = $"已将「{targetMeta.ShortLabel}」改为 {candidate.ToDisplayName()}，并与「{otherMeta.ShortLabel}」自动互换。";
            return true;
        }

        SetRaw(target, candidate.Clone());
        message = $"已将「{targetMeta.ShortLabel}」改为 {candidate.ToDisplayName()}。";
        return true;
    }

    public bool IsKeyBoundToAnyAction(ScanKey key)
    {
        foreach (BindableAction action in Enum.GetValues<BindableAction>())
        {
            if (Get(action).MatchesKey(key)) return true;
        }
        return false;
    }

    public bool TryMapPrimaryKey(ScanKey key, out MoveDirections dir, out GamepadButtons btn, out string label)
    {
        dir = MoveDirections.None;
        btn = GamepadButtons.None;

        if (MoveUp.MatchesKey(key)) { dir = MoveDirections.Up; label = MoveUp.ToDisplayName(); return true; }
        if (MoveDown.MatchesKey(key)) { dir = MoveDirections.Down; label = MoveDown.ToDisplayName(); return true; }
        if (MoveLeft.MatchesKey(key)) { dir = MoveDirections.Left; label = MoveLeft.ToDisplayName(); return true; }
        if (MoveRight.MatchesKey(key)) { dir = MoveDirections.Right; label = MoveRight.ToDisplayName(); return true; }

        if (ButtonA.MatchesKey(key)) { btn = GamepadButtons.A; label = ButtonA.ToDisplayName(); return true; }
        if (ButtonX.MatchesKey(key)) { btn = GamepadButtons.X; label = ButtonX.ToDisplayName(); return true; }
        if (ButtonB.MatchesKey(key)) { btn = GamepadButtons.B; label = ButtonB.ToDisplayName(); return true; }
        if (ButtonBAlt.MatchesKey(key)) { btn = GamepadButtons.B; label = ButtonBAlt.ToDisplayName(); return true; }
        if (ButtonY.MatchesKey(key)) { btn = GamepadButtons.Y; label = ButtonY.ToDisplayName(); return true; }
        if (RightShoulder.MatchesKey(key)) { btn = GamepadButtons.RightShoulder; label = RightShoulder.ToDisplayName(); return true; }
        if (LeftShoulder.MatchesKey(key)) { btn = GamepadButtons.LeftShoulder; label = LeftShoulder.ToDisplayName(); return true; }
        if (RightTrigger.MatchesKey(key)) { btn = GamepadButtons.RightTrigger; label = RightTrigger.ToDisplayName(); return true; }
        if (LeftTrigger.MatchesKey(key)) { btn = GamepadButtons.LeftTrigger; label = LeftTrigger.ToDisplayName(); return true; }
        if (RightThumb.MatchesKey(key)) { btn = GamepadButtons.RightThumb; label = RightThumb.ToDisplayName(); return true; }
        if (LeftThumb.MatchesKey(key)) { btn = GamepadButtons.LeftThumb; label = LeftThumb.ToDisplayName(); return true; }
        if (Start.MatchesKey(key)) { btn = GamepadButtons.Start; label = Start.ToDisplayName(); return true; }

        // 保留回车/退格作为菜单快捷确认与返回兜底（仅当未被显式改绑为其他动作时生效）
        if (key == ScanKey.Enter && !IsKeyBoundToAnyAction(ScanKey.Enter))
        {
            btn = GamepadButtons.A;
            label = "Enter";
            return true;
        }

        if (key == ScanKey.Backspace && !IsKeyBoundToAnyAction(ScanKey.Backspace))
        {
            btn = GamepadButtons.B;
            label = "Backspace";
            return true;
        }

        label = string.Empty;
        return false;
    }

    public bool TryMapPrimaryMouse(MouseButtonId mouseBtn, out GamepadButtons btn)
    {
        btn = GamepadButtons.None;
        if (mouseBtn == MouseButtonId.None) return false;

        if (RightTrigger.MatchesMouse(mouseBtn)) { btn = GamepadButtons.RightTrigger; return true; }
        if (LeftTrigger.MatchesMouse(mouseBtn)) { btn = GamepadButtons.LeftTrigger; return true; }
        if (RightThumb.MatchesMouse(mouseBtn)) { btn = GamepadButtons.RightThumb; return true; }
        if (ButtonA.MatchesMouse(mouseBtn)) { btn = GamepadButtons.A; return true; }
        if (ButtonX.MatchesMouse(mouseBtn)) { btn = GamepadButtons.X; return true; }
        if (ButtonB.MatchesMouse(mouseBtn)) { btn = GamepadButtons.B; return true; }
        if (ButtonBAlt.MatchesMouse(mouseBtn)) { btn = GamepadButtons.B; return true; }
        if (ButtonY.MatchesMouse(mouseBtn)) { btn = GamepadButtons.Y; return true; }
        if (RightShoulder.MatchesMouse(mouseBtn)) { btn = GamepadButtons.RightShoulder; return true; }
        if (LeftShoulder.MatchesMouse(mouseBtn)) { btn = GamepadButtons.LeftShoulder; return true; }
        if (LeftThumb.MatchesMouse(mouseBtn)) { btn = GamepadButtons.LeftThumb; return true; }
        if (Start.MatchesMouse(mouseBtn)) { btn = GamepadButtons.Start; return true; }

        return false;
    }

    public bool TryMapHotkey(ScanKey key, out BindableAction action)
    {
        if (SwitchPlayer.MatchesKey(key)) { action = BindableAction.SwitchPlayer; return true; }
        if (LockAndSwitch.MatchesKey(key)) { action = BindableAction.LockAndSwitch; return true; }
        if (ToggleSync.MatchesKey(key)) { action = BindableAction.ToggleSync; return true; }
        if (ClearLocks.MatchesKey(key)) { action = BindableAction.ClearLocks; return true; }
        if (ToggleFollow.MatchesKey(key)) { action = BindableAction.ToggleFollow; return true; }
        if (SummonTeammate.MatchesKey(key)) { action = BindableAction.SummonTeammate; return true; }
        action = default;
        return false;
    }

    public bool TryMapSecondaryKey(ScanKey key, out MoveDirections dir, out GamepadButtons btn)
    {
        dir = MoveDirections.None;
        btn = GamepadButtons.None;

        if (SecondaryMoveUp.MatchesKey(key)) { dir = MoveDirections.Up; return true; }
        if (SecondaryMoveDown.MatchesKey(key)) { dir = MoveDirections.Down; return true; }
        if (SecondaryMoveLeft.MatchesKey(key)) { dir = MoveDirections.Left; return true; }
        if (SecondaryMoveRight.MatchesKey(key)) { dir = MoveDirections.Right; return true; }

        if (SecondaryA.MatchesKey(key)) { btn = GamepadButtons.A; return true; }
        if (SecondaryX.MatchesKey(key)) { btn = GamepadButtons.X; return true; }
        if (SecondaryB.MatchesKey(key)) { btn = GamepadButtons.B; return true; }
        if (SecondaryY.MatchesKey(key)) { btn = GamepadButtons.Y; return true; }
        if (SecondaryRB.MatchesKey(key)) { btn = GamepadButtons.RightShoulder; return true; }
        if (SecondaryRT.MatchesKey(key)) { btn = GamepadButtons.RightTrigger; return true; }
        if (SecondaryLT.MatchesKey(key)) { btn = GamepadButtons.LeftTrigger; return true; }

        return false;
    }

    public string FormatHudBLabel()
    {
        string alt = ButtonBAlt.ToCompactName();
        string main = ButtonB.ToCompactName();
        return alt == main ? main : $"{alt}/{main}";
    }
}
