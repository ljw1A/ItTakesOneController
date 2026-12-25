namespace ItTakesOneController.Core;

/// <summary>
/// 200Hz 状态/事件触发型 3D 闭环跟随控制器（零固定时间轴盲播）：
/// 1. 后台将领跑者路线自动提炼为离散的「平地路点」与「起跳点 → 落脚点」物理步骤（记录跳/二段跳/冲刺/抓钩/蹲滑/跳墙落点）
/// 2. 起跳前精准对齐（32cm 收敛半径），绝不提前乱跳
/// 3. 起跳后完全依据真实物理状态抓时机：
///    - 实时读引擎 NegativeVerticalAirTime / Vz，在真正到达跳高顶点时触发二段跳
///    - 实时读引擎 ActiveWallJumpVolumes + Vz，在真正贴上墙面时触发蹬墙并切向对侧墙目标
///    - 严格落脚确认：必须真踩到中间落脚点（如杯子顶）才进入下一跳，滑落绝不在地面瞎播后续按键
/// 4. 同一难点连续失败后自动停手并提示「按 F3 一键拉队友 / Tab 切人」，不再原地鬼畜循环
/// </summary>
public sealed class ClosedLoopFollowController
{
    public readonly record struct FollowOutput(
        short LeftThumbX,
        short LeftThumbY,
        short RightThumbX,
        short RightThumbY,
        GamepadButtons Buttons,
        bool IsMoving,
        double DistanceMeters,
        bool IsBlocked = false)
    {
        public static FollowOutput Neutral => new(0, 0, 0, 0, GamepadButtons.None, false, 0, false);
    }

    private enum StepKind
    {
        Walk,
        ParkourLeap
    }

    private sealed class PathStep
    {
        public StepKind Kind;
        public Vec3 TakeoffPos;
        public Vec3 LandingPos;
        public float TakeoffDirX;
        public float TakeoffDirY;
        public float PeakZ;
        public bool UsedJump;
        public bool UsedDoubleJump;
        public bool UsedDash;
        public bool UsedGrapple;
        public bool UsedCrouch;
        public bool UsedWallJump;
        public bool IsCompletedByLeader;
        public List<Vec3>? WallBounceTargets;
    }

    private enum LeapPhase
    {
        Idle,
        Backstep,
        FirstJump,
        ReleaseForDouble,
        SecondJump,
        AirDash,
        WallJumpClimb,
        WaitLanding,
        Cooldown
    }

    private const float MaxValidFollowDistanceCm = 5500f;
    private const float LeaderTeleportResetCm = 480f;
    private const float WalkStepSpacingCm = 55f;
    private const int MaxPathSteps = 120;

    // 精准起跳对齐半径（比杯子/窄箱面更紧，告别 62cm 宽容偏跳）
    private const float TakeoffAlignRadiusXYCm = 34f;
    private const float TakeoffAlignRadiusZCm = 65f;
    private const float LandingConfirmRadiusXYCm = 110f;
    private const float LandingConfirmRadiusZCm = 55f;

    private const float HighClimbZThresholdCm = 55f;
    private const float HighClimbMaxXYCm = 460f;
    private const double BackstepDurationSec = 0.24;
    private const double MinFirstJumpHoldSec = 0.14;
    private const double MaxFirstJumpHoldSec = 0.28;
    private const double ReleaseGapSec = 0.055;
    private const double MinSecondJumpHoldSec = 0.12;
    private const double MaxSecondJumpHoldSec = 0.28;
    private const double AirDashPulseSec = 0.09;
    private const double MinCooldownSec = 0.28;
    private const double MaxCooldownSec = 0.70;
    private const double WaitLandingTimeoutSec = 1.35;
    private const int MaxConsecutiveStepFails = 3; // 尝试 1 -> 重试 2 -> 后撤助跑尝试 3 -> 提示按 F3

    // 领跑者离散物理步骤列表
    private readonly List<PathStep> _steps = new(MaxPathSteps + 4);
    private PathStep? _recordingLeap;
    private double _leaderGroundedCalmSec;
    private PlayerSlot? _recordedLeaderSlot;
    private bool _hasLastLeaderPos;
    private Vec3 _lastLeaderPos;
    private GamepadButtons _lastLeaderBtns;
    private bool _lastLeaderAirborne;

    // 跟随执行游标与状态机
    private int _stepCursor;
    private LeapPhase _leapPhase = LeapPhase.Idle;
    private double _leapElapsedSec;
    private bool _leapAllowDouble;
    private bool _leapWantDash;
    private bool _leapWantGrapple;
    private float _leapStartZ;
    private int _wallTargetIdx;
    private double _wallKickPulseSec;
    private double _wallKickCooldownSec;
    private double _grapplePulseSec;
    private bool _grappleFiredInLeap;
    private PathStep? _activeLeapStep;

    // 卡阻保护（连续失败后停手提示按 F3）
    private int _stepFailCount;
    private bool _isBlocked;
    private Vec3 _blockedLeaderPos;

    // 通用跟随状态
    private bool _isMoving;
    private double _lastDirX = 1.0;
    private double _lastDirY;
    private bool _sprintLatched;
    private double _sprintCooldownSec;
    private double _sprintPulseSec;

    // 平地卡墙监测
    private bool _hasStuckAnchor;
    private Vec3 _stuckAnchorPos;
    private double _stuckWatchSec;
    private int _flatStuckCount;
    private double _weaveRemainingSec;
    private int _weaveSign = 1;

    public bool IsBlocked => _isBlocked;

