using ItTakesOneController.Config;
using ItTakesOneController.Core;
using Xunit;

namespace ItTakesOneController.Tests;

public sealed class CoreEngineTests
{
    private sealed class FakeGamepadSink : IVirtualGamepadSink
    {
        public bool IsConnected { get; private set; } = true;
        public string StatusText => "Fake";
        public GamepadState P1 { get; private set; } = GamepadState.Neutral;
        public GamepadState P2 { get; private set; } = GamepadState.Neutral;

        public void Connect() => IsConnected = true;
        public void Disconnect() => IsConnected = false;

        public void SubmitState(PlayerSlot slot, GamepadState state)
        {
            if (slot == PlayerSlot.Player1) P1 = state;
            else P2 = state;
        }

        public void ResetAllToNeutral()
        {
            P1 = GamepadState.Neutral;
            P2 = GamepadState.Neutral;
        }

        public void Dispose() { }
    }

    private static AppSettings SilentSettings() => new()
    {
        EnableSoundFeedback = false,
        EnableSecondaryMicroControl = true,
        StartInMenuFreeMode = false
    };

    [Fact]
    public void DefaultSettings_StartsInMenuFreeMode_UntilF12Enabled()
    {
        var sink = new FakeGamepadSink();
        var defaultSettings = new AppSettings { EnableSoundFeedback = false };
        using var router = new DualPlayerRouter(sink, defaultSettings);

        Assert.False(router.IsCapturing);
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.Step(0.005);
        Assert.Equal(0, sink.P1.LeftThumbY);

        Assert.True(router.ToggleCapturing());
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);
    }

    [Fact]
    public void SwitchPlayer_PreventsAccidentalFireUntilKeyReleased()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        // P1 按住 RT 开火
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.005);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.RightTrigger);

        // 切到 P2（手指还没松开鼠标左键）
        router.SwitchPlayer();
        router.Step(0.005);
        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);
        Assert.Equal(0, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.RightTrigger); // 防止切人瞬间误射！

        // 松开后再重新按下，P2 正常开火
        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.005);
        Assert.Equal(255, sink.P2.RightTrigger);
        Assert.Equal(0, sink.P1.RightTrigger);
    }

    [Fact]
    public void LockCurrentAndSwitch_HoldsP1ActionWhileControllingP2_AndManualRepressUnlocks()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        // P1 按住 RT（喷树液）+ 向前走
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.Step(0.005);

        // 按下“锁键并切人”
        router.LockCurrentAndSwitch();
        router.Step(0.005);

        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(0, sink.P2.RightTrigger); // P2 不会误触发

        // 松开物理键后，P1 依旧死死按住 RT 和向前
        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);
        router.SetPrimaryMove(MoveDirections.Up, false);
        router.Step(0.005);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY);

        // 同时自由操控 P2 跳跃
        router.SetPrimaryButton(GamepadButtons.A, true);
        router.Step(0.005);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(255, sink.P1.RightTrigger);
        router.SetPrimaryButton(GamepadButtons.A, false);

        // 切回 P1，重新按一次 RT 并松手 → 自动解除 RT 锁定！
        router.SwitchPlayer();
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.005);
        Assert.Equal(255, sink.P1.RightTrigger);

        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);
        router.Step(0.005);
        Assert.Equal(0, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY); // 移动仍保持锁定

        // 一键清空全部锁定
        router.ClearAllLocks();
        router.Step(0.005);
        Assert.Equal(0, sink.P1.LeftThumbY);
    }

    [Fact]
    public void FollowMode_ReplaysMovementJumpAndCameraTrajectoryAfterDelay_WithoutFiringWeapons()
    {
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDelaySeconds = 0.25;
        settings.FollowCameraRotation = true;
        using var router = new DualPlayerRouter(sink, settings);

        Assert.True(router.ToggleFollowMode());

        // P1 向前跳 + 右转视角 + 开火 RT（RT 不应被跟随误触发）
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        for (int i = 0; i < 8; i++)
        {
            router.AddMouseDelta(25, 0);
            router.Step(0.01);
        }

        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.LeftThumbY); // 延迟未到，P2 尚未动作

        // P1 松手，推进时间越过 0.25s 延迟窗口 → P2 自动复现前移、跳跃与视角右转，但不误射 RT
        router.SetPrimaryMove(MoveDirections.Up, false);
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);

        bool p2ReplayedTrajectory = false;
        bool p2NeverFiredRt = true;
        for (int i = 0; i < 35; i++)
        {
            router.Step(0.01);
            if (sink.P2.RightTrigger > 0) p2NeverFiredRt = false;
            if (sink.P2.LeftThumbY == 32767
                && sink.P2.Buttons.HasFlag(GamepadButtons.A)
                && sink.P2.RightThumbX > 3000)
            {
                p2ReplayedTrajectory = true;
            }
        }

        Assert.True(p2ReplayedTrajectory);
        Assert.True(p2NeverFiredRt);
    }

    [Fact]
    public void FollowMode_SwapsLeaderOnSwitchPlayer_AndRespectsHoldLockAndSecondaryCorrection()
    {
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDelaySeconds = 0.20;
        settings.FollowCameraRotation = false;
        using var router = new DualPlayerRouter(sink, settings);

        Assert.True(router.ToggleFollowMode());

        // 切到 P2 领跑，现在应由 P1 延迟跟随 P2
        router.SwitchPlayer();
        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);

        router.SetPrimaryMove(MoveDirections.Up, true);
        for (int i = 0; i < 25; i++) router.Step(0.01);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(0, sink.P1.RightThumbX); // 关闭视角跟随后不转镜头

        // 副手方向键纠偏向右时，优先按副手方向移动，不与跟随前移混成斜走
        router.SetSecondaryMove(MoveDirections.Right, true);
        router.Step(0.01);
        Assert.Equal(32767, sink.P1.LeftThumbX);
        Assert.Equal(0, sink.P1.LeftThumbY);
        router.SetSecondaryMove(MoveDirections.Right, false);
        router.SetPrimaryMove(MoveDirections.Up, false);

        // 若把 P2 锁键切回 P1，P2 应停在原地死死按住 RT，不被 P1 跟随拉走
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.01);
        router.LockCurrentAndSwitch();
        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);

        Assert.Equal(ControlMode.SinglePlayer1, router.Mode);
        router.SetPrimaryMove(MoveDirections.Up, true);
        for (int i = 0; i < 30; i++) router.Step(0.01);
        Assert.Equal(255, sink.P2.RightTrigger);
        Assert.Equal(0, sink.P2.LeftThumbY); // 有锁键时暂不被跟随拉走
    }

    [Fact]
    public void SyncMode_DrivesBothGamepadsSimultaneously()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        router.ToggleSyncMode();
        Assert.Equal(ControlMode.SyncBoth, router.Mode);

        router.SetPrimaryMove(MoveDirections.Up | MoveDirections.Right, true);
        router.SetPrimaryButton(GamepadButtons.Y, true);
        router.AddMouseDelta(40, 0);
        router.Step(0.005);

        // 两人斜向单位圆归一化（约 23170）且同步按 Y、同步向右转视角
        Assert.InRange(sink.P1.LeftThumbX, 23000, 23300);
        Assert.InRange(sink.P1.LeftThumbY, 23000, 23300);
        Assert.Equal(sink.P1, sink.P2);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.Y));
        Assert.True(sink.P1.RightThumbX > 5000);
    }

    [Fact]
    public void PrimaryBButton_FollowsSinglePlayer1To1Mapping_AndSkipsCutsceneInSyncMode()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        // 单控 P1 时按 Q（映射为 B），仅作用于 P1，不误触 P2
        Assert.Equal(ControlMode.SinglePlayer1, router.Mode);
        router.SetPrimaryButton(GamepadButtons.B, true);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.B));
        router.SetPrimaryButton(GamepadButtons.B, false);

        // 切双人同步模式（~）后长按 Q（B），P1 + P2 同时输出 B 以跳过剧情
        router.ToggleSyncMode();
        Assert.Equal(ControlMode.SyncBoth, router.Mode);
        router.SetPrimaryButton(GamepadButtons.B, true);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.B));

        router.SetPrimaryButton(GamepadButtons.B, false);
        router.Step(0.005);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.B));
    }

    [Fact]
    public void SecondaryMicroControl_AlwaysControlsInactivePlayer()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        // 当前主控 P1，按副手方向键向右 + 跳跃 → 应作用于 P2
        router.SetSecondaryMove(MoveDirections.Right, true);
        router.SetSecondaryButton(GamepadButtons.A, true);
        router.Step(0.005);

        Assert.Equal(0, sink.P1.LeftThumbX);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(32767, sink.P2.LeftThumbX);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));

        // 切到主控 P2 后，副手自动转去控制 P1
        router.SwitchPlayer();
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbX);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(0, sink.P2.LeftThumbX);
    }

    [Fact]
    public void MouseToStickConverter_AppliesAntiDeadzoneAimMultiplierAndReturnsToZero()
    {
        var converter = new MouseToStickConverter();
        var settings = new AppSettings
        {
            MouseSensitivity = 1.0,
            AimSensitivityMultiplier = 0.5,
            AntiDeadzone = 0.20,
            ResponseExponent = 1.0,
            MouseSmoothing = 0.85
        };

        // 轻动鼠标越过 20% 反死区
        var (xNormal, _) = converter.Update(4, 0, 0.005, settings, isAiming: false);
        Assert.True(xNormal >= (short)(32767 * 0.20));

        // 瞄准态明显降低输出幅度
        converter.Reset();
        var (xAim, _) = converter.Update(10, 0, 0.005, settings, isAiming: true);
        converter.Reset();
        var (xHip, _) = converter.Update(10, 0, 0.005, settings, isAiming: false);
        Assert.True(xAim < xHip);

        // 鼠标停止约 60ms 内完全归零
        short rx = xHip;
        for (int i = 0; i < 15; i++)
        {
            (rx, _) = converter.Update(0, 0, 0.005, settings, isAiming: false);
        }
        Assert.Equal(0, rx);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void LiveViGEmBus_SmokeTest_ConnectsTwoVirtualXbox360Pads()
    {
        using var manager = new ViGEmGamepadManager();
        manager.Connect();
        Assert.True(manager.IsConnected);

        manager.SubmitState(PlayerSlot.Player1, new GamepadState(16000, 0, 0, 0, 0, 255, GamepadButtons.A));
        manager.SubmitState(PlayerSlot.Player2, new GamepadState(-16000, 0, 0, 0, 255, 0, GamepadButtons.Y));
        Thread.Sleep(30);

        manager.ResetAllToNeutral();
        manager.Disconnect();
        Assert.False(manager.IsConnected);
    }
}
