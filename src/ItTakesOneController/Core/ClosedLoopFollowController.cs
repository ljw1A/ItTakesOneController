namespace ItTakesOneController.Core;

/// <summary>
/// 200Hz 3D 坐标闭环贴身跟随控制器：
/// - 实时计算领跑者与跟随者的 3D 坐标差，并投影到跟随者当前渲染相机坐标系（支持 3D/固定/俯视/横版所有镜头）
/// - 滞回区间 + 比例减速停靠，贴身不抖动、不来回画圈
/// - 空间面包屑路径点拐弯绕柱 + 抄近道自动裁剪
/// - 专用高台攀爬与二段跳状态机（满长按 A 起跳 → 清晰松手边沿 → 满长按 A 二段跳 → 必要时空中 X 冲刺上沿 → 连续顶头自动后撤助跑）
/// - 远距自动疾跑（L3）、平地卡墙单跳与微偏航绕障、平滑视角对准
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
        double DistanceMeters)
    {
        public static FollowOutput Neutral => new(0, 0, 0, 0, GamepadButtons.None, false, 0);
    }

    private readonly record struct Breadcrumb(Vec3 Position, bool IsJumpPoint);

    private enum JumpPhase
    {
        Idle,
        Backstep,       // 连续 2 次贴墙二段跳未上高台时，短退 0.25s 拉开助跑距防顶头
        FirstJumpHold,  // 长按 A 0.25s（《双人成行》可变跳高，按足才跳满第 1 段高度）
        ReleaseGap,     // 清晰松手 0.06s，确保引擎检测到第 2 次按下沿
        SecondJumpHold, // 长按 A 0.26s（满高度二段跳）
        AirDashPulse,   // 二段跳接近最高点仍差一点时，补 0.09s 空中 X 冲刺推上箱沿/跨缝
        Cooldown        // 落地缓冲冷却
    }

    private const float MaxValidFollowDistanceCm = 5500f;  // >55m 视为切场景/分离区域，安全停步
    private const float LeaderTeleportResetCm = 450f;
    private const float BreadcrumbSpacingCm = 65f;
    private const float BreadcrumbReachRadiusCm = 95f;
    private const float DirectPursuitRadiusCm = 220f;
    private const int MaxBreadcrumbs = 30;

    private const float HighClimbZThresholdCm = 55f;
    private const float HighClimbMaxXYCm = 460f;

    private const double BackstepDurationSec = 0.25;
    private const double FirstJumpHoldSec = 0.25;
    private const double ReleaseGapSec = 0.06;
    private const double SecondJumpHoldSec = 0.26;
    private const double AirDashPulseSec = 0.09;
    private const double MinCooldownSec = 0.32;
    private const double MaxCooldownSec = 0.75;

    private readonly List<Breadcrumb> _breadcrumbs = new(MaxBreadcrumbs + 2);
    private bool _hasLastLeaderPos;
    private Vec3 _lastLeaderPos;
    private bool _lastLeaderAirborne;

    private bool _isMoving;
    private double _lastDirX = 1.0;
    private double _lastDirY;

    private bool _sprintLatched;
    private double _sprintCooldownSec;
    private double _sprintPulseSec;

    // 专用跳跃 / 高台二段跳状态机
    private JumpPhase _jumpPhase = JumpPhase.Idle;
    private double _jumpPhaseElapsedSec;
    private bool _jumpAllowDouble;
    private float _jumpStartZ;
    private int _climbFailCount;

    // 平地卡墙监测
    private bool _hasStuckAnchor;
    private Vec3 _stuckAnchorPos;
    private double _stuckWatchSec;
    private int _flatStuckCount;
    private double _weaveRemainingSec;
    private int _weaveSign = 1;

    public void Reset()
    {
        _breadcrumbs.Clear();
        _hasLastLeaderPos = false;
        _lastLeaderAirborne = false;
        _isMoving = false;
        _sprintLatched = false;
        _sprintCooldownSec = 0;
        _sprintPulseSec = 0;

        _jumpPhase = JumpPhase.Idle;
        _jumpPhaseElapsedSec = 0;
        _jumpAllowDouble = false;
        _jumpStartZ = 0;
        _climbFailCount = 0;

        _hasStuckAnchor = false;
        _stuckWatchSec = 0;
        _flatStuckCount = 0;
        _weaveRemainingSec = 0;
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
        if (dtSeconds <= 0)
            dtSeconds = 0.005;
        dtSeconds = Math.Min(dtSeconds, 0.1);

        if (!snapshot.IsValid || snapshot.IsPaused)
        {
            Reset();
            return FollowOutput.Neutral;
        }

        var leader = snapshot.GetPose(leaderSlot);
        var follower = snapshot.GetPose(followerSlot);

        if (leader.IsInCutscene || follower.IsInCutscene)
        {
            Reset();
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
            Reset();
            return FollowOutput.Neutral with { DistanceMeters = distMeters };
        }

        if (_hasLastLeaderPos && leader.Position.Distance3DTo(_lastLeaderPos) > LeaderTeleportResetCm)
        {
            _breadcrumbs.Clear();
        }

        UpdateBreadcrumbs(leader, follower, distXY, dzDirect);
        _lastLeaderPos = leader.Position;
        _lastLeaderAirborne = leader.IsAirborne;
        _hasLastLeaderPos = true;

        _sprintPulseSec = Math.Max(0, _sprintPulseSec - dtSeconds);
        _sprintCooldownSec = Math.Max(0, _sprintCooldownSec - dtSeconds);
        _weaveRemainingSec = Math.Max(0, _weaveRemainingSec - dtSeconds);

        bool isHighClimb = dzDirect > HighClimbZThresholdCm && distXY < HighClimbMaxXYCm;
        bool hasHeightDiff = MathF.Abs(dzDirect) > HighClimbZThresholdCm;

        // 滞回区间：有显著高低差时（即使水平贴得很近）也必须持续跟进/攀爬，绝不提前停步
        double stopDistCm = Math.Clamp(targetDistanceMeters * 100.0, 80.0, 300.0);
        double startDistCm = stopDistCm + 35.0;

        if (!_isMoving)
        {
            bool needMove = distXY > startDistCm || hasHeightDiff;
            if (!needMove)
            {
                _sprintLatched = false;
                _hasStuckAnchor = false;
                _stuckWatchSec = 0;
                _flatStuckCount = 0;
                _climbFailCount = 0;
                _jumpPhase = JumpPhase.Idle;
                return FollowOutput.Neutral with { DistanceMeters = distMeters };
            }

            _isMoving = true;
            _hasStuckAnchor = true;
            _stuckAnchorPos = follower.Position;
            _stuckWatchSec = 0;
            _flatStuckCount = 0;
        }
        else if (distXY <= stopDistCm && MathF.Abs(dzDirect) <= 45f && _jumpPhase is JumpPhase.Idle or JumpPhase.Cooldown)
        {
            _isMoving = false;
            _sprintLatched = false;
            _hasStuckAnchor = false;
            _stuckWatchSec = 0;
            _flatStuckCount = 0;
            _climbFailCount = 0;
            _weaveRemainingSec = 0;
            _jumpPhase = JumpPhase.Idle;
            return FollowOutput.Neutral with { DistanceMeters = distMeters };
        }

        // 选择追击点：近距或正在攀爬高台时直指领跑者；远距平地沿路径点顺畅绕弯
        bool usingBreadcrumb = _breadcrumbs.Count > 0 && distXY >= DirectPursuitRadiusCm && !isHighClimb;
        var activeTarget = usingBreadcrumb ? _breadcrumbs[0] : new Breadcrumb(leader.Position, false);

        float tx = activeTarget.Position.X - follower.Position.X;
        float ty = activeTarget.Position.Y - follower.Position.Y;
        float tDistXY = MathF.Sqrt(tx * tx + ty * ty);

        double dirX;
        double dirY;
        if (tDistXY > 5f)
        {
            dirX = tx / tDistXY;
            dirY = ty / tDistXY;
            _lastDirX = dirX;
            _lastDirY = dirY;
        }
        else
        {
            dirX = _lastDirX;
            dirY = _lastDirY;
        }

        // 平地卡墙监测（爬高台或正在执行跳跃序列期间禁用平地侧绕，避免把人物从箱子前推偏）
        bool flatStuckTriggered = false;
        if (autoJump && !isHighClimb && _jumpPhase == JumpPhase.Idle && !follower.IsAirborne)
        {
            if (!_hasStuckAnchor)
            {
                _hasStuckAnchor = true;
                _stuckAnchorPos = follower.Position;
                _stuckWatchSec = 0;
            }
            else
            {
                _stuckWatchSec += dtSeconds;
                if (_stuckWatchSec >= 0.38)
                {
                    float moved = follower.Position.Distance2DTo(_stuckAnchorPos);
                    _stuckAnchorPos = follower.Position;
                    _stuckWatchSec = 0;

                    if (moved < 18f)
                    {
                        _flatStuckCount++;
                        flatStuckTriggered = true;
                        if (_flatStuckCount >= 2)
                        {
                            _weaveRemainingSec = 0.45;
                            _weaveSign = -_weaveSign;
                        }
                    }
                    else
                    {
                        _flatStuckCount = 0;
                    }
                }
            }
        }
        else
        {
            _stuckWatchSec = 0;
            _hasStuckAnchor = false;
            if (isHighClimb)
            {
                _weaveRemainingSec = 0;
                _flatStuckCount = 0;
            }
        }

        // 更新跳跃 / 高台二段跳状态机
        GamepadButtons jumpBtns = GamepadButtons.None;
        bool backstepping = false;
        if (autoJump)
        {
            bool atJumpBreadcrumb = usingBreadcrumb && activeTarget.IsJumpPoint && tDistXY < 100f;
            (jumpBtns, backstepping) = StepJumpStateMachine(
                dtSeconds,
                follower,
                distXY,
                dzDirect,
                isHighClimb,
                atJumpBreadcrumb,
                flatStuckTriggered);
        }
        else
        {
            _jumpPhase = JumpPhase.Idle;
            _climbFailCount = 0;
        }

        // 计算推杆油门：攀爬、起跳、后撤助跑或追路径点时必须满杆 1.0，平地临近停靠点才平滑减速
        double throttle;
        if (isHighClimb || hasHeightDiff || usingBreadcrumb || _jumpPhase is not (JumpPhase.Idle or JumpPhase.Cooldown))
        {
            throttle = 1.0;
        }
        else
        {
            double excess = Math.Max(0.0, distXY - stopDistCm);
            throttle = Math.Clamp(0.48 + (excess / 130.0) * 0.52, 0.48, 1.0);
        }

        double steerX = dirX;
        double steerY = dirY;
        if (backstepping)
        {
            // 贴墙顶头后短暂后撤，拉开 ~60cm 助跑空间再满速二段跳
            steerX = -dirX;
            steerY = -dirY;
        }
        else if (_weaveRemainingSec > 0 && !isHighClimb)
        {
            double weaveRad = _weaveSign * (48.0 * Math.PI / 180.0);
            double cw = Math.Cos(weaveRad);
            double sw = Math.Sin(weaveRad);
            steerX = dirX * cw - dirY * sw;
            steerY = dirX * sw + dirY * cw;
        }

        short lx = 0;
        short ly = 0;
        if (tDistXY > 5f || backstepping || _jumpPhase is JumpPhase.FirstJumpHold or JumpPhase.ReleaseGap or JumpPhase.SecondJumpHold or JumpPhase.AirDashPulse)
        {
            // UE4 左手 Z-up 相机水平基向量：Forward = (cos yaw, sin yaw), Right = (-sin yaw, cos yaw)
            double yawRad = follower.CameraYawDegrees * (Math.PI / 180.0);
            double cosYaw = Math.Cos(yawRad);
            double sinYaw = Math.Sin(yawRad);

            double forward = steerX * cosYaw + steerY * sinYaw;
            double right = -steerX * sinYaw + steerY * cosYaw;

            lx = MouseToStickConverter.ToShortAxis(right * throttle);
            ly = MouseToStickConverter.ToShortAxis(forward * throttle);
        }

        // 远距平地追赶自动触发 L3 疾跑脉冲
        if (distXY > Math.Max(320.0, stopDistCm + 180.0)
            && !follower.IsAirborne
            && !isHighClimb
            && _jumpPhase == JumpPhase.Idle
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

        // 平滑旋转跟随者副视角朝向目标
        short rx = 0;
        if (autoAlignCamera && (distXY > stopDistCm + 20.0 || isHighClimb) && tDistXY > 30f)
        {
            double targetYawDeg = Math.Atan2(ty, tx) * (180.0 / Math.PI);
            double yawErrDeg = WrapAngleDegrees(targetYawDeg - follower.CameraYawDegrees);
            double absErr = Math.Abs(yawErrDeg);
            if (absErr > 20.0)
            {
                double norm = Math.Clamp((absErr - 18.0) / 70.0, 0.22, 0.68);
                rx = MouseToStickConverter.ToShortAxis(Math.Sign(yawErrDeg) * norm);
            }
        }

        GamepadButtons btns = jumpBtns;
        if (_sprintPulseSec > 0) btns |= GamepadButtons.LeftThumb;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters);
    }

    private (GamepadButtons Buttons, bool IsBackstepping) StepJumpStateMachine(
        double dtSeconds,
        CharacterPose follower,
        float distXY,
        float dzDirect,
        bool isHighClimb,
        bool atJumpBreadcrumb,
        bool flatStuckTriggered)
    {
        if (_jumpPhase == JumpPhase.Idle)
        {
            if (isHighClimb && !follower.IsAirborne)
            {
                _jumpAllowDouble = true;
                _jumpStartZ = follower.Position.Z;
                _jumpPhaseElapsedSec = 0;

                if (_climbFailCount >= 2)
                {
                    _climbFailCount = 0;
                    _jumpPhase = JumpPhase.Backstep;
                    return (GamepadButtons.None, true);
                }

                _jumpPhase = JumpPhase.FirstJumpHold;
                return (GamepadButtons.A, false);
            }

            if (atJumpBreadcrumb && !follower.IsAirborne)
            {
                _jumpAllowDouble = true;
                _jumpStartZ = follower.Position.Z;
                _jumpPhaseElapsedSec = 0;
                _jumpPhase = JumpPhase.FirstJumpHold;
                return (GamepadButtons.A, false);
            }

            if (flatStuckTriggered && !follower.IsAirborne)
            {
                _jumpAllowDouble = false;
                _jumpStartZ = follower.Position.Z;
                _jumpPhaseElapsedSec = 0;
                _jumpPhase = JumpPhase.FirstJumpHold;
                return (GamepadButtons.A, false);
            }

            return (GamepadButtons.None, false);
        }

        _jumpPhaseElapsedSec += dtSeconds;

        switch (_jumpPhase)
        {
            case JumpPhase.Backstep:
                if (_jumpPhaseElapsedSec >= BackstepDurationSec)
                {
                    _jumpPhase = JumpPhase.FirstJumpHold;
                    _jumpPhaseElapsedSec = 0;
                    return (GamepadButtons.A, false);
                }
                return (GamepadButtons.None, true);

            case JumpPhase.FirstJumpHold:
                if (_jumpPhaseElapsedSec >= FirstJumpHoldSec)
                {
                    // 判断是否需要继续接二段跳（高台未爬上去，或空中远距跨缝）
                    bool needSecondJump = _jumpAllowDouble
                        && (dzDirect > 35f || (follower.IsAirborne && distXY > 155f));
                    _jumpPhase = needSecondJump ? JumpPhase.ReleaseGap : JumpPhase.Cooldown;
                    _jumpPhaseElapsedSec = 0;
                    return (GamepadButtons.None, false);
                }
                return (GamepadButtons.A, false);

            case JumpPhase.ReleaseGap:
                if (_jumpPhaseElapsedSec >= ReleaseGapSec)
                {
                    bool stillNeedSecond = dzDirect > 25f || (follower.IsAirborne && distXY > 145f);
                    if (stillNeedSecond)
                    {
                        _jumpPhase = JumpPhase.SecondJumpHold;
                        _jumpPhaseElapsedSec = 0;
                        return (GamepadButtons.A, false);
                    }

                    _climbFailCount = 0;
                    _jumpPhase = JumpPhase.Cooldown;
                    _jumpPhaseElapsedSec = 0;
                    return (GamepadButtons.None, false);
                }
                return (GamepadButtons.None, false);

            case JumpPhase.SecondJumpHold:
                // 提前踩上高台则立即松手收尾
                if (dzDirect <= 20f && !follower.IsAirborne && _jumpPhaseElapsedSec >= 0.08)
                {
                    _climbFailCount = 0;
                    _jumpPhase = JumpPhase.Cooldown;
                    _jumpPhaseElapsedSec = 0;
                    return (GamepadButtons.None, false);
                }

                if (_jumpPhaseElapsedSec >= SecondJumpHoldSec)
                {
                    // 二段跳接近顶点若仍在空中且离高台边缘/对岸差一点，自动补空中 X 冲刺推上去
                    bool needAirDash = follower.IsAirborne && (dzDirect > 15f || distXY > 135f);
                    _jumpPhase = needAirDash ? JumpPhase.AirDashPulse : JumpPhase.Cooldown;
                    _jumpPhaseElapsedSec = 0;
                    return (needAirDash ? GamepadButtons.X : GamepadButtons.None, false);
                }
                return (GamepadButtons.A, false);

            case JumpPhase.AirDashPulse:
                if (_jumpPhaseElapsedSec >= AirDashPulseSec)
                {
                    _jumpPhase = JumpPhase.Cooldown;
                    _jumpPhaseElapsedSec = 0;
                    return (GamepadButtons.None, false);
                }
                return (GamepadButtons.X, false);

            case JumpPhase.Cooldown:
            default:
                if (_jumpPhaseElapsedSec >= MinCooldownSec
                    && (!follower.IsAirborne || _jumpPhaseElapsedSec >= MaxCooldownSec))
                {
                    if (dzDirect > HighClimbZThresholdCm && follower.Position.Z - _jumpStartZ < 45f)
                        _climbFailCount++;
                    else
                        _climbFailCount = 0;

                    _jumpPhase = JumpPhase.Idle;
                    _jumpPhaseElapsedSec = 0;
                }
                return (GamepadButtons.None, false);
        }
    }

    private void UpdateBreadcrumbs(CharacterPose leader, CharacterPose follower, float distXY, float dzDirect)
    {
        if (distXY < DirectPursuitRadiusCm && MathF.Abs(dzDirect) < 75f)
        {
            _breadcrumbs.Clear();
            return;
        }

        bool leaderJustJumped = !_lastLeaderAirborne && leader.IsAirborne;

        if (_breadcrumbs.Count == 0)
        {
            if (distXY >= DirectPursuitRadiusCm)
                _breadcrumbs.Add(new Breadcrumb(leader.Position, leaderJustJumped));
        }
        else
        {
            var last = _breadcrumbs[^1];
            float dFromLast = leader.Position.Distance3DTo(last.Position);
            if (leaderJustJumped)
            {
                if (dFromLast < 35f)
                    _breadcrumbs[^1] = last with { IsJumpPoint = true };
                else
                    _breadcrumbs.Add(new Breadcrumb(leader.Position, IsJumpPoint: true));
            }
            else if (dFromLast >= BreadcrumbSpacingCm)
            {
                _breadcrumbs.Add(new Breadcrumb(leader.Position, IsJumpPoint: false));
            }
        }

        while (_breadcrumbs.Count > MaxBreadcrumbs)
            _breadcrumbs.RemoveAt(0);

        while (_breadcrumbs.Count > 0)
        {
            var head = _breadcrumbs[0];
            if (follower.Position.Distance2DTo(head.Position) <= BreadcrumbReachRadiusCm
                && MathF.Abs(head.Position.Z - follower.Position.Z) <= 105f)
            {
                _breadcrumbs.RemoveAt(0);
            }
            else
            {
                break;
            }
        }

        // 抄近道裁剪 1：领跑者本身已经比队头旧路径点更近时，丢弃旧路径点避免折返
        while (_breadcrumbs.Count > 0)
        {
            float distToHead = follower.Position.Distance2DTo(_breadcrumbs[0].Position);
            if (distXY <= distToHead + 40f && MathF.Abs(dzDirect) <= 95f)
                _breadcrumbs.RemoveAt(0);
            else
                break;
        }

        // 抄近道裁剪 2：跟随者离后面的某个路径点足够近时，跳过前面绕远的点
        for (int i = _breadcrumbs.Count - 1; i >= 1; i--)
        {
            var pt = _breadcrumbs[i];
            if (follower.Position.Distance2DTo(pt.Position) < 150f
                && MathF.Abs(pt.Position.Z - follower.Position.Z) < 95f)
            {
                _breadcrumbs.RemoveRange(0, i);
                break;
            }
        }
    }

    internal static double WrapAngleDegrees(double deg)
    {
        deg %= 360.0;
        if (deg > 180.0) deg -= 360.0;
        if (deg <= -180.0) deg += 360.0;
        return deg;
    }
}