    /// <summary>完全清空历史与状态（切人、同步、退出接管或 F3 召唤后调用）</summary>
    public void Reset()
    {
        _steps.Clear();
        _recordingLeap = null;
        _leaderGroundedCalmSec = 0;
        _recordedLeaderSlot = null;
        _hasLastLeaderPos = false;
        _lastLeaderBtns = GamepadButtons.None;
        _lastLeaderAirborne = false;
        ResetExecutionOnly();
    }

    /// <summary>开关 F2 跟随时保留刚录制好的领跑物理步骤，仅重置执行游标与卡阻状态</summary>
    public void OnFollowToggled(bool enabled, WorldTrackingSnapshot? snapshot = null, PlayerSlot? followerSlot = null)
    {
        ResetExecutionOnly();
        if (enabled && snapshot is { IsValid: true, IsPaused: false } && followerSlot.HasValue && _steps.Count > 0)
        {
            _stepCursor = FindBestStartStepForFollower(snapshot.GetPose(followerSlot.Value).Position);
        }
    }

    private void ResetExecutionOnly()
    {
        _stepCursor = 0;
        _leapPhase = LeapPhase.Idle;
        _leapElapsedSec = 0;
        _leapAllowDouble = false;
        _leapWantDash = false;
        _leapWantGrapple = false;
        _leapStartZ = 0;
        _wallTargetIdx = 0;
        _wallKickPulseSec = 0;
        _wallKickCooldownSec = 0;
        _grapplePulseSec = 0;
        _grappleFiredInLeap = false;
        _activeLeapStep = null;
        _stepFailCount = 0;
        _isBlocked = false;
        _isMoving = false;
        _sprintLatched = false;
        _sprintCooldownSec = 0;
        _sprintPulseSec = 0;
        _hasStuckAnchor = false;
        _stuckWatchSec = 0;
        _flatStuckCount = 0;
        _weaveRemainingSec = 0;
    }

