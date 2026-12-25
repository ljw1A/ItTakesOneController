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

        public int GetXInputUserIndex(PlayerSlot slot) => slot == PlayerSlot.Player1 ? 0 : 1;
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

    private sealed class FakeWorldTracker : IGameWorldTracker
    {
        public WorldTrackingSnapshot LatestSnapshot { get; set; } =
            WorldTrackingSnapshot.Unavailable(TrackingStatus.WaitingForLevel, "等待进入关卡");

        public bool HighFrequency { get; private set; }
        public void SetHighFrequency(bool highFrequency) => HighFrequency = highFrequency;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }

        public void SetPoses(
            Vec3 p1Pos,
            float p1Yaw,
            Vec3 p2Pos,
            float p2Yaw,
            bool isPaused = false,
            float p1Air = 0f,
            float p2Air = 0f,
            bool p1Cutscene = false,
            bool p2Cutscene = false)
        {
            var pose1 = new CharacterPose("Cody", p1Pos, p1Yaw, -15f, p1Air, p1Cutscene, 0);
            var pose2 = new CharacterPose("May", p2Pos, p2Yaw, -15f, p2Air, p2Cutscene, 1);
            double distMeters = p1Pos.Distance3DTo(p2Pos) / 100.0;
            LatestSnapshot = new WorldTrackingSnapshot(
                isPaused || p1Cutscene || p2Cutscene ? TrackingStatus.PausedOrCutscene : TrackingStatus.Ready,
                isPaused ? "游戏已暂停" : $"3D 坐标已锁定 · 双人距离 {distMeters:F1}m",
                IsValid: true,
                IsPaused: isPaused,
                IsSwappedSlotMapping: false,
                pose1,
                pose2,
                distMeters,
                SampleTimestampTicks: 1);
        }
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

        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.005);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.RightTrigger);

        router.SwitchPlayer();
        router.Step(0.005);
        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);
        Assert.Equal(0, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.RightTrigger);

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

        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.Step(0.005);

        router.LockCurrentAndSwitch();
        router.Step(0.005);

        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(0, sink.P2.RightTrigger);

        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);
        router.SetPrimaryMove(MoveDirections.Up, false);
        router.Step(0.005);
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY);

        router.SetPrimaryButton(GamepadButtons.A, true);
        router.Step(0.005);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(255, sink.P1.RightTrigger);
        router.SetPrimaryButton(GamepadButtons.A, false);

        router.SwitchPlayer();
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.005);
        Assert.Equal(255, sink.P1.RightTrigger);

        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);
        router.Step(0.005);
        Assert.Equal(0, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY);

        router.ClearAllLocks();
        router.Step(0.005);
        Assert.Equal(0, sink.P1.LeftThumbY);
    }

    [Fact]
    public void ClosedLoopFollow_ProjectsWorldDeltaIntoFollowerCameraFrame_AcrossAllQuadrants()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowCameraRotation = true;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 情况 1：P1 在 (+300, 0, 0)，P2 在 (0, 0, 0) 且相机朝 +X (Yaw=0°) → 应纯向前推左摇杆 (LY > 0, LX ≈ 0)
        tracker.SetPoses(new Vec3(300, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.True(sink.P2.LeftThumbY > 30000);
        Assert.InRange(sink.P2.LeftThumbX, -500, 500);
        Assert.Equal(0, sink.P2.RightThumbX); // 已正对领跑者，不乱转视角

        // 情况 2：P1 在 (0, +300, 0)（P2 右侧 +Y），P2 相机朝 +X (Yaw=0°) → 应向右走 (LX > 0, LY ≈ 0) 且右摇杆向右转视角
        tracker.SetPoses(new Vec3(0, 300, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.True(sink.P2.LeftThumbX > 30000);
        Assert.InRange(sink.P2.LeftThumbY, -500, 500);
        Assert.True(sink.P2.RightThumbX > 5000);

        // 情况 3：P1 在 (+300, 0, 0)，P2 相机朝 -X (Yaw=180°，背对领跑者) → 应向后拉左摇杆 (LY < 0)
        tracker.SetPoses(new Vec3(300, 0, 0), 0f, new Vec3(0, 0, 0), 180f);
        router.Step(0.01);
        Assert.True(sink.P2.LeftThumbY < -30000);
        Assert.InRange(sink.P2.LeftThumbX, -500, 500);

        // 情况 4：P1 在 (+300, 0, 0)，P2 相机朝 -Y (Yaw=-90°，+X 在右侧) → 应向右走 (LX > 0) 且视角右转
        tracker.SetPoses(new Vec3(300, 0, 0), 0f, new Vec3(0, 0, 0), -90f);
        router.Step(0.01);
        Assert.True(sink.P2.LeftThumbX > 30000);
        Assert.InRange(sink.P2.LeftThumbY, -500, 500);
        Assert.True(sink.P2.RightThumbX > 5000);
    }

    [Fact]
    public void ClosedLoopFollow_HysteresisStopsTightlyWithoutJitter_AndSlowsNearTarget()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20; // stop=120cm, start=155cm
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 远距 300cm → 满速追击
        tracker.SetPoses(new Vec3(300, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        short farY = sink.P2.LeftThumbY;
        Assert.True(farY > 31000);

        // 逼近到 140cm → 仍在移动，但平滑比例减速（低于满杆）
        tracker.SetPoses(new Vec3(140, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        short nearY = sink.P2.LeftThumbY;
        Assert.InRange(nearY, 15000, 26000);
        Assert.True(nearY < farY);

        // 到达 115cm（<= 120cm）→ 平稳停步
        tracker.SetPoses(new Vec3(115, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.Equal(0, sink.P2.LeftThumbX);
        Assert.Equal(0, sink.P2.LeftThumbY);

        // 领跑者微移到 145cm（滞回死区 120..155cm 内）→ 保持静止不抖动！
        tracker.SetPoses(new Vec3(145, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.Equal(0, sink.P2.LeftThumbY);

        // 领跑者走远至 165cm（> 155cm）→ 立刻再次贴身跟进
        tracker.SetPoses(new Vec3(165, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.True(sink.P2.LeftThumbY > 15000);
    }

    [Fact]
    public void ClosedLoopFollow_TriggersSprintWhenFar_AndAutoJumpOnElevationOrStuck()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowAutoJump = true;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 1. 远距 420cm → 自动触发 L3 疾跑脉冲
        tracker.SetPoses(new Vec3(420, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.LeftThumb));

        // 2. 领跑者在上方 85cm 台阶 → 自动触发 A 跳跃
        tracker.SetPoses(new Vec3(220, 0, 85), 0f, new Vec3(0, 0, 0), 0f);
        router.Step(0.01);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));

        // 3. 平地原地卡墙 0.45s 不动 → 卡墙检测自动触发跳跃脱困
        router.ToggleFollowMode(); // 重置状态
        router.ToggleFollowMode();
        tracker.SetPoses(new Vec3(250, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
        bool jumpedAfterStuck = false;
        for (int i = 0; i < 45; i++)
        {
            router.Step(0.01);
            if (sink.P2.Buttons.HasFlag(GamepadButtons.A))
            {
                jumpedAfterStuck = true;
                break;
            }
        }
        Assert.True(jumpedAfterStuck);
    }

    [Fact]
    public void ClosedLoopFollow_HighLedgeClimb_ExecutesFullHoldDoubleJumpAirDashAndFullThrottle()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowAutoJump = true;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 模拟截图场景：P1 在高木箱顶 (+240cm)，P2 紧贴箱子脚下（水平仅 80cm < stopDist 120cm）
        int aRisingEdges = 0;
        bool prevA = false;
        bool sawReleaseGap = false;
        bool sawFirstJump = false;
        bool sawAirDashX = false;
        bool alwaysFullForward = true;

        for (int i = 0; i < 80; i++) // 0.80s 完整攀爬周期
        {
            float t = i * 0.01f;
            float p2Air = i >= 2 ? t : 0f;
            float p2Z = i < 25 ? i * 5f : (i < 58 ? 125f + (i - 25) * 3f : 210f);
            tracker.SetPoses(new Vec3(80, 0, 240), 0f, new Vec3(0, 0, p2Z), 0f, p2Air: p2Air);
            router.Step(0.01);

            bool curA = sink.P2.Buttons.HasFlag(GamepadButtons.A);
            if (curA && !prevA) aRisingEdges++;
            if (aRisingEdges == 1 && !curA) sawReleaseGap = true;
            if (aRisingEdges >= 1) sawFirstJump = true;
            if (sink.P2.Buttons.HasFlag(GamepadButtons.X)) sawAirDashX = true;
            if (i < 60 && sink.P2.LeftThumbY < 31000) alwaysFullForward = false;
            prevA = curA;
        }

        Assert.True(sawFirstJump);
        Assert.True(sawReleaseGap);       // 第 1 段跳与第 2 段跳之间有清晰松手沿
        Assert.Equal(2, aRisingEdges);    // 完整触发 2 次 A 键（起跳 + 二段跳）
        Assert.True(sawAirDashX);         // 顶点仍在空中且未上沿时补 X 空中冲刺
        Assert.True(alwaysFullForward);   // 贴墙爬高全程满推杆，绝不被减速为 0.48
    }

    [Fact]
    public void ClosedLoopFollow_RepeatedFailedHighClimb_TriggersBackstepRunway()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowAutoJump = true;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 模拟连续 2 次贴墙二段跳都顶头掉回原地 (Z 始终为 0)
        bool sawBackstep = false;
        for (int i = 0; i < 320; i++) // 3.2s
        {
            tracker.SetPoses(new Vec3(90, 0, 250), 0f, new Vec3(0, 0, 0), 0f, p2Air: 0f);
            router.Step(0.01);
            if (sink.P2.LeftThumbY < -30000)
            {
                sawBackstep = true;
                break;
            }
        }

        Assert.True(sawBackstep);
    }

    [Fact]
    public void ClosedLoopFollow_LearnsAndReplaysWallJumpChimney_EvenAcrossDifferentCameraAngles()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowAutoJump = true;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        // 阶段 1：F2 尚未开启，P1（相机朝 +X, Yaw=0°）自己示范走入窄缝并完成左↔右↔左三连跳墙登顶
        // 起点 (0,0,0) -> 窄缝入口 (200,0,0)
        for (int i = 0; i <= 20; i++)
        {
            tracker.SetPoses(new Vec3(i * 10f, 0, 0), 0f, new Vec3(0, 0, 0), 90f);
            router.SetPrimaryMove(MoveDirections.Up, true);
            router.Step(0.02);
        }
        router.SetPrimaryMove(MoveDirections.Up, false);

        // 跳墙第 1 跳：向左侧壁 (-Y) 跳起（按 A + Left，持续 0.16s）
        router.SetPrimaryMove(MoveDirections.Left, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 8; i++)
        {
            tracker.SetPoses(new Vec3(200, -i * 8f, i * 12f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.05f + i * 0.02f);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.SetPrimaryMove(MoveDirections.Left, false);
        for (int i = 0; i < 4; i++)
        {
            tracker.SetPoses(new Vec3(200, -64f, 100f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.25f);
            router.Step(0.02);
        }

        // 跳墙第 2 跳：从左壁蹬向右侧壁 (+Y)（按 A + Right，持续 0.16s）
        router.SetPrimaryMove(MoveDirections.Right, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 8; i++)
        {
            tracker.SetPoses(new Vec3(200, -64f + i * 16f, 100f + i * 14f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.35f + i * 0.02f);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.SetPrimaryMove(MoveDirections.Right, false);
        for (int i = 0; i < 4; i++)
        {
            tracker.SetPoses(new Vec3(200, 64f, 212f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.55f);
            router.Step(0.02);
        }

        // 跳墙第 3 跳：从右壁蹬向左侧登顶 (-Y)（按 A + Left，持续 0.16s）
        router.SetPrimaryMove(MoveDirections.Left, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 8; i++)
        {
            tracker.SetPoses(new Vec3(200, 64f - i * 12f, 212f + i * 20f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.65f + i * 0.02f);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.SetPrimaryMove(MoveDirections.Left, false);

        // 登顶后在 (200, -20, 380) 站稳等待
        for (int i = 0; i < 15; i++)
        {
            tracker.SetPoses(new Vec3(200, -20f, 380f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0f);
            router.Step(0.02);
        }

        // 阶段 2：P1 在顶部此时才按 F2 呼唤 P2（P2 相机朝 +Y, Yaw=90°，与 P1 差 90°！）
        Assert.True(router.ToggleFollowMode());

        // 2a. P2 先从 (0,0,0) 走向窄缝入口 (200,0,0)：途中绝不提前乱按 A
        tracker.SetPoses(new Vec3(200, -20f, 380f), 0f, new Vec3(50, 0, 0), 90f, p1Air: 0f, p2Air: 0f);
        router.Step(0.02);
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.A)); // 未到起跳入口不乱跳

        // 2b. P2 到达窄缝入口 (200,0,0) 后开始示教复现：验证复刻出全部 3 次交替跳墙 + 世界左右切换！
        int wallJumpAPresses = 0;
        bool prevA = false;
        bool sawWorldNegY = false; // 朝左壁 (-Y) -> 在 Yaw=90° 相机下即 LeftThumbY < 0
        bool sawWorldPosY = false; // 朝右壁 (+Y) -> 在 Yaw=90° 相机下即 LeftThumbY > 0

        for (int i = 0; i < 90; i++)
        {
            // 让 P2 位置大致跟上攀爬高度（不触发坠落重置）
            float simZ = Math.Min(360f, i * 4.5f);
            float simY = i < 20 ? -20f : (i < 42 ? 20f : -20f);
            tracker.SetPoses(new Vec3(200, -20f, 380f), 0f, new Vec3(200, simY, simZ), 90f, p1Air: 0f, p2Air: i > 8 ? 0.2f : 0f);
            router.Step(0.02);

            bool curA = sink.P2.Buttons.HasFlag(GamepadButtons.A);
            if (curA && !prevA) wallJumpAPresses++;
            if (sink.P2.LeftThumbY < -10000) sawWorldNegY = true;
            if (sink.P2.LeftThumbY > 10000) sawWorldPosY = true;
            prevA = curA;
        }

        Assert.True(wallJumpAPresses >= 3, $"Expected >=3 wall-jump A presses, got {wallJumpAPresses}");
        Assert.True(sawWorldNegY); // 正确复现向左侧壁推杆（跨 90° 镜头投影）
        Assert.True(sawWorldPosY); // 正确复现向右侧壁推杆（跨 90° 镜头投影）
    }

    [Fact]
    public void ClosedLoopFollow_LearnsGrappleRopeAction_AndRetriesOnSlipFall()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowAutoJump = true;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // P1 走到 (200,0,0) 按 RB 抓钩摆荡到高台 (500,0,220)
        for (int i = 0; i <= 10; i++)
        {
            tracker.SetPoses(new Vec3(i * 20f, 0, 0), 0f, new Vec3(0, 0, 0), 0f);
            router.SetPrimaryMove(MoveDirections.Up, true);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.RightShoulder, true);
        for (int i = 1; i <= 20; i++)
        {
            tracker.SetPoses(new Vec3(200 + i * 15f, 0, i * 11f), 0f, new Vec3(0, 0, 0), 0f, p1Air: i * 0.02f);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.RightShoulder, false);
        router.SetPrimaryMove(MoveDirections.Up, false);
        for (int i = 0; i < 15; i++)
        {
            tracker.SetPoses(new Vec3(500, 0, 220), 0f, new Vec3(0, 0, 0), 0f, p1Air: 0f);
            router.Step(0.02);
        }

        // P2 抵达起跳入口 (200,0,0) -> 自动复刻按下 RB 抓钩！
        bool pressedGrappleRb = false;
        for (int i = 0; i < 20; i++)
        {
            tracker.SetPoses(new Vec3(500, 0, 220), 0f, new Vec3(200, 0, 0), 0f, p1Air: 0f, p2Air: 0.05f);
            router.Step(0.02);
            if (sink.P2.Buttons.HasFlag(GamepadButtons.RightShoulder))
                pressedGrappleRb = true;
        }
        Assert.True(pressedGrappleRb);

        // 模拟 P2 中途失误掉回底部 (120, 0, 0) 落地 -> 应立即中止旧回放并朝入口 (200,0,0) 走回重试，不再乱按 RB
        bool stoppedRbAndWalkedToEntry = false;
        for (int i = 0; i < 20; i++)
        {
            tracker.SetPoses(new Vec3(500, 0, 220), 0f, new Vec3(120, 0, 0), 0f, p1Air: 0f, p2Air: 0f);
            router.Step(0.02);
            if (!sink.P2.Buttons.HasFlag(GamepadButtons.RightShoulder) && sink.P2.LeftThumbY > 15000)
                stoppedRbAndWalkedToEntry = true;
        }
        Assert.True(stoppedRbAndWalkedToEntry);
    }

    [Fact]
    public void ClosedLoopFollow_SwapsLeader_YieldsToPauseCutsceneHoldLockAndSecondarySteer()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 切到 P2 领跑 → P1 自动朝 P2 移动
        router.SwitchPlayer();
        Assert.Equal(ControlMode.SinglePlayer2, router.Mode);
        tracker.SetPoses(new Vec3(0, 0, 0), 0f, new Vec3(300, 0, 0), 0f);
        router.Step(0.01);
        Assert.True(sink.P1.LeftThumbY > 30000);
        Assert.True(tracker.HighFrequency);

        // 副手方向键纠偏向右时，优先按副手方向移动，不与闭环向量混合
        router.SetSecondaryMove(MoveDirections.Right, true);
        router.Step(0.01);
        Assert.Equal(32767, sink.P1.LeftThumbX);
        Assert.Equal(0, sink.P1.LeftThumbY);
        router.SetSecondaryMove(MoveDirections.Right, false);

        // 游戏暂停或剧情过场 → 立即归零停步
        tracker.SetPoses(new Vec3(0, 0, 0), 0f, new Vec3(300, 0, 0), 0f, isPaused: true);
        router.Step(0.01);
        Assert.Equal(0, sink.P1.LeftThumbX);
        Assert.Equal(0, sink.P1.LeftThumbY);

        // 恢复正常后锁键切回 P1 → P2 停在原地死死按住 RT，不被跟随拉走
        tracker.SetPoses(new Vec3(300, 0, 0), 0f, new Vec3(0, 0, 0), 0f, isPaused: false);
        router.SetPrimaryButton(GamepadButtons.RightTrigger, true);
        router.Step(0.01);
        router.LockCurrentAndSwitch();
        router.SetPrimaryButton(GamepadButtons.RightTrigger, false);

        Assert.Equal(ControlMode.SinglePlayer1, router.Mode);
        router.Step(0.01);
        Assert.Equal(255, sink.P2.RightTrigger);
        Assert.Equal(0, sink.P2.LeftThumbY);
        Assert.Equal(0, sink.P2.LeftThumbX);
    }

    [Fact]
    public void GameMemoryReader_DetermineSwappedMapping_HandlesNormalAndSwappedSlots()
    {
        Assert.False(GameMemoryReader.DetermineSwappedMapping(codyCtrlId: 0, mayCtrlId: 1, pad1Idx: 0, pad2Idx: 1));
        Assert.True(GameMemoryReader.DetermineSwappedMapping(codyCtrlId: 1, mayCtrlId: 0, pad1Idx: 0, pad2Idx: 1));
        Assert.False(GameMemoryReader.DetermineSwappedMapping(codyCtrlId: 0, mayCtrlId: -1, pad1Idx: 0, pad2Idx: 1));
        Assert.True(GameMemoryReader.DetermineSwappedMapping(codyCtrlId: 1, mayCtrlId: -1, pad1Idx: 0, pad2Idx: 1));
        Assert.False(GameMemoryReader.DetermineSwappedMapping(codyCtrlId: -1, mayCtrlId: -1, pad1Idx: 0, pad2Idx: 1));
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

        Assert.Equal(ControlMode.SinglePlayer1, router.Mode);
        router.SetPrimaryButton(GamepadButtons.B, true);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.B));
        router.SetPrimaryButton(GamepadButtons.B, false);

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

        router.SetSecondaryMove(MoveDirections.Right, true);
        router.SetSecondaryButton(GamepadButtons.A, true);
        router.Step(0.005);

        Assert.Equal(0, sink.P1.LeftThumbX);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(32767, sink.P2.LeftThumbX);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));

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

        var (xNormal, _) = converter.Update(4, 0, 0.005, settings, isAiming: false);
        Assert.True(xNormal >= (short)(32767 * 0.20));

        converter.Reset();
        var (xAim, _) = converter.Update(10, 0, 0.005, settings, isAiming: true);
        converter.Reset();
        var (xHip, _) = converter.Update(10, 0, 0.005, settings, isAiming: false);
        Assert.True(xAim < xHip);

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
