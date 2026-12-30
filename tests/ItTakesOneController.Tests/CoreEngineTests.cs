using ItTakesOneController.Config;
using ItTakesOneController.Core;
using ItTakesOneController.Input;
using Xunit;

namespace ItTakesOneController.Tests;

public sealed class CoreEngineTests
{
    private sealed class FakeGamepadSink : IVirtualGamepadSink
    {
        public bool IsConnected { get; private set; } = true;
        public int ActiveGamepadCount { get; private set; } = 2;
        public string StatusText => "Fake";
        public GamepadState P1 { get; private set; } = GamepadState.Neutral;
        public GamepadState P2 { get; private set; } = GamepadState.Neutral;

        public int GetXInputUserIndex(PlayerSlot slot) => slot == PlayerSlot.Player1 ? 0 : 1;
        public void Connect() => IsConnected = true;
        public void Disconnect() { IsConnected = false; ActiveGamepadCount = 0; }
        public void SetActiveGamepadCount(int count)
        {
            ActiveGamepadCount = Math.Clamp(count, 1, 2);
            if (ActiveGamepadCount == 1) P2 = GamepadState.Neutral;
        }

        public void SubmitState(PlayerSlot slot, GamepadState state)
        {
            if (slot == PlayerSlot.Player1) P1 = state;
            else if (ActiveGamepadCount >= 2) P2 = state;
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
        public int SummonCalls { get; private set; }
        public void SetHighFrequency(bool highFrequency) => HighFrequency = highFrequency;

        public bool TrySummonSlotToOther(PlayerSlot followerSlot, PlayerSlot leaderSlot, out string message)
        {
            SummonCalls++;
            if (!LatestSnapshot.IsValid || LatestSnapshot.IsPaused)
            {
                message = "未就绪";
                return false;
            }
            var leaderPose = LatestSnapshot.GetPose(leaderSlot);
            var followerPose = LatestSnapshot.GetPose(followerSlot);
            var movedFollower = followerPose with
            {
                Position = new Vec3(leaderPose.Position.X, leaderPose.Position.Y, leaderPose.Position.Z + 35f),
                AirTimeSeconds = 0f,
                VelocityZ = 0f
            };
            LatestSnapshot = followerSlot == PlayerSlot.Player1
                ? LatestSnapshot with { Player1 = movedFollower, DistanceMeters = 0.35 }
                : LatestSnapshot with { Player2 = movedFollower, DistanceMeters = 0.35 };
            message = "已拉回身边";
            return true;
        }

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
            bool p2Cutscene = false,
            float p2VelZ = 0f,
            float p2NegAir = 0f,
            bool p1Wall = false,
            bool p2Wall = false)
        {
            var pose1 = new CharacterPose("Cody", p1Pos, p1Yaw, -15f, p1Air, p1Cutscene, 0, 0f, 0f, p1Wall);
            var pose2 = new CharacterPose("May", p2Pos, p2Yaw, -15f, p2Air, p2Cutscene, 1, p2VelZ, p2NegAir, p2Wall);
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

        // 模拟连续 2 次贴墙二段跳都顶头掉回原地 (Z 始终为 0) → 第 3 次触发后撤助跑
        bool sawBackstep = false;
        for (int i = 0; i < 600; i++) // 6.0s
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

        // 阶段 1：F2 未开启，P1（相机朝 +X, Yaw=0°）走进跳墙窄缝并三连跳墙登顶
        for (int i = 0; i <= 20; i++)
        {
            tracker.SetPoses(new Vec3(i * 10f, 0, 0), 0f, new Vec3(0, 0, 0), 90f);
            router.SetPrimaryMove(MoveDirections.Up, true);
            router.Step(0.02);
        }
        router.SetPrimaryMove(MoveDirections.Up, false);

        // 跳墙区域内交替左壁 (-Y) ↔ 右壁 (+Y) ↔ 左壁 (-Y)
        router.SetPrimaryMove(MoveDirections.Left, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 6; i++)
        {
            tracker.SetPoses(new Vec3(200, -64f, 80f + i * 6f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.1f + i * 0.02f, p1Wall: true);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.Step(0.02);

        router.SetPrimaryMove(MoveDirections.Left, false);
        router.SetPrimaryMove(MoveDirections.Right, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 6; i++)
        {
            tracker.SetPoses(new Vec3(200, 64f, 190f + i * 6f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.3f + i * 0.02f, p1Wall: true);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.Step(0.02);

        router.SetPrimaryMove(MoveDirections.Right, false);
        router.SetPrimaryMove(MoveDirections.Left, true);
        router.SetPrimaryButton(GamepadButtons.A, true);
        for (int i = 0; i < 6; i++)
        {
            tracker.SetPoses(new Vec3(200, -64f, 300f + i * 10f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0.5f + i * 0.02f, p1Wall: true);
            router.Step(0.02);
        }
        router.SetPrimaryButton(GamepadButtons.A, false);
        router.SetPrimaryMove(MoveDirections.Left, false);

        for (int i = 0; i < 12; i++)
        {
            tracker.SetPoses(new Vec3(200, -20f, 380f), 0f, new Vec3(0, 0, 0), 90f, p1Air: 0f);
            router.Step(0.02);
        }

        // 阶段 2：P1 登顶后按 F2（P2 相机朝 +Y, Yaw=90°，与 P1 差 90°）
        Assert.True(router.ToggleFollowMode());

        // 2a. 未到起跳点绝不乱跳
        tracker.SetPoses(new Vec3(200, -20f, 380f), 0f, new Vec3(50, 0, 0), 90f, p1Air: 0f, p2Air: 0f);
        router.Step(0.02);
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.A));

        // 2b. P2 精准抵达窄缝起跳点 (200,0,0) → 进入物理状态驱动跳墙：每次贴墙减速 (p2NegAir>0 / p2VelZ<0) 自动蹬 A 并切换左右方向！
        int wallJumpAPresses = 0;
        bool prevA = false;
        bool sawWorldNegY = false; // 朝左壁 (-Y) -> 在 Yaw=90° 相机下即 LeftThumbY < 0
        bool sawWorldPosY = false; // 朝右壁 (+Y) -> 在 Yaw=90° 相机下即 LeftThumbY > 0

        for (int i = 0; i < 80; i++)
        {
            float simZ = Math.Min(360f, i * 5f);
            float simY = i < 2 ? 0f : (i < 20 ? -50f : (i < 42 ? 50f : -50f));
            // 模拟从入口起跳后贴墙下滑状态 (p2Wall=true, p2Air>0.1, p2VelZ=-50, p2NegAir=0.05)
            tracker.SetPoses(
                new Vec3(200, -20f, 380f), 0f,
                new Vec3(200, simY, simZ), 90f,
                p1Air: 0f,
                p2Air: i >= 2 ? 0.25f : 0f,
                p2VelZ: -50f,
                p2NegAir: i > 4 ? 0.05f : 0f,
                p2Wall: i >= 2);
            router.Step(0.02);

            bool curA = sink.P2.Buttons.HasFlag(GamepadButtons.A);
            if (curA && !prevA) wallJumpAPresses++;
            if (sink.P2.LeftThumbY < -10000) sawWorldNegY = true;
            if (sink.P2.LeftThumbY > 10000) sawWorldPosY = true;
            prevA = curA;
        }

        Assert.True(wallJumpAPresses >= 3, $"Expected >=3 state-triggered wall-jump A presses, got {wallJumpAPresses}");
        Assert.True(sawWorldNegY);
        Assert.True(sawWorldPosY);
    }

    [Fact]
    public void ClosedLoopFollow_LearnsGrappleRopeAction_AndTriggersWhenAirborne()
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
        for (int i = 0; i < 12; i++)
        {
            tracker.SetPoses(new Vec3(500, 0, 220), 0f, new Vec3(0, 0, 0), 0f, p1Air: 0f);
            router.Step(0.02);
        }

        // P2 抵达起跳点 (200,0,0) -> 升空时触发 RB 抓钩
        bool pressedGrappleRb = false;
        for (int i = 0; i < 15; i++)
        {
            tracker.SetPoses(new Vec3(500, 0, 220), 0f, new Vec3(200, 0, i * 5f), 0f, p1Air: 0f, p2Air: i > 0 ? 0.08f : 0f);
            router.Step(0.02);
            if (sink.P2.Buttons.HasFlag(GamepadButtons.RightShoulder))
                pressedGrappleRb = true;
        }
        Assert.True(pressedGrappleRb);
    }

    [Fact]
    public void ClosedLoopFollow_MultiStageMugClimb_StopsThrashingAfterRepeatedFails_AndF3SummonRespectsOptIn()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = SilentSettings();
        settings.FollowDistanceMeters = 1.20;
        settings.FollowAutoJump = true;
        settings.EnableSummonTeammate = false; // 默认关闭纯只读
        using var router = new DualPlayerRouter(sink, settings, tracker);

        Assert.True(router.ToggleFollowMode());

        // 模拟复杂曲面杯子/高木梁：P2 连续 3 次尝试起跳都滑回地面 Z=0，最终进入 IsFollowBlocked 停手保护
        bool becameBlocked = false;
        for (int i = 0; i < 900; i++)
        {
            tracker.SetPoses(new Vec3(90, 0, 260), 0f, new Vec3(0, 0, 0), 0f, p2Air: 0f);
            router.Step(0.01);
            if (router.GetTelemetrySnapshot().IsFollowBlocked)
            {
                becameBlocked = true;
                break;
            }
        }
        Assert.True(becameBlocked);
        Assert.Equal(0, sink.P2.LeftThumbY); // 停手后安静输出归零，不再原地抽搐

        // 默认关闭开关时按 F3：严禁执行任何内存写入！
        Assert.False(router.SummonFollowerToLeader(out _));
        Assert.Equal(0, tracker.SummonCalls);

        // 用户主动开启 EnableSummonTeammate 后按 F3：安全拉回并自动解除卡阻状态
        settings.EnableSummonTeammate = true;
        router.Settings = settings;
        Assert.True(router.SummonFollowerToLeader(out _));
        Assert.Equal(1, tracker.SummonCalls);
        Assert.False(router.GetTelemetrySnapshot().IsFollowBlocked);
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

    private static DualPlayerRouter CreateReadyDualKbmRouter(
        IVirtualGamepadSink sink,
        out AppSettings settings,
        double p1Sens = 1.0,
        double p2Sens = 1.0)
    {
        settings = new AppSettings
        {
            OperatingMode = OperatingMode.DualKbm,
            EnableSoundFeedback = false,
            StartInMenuFreeMode = false,
            DualP1MouseSensitivity = p1Sens,
            DualP2MouseSensitivity = p2Sens,
            AimSensitivityMultiplier = 0.5,
            AntiDeadzone = 0.15,
            ResponseExponent = 1.0,
            MouseSmoothing = 0.85
        };

        var router = new DualPlayerRouter(sink, settings);
        router.SetDualDeviceStatus(true, "四设备已就绪");
        router.SetCapturing(true);
        router.SetGameWindowFocused(true);
        return router;
    }

    private sealed class ThrowingGamepadSink : IVirtualGamepadSink
    {
        public bool IsConnected => true;
        public int ActiveGamepadCount { get; private set; } = 2;
        public string StatusText => "Throwing";
        public bool ShouldThrow { get; set; }
        public int ResetCalls { get; private set; }
        public int GetXInputUserIndex(PlayerSlot slot) => (int)slot;
        public void Connect() { }
        public void Disconnect() { }
        public void SetActiveGamepadCount(int count) => ActiveGamepadCount = Math.Clamp(count, 1, 2);
        public void SubmitState(PlayerSlot slot, GamepadState state)
        {
            if (ShouldThrow)
                throw new InvalidOperationException("Simulated ViGEm submit failure");
        }
        public void ResetAllToNeutral() => ResetCalls++;
        public void Dispose() { }
    }

    [Fact]
    public void DualKbm_SimultaneousSameKey_IndependentRelease_AndMultiKeySameButton()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _);

        // 双方同时按住 W
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.SetDualKey(PlayerSlot.Player2, ScanKey.W, true);
        router.Step(0.005);

        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(32767, sink.P2.LeftThumbY);

        // P1 单独松开 W，绝不影响 P2
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, false);
        router.Step(0.005);