    /// <summary>
    /// 后台持续把领跑者的真实移动提炼成离散「平地路点 / 起跳点→落脚点」物理步骤。
    /// </summary>
    public void RecordLeaderDemo(
        double dtSeconds,
        WorldTrackingSnapshot snapshot,
        PlayerSlot leaderSlot,
        double leaderStickX,
        double leaderStickY,
        GamepadButtons leaderButtons)
    {
        if (dtSeconds <= 0) dtSeconds = 0.005;
        dtSeconds = Math.Min(dtSeconds, 0.1);

        if (!snapshot.IsValid || snapshot.IsPaused)
            return;

        var leader = snapshot.GetPose(leaderSlot);
        if (leader.IsInCutscene)
            return;

        if (_recordedLeaderSlot != leaderSlot)
        {
            _steps.Clear();
            _recordingLeap = null;
            _stepCursor = 0;
            _hasLastLeaderPos = false;
            _recordedLeaderSlot = leaderSlot;
        }

        if (_hasLastLeaderPos && leader.Position.Distance3DTo(_lastLeaderPos) > LeaderTeleportResetCm)
        {
            _steps.Clear();
            _recordingLeap = null;
            _stepCursor = 0;
            _isBlocked = false;
        }

        // 若此前因卡地形停手，领跑者明显挪动（>150cm）后自动解除停手，尝试新路线
        if (_isBlocked && leader.Position.Distance3DTo(_blockedLeaderPos) > 150f)
        {
            _isBlocked = false;
            _stepFailCount = 0;
        }

        // 换算领跑者的世界推杆方向
        double yawRad = leader.CameraYawDegrees * (Math.PI / 180.0);
        double cosYaw = Math.Cos(yawRad);
        double sinYaw = Math.Sin(yawRad);
        float worldDirX = (float)(leaderStickY * cosYaw - leaderStickX * sinYaw);
        float worldDirY = (float)(leaderStickY * sinYaw + leaderStickX * cosYaw);

        bool aPressed = leaderButtons.HasFlag(GamepadButtons.A) && !_lastLeaderBtns.HasFlag(GamepadButtons.A);
        bool xPressed = leaderButtons.HasFlag(GamepadButtons.X) && !_lastLeaderBtns.HasFlag(GamepadButtons.X);
        bool rbPressed = leaderButtons.HasFlag(GamepadButtons.RightShoulder) && !_lastLeaderBtns.HasFlag(GamepadButtons.RightShoulder);
        bool bHeld = leaderButtons.HasFlag(GamepadButtons.B);
        bool takeoffEdge = (!_lastLeaderAirborne && leader.IsAirborne) || aPressed || rbPressed || (bHeld && !_lastLeaderBtns.HasFlag(GamepadButtons.B));

        if (_recordingLeap is null)
        {
            if (takeoffEdge)
            {
                // 新建一个「起跳点 → 落脚点」物理跃迁步骤
                var takeoffPos = _hasLastLeaderPos && !_lastLeaderAirborne ? _lastLeaderPos : leader.Position;
                var leap = new PathStep
                {
                    Kind = StepKind.ParkourLeap,
                    TakeoffPos = takeoffPos,
                    LandingPos = leader.Position,
                    TakeoffDirX = worldDirX,
                    TakeoffDirY = worldDirY,
                    PeakZ = leader.Position.Z,
                    UsedJump = aPressed || leader.IsAirborne,
                    UsedDash = xPressed,
                    UsedGrapple = rbPressed,
                    UsedCrouch = bHeld && !leader.IsAirborne && !aPressed,
                    UsedWallJump = leader.InWallJumpZone
                };
                if (leader.InWallJumpZone)
                    leap.WallBounceTargets = [leader.Position];

                AddStep(leap);
                _recordingLeap = leap;
                _leaderGroundedCalmSec = 0;
            }
            else if (!leader.IsAirborne)
            {
                // 平地离散路点（每 55cm 记一个）
                if (_steps.Count == 0 || leader.Position.Distance3DTo(_steps[^1].LandingPos) >= WalkStepSpacingCm)
                {
                    AddStep(new PathStep
                    {
                        Kind = StepKind.Walk,
                        TakeoffPos = leader.Position,
                        LandingPos = leader.Position,
                        IsCompletedByLeader = true
                    });
                }
            }
        }
        else
        {
            // 持续追踪当前跃迁的最高点、空中二段跳/冲刺/抓钩/跳墙点，直到领跑者真正落地站稳！
            var leap = _recordingLeap;
            leap.LandingPos = leader.Position;
            if (leader.Position.Z > leap.PeakZ)
                leap.PeakZ = leader.Position.Z;

            if (aPressed && (leader.IsAirborne || _lastLeaderAirborne))
            {
                leap.UsedDoubleJump = true;
                if (leader.InWallJumpZone || leap.UsedWallJump)
                {
                    leap.UsedWallJump = true;
                    leap.WallBounceTargets ??= [];
                    if (leap.WallBounceTargets.Count == 0
                        || leader.Position.Distance3DTo(leap.WallBounceTargets[^1]) > 25f)
                    {
                        leap.WallBounceTargets.Add(leader.Position);
                    }
                }
            }

            if (leader.InWallJumpZone)
            {
                leap.UsedWallJump = true;
                leap.WallBounceTargets ??= [];
                if (leap.WallBounceTargets.Count == 0)
                    leap.WallBounceTargets.Add(leader.Position);
            }

            if (xPressed) leap.UsedDash = true;
            if (rbPressed) leap.UsedGrapple = true;
            if (bHeld) leap.UsedCrouch = true;

            // 判断领跑者是否已稳稳落地（注意：若领跑者刚落杯子顶立刻又按 A 跳木板，立即切分为两个独立步骤！）
            bool calmGrounded = !leader.IsAirborne && !bHeld && !leaderButtons.HasFlag(GamepadButtons.RightShoulder);
            if (calmGrounded)
            {
                // 若落地后紧接着立刻按 A 发起下一跳（例如杯子顶无缝起跳去木板！），立即封存本步并开启下一步！
                if (aPressed)
                {
                    leap.LandingPos = _hasLastLeaderPos ? _lastLeaderPos : leader.Position;
                    leap.IsCompletedByLeader = true;
                    _recordingLeap = null;

                    var nextLeap = new PathStep
                    {
                        Kind = StepKind.ParkourLeap,
                        TakeoffPos = leap.LandingPos,
                        LandingPos = leader.Position,
                        TakeoffDirX = worldDirX,
                        TakeoffDirY = worldDirY,
                        PeakZ = leader.Position.Z,
                        UsedJump = true,
                        UsedWallJump = leader.InWallJumpZone
                    };
                    AddStep(nextLeap);
                    _recordingLeap = nextLeap;
                    _leaderGroundedCalmSec = 0;
                }
                else
                {
                    _leaderGroundedCalmSec += dtSeconds;
                    if (_leaderGroundedCalmSec >= 0.14)
                    {
                        leap.IsCompletedByLeader = true;
                        _recordingLeap = null;
                        _leaderGroundedCalmSec = 0;
                    }
                }
            }
            else
            {
                _leaderGroundedCalmSec = 0;
            }
        }

        _lastLeaderPos = leader.Position;
        _lastLeaderBtns = leaderButtons;
        _lastLeaderAirborne = leader.IsAirborne;
        _hasLastLeaderPos = true;
    }

