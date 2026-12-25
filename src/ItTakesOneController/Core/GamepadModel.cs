namespace ItTakesOneController.Core;

public enum PlayerSlot
{
    Player1 = 0, // 科迪 (Cody)
    Player2 = 1  // 小梅 (May)
}

public enum ControlMode
{
    SinglePlayer1,       // 单控 P1 科迪
    SinglePlayer2,       // 单控 P2 小梅
    SyncBoth,            // 双人同向同步（P1 + P2）
    MirrorSyncBoth,      // 双人左右镜像同步（P1 与 P2 左右反向，专治对称机关/划船）
    CombinedP1MoveP2Aim, // 合体模式：左手移动/跳冲控 P1，右手鼠标/瞄准开火控 P2
    CombinedP2MoveP1Aim  // 合体模式：左手移动/跳冲控 P2，右手鼠标/瞄准开火控 P1
}

[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    A = 1 << 0,             // 跳跃 / 二段跳
    B = 1 << 1,             // 下蹲 / 空中下砸 / 取消
    X = 1 << 2,             // 冲刺 / 闪避
    Y = 1 << 3,             // 互动 / 机关
    LeftShoulder = 1 << 4,  // LB 辅助技能
    RightShoulder = 1 << 5, // RB 绳索抓钩
    LeftThumb = 1 << 6,     // L3 快跑
    RightThumb = 1 << 7,    // R3 查找队友
    Start = 1 << 8,         // 暂停菜单
    Back = 1 << 9,          // View
    DPadUp = 1 << 10,
    DPadDown = 1 << 11,
    DPadLeft = 1 << 12,
    DPadRight = 1 << 13,
    LeftTrigger = 1 << 14,  // LT 章节副能力 / 瞄准（逻辑数字态）
    RightTrigger = 1 << 15  // RT 章节主能力（逻辑数字态）
}

[Flags]
public enum MoveDirections : byte
{
    None = 0,
    Up = 1 << 0,
    Down = 1 << 1,
    Left = 1 << 2,
    Right = 1 << 3
}

public enum SyncComboKind
{
    SyncInteract,     // 双柄 0ms 同步互动 (Y)
    SyncGroundPound,  // 双柄 0ms 同步跳起 + 空中下砸 (A -> B)
    SyncFindPartner   // 双柄 0ms 同步查找队友 (R3)
}

public readonly record struct GamepadState(
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY,
    byte LeftTrigger,
    byte RightTrigger,
    GamepadButtons Buttons)
{
    public static GamepadState Neutral => new(0, 0, 0, 0, 0, 0, GamepadButtons.None);
}

public sealed record PlayerLockSnapshot(
    GamepadButtons HoldButtons,
    GamepadButtons TurboButtons,
    MoveDirections LockedMove)
{
    public bool HasAnyLock => HoldButtons != GamepadButtons.None
                           || TurboButtons != GamepadButtons.None
                           || LockedMove != MoveDirections.None;

    public string ToDisplayString()
    {
        if (!HasAnyLock)
            return string.Empty;

        var parts = new List<string>(8);
        AppendButtons(parts, HoldButtons, "");
        AppendButtons(parts, TurboButtons, "连发");

        if (LockedMove != MoveDirections.None)
        {
            var dir = "";
            if (LockedMove.HasFlag(MoveDirections.Up)) dir += "↑";
            if (LockedMove.HasFlag(MoveDirections.Down)) dir += "↓";
            if (LockedMove.HasFlag(MoveDirections.Left)) dir += "←";
            if (LockedMove.HasFlag(MoveDirections.Right)) dir += "→";
            parts.Add($"移动{dir}");
        }

        return string.Join("+", parts);
    }

    private static void AppendButtons(List<string> parts, GamepadButtons buttons, string prefix)
    {
        if (buttons == GamepadButtons.None) return;
        if (buttons.HasFlag(GamepadButtons.RightTrigger)) parts.Add($"{prefix}RT主技");
        if (buttons.HasFlag(GamepadButtons.LeftTrigger)) parts.Add($"{prefix}LT瞄准");
        if (buttons.HasFlag(GamepadButtons.Y)) parts.Add($"{prefix}Y互动");
        if (buttons.HasFlag(GamepadButtons.RightShoulder)) parts.Add($"{prefix}RB抓钩");
        if (buttons.HasFlag(GamepadButtons.A)) parts.Add($"{prefix}A跳");
        if (buttons.HasFlag(GamepadButtons.X)) parts.Add($"{prefix}X冲刺");
        if (buttons.HasFlag(GamepadButtons.B)) parts.Add($"{prefix}B蹲砸");
        if (buttons.HasFlag(GamepadButtons.LeftShoulder)) parts.Add($"{prefix}LB");
        if (buttons.HasFlag(GamepadButtons.LeftThumb)) parts.Add($"{prefix}L3跑");
        if (buttons.HasFlag(GamepadButtons.RightThumb)) parts.Add($"{prefix}R3找人");
    }
}

public sealed record MacroTelemetrySnapshot(
    bool IsRecording,
    bool IsPlaying,
    bool IsLooping,
    PlayerSlot TargetSlot,
    double RecordedDurationSeconds,
    int FrameCount);

public sealed record RouterTelemetrySnapshot(
    bool IsCapturing,
    bool IsGameWindowFocused,
    ControlMode Mode,
    bool DelayedFollowEnabled,
    double DelayedFollowSeconds,
    string? ActiveComboName,
    MacroTelemetrySnapshot Macro,
    GamepadState Player1State,
    GamepadState Player2State,
    PlayerLockSnapshot Player1Locks,
    PlayerLockSnapshot Player2Locks);