        Assert.Equal(0, sink.P1.LeftThumbY);
        Assert.Equal(32767, sink.P2.LeftThumbY);

        // 同槽位多键映射到同一手柄按键（Q 与 LeftCtrl 均映射 B）：松开 Q 时 LeftCtrl 仍保持 B 按住
        router.SetDualKey(PlayerSlot.Player1, ScanKey.Q, true);
        router.SetDualKey(PlayerSlot.Player1, ScanKey.LeftCtrl, true);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.B));
        Assert.False(sink.P2.Buttons.HasFlag(GamepadButtons.B));

        router.SetDualKey(PlayerSlot.Player1, ScanKey.Q, false);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.B));

        router.SetDualKey(PlayerSlot.Player1, ScanKey.LeftCtrl, false);
        router.Step(0.005);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.B));
    }

    [Fact]
    public void DualKbm_OppositeMouseMovement_AndIndependentSensitivities()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _, p1Sens: 2.0, p2Sens: 0.6);

        // 两只鼠标同时向相反方向移动
        router.AddDualMouseDelta(PlayerSlot.Player1, +10, 0);
        router.AddDualMouseDelta(PlayerSlot.Player2, -10, 0);
        router.Step(0.005);

        Assert.True(sink.P1.RightThumbX > 5000);
        Assert.True(sink.P2.RightThumbX < -5000);
        Assert.True(Math.Abs(sink.P1.RightThumbX) > Math.Abs(sink.P2.RightThumbX));

        // 停止移动后各自独立衰减归零
        for (int i = 0; i < 15; i++)
            router.Step(0.005);

        Assert.Equal(0, sink.P1.RightThumbX);
        Assert.Equal(0, sink.P2.RightThumbX);
    }

    [Fact]
    public void DualKbm_AimSensitivityIsolation_P1AimingDoesNotSlowP2()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _, p1Sens: 1.0, p2Sens: 1.0);

        // P1 按住右键瞄准 (LT)，P2 按住左键主技能 (RT)，相同鼠标位移下仅 P1 降敏
        router.SetDualMouseButton(PlayerSlot.Player1, GamepadButtons.LeftTrigger, true);
        router.SetDualMouseButton(PlayerSlot.Player2, GamepadButtons.RightTrigger, true);
        router.AddDualMouseDelta(PlayerSlot.Player1, 10, 0);
        router.AddDualMouseDelta(PlayerSlot.Player2, 10, 0);
        router.Step(0.005);

        Assert.Equal(255, sink.P1.LeftTrigger);
        Assert.Equal(0, sink.P1.RightTrigger);
        Assert.Equal(0, sink.P2.LeftTrigger);
        Assert.Equal(255, sink.P2.RightTrigger);
        Assert.True(sink.P1.RightThumbX > 0);
        Assert.True(sink.P2.RightThumbX > sink.P1.RightThumbX);
    }

    [Fact]
    public void DualKbm_ShortTapWithinSingleStep_IsPreservedForOneTick_ThenReleased()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _);

        // 同帧内按下并松开 Space、W 与鼠标左键
        router.SetDualKey(PlayerSlot.Player1, ScanKey.Space, true);
        router.SetDualKey(PlayerSlot.Player1, ScanKey.Space, false);
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, false);
        router.SetDualMouseButton(PlayerSlot.Player1, GamepadButtons.RightTrigger, true);
        router.SetDualMouseButton(PlayerSlot.Player1, GamepadButtons.RightTrigger, false);

        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(GamepadState.Neutral, sink.P2);

        // 下一帧自动释放，不粘键
        router.Step(0.005);
        Assert.Equal(GamepadState.Neutral, sink.P1);
    }

    [Fact]
    public void DualKbm_DisablesSinglePlayerSwitchLockSyncFollowSummonAndSecondary()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = new AppSettings
        {
            OperatingMode = OperatingMode.DualKbm,
            EnableSoundFeedback = false,
            EnableSummonTeammate = true,
            EnableSecondaryMicroControl = true
        };
        using var router = new DualPlayerRouter(sink, settings, tracker);
        router.SetDualDeviceStatus(true, "就绪");
        router.SetCapturing(true);

        var initialMode = router.Mode;
        router.SwitchPlayer();
        router.SelectPlayer(PlayerSlot.Player2);
        router.LockCurrentAndSwitch();
        router.ToggleSyncMode();
        Assert.False(router.ToggleFollowMode());
        Assert.False(router.SummonFollowerToLeader(out _));
        Assert.Equal(0, tracker.SummonCalls);
        Assert.Equal(initialMode, router.Mode);

        // 单人主/副输入入口在双人模式下不生效
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.SetSecondaryMove(MoveDirections.Right, true);
        router.Step(0.005);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.Equal(GamepadState.Neutral, sink.P2);
    }

    [Fact]
    public void DualKbm_FocusLossResetsImmediately_AndWaitsForKeyReleaseBeforeResuming()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _);

        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.AddDualMouseDelta(PlayerSlot.Player1, 20, 0);
        router.SetDualKey(PlayerSlot.Player2, ScanKey.Space, true);
        router.SetDualMouseButton(PlayerSlot.Player2, GamepadButtons.LeftTrigger, true);
        router.Step(0.005);

        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.True(sink.P1.RightThumbX > 0);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));
        Assert.Equal(255, sink.P2.LeftTrigger);

        // 失焦瞬间立即双柄归零（无需等待下一帧 Step）
        router.SetGameWindowFocused(false);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.Equal(GamepadState.Neutral, sink.P2);
        Assert.True(router.GetTelemetrySnapshot().DualKbmWaitingRelease);

        // 失焦期间 P2 松开了 Space；P1 仍死死按住 W
        router.NotifyDualKeyReleasedWhileInactive(PlayerSlot.Player2, ScanKey.Space);
        router.NotifyDualMouseButtonReleasedWhileInactive(PlayerSlot.Player2, GamepadButtons.LeftTrigger);
        router.Step(0.005);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.Equal(GamepadState.Neutral, sink.P2);

        // 恢复焦点：P1 持续按住 W（重复 Down）仍被拦截，P2 已松开后重新按下立即生效
        router.SetGameWindowFocused(true);
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.SetDualKey(PlayerSlot.Player2, ScanKey.Space, true);
        router.Step(0.005);
        Assert.Equal(0, sink.P1.LeftThumbY);
        Assert.True(sink.P2.Buttons.HasFlag(GamepadButtons.A));

        // P1 真正松开 W 后再次按下，恢复正常控制
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, false);
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);
    }

    [Fact]
    public void DualKbm_DeviceDisconnect_ResetsImmediately_AndBlocksRecaptureUntilReady()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _);

        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.SetDualKey(PlayerSlot.Player2, ScanKey.D, true);
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(32767, sink.P2.LeftThumbX);

        router.OnDualDeviceDisconnected("P2 键盘已断开");
        Assert.False(router.IsCapturing);
        Assert.False(router.DualKbmDevicesReady);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.Equal(GamepadState.Neutral, sink.P2);

        // 设备未就绪时禁止重新开启接管
        Assert.False(router.ToggleCapturing());
        Assert.False(router.IsCapturing);

        // 恢复设备就绪后可重新开启
        router.SetDualDeviceStatus(true, "四设备已就绪");
        Assert.True(router.ToggleCapturing());
    }

    [Fact]
    public void DualKbm_ModeSwitch_ClearsAndResets_AndLegacyConfigDefaultsToSinglePlayer()
    {
        var sink = new FakeGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _);

        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.SetDualKey(PlayerSlot.Player2, ScanKey.A, true);
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(-32767, sink.P2.LeftThumbX);

        // 切回单人模式：立刻归零并暂停接管，单人功能恢复正常
        router.SetOperatingMode(OperatingMode.SinglePlayerSwitch);
        Assert.Equal(OperatingMode.SinglePlayerSwitch, router.OperatingMode);
        Assert.False(router.IsCapturing);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.Equal(GamepadState.Neutral, sink.P2);

        router.SetCapturing(true);
        router.SetPrimaryMove(MoveDirections.Up, true);
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.Equal(0, sink.P2.LeftThumbX);

        // 旧版配置文件（不含 OperatingMode 与双人绑定字段）加载后保持单人默认行为
        string tempPath = Path.Combine(Path.GetTempPath(), $"itt_legacy_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, """{"MouseSensitivity":1.42,"StartInMenuFreeMode":true,"InvertY":true}""");
            var loaded = AppSettings.Load(tempPath);
            Assert.Equal(OperatingMode.SinglePlayerSwitch, loaded.OperatingMode);
            Assert.Equal(1.42, loaded.MouseSensitivity, 2);
            Assert.True(loaded.InvertY);
            Assert.NotNull(loaded.DualP1Keyboard);
            Assert.True(loaded.DualP1Keyboard.IsEmpty);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void DualKbm_SinkOutputFailure_PausesAndResetsSafely()
    {
        var sink = new ThrowingGamepadSink();
        using var router = CreateReadyDualKbmRouter(sink, out _);

        string? notice = null;
        router.StatusNotification += msg => notice = msg;

        sink.ShouldThrow = true;
        router.SetDualKey(PlayerSlot.Player1, ScanKey.W, true);
        router.Step(0.005);

        Assert.False(router.IsCapturing);
        Assert.True(sink.ResetCalls >= 1);
        Assert.Contains("输出异常", notice ?? string.Empty);
    }

    [Fact]
    public void DualDeviceBinder_PairingDuplicateMergedReceiverSwapAndNoAutoRebindOnDisconnect()
    {
        var k1 = new RawDeviceInfo((IntPtr)101, RawDeviceKind.Keyboard, "rawkbd:046D:C332@SN001.00", "Logitech K1", "046D:C332", true, "pathK1");
        var m1 = new RawDeviceInfo((IntPtr)201, RawDeviceKind.Mouse, "rawmouse:046D:C08B@SNM01.00", "Logitech M1", "046D:C08B", true, "pathM1");
        var k2 = new RawDeviceInfo((IntPtr)102, RawDeviceKind.Keyboard, "rawkbd:046D:C332@SN002.00", "Logitech K2", "046D:C332", true, "pathK2");
        var m2 = new RawDeviceInfo((IntPtr)202, RawDeviceKind.Mouse, "rawmouse:046D:C08B@SNM02.00", "Logitech M2", "046D:C08B", true, "pathM2");
        var k3 = new RawDeviceInfo((IntPtr)103, RawDeviceKind.Keyboard, "rawkbd:046D:C332@SN003.00", "Logitech K3", "046D:C332", true, "pathK3");

        var binder = new DualDeviceBinder();
        binder.UpdateConnectedDevices([k1, m1, k2, m2]);
        binder.StartFullPairing();

        // 非 W 键被拒绝并提示按 W
        var wrongKey = binder.HandlePairingKeyDown(k1, ScanKey.Space);
        Assert.False(wrongKey.Accepted);
        Assert.Equal(DualPairingStep.WaitingP1Keyboard, wrongKey.NextStep);

        // P1 键盘(W) -> P1 鼠标(左击)
        Assert.True(binder.HandlePairingKeyDown(k1, ScanKey.W).Accepted);
        Assert.Equal(DualPairingStep.WaitingP1Mouse, binder.PairingStep);
        Assert.True(binder.HandlePairingMouseLeftDown(m1).Accepted);
        Assert.Equal(DualPairingStep.WaitingP2Keyboard, binder.PairingStep);

        // P2 误用 P1 同款/合并接收器键盘：明确拒绝并标明已归属 P1 键盘及缺少独立键盘
        var dupKbd = binder.HandlePairingKeyDown(k1, ScanKey.W);
        Assert.False(dupKbd.Accepted);
        Assert.Contains("P1 键盘", dupKbd.Message);
        Assert.Contains("缺少独立键盘", dupKbd.Message);
        Assert.Equal(DualPairingStep.WaitingP2Keyboard, binder.PairingStep);

        // P2 正确绑定独立键盘
        Assert.True(binder.HandlePairingKeyDown(k2, ScanKey.W).Accepted);
        Assert.Equal(DualPairingStep.WaitingP2Mouse, binder.PairingStep);

        // P2 误用 P1 同款/合并接收器鼠标：明确拒绝并标明已归属 P1 鼠标及缺少独立鼠标
        var dupMse = binder.HandlePairingMouseLeftDown(m1);
        Assert.False(dupMse.Accepted);
        Assert.Contains("P1 鼠标", dupMse.Message);
        Assert.Contains("缺少独立鼠标", dupMse.Message);

        // P2 正确绑定独立鼠标 -> 全部就绪
        var done = binder.HandlePairingMouseLeftDown(m2);
        Assert.True(done.Accepted);
        Assert.True(done.Completed);
        Assert.True(binder.GetSnapshot().AllReady);

        // 验证路由归属与整组互换
        Assert.True(binder.TryResolveKeyboardSlot(k1.Handle, k1.DeviceId, out var slotK1));
        Assert.Equal(PlayerSlot.Player1, slotK1);
        binder.SwapPlayers();
        Assert.True(binder.TryResolveKeyboardSlot(k1.Handle, k1.DeviceId, out var swappedK1));
        Assert.Equal(PlayerSlot.Player2, swappedK1);
        Assert.True(binder.TryResolveMouseSlot(m2.Handle, m2.DeviceId, out var swappedM2));
        Assert.Equal(PlayerSlot.Player1, swappedM2);

        // 断开当前 P1 键盘 (k2) 并插入陌生键盘 k3：报告断开且绝不自动换绑到 k3
        var disconnected = binder.UpdateConnectedDevices([k1, m1, m2, k3]);
        Assert.Contains(DualBindingSlot.P1Keyboard, disconnected);
        Assert.False(binder.GetSnapshot().AllReady);
        Assert.Equal(DeviceSlotHealth.Disconnected, binder.GetSnapshot().P1Keyboard.Health);
        Assert.False(binder.TryResolveKeyboardSlot(k3.Handle, k3.DeviceId, out _));
    }

    [Fact]
    public void DualDeviceBinder_SwapKeyboardsAndSwapMice_IndependentlyAndPersist()
    {
        var k1 = new RawDeviceInfo((IntPtr)101, RawDeviceKind.Keyboard, "rawkbd:046D:C332@SN001.00", "K1", "046D:C332", true, "pathK1");
        var m1 = new RawDeviceInfo((IntPtr)201, RawDeviceKind.Mouse, "rawmouse:046D:C08B@SNM01.00", "M1", "046D:C08B", true, "pathM1");
        var k2 = new RawDeviceInfo((IntPtr)102, RawDeviceKind.Keyboard, "rawkbd:046D:C332@SN002.00", "K2", "046D:C332", true, "pathK2");
        var m2 = new RawDeviceInfo((IntPtr)202, RawDeviceKind.Mouse, "rawmouse:046D:C08B@SNM02.00", "M2", "046D:C08B", true, "pathM2");

        var binder = new DualDeviceBinder();
        binder.UpdateConnectedDevices([k1, m1, k2, m2]);
        binder.StartFullPairing();
        Assert.True(binder.HandlePairingKeyDown(k1, ScanKey.W).Accepted);
        Assert.True(binder.HandlePairingMouseLeftDown(m1).Accepted);
        Assert.True(binder.HandlePairingKeyDown(k2, ScanKey.W).Accepted);
        Assert.True(binder.HandlePairingMouseLeftDown(m2).Accepted);

        // 1. 仅互换键盘：P1/P2 键盘交换，鼠标保持不变
        binder.SwapKeyboards();
        Assert.True(binder.GetSnapshot().AllReady);
        Assert.True(binder.TryResolveKeyboardSlot(k2.Handle, k2.DeviceId, out var k2SlotAfterKbdSwap));
        Assert.True(binder.TryResolveKeyboardSlot(k1.Handle, k1.DeviceId, out var k1SlotAfterKbdSwap));
        Assert.True(binder.TryResolveMouseSlot(m1.Handle, m1.DeviceId, out var m1SlotAfterKbdSwap));
        Assert.True(binder.TryResolveMouseSlot(m2.Handle, m2.DeviceId, out var m2SlotAfterKbdSwap));
        Assert.Equal(PlayerSlot.Player1, k2SlotAfterKbdSwap);
        Assert.Equal(PlayerSlot.Player2, k1SlotAfterKbdSwap);
        Assert.Equal(PlayerSlot.Player1, m1SlotAfterKbdSwap);
        Assert.Equal(PlayerSlot.Player2, m2SlotAfterKbdSwap);

        // 2. 仅互换鼠标：P1/P2 鼠标交换，键盘保持不变
        binder.SwapMice();
        Assert.True(binder.GetSnapshot().AllReady);
        Assert.True(binder.TryResolveKeyboardSlot(k2.Handle, k2.DeviceId, out var k2SlotAfterMouseSwap));
        Assert.True(binder.TryResolveMouseSlot(m2.Handle, m2.DeviceId, out var m2SlotAfterMouseSwap));
        Assert.True(binder.TryResolveMouseSlot(m1.Handle, m1.DeviceId, out var m1SlotAfterMouseSwap));
        Assert.Equal(PlayerSlot.Player1, k2SlotAfterMouseSwap);
        Assert.Equal(PlayerSlot.Player1, m2SlotAfterMouseSwap);
        Assert.Equal(PlayerSlot.Player2, m1SlotAfterMouseSwap);

        // 3. 写入配置后重新加载应精确保持当前交叉组合 (P1=k2+m2, P2=k1+m1)
        var settings = new AppSettings();
        binder.WriteToSettings(settings);
        Assert.Equal(k2.DeviceId, settings.DualP1Keyboard.DeviceId);
        Assert.Equal(m2.DeviceId, settings.DualP1Mouse.DeviceId);
        Assert.Equal(k1.DeviceId, settings.DualP2Keyboard.DeviceId);
        Assert.Equal(m1.DeviceId, settings.DualP2Mouse.DeviceId);
    }

    [Fact]
    public void RawDeviceIdentity_DistinguishesSerialPortBluetoothAndInterfaces_AndFlagsPortChangeAmbiguity()
    {
        // 1. 同型号有序列号：跨端口稳定且区分接口 MI/COL
        string idSerialA = RawDeviceIdentity.BuildStableId(
            RawDeviceKind.Keyboard,
            @"\\?\HID#VID_046D&PID_C52B&MI_00&Col01#7&1111&0&0000#{884b96c3}",
            (IntPtr)1,
            out var infoSerialA,
            _ => @"USB\VID_046D&PID_C52B\ABC12345");
        string idSerialB = RawDeviceIdentity.BuildStableId(
            RawDeviceKind.Keyboard,
            @"\\?\HID#VID_046D&PID_C52B&MI_01&Col02#7&2222&0&0000#{884b96c3}",
            (IntPtr)2,
            out var infoSerialB,
            _ => @"USB\VID_046D&PID_C52B\ABC12345");

        Assert.True(infoSerialA.FromSerial);
        Assert.True(infoSerialB.FromSerial);
        Assert.NotEqual(idSerialA, idSerialB);
        Assert.EndsWith(".00.01", idSerialA);
        Assert.EndsWith(".01.02", idSerialB);

        // 2. 蓝牙 GATT HID 设备提取 MAC 与 VID:PID
        string btId = RawDeviceIdentity.BuildStableId(
            RawDeviceKind.Mouse,
            @"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&0217ef_PID&614c_REV&0100_d86df7c22914&Col01#9&18fc05d2&0&0000#{378de44c}",
            (IntPtr)3,
            out var btInfo,
            _ => null);
        Assert.True(btInfo.FromSerial);
        Assert.Equal("17EF:614C", btInfo.VidPid);
        Assert.Contains("BTD86DF7C22914.01", btId);

        // 3. 无序列号设备换 USB 口：不按 VID/PID 自动恢复，标记换口歧义要求重绑
        string portA = RawDeviceIdentity.BuildStableId(
            RawDeviceKind.Mouse,
            @"\\?\HID#VID_1241&PID_1111&MI_00#7&1111&0&0000#{378de44c}",
            (IntPtr)10,
            out var infoPortA,
            _ => @"USB\VID_1241&PID_1111\6&AAAA&0&1");
        string portB = RawDeviceIdentity.BuildStableId(
            RawDeviceKind.Mouse,
            @"\\?\HID#VID_1241&PID_1111&MI_00#7&2222&0&0000#{378de44c}",
            (IntPtr)11,
            out var infoPortB,
            _ => @"USB\VID_1241&PID_1111\6&BBBB&0&2");

        Assert.False(infoPortA.FromSerial);
        Assert.False(infoPortB.FromSerial);
        Assert.NotEqual(portA, portB);

        var settings = new AppSettings
        {
            DualP1Mouse = new DeviceBindingRecord
            {
                DeviceId = portA,
                DisplayName = "Mouse 1241:1111",
                VidPid = infoPortA.VidPid,
                FromSerial = false
            }
        };
        var binder = new DualDeviceBinder();
        binder.LoadFromSettings(settings);
        binder.UpdateConnectedDevices(
        [
            new RawDeviceInfo((IntPtr)11, RawDeviceKind.Mouse, portB, "Mouse 1241:1111", infoPortB.VidPid, false, "pathB")
        ]);

        var snap = binder.GetSnapshot();
        Assert.Equal(DeviceSlotHealth.AmbiguousPortChange, snap.P1Mouse.Health);
        Assert.False(binder.TryResolveMouseSlot((IntPtr)11, portB, out _));
    }

    [Fact]
    public void RemoteCoop_SingleGamepadToggle_IndependentSensitivity_ShortTap_AndRestoreOnModeSwitch()
    {
        var sink = new FakeGamepadSink();
        var settings = new AppSettings
        {
            OperatingMode = OperatingMode.RemoteCoop,
            RemoteCoopSingleGamepad = true,
            RemoteLocalMouseSensitivity = 1.6,
            AimSensitivityMultiplier = 0.5,
            AntiDeadzone = 0.15,
            ResponseExponent = 1.0,
            MouseSmoothing = 0.85,
            EnableSoundFeedback = false
        };
        using var router = new DualPlayerRouter(sink, settings);

        // 启动进入远程同乐默认单手柄在线，无需四设备配对即可直接 F12 开启接管
        Assert.Equal(1, sink.ActiveGamepadCount);
        Assert.False(router.IsCapturing);
        Assert.True(router.ToggleCapturing());
        router.SetGameWindowFocused(true);

        // 本地按键、短按、鼠标位移与瞄准降敏只驱动 P1，P2 保持回中
        router.SetRemoteLocalKey(ScanKey.W, true);
        router.SetRemoteLocalKey(ScanKey.E, true);
        router.SetRemoteLocalKey(ScanKey.E, false); // 同帧短按
        router.SetRemoteLocalMouseButton(GamepadButtons.RightTrigger, true);
        router.AddRemoteLocalMouseDelta(12, 0);
        router.Step(0.005);

        Assert.Equal(32767, sink.P1.LeftThumbY);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.Y));
        Assert.Equal(255, sink.P1.RightTrigger);
        Assert.True(sink.P1.RightThumbX > 5000);
        Assert.Equal(GamepadState.Neutral, sink.P2);

        // 下一帧短按 E 自动释放，W 持续按住
        router.Step(0.005);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.Y));
        Assert.Equal(32767, sink.P1.LeftThumbY);

        // 关闭「仅启用 1 只虚拟手柄」时立即恢复为 2 只手柄
        settings.RemoteCoopSingleGamepad = false;
        router.Settings = settings;
        Assert.Equal(2, sink.ActiveGamepadCount);

        // 切回单人模式：归零、暂停接管、恢复 2 只手柄且单人控制恢复正常
        router.SetOperatingMode(OperatingMode.SinglePlayerSwitch);
        Assert.Equal(2, sink.ActiveGamepadCount);
        Assert.False(router.IsCapturing);
        Assert.Equal(GamepadState.Neutral, sink.P1);
    }

    [Fact]
    public void RemoteCoop_DisablesSinglePlayerFeatures_AndFocusLossWaitsForKeyRelease()
    {
        var tracker = new FakeWorldTracker();
        var sink = new FakeGamepadSink();
        var settings = new AppSettings
        {
            OperatingMode = OperatingMode.RemoteCoop,
            EnableSoundFeedback = false,
            EnableSummonTeammate = true,
            EnableSecondaryMicroControl = true
        };
        using var router = new DualPlayerRouter(sink, settings, tracker);
        Assert.True(router.ToggleCapturing());
        router.SetGameWindowFocused(true);

        var initialMode = router.Mode;
        router.SwitchPlayer();
        router.SelectPlayer(PlayerSlot.Player2);
        router.LockCurrentAndSwitch();
        router.ToggleSyncMode();
        Assert.False(router.ToggleFollowMode());
        Assert.False(router.SummonFollowerToLeader(out _));
        Assert.Equal(0, tracker.SummonCalls);
        Assert.Equal(initialMode, router.Mode);

        router.SetPrimaryMove(MoveDirections.Up, true);
        router.SetSecondaryMove(MoveDirections.Right, true);
        router.Step(0.005);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.Equal(GamepadState.Neutral, sink.P2);

        // 失焦立即归零并等待按住的 W 松开后再恢复
        router.SetRemoteLocalKey(ScanKey.W, true);
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);

        router.SetGameWindowFocused(false);
        Assert.Equal(GamepadState.Neutral, sink.P1);
        Assert.True(router.GetTelemetrySnapshot().DualKbmWaitingRelease);

        router.SetGameWindowFocused(true);
        router.SetRemoteLocalKey(ScanKey.W, true); // 未松开的重发 Down 应被拦截
        router.Step(0.005);
        Assert.Equal(0, sink.P1.LeftThumbY);

        router.SetRemoteLocalKey(ScanKey.W, false);
        router.SetRemoteLocalKey(ScanKey.W, true);
        router.Step(0.005);
        Assert.Equal(32767, sink.P1.LeftThumbY);
    }

    [Fact]
    public void KeyBindings_CustomRebind_AutoSwap_ReservedKeyRejection_AndResetToDefaults()
    {
        var kb = KeyBindingsConfig.CreateDefault();
        Assert.Equal(0, kb.CountCustomized());

        // 1. 拒绝系统保留热键（F12 / F10 / Esc / 左 Alt）
        Assert.False(kb.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(ScanKey.F12), out _, out _));
        Assert.False(kb.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(ScanKey.F10), out _, out _));
        Assert.False(kb.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(ScanKey.Esc), out _, out _));
        Assert.False(kb.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(ScanKey.LeftAlt), out _, out _));

        // 2. 拒绝把鼠标按键绑定到仅支持键盘的移动/热键动作
        Assert.False(kb.TryApplyBinding(BindableAction.MoveUp, InputBind.FromMouse(MouseButtonId.Right), out _, out _));
        Assert.False(kb.TryApplyBinding(BindableAction.SwitchPlayer, InputBind.FromMouse(MouseButtonId.XButton1), out _, out _));

        // 3. 冲突自动互换：把 互动 Y (E) 改为 F，自动与 抓钩 RB (F) 互换
        Assert.True(kb.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(ScanKey.F), out _, out var swapped));
        Assert.Equal(BindableAction.RightShoulder, swapped);
        Assert.True(kb.ButtonY.MatchesKey(ScanKey.F));
        Assert.True(kb.RightShoulder.MatchesKey(ScanKey.E));
        Assert.Equal(2, kb.CountCustomized());

        // 4. 拒绝无法互换的跨类型冲突（RT 原为鼠标左键，试图抢占仅支持键盘的 W 向上移动）
        Assert.False(kb.TryApplyBinding(BindableAction.RightTrigger, InputBind.FromKey(ScanKey.W), out _, out _));
        Assert.True(kb.RightTrigger.MatchesMouse(MouseButtonId.Left));
        Assert.True(kb.MoveUp.MatchesKey(ScanKey.W));

        // 5. 允许将动作改绑为鼠标侧键
        Assert.True(kb.TryApplyBinding(BindableAction.LeftShoulder, InputBind.FromMouse(MouseButtonId.XButton1), out _, out _));
        Assert.True(kb.TryMapPrimaryMouse(MouseButtonId.XButton1, out var mappedMouseBtn));
        Assert.Equal(GamepadButtons.LeftShoulder, mappedMouseBtn);

        // 6. 一键恢复默认键位映射
        kb.ResetToDefaults();
        Assert.Equal(0, kb.CountCustomized());
        Assert.True(kb.ButtonY.MatchesKey(ScanKey.E));
        Assert.True(kb.RightShoulder.MatchesKey(ScanKey.F));
        Assert.True(kb.LeftShoulder.MatchesKey(ScanKey.G));
        Assert.True(kb.RightTrigger.MatchesMouse(MouseButtonId.Left));
    }

    [Fact]
    public void KeyBindings_Persistence_SaveLoad_AndLegacyFallback()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"ito-keybind-{Guid.NewGuid():N}.json");
        try
        {
            var saved = new AppSettings();
            var hKey = new ScanKey(0x23, false); // H
            Assert.True(saved.KeyBindings.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(hKey), out _, out _));
            Assert.True(saved.KeyBindings.TryApplyBinding(BindableAction.RightTrigger, InputBind.FromMouse(MouseButtonId.Right), out _, out _));
            saved.Save(tmp);

            var loaded = AppSettings.Load(tmp);
            Assert.True(loaded.KeyBindings.ButtonY.MatchesKey(hKey));
            Assert.True(loaded.KeyBindings.RightTrigger.MatchesMouse(MouseButtonId.Right));
            Assert.True(loaded.KeyBindings.LeftTrigger.MatchesMouse(MouseButtonId.Left));
            Assert.Equal(3, loaded.KeyBindings.CountCustomized());

            // 旧版配置不含 KeyBindings 字段时自动补全默认键位
            File.WriteAllText(tmp, "{\"MouseSensitivity\":1.25}");
            var legacy = AppSettings.Load(tmp);
            Assert.Equal(0, legacy.KeyBindings.CountCustomized());
            Assert.True(legacy.KeyBindings.MoveUp.MatchesKey(ScanKey.W));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void KeyBindings_CustomBindingsApplyToDualKbmAndRemoteCoopRouting()
    {
        var sink = new FakeGamepadSink();
        var settings = new AppSettings
        {
            OperatingMode = OperatingMode.RemoteCoop,
            EnableSoundFeedback = false
        };
        var hKey = new ScanKey(0x23, false); // H
        Assert.True(settings.KeyBindings.TryApplyBinding(BindableAction.ButtonY, InputBind.FromKey(hKey), out _, out _));

        using var router = new DualPlayerRouter(sink, settings);
        router.SetCapturing(true);
        router.SetGameWindowFocused(true);

        // 自定义的 H 触发 Y，原 E 不再触发
        router.SetRemoteLocalKey(ScanKey.E, true);
        router.Step(0.005);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.Y));

        router.SetRemoteLocalKey(hKey, true);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.Y));

        // 恢复默认并刷新 Settings 后，E 恢复生效、H 失效
        settings.KeyBindings.ResetToDefaults();
        router.Settings = settings;
        router.ForceResetAll("恢复默认");

        router.SetRemoteLocalKey(hKey, true);
        router.Step(0.005);
        Assert.False(sink.P1.Buttons.HasFlag(GamepadButtons.Y));

        router.SetRemoteLocalKey(ScanKey.E, true);
        router.Step(0.005);
        Assert.True(sink.P1.Buttons.HasFlag(GamepadButtons.Y));
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void LiveViGEmBus_SmokeTest_ConnectsTwoVirtualXbox360Pads()
    {
        using var manager = new ViGEmGamepadManager();
        manager.Connect();
        Assert.True(manager.IsConnected);
        Assert.Equal(2, manager.ActiveGamepadCount);

        manager.SubmitState(PlayerSlot.Player1, new GamepadState(16000, 0, 0, 0, 0, 255, GamepadButtons.A));
        manager.SubmitState(PlayerSlot.Player2, new GamepadState(-16000, 0, 0, 0, 255, 0, GamepadButtons.Y));
        Thread.Sleep(30);

        // 动态切换为单手柄（远程同乐）再恢复双柄
        manager.SetActiveGamepadCount(1);
        Assert.Equal(1, manager.ActiveGamepadCount);
        manager.SetActiveGamepadCount(2);
        Assert.Equal(2, manager.ActiveGamepadCount);

        manager.ResetAllToNeutral();
        manager.Disconnect();
        Assert.False(manager.IsConnected);
    }
}