    public FollowOutput Step(
        double dtSeconds,
        WorldTrackingSnapshot snapshot,
        PlayerSlot leaderSlot,
        PlayerSlot followerSlot,
        double targetDistanceMeters,
        bool autoJump,
        bool autoAlignCamera)
    {
        if (dtSeconds <= 0) dtSeconds = 0.005;
        dtSeconds = Math.Min(dtSeconds, 0.1);

        if (!snapshot.IsValid || snapshot.IsPaused)
        {
            ResetExecutionOnly();
            return FollowOutput.Neutral;
        }

        var leader = snapshot.GetPose(leaderSlot);
        var follower = snapshot.GetPose(followerSlot);

        if (leader.IsInCutscene || follower.IsInCutscene)
        {
            ResetExecutionOnly();
            return FollowOutput.Neutral;
        }

        float dxDirect = leader.Position.X - follower.Position.X;
        float dyDirect = leader.Position.Y - follower.Position.Y;
        float dzDirect = leader.Position.Z - follower.Position.Z;
        float distXY = MathF.Sqrt(dxDirect * dxDirect + dyDirect * dyDirect);
        float dist3D = MathF.Sqrt(dxDirect * dxDirect + dyDirect * dyDirect + dzDirect * dzDirect);
        double distMeters = dist3D / 100.0;

        if (dist3D > MaxValidFollowDistanceCm)
        {
            ResetExecutionOnly();
            return FollowOutput.Neutral with { DistanceMeters = distMeters };
        }

        _sprintPulseSec = Math.Max(0, _sprintPulseSec - dtSeconds);
        _sprintCooldownSec = Math.Max(0, _sprintCooldownSec - dtSeconds);
        _weaveRemainingSec = Math.Max(0, _weaveRemainingSec - dtSeconds);
        _wallKickPulseSec = Math.Max(0, _wallKickPulseSec - dtSeconds);
        _wallKickCooldownSec = Math.Max(0, _wallKickCooldownSec - dtSeconds);
        _grapplePulseSec = Math.Max(0, _grapplePulseSec - dtSeconds);

        double stopDistCm = Math.Clamp(targetDistanceMeters * 100.0, 80.0, 300.0);
        double startDistCm = stopDistCm + 35.0;
        bool hasHeightDiff = MathF.Abs(dzDirect) > HighClimbZThresholdCm;

        // 若已经回到贴身范围，立即解除任何卡阻状态并平稳停步
        if (distXY <= stopDistCm && MathF.Abs(dzDirect) <= 45f && _leapPhase is LeapPhase.Idle or LeapPhase.Cooldown)
        {
            _stepCursor = _steps.Count;
            _isMoving = false;
            _isBlocked = false;
            _stepFailCount = 0;
            _sprintLatched = false;
            _hasStuckAnchor = false;
            _stuckWatchSec = 0;
            _flatStuckCount = 0;
            _weaveRemainingSec = 0;
            _leapPhase = LeapPhase.Idle;
            _activeLeapStep = null;
            return FollowOutput.Neutral with { DistanceMeters = distMeters };
        }

        // 若同一处连续尝试仍卡住，安静停手并向 UI/HUD 报告 IsBlocked（提示按 F3 拉队友），不再原地鬼畜
        if (_isBlocked)
        {
            return FollowOutput.Neutral with { DistanceMeters = distMeters, IsBlocked = true };
        }

        if (!_isMoving && _leapPhase == LeapPhase.Idle)
        {
            bool needMove = distXY > startDistCm || hasHeightDiff;
            if (!needMove)
            {
                _stepCursor = _steps.Count;
                return FollowOutput.Neutral with { DistanceMeters = distMeters };
            }

            _isMoving = true;
            _hasStuckAnchor = true;
            _stuckAnchorPos = follower.Position;
            _stuckWatchSec = 0;
            _flatStuckCount = 0;
            if (_stepCursor >= _steps.Count && _steps.Count > 0)
                _stepCursor = FindBestStartStepForFollower(follower.Position);
        }

        // 1. 若正在执行一个「物理状态触发跃迁」步骤（跳箱/跳杯子/跳墙/抓钩/蹲滑），持续闭环推进直到落地确认！
        if (autoJump && _leapPhase != LeapPhase.Idle && _activeLeapStep is not null)
        {
            return StepActiveParkourLeap(dtSeconds, leader, follower, distMeters, autoAlignCamera);
        }

        // 2. 检查前方是否存在已录制的「起跳点 → 落脚点」步骤（ParkourLeap）
        if (autoJump && _recordedLeaderSlot == leaderSlot && TryGetNextParkourStep(follower.Position, out int leapIdx))
        {
            var leap = _steps[leapIdx];

            // 先跳过已经落脚成功的步骤
            if (leap.IsCompletedByLeader
                && follower.Position.Distance2DTo(leap.LandingPos) <= LandingConfirmRadiusXYCm
                && MathF.Abs(follower.Position.Z - leap.LandingPos.Z) <= LandingConfirmRadiusZCm
                && !follower.IsAirborne)
            {
                _stepCursor = leapIdx + 1;
                _stepFailCount = 0;
            }
            else
            {
                // 若跟随者已经精准走到起跳点（窄平台 36cm 紧收敛，跳墙区域放宽至 65cm 或已进跳墙区），立刻启动「状态触发跃迁」！
                float alignRadiusXY = (leap.UsedWallJump || follower.InWallJumpZone) ? 65f : TakeoffAlignRadiusXYCm;
                float dTakeoffXY = follower.Position.Distance2DTo(leap.TakeoffPos);
                float dTakeoffZ = MathF.Abs(follower.Position.Z - leap.TakeoffPos.Z);
                if ((dTakeoffXY <= alignRadiusXY || (leap.UsedWallJump && follower.InWallJumpZone))
                    && dTakeoffZ <= TakeoffAlignRadiusZCm
                    && !follower.IsAirborne)
                {
                    StartParkourLeap(leap, follower);
                    return StepActiveParkourLeap(dtSeconds, leader, follower, distMeters, autoAlignCamera);
                }

                // 还没对齐起跳点：沿平地步骤精准走过去，绝不提前乱跳！
                return StepApproachTakeoff(dtSeconds, follower, leapIdx, distMeters, autoJump, autoAlignCamera);
            }
        }

        // 3. 平地路点跟踪 或 无录制跃迁时的 3D 闭环直追（带实时顶点触发二段跳兜底）
        return StepDirectClosedLoop(
            dtSeconds,
            leader,
            follower,
            dxDirect,
            dyDirect,
            dzDirect,
            distXY,
            stopDistCm,
            distMeters,
            autoJump,
            autoAlignCamera);
    }

