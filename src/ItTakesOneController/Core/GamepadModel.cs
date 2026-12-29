using ItTakesOneController.Config;

namespace ItTakesOneController.Core;

public enum PlayerSlot
{
    Player1 = 0, // 科迪 (Cody)
    Player2 = 1  // 小梅 (May)
}

public enum ControlMode
{
    SinglePlayer1,
    SinglePlayer2,
    SyncBoth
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
    GamepadButtons LockedButtons,
    MoveDirections LockedMove)
{
    public bool HasAnyLock => LockedButtons != GamepadButtons.None || LockedMove != MoveDirections.None;

    public string ToDisplayString()
    {
        if (!HasAnyLock)
            return string.Empty;

        var parts = new List<string>(6);
        if (LockedButtons.HasFlag(GamepadButtons.RightTrigger)) parts.Add("RT主技");
        if (LockedButtons.HasFlag(GamepadButtons.LeftTrigger)) parts.Add("LT瞄准");
        if (LockedButtons.HasFlag(GamepadButtons.Y)) parts.Add("Y互动");
        if (LockedButtons.HasFlag(GamepadButtons.RightShoulder)) parts.Add("RB抓钩");
        if (LockedButtons.HasFlag(GamepadButtons.A)) parts.Add("A跳");
        if (LockedButtons.HasFlag(GamepadButtons.X)) parts.Add("X冲刺");
        if (LockedButtons.HasFlag(GamepadButtons.B)) parts.Add("B蹲砸");
        if (LockedButtons.HasFlag(GamepadButtons.LeftShoulder)) parts.Add("LB");
        if (LockedButtons.HasFlag(GamepadButtons.LeftThumb)) parts.Add("L3跑");
        if (LockedButtons.HasFlag(GamepadButtons.RightThumb)) parts.Add("R3找人");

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
}

public sealed record RouterTelemetrySnapshot(
    bool IsCapturing,
    bool IsGameWindowFocused,
    ControlMode Mode,
    bool IsFollowEnabled,
    double FollowDistanceMeters,
    TrackingStatus TrackingStatus,
    string TrackingStatusText,
    double CurrentCharacterDistanceMeters,
    bool IsFollowerMoving,
    bool IsFollowBlocked,
    bool SummonEnabled,
    GamepadState Player1State,
    GamepadState Player2State,
    PlayerLockSnapshot Player1Locks,
    PlayerLockSnapshot Player2Locks,
    OperatingMode OperatingMode = OperatingMode.SinglePlayerSwitch,
    bool DualKbmDevicesReady = false,
    bool DualKbmWaitingRelease = false,
    string DualKbmStatusText = "",
    int ActiveGamepadCount = 2);
