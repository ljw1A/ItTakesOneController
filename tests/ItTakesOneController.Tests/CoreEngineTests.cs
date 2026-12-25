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
    public void CombinedMode_SplitsLeftHandMovementAndRightHandAimingAcrossPlayers()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        router.ToggleCombinedMode();
        Assert.Equal(ControlMode.CombinedP1MoveP2Aim, router.Mode);

        // 左手向前跳，右手鼠标右转+左键开火
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.AddMouseDelta(30, 0);
        router.Step(0.005);

        // P1 收到左手移动和跳跃，但绝不收到鼠标和 RT
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(0, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P1.RightThumbX);

        // P2 收到右手鼠标和 RT，但绝不收到左手 WASD 和跳跃
        Assert.Equal(0, sink.P2.LeftThumbY);
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(255, sink.P2.RightTrigger);
        Assert.True(sink.P2.RightThumbX > 3000);

        // 按 Tab 一键互换合体左右手归属
        router.SwitchPlayer();
        Assert.Equal(ControlMode.CombinedP2MoveP1Aim, router.Mode);
    }

    [Fact]
    public void DelayedFollow_ReplaysLeaderMovementAndJumpAfterConfiguredDelay()
    {
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.DelayedFollowSeconds = 0.25;
        using var router = new DualPlayerRouter(sink, settings);

        Assert.True(router.ToggleDelayedFollow());

        // t=0.05s: P1 向前跳，P2 此时还处于延迟前，尚未动作
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 10; i++) router.Step(0.01);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(0, sink.P2.LeftThumbY);

        // P1 松手，继续推进时间超过 0.25s 延迟窗口 → P2 自动复现向前跳
        router.SetPrimaryMove(MoveDirections.Up, false);
        router.SetPrimaryButton(GamepadButtons.A, false);
        bool p2Followed = false;
        for (int i = 0; i < 30; i++)
        {
            router.Step(0.01);
            if (sink.P2.LeftThumbY == 32767 && sink.P2.Buttons.HasFlag(GamepadButtons.A))
            {
                p2Followed = true;
                break;
            }
        }
        Assert.True(p2Followed);
    }

    [Fact]
    public void MirrorSyncMode_FlipsHorizontalMovementAndCameraForPlayer2()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        router.ToggleMirrorSyncMode();
        Assert.Equal(ControlMode.MirrorSyncBoth, router.Mode);

        router.SetPrimaryMove(MoveDirections.Left, true);
        router.AddMouseDelta(25, 0);
        router.Step(0.005);

        Assert.Equal(-32767, sink.P1.LeftThumbX);
        Assert.Equal(32767, sink.P2.LeftThumbX);
        Assert.True(sink.P1.RightThumbX > 0);
        Assert.Equal(-sink.P1.RightThumbX, sink.P2.RightThumbX);
    }

    [Fact]
    public void TurboLockAndSwitch_PulsesLockedButtonAtConfiguredFrequency()
    {
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.TurboFrequencyHz = 10.0; // 100ms 周期：50ms 高、50ms 低
        using var router = new DualPlayerRouter(sink, settings);

        router.SetPrimaryButton(GamepadButtons.Y, true);
        router.Step(0.005);
        router.TurboLockCurrentAndSwitch();
        router.SetPrimaryButton(GamepadButtons.Y, false);

        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);

        bool sawHigh = false;
        bool sawLow = false;
        for (int i = 0; i < 15; i++)
        {
            router.Step(0.01);
            if (sink.P1.Buttons.HasFlag(GamepadButtons.Y)) sawHigh = true;
            else sawLow = true;
        }
        Assert.True(sawHigh && sawLow);
    }

    [Fact]
    public void ActionMacro_RecordsAndPlaysBackToInactivePlayer()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        // 录制 P1 向右走 + 按 RT 持续 60ms
        router.ToggleMacroRecording();
        router.SetPrimaryMove(MoveDirections.Right, true);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        for (int i = 0; i < 6; i++) router.Step(0.01);
        router.ToggleMacroRecording();
        router.SetPrimaryMove(MoveDirections.Right, false);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);

        // 切到 P2 并对非激活角色 (P1) 开启循环回放
        router.SwitchPlayer();
        router.ToggleMacroPlayback(loop: true);
        router.Step(0.02);

        Assert.Equal(32767, sink.P1.LeftThumbX);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.LeftThumbX);

        // 按全清停止回放
        router.ClearAllLocks();
        router.Step(0.01);
        Assert.Equal(0, sink.P1.LeftThumbX);
    }

    [Fact]
    public void SyncCombo_GroundPound_FiresJumpThenSlamOnBothPads()
    {
        var sink = new FakeGamepadSink();
        using var router = new DualPlayerRouter(sink, SilentSettings());

        router.TriggerSyncCombo(SyncComboKind.SyncGroundPound);

        // 0~110ms: 双柄同时起跳 A
        router.Step(0.05);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));

        // 150~330ms: 双柄同时空中下砸 B
        router.Step(0.15);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.B));

        // 超过 330ms 自动结束归零
        router.Step(0.20);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.B));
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