    private void StartParkourLeap(PathStep leap, CharacterPose follower)
    {
        _activeLeapStep = leap;
        _leapElapsedSec = 0;
        _leapStartZ = follower.Position.Z;
        _leapAllowDouble = leap.UsedDoubleJump
            || (leap.LandingPos.Z - follower.Position.Z > 45f)
            || (leap.TakeoffPos.Distance2DTo(leap.LandingPos) > 165f);
        _leapWantDash = leap.UsedDash;
        _leapWantGrapple = leap.UsedGrapple;
        _grappleFiredInLeap = false;
        _wallTargetIdx = 0;
        _wallKickPulseSec = 0;
        _wallKickCooldownSec = 0;
        _weaveRemainingSec = 0;

        if (_stepFailCount >= 2 && leap.LandingPos.Z - follower.Position.Z > HighClimbZThresholdCm)
        {
            _leapPhase = LeapPhase.Backstep;
        }
        else if (leap.UsedCrouch && !leap.UsedJump && !leap.UsedGrapple)
        {
            _leapPhase = LeapPhase.WaitLanding;
        }
        else
        {
            _leapPhase = LeapPhase.FirstJump;
        }
    }

    private FollowOutput StepActiveParkourLeap(
        double dtSeconds,
        CharacterPose leader,
        CharacterPose follower,
        double distMeters,
        bool autoAlignCamera)
    {
        var leap = _activeLeapStep!;
        _leapElapsedSec += dtSeconds;

        // 目标点：跳墙阶段指向当前对侧墙目标，其它阶段直指真正的落脚点 LandingPos！
        Vec3 aimTarget = leap.LandingPos;
        if (leap.UsedWallJump && leap.WallBounceTargets is { Count: > 0 })
        {
            int idx = Math.Clamp(_wallTargetIdx, 0, leap.WallBounceTargets.Count - 1);
            aimTarget = _wallTargetIdx < leap.WallBounceTargets.Count
                ? leap.WallBounceTargets[idx]
                : leap.LandingPos;
        }

        float tx = aimTarget.X - follower.Position.X;
        float ty = aimTarget.Y - follower.Position.Y;
        float tz = leap.LandingPos.Z - follower.Position.Z;
        float tDistXY = MathF.Sqrt(tx * tx + ty * ty);

        double dirX;
        double dirY;
        if (tDistXY > 8f)
        {
            dirX = tx / tDistXY;
            dirY = ty / tDistXY;
            _lastDirX = dirX;
            _lastDirY = dirY;
        }
        else if (Math.Abs(leap.TakeoffDirX) > 0.1f || Math.Abs(leap.TakeoffDirY) > 0.1f)
        {
            double len = Math.Sqrt(leap.TakeoffDirX * leap.TakeoffDirX + leap.TakeoffDirY * leap.TakeoffDirY);
            dirX = leap.TakeoffDirX / len;
            dirY = leap.TakeoffDirY / len;
        }
        else
        {
            dirX = _lastDirX;
            dirY = _lastDirY;
        }

        GamepadButtons btns = GamepadButtons.None;
        bool backstep = false;

        // 纯蹲滑钻洞（不跳）
        if (leap.UsedCrouch && !leap.UsedJump && !leap.UsedGrapple && _leapPhase == LeapPhase.WaitLanding)
        {
            btns |= GamepadButtons.B;
            if (follower.Position.Distance2DTo(leap.LandingPos) <= 65f || _leapElapsedSec >= 2.2)
            {
                FinishLeapAndConfirmLanding(leap, leader, follower);
            }
        }
        else
        {
            switch (_leapPhase)
            {
                case LeapPhase.Backstep:
                    backstep = true;
                    if (_leapElapsedSec >= BackstepDurationSec)
                    {
                        _leapPhase = LeapPhase.FirstJump;
                        _leapElapsedSec = 0;
                    }
                    break;

                case LeapPhase.FirstJump:
                    btns |= GamepadButtons.A;

                    // 抓钩起跳：升空瞬间按 RB
                    if (_leapWantGrapple && !_grappleFiredInLeap && (follower.IsAirborne || _leapElapsedSec >= 0.08))
                    {
                        _grappleFiredInLeap = true;
                        _grapplePulseSec = 0.12;
                    }

                    // 若已进入跳墙区域，优先转入物理状态驱动的跳墙模式（早于普通二段跳顶点判定）
                    if ((leap.UsedWallJump || follower.InWallJumpZone) && _leapElapsedSec >= 0.12)
                    {
                        _leapPhase = LeapPhase.WallJumpClimb;
                        _leapElapsedSec = 0;
                        _wallKickCooldownSec = 0.10;
                        break;
                    }

                    // 顶点物理触发：按足最小起跳时长后，一旦引擎报已过跳高顶点 (NegativeVerticalAirTime>0 或 Vz<=45) 或达满按上限，立刻切入二段跳松手沿！
                    bool hitFirstApex = _leapElapsedSec >= MinFirstJumpHoldSec && follower.IsPastJumpApex;
                    if (hitFirstApex || _leapElapsedSec >= MaxFirstJumpHoldSec)
                    {
                        bool needDouble = _leapAllowDouble && (tz > 28f || tDistXY > 120f || follower.IsAirborne);
                        _leapPhase = needDouble ? LeapPhase.ReleaseForDouble : LeapPhase.WaitLanding;
                        _leapElapsedSec = 0;
                    }
                    break;

                case LeapPhase.ReleaseForDouble:
                    // 清晰松开 A 55ms 让游戏识别第二次按下沿
                    if (_leapElapsedSec >= ReleaseGapSec)
                    {
                        if (!follower.IsAirborne && tz <= 30f && tDistXY <= LandingConfirmRadiusXYCm)
                        {
                            FinishLeapAndConfirmLanding(leap, leader, follower);
                        }
                        else
                        {
                            _leapPhase = LeapPhase.SecondJump;
                            _leapElapsedSec = 0;
                        }
                    }
                    break;

                case LeapPhase.SecondJump:
                    btns |= GamepadButtons.A;
                    if (!follower.IsAirborne && tz <= 25f && _leapElapsedSec >= 0.08)
                    {
                        FinishLeapAndConfirmLanding(leap, leader, follower);
                        break;
                    }

                    bool hitSecondApex = _leapElapsedSec >= MinSecondJumpHoldSec && follower.IsPastJumpApex;
                    if (hitSecondApex || _leapElapsedSec >= MaxSecondJumpHoldSec)
                    {
                        bool needDash = follower.IsAirborne && (_leapWantDash || tz > 18f || tDistXY > 75f);
                        _leapPhase = needDash ? LeapPhase.AirDash : LeapPhase.WaitLanding;
                        _leapElapsedSec = 0;
                        if (needDash) btns |= GamepadButtons.X;
                    }
                    break;

                case LeapPhase.AirDash:
                    btns |= GamepadButtons.X;
                    if (_leapElapsedSec >= AirDashPulseSec)
                    {
                        _leapPhase = LeapPhase.WaitLanding;
                        _leapElapsedSec = 0;
                    }
                    break;

                case LeapPhase.WallJumpClimb:
                    // 纯物理状态抓跳墙时机：只要在空中贴墙减速/下落，立即蹬 A 并切换到对侧墙目标！
                    if (!follower.IsAirborne && _leapElapsedSec > 0.25)
                    {
                        FinishLeapAndConfirmLanding(leap, leader, follower);
                        break;
                    }

                    if (follower.IsAirborne
                        && _wallKickCooldownSec <= 0
                        && (follower.IsPastJumpApex || follower.VelocityZ <= 65f || tDistXY < 55f))
                    {
                        _wallKickPulseSec = 0.13;
                        _wallKickCooldownSec = 0.22;
                        if (leap.WallBounceTargets is { Count: > 0 } && _wallTargetIdx < leap.WallBounceTargets.Count)
                            _wallTargetIdx++;
                    }

                    if (_wallKickPulseSec > 0)
                        btns |= GamepadButtons.A;

                    if (_leapElapsedSec > 3.5)
                    {
                        FinishLeapAndConfirmLanding(leap, leader, follower);
                    }
                    break;

                case LeapPhase.WaitLanding:
                    if (_leapWantGrapple && !_grappleFiredInLeap && follower.IsAirborne)
                    {
                        _grappleFiredInLeap = true;
                        _grapplePulseSec = 0.12;
                    }

                    if ((!follower.IsAirborne && _leapElapsedSec >= 0.08) || _leapElapsedSec >= WaitLandingTimeoutSec)
                    {
                        FinishLeapAndConfirmLanding(leap, leader, follower);
                    }
                    break;

                case LeapPhase.Cooldown:
                    if (_leapElapsedSec >= MinCooldownSec && (!follower.IsAirborne || _leapElapsedSec >= MaxCooldownSec))
                    {
                        _leapPhase = LeapPhase.Idle;
                        _activeLeapStep = null;
                        _leapElapsedSec = 0;
                    }
                    break;
            }
        }

        if (_isBlocked)
            return FollowOutput.Neutral with { DistanceMeters = distMeters, IsBlocked = true };

        if (_grapplePulseSec > 0)
            btns |= GamepadButtons.RightShoulder;

        double steerX = backstep ? -dirX : dirX;
        double steerY = backstep ? -dirY : dirY;
        var (lx, ly) = WorldVectorToFollowerStick(steerX, steerY, follower.CameraYawDegrees);

        short rx = autoAlignCamera && tDistXY > 30f
            ? ComputeCameraAlignStickX(tx, ty, follower.CameraYawDegrees)
            : (short)0;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters, IsBlocked: _isBlocked);
    }

    private void FinishLeapAndConfirmLanding(PathStep leap, CharacterPose leader, CharacterPose follower)
    {
        bool landedOnTarget = follower.Position.Distance2DTo(leap.LandingPos) <= LandingConfirmRadiusXYCm
            && MathF.Abs(follower.Position.Z - leap.LandingPos.Z) <= LandingConfirmRadiusZCm;
        bool reachedLeader = follower.Position.Distance3DTo(leader.Position) <= 160f;
        bool climbedHigher = follower.Position.Z - _leapStartZ >= 45f && leap.LandingPos.Z - follower.Position.Z <= 55f;

        if (landedOnTarget || reachedLeader || climbedHigher)
        {
            // 真正踩上落脚点 → 推进到下一步！
            int idx = _steps.IndexOf(leap);
            if (idx >= 0) _stepCursor = idx + 1;
            _stepFailCount = 0;
            _isBlocked = false;
        }
        else
        {
            // 没踩上去（滑回底面了）→ 绝不瞎进下一步！累计失败次数，超限则停手提示按 F3
            _stepFailCount++;
            if (_stepFailCount >= MaxConsecutiveStepFails)
            {
                _isBlocked = true;
                _blockedLeaderPos = leader.Position;
                _leapPhase = LeapPhase.Idle;
                _activeLeapStep = null;
                _leapElapsedSec = 0;
                return;
            }
        }

        _leapPhase = LeapPhase.Cooldown;
        _leapElapsedSec = 0;
    }

    private FollowOutput StepApproachTakeoff(
        double dtSeconds,
        CharacterPose follower,
        int leapIdx,
        double distMeters,
        bool autoJump,
        bool autoAlignCamera)
    {
        // 先沿平地步点走到起跳点，不穿墙
        while (_stepCursor < leapIdx)
        {
            var pt = _steps[_stepCursor];
            if (follower.Position.Distance2DTo(pt.LandingPos) <= 75f
                && MathF.Abs(follower.Position.Z - pt.LandingPos.Z) <= 85f)
            {
                _stepCursor++;
            }
            else
            {
                break;
            }
        }

        int targetIdx = _stepCursor < leapIdx ? _stepCursor : leapIdx;
        Vec3 targetPos = targetIdx == leapIdx ? _steps[leapIdx].TakeoffPos : _steps[targetIdx].LandingPos;

        // 若已经很靠近起跳点，直接对准起跳点
        float dDirectTakeoff = follower.Position.Distance2DTo(_steps[leapIdx].TakeoffPos);
        if (dDirectTakeoff < 140f && MathF.Abs(follower.Position.Z - _steps[leapIdx].TakeoffPos.Z) < 75f)
        {
            targetIdx = leapIdx;
            _stepCursor = leapIdx;
            targetPos = _steps[leapIdx].TakeoffPos;
        }

        float tx = targetPos.X - follower.Position.X;
        float ty = targetPos.Y - follower.Position.Y;
        float tDistXY = MathF.Sqrt(tx * tx + ty * ty);

        double dirX = tDistXY > 5f ? tx / tDistXY : _lastDirX;
        double dirY = tDistXY > 5f ? ty / tDistXY : _lastDirY;
        if (tDistXY > 5f) { _lastDirX = dirX; _lastDirY = dirY; }

        // 走向起跳点时精细减速收敛，避免冲过窄起跳点
        double throttle = targetIdx == leapIdx
            ? Math.Clamp(0.45 + (tDistXY / 100.0) * 0.55, 0.45, 1.0)
            : 1.0;

        bool flatStuck = UpdateFlatStuckDetector(dtSeconds, follower, enabled: autoJump && tDistXY > 45f);
        GamepadButtons btns = GamepadButtons.None;
        if (flatStuck && !follower.IsAirborne)
            btns |= GamepadButtons.A;

        double steerX = dirX;
        double steerY = dirY;
        if (_weaveRemainingSec > 0)
            (steerX, steerY) = Rotate2D(steerX, steerY, _weaveSign * 48.0);

        var (lx, ly) = WorldVectorToFollowerStick(steerX * throttle, steerY * throttle, follower.CameraYawDegrees);
        short rx = autoAlignCamera && tDistXY > 30f
            ? ComputeCameraAlignStickX(tx, ty, follower.CameraYawDegrees)
            : (short)0;

        if (tDistXY > 340f && !follower.IsAirborne && _sprintCooldownSec <= 0 && !_sprintLatched)
        {
            _sprintPulseSec = 0.085;
            _sprintCooldownSec = 2.6;
            _sprintLatched = true;
        }
        if (_sprintPulseSec > 0) btns |= GamepadButtons.LeftThumb;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters);
    }

    private FollowOutput StepDirectClosedLoop(
        double dtSeconds,
        CharacterPose leader,
        CharacterPose follower,
        float dxDirect,
        float dyDirect,
        float dzDirect,
        float distXY,
        double stopDistCm,
        double distMeters,
        bool autoJump,
        bool autoAlignCamera)
    {
        bool isHighClimb = dzDirect > HighClimbZThresholdCm && distXY < HighClimbMaxXYCm;
        bool hasHeightDiff = MathF.Abs(dzDirect) > HighClimbZThresholdCm;

        // 若无录制跃迁但领跑者明显在高台，创建一个即时的物理状态跃迁步骤（顶点二段跳 + 冲刺 + 顶头后撤 + 失败保护）
        if (autoJump && isHighClimb && !follower.IsAirborne && _leapPhase == LeapPhase.Idle)
        {
            var synthLeap = new PathStep
            {
                Kind = StepKind.ParkourLeap,
                TakeoffPos = follower.Position,
                LandingPos = leader.Position,
                UsedJump = true,
                UsedDoubleJump = true,
                UsedDash = dzDirect > 130f,
                UsedWallJump = follower.InWallJumpZone,
                IsCompletedByLeader = true
            };
            StartParkourLeap(synthLeap, follower);
            return StepActiveParkourLeap(dtSeconds, leader, follower, distMeters, autoAlignCamera);
        }

        // 平地路点跟踪（绕柱/拐弯，带抄近道裁剪）
        Vec3 targetPos = leader.Position;
        bool usingWalkStep = false;
        if (!isHighClimb && distXY >= 220f && _stepCursor < _steps.Count)
        {
            while (_stepCursor < _steps.Count)
            {
                var st = _steps[_stepCursor];
                float dPt = follower.Position.Distance2DTo(st.LandingPos);
                if (dPt <= 95f || (distXY <= dPt + 40f && MathF.Abs(dzDirect) <= 95f))
                    _stepCursor++;
                else
                    break;
            }

            if (_stepCursor < _steps.Count)
            {
                targetPos = _steps[_stepCursor].LandingPos;
                usingWalkStep = true;
            }
        }
        else if (!isHighClimb && distXY < 220f)
        {
            _stepCursor = _steps.Count;
        }

        float tx = targetPos.X - follower.Position.X;
        float ty = targetPos.Y - follower.Position.Y;
        float tDistXY = MathF.Sqrt(tx * tx + ty * ty);

        double dirX = tDistXY > 5f ? tx / tDistXY : _lastDirX;
        double dirY = tDistXY > 5f ? ty / tDistXY : _lastDirY;
        if (tDistXY > 5f) { _lastDirX = dirX; _lastDirY = dirY; }

        bool flatStuck = UpdateFlatStuckDetector(dtSeconds, follower, enabled: autoJump && !isHighClimb);
        GamepadButtons btns = GamepadButtons.None;
        if (flatStuck && !follower.IsAirborne)
            btns |= GamepadButtons.A;

        double throttle = (isHighClimb || hasHeightDiff || usingWalkStep)
            ? 1.0
            : Math.Clamp(0.48 + (Math.Max(0.0, distXY - stopDistCm) / 130.0) * 0.52, 0.48, 1.0);

        double steerX = dirX;
        double steerY = dirY;
        if (_weaveRemainingSec > 0 && !isHighClimb)
            (steerX, steerY) = Rotate2D(steerX, steerY, _weaveSign * 48.0);

        var (lx, ly) = tDistXY > 5f
            ? WorldVectorToFollowerStick(steerX * throttle, steerY * throttle, follower.CameraYawDegrees)
            : ((short)0, (short)0);

        if (distXY > Math.Max(320.0, stopDistCm + 180.0)
            && !follower.IsAirborne
            && !isHighClimb
            && _flatStuckCount == 0
            && _sprintCooldownSec <= 0
            && (!_sprintLatched || distXY > 480.0))
        {
            _sprintPulseSec = 0.085;
            _sprintCooldownSec = 2.6;
            _sprintLatched = true;
        }
        else if (distXY < stopDistCm + 80.0)
        {
            _sprintLatched = false;
        }

        if (_sprintPulseSec > 0) btns |= GamepadButtons.LeftThumb;

        short rx = autoAlignCamera && (distXY > stopDistCm + 20.0 || isHighClimb) && tDistXY > 30f
            ? ComputeCameraAlignStickX(tx, ty, follower.CameraYawDegrees)
            : (short)0;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters);
    }

    private bool TryGetNextParkourStep(Vec3 followerPos, out int leapIdx)
    {
        leapIdx = -1;
        int start = Math.Clamp(_stepCursor, 0, _steps.Count);
        for (int i = start; i < _steps.Count; i++)
        {
            var st = _steps[i];
            if (st.Kind != StepKind.ParkourLeap) continue;
            // 入口高出太多（如 >240cm 说明中途缺失低处起跳点），跳过走兜底攀爬
            if (st.TakeoffPos.Z - followerPos.Z > 240f)
                return false;
            leapIdx = i;
            return true;
        }
        return false;
    }

    private int FindBestStartStepForFollower(Vec3 followerPos)
    {
        if (_steps.Count == 0) return 0;
        int bestIdx = 0;
        float bestDist = float.MaxValue;
        for (int i = 0; i < _steps.Count; i++)
        {
            float d = followerPos.Distance3DTo(_steps[i].TakeoffPos);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private void AddStep(PathStep step)
    {
        _steps.Add(step);
        if (_steps.Count > MaxPathSteps)
        {
            int drop = _steps.Count - MaxPathSteps;
            _steps.RemoveRange(0, drop);
            _stepCursor = Math.Max(0, _stepCursor - drop);
        }
    }

    private bool UpdateFlatStuckDetector(double dtSeconds, CharacterPose follower, bool enabled)
    {
        if (!enabled || follower.IsAirborne)
        {
            _stuckWatchSec = 0;
            _hasStuckAnchor = false;
            return false;
        }

        if (!_hasStuckAnchor)
        {
            _hasStuckAnchor = true;
            _stuckAnchorPos = follower.Position;
            _stuckWatchSec = 0;
            return false;
        }

        _stuckWatchSec += dtSeconds;
        if (_stuckWatchSec < 0.38)
            return false;

        float moved = follower.Position.Distance2DTo(_stuckAnchorPos);
        _stuckAnchorPos = follower.Position;
        _stuckWatchSec = 0;

        if (moved < 18f)
        {
            _flatStuckCount++;
            if (_flatStuckCount >= 2)
            {
                _weaveRemainingSec = 0.45;
                _weaveSign = -_weaveSign;
            }
            return true;
        }

        _flatStuckCount = 0;
        return false;
    }

    private static (short LX, short LY) WorldVectorToFollowerStick(double wx, double wy, float followerYawDeg)
    {
        double yawRad = followerYawDeg * (Math.PI / 180.0);
        double cosYaw = Math.Cos(yawRad);
        double sinYaw = Math.Sin(yawRad);

        double forward = wx * cosYaw + wy * sinYaw;
        double right = -wx * sinYaw + wy * cosYaw;

        return (MouseToStickConverter.ToShortAxis(right), MouseToStickConverter.ToShortAxis(forward));
    }

    private static short ComputeCameraAlignStickX(float dx, float dy, float followerYawDeg)
    {
        double targetYawDeg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
        double yawErrDeg = WrapAngleDegrees(targetYawDeg - followerYawDeg);
        double absErr = Math.Abs(yawErrDeg);
        if (absErr <= 20.0) return 0;

        double norm = Math.Clamp((absErr - 18.0) / 70.0, 0.22, 0.68);
        return MouseToStickConverter.ToShortAxis(Math.Sign(yawErrDeg) * norm);
    }

    private static (double X, double Y) Rotate2D(double x, double y, double degrees)
    {
        double rad = degrees * (Math.PI / 180.0);
        double c = Math.Cos(rad);
        double s = Math.Sin(rad);
        return (x * c - y * s, x * s + y * c);
    }

    internal static double WrapAngleDegrees(double deg)
    {
        deg %= 360.0;
        if (deg > 180.0) deg -= 360.0;
        if (deg <= -180.0) deg += 360.0;
        return deg;
    }
}
