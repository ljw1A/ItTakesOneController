namespace ItTakesOneController.Core;

/// <summary>
/// 200Hz 3D 坐标闭环 + 领跑动作示教复现（Spatial Action Imitation）跟随控制器：
/// 1. 后台持续录制领跑者的 3D 轨迹与跑酷操作（A 跳/跳墙、X 冲刺、B 蹲滑、RB 抓钩、世界方向推杆与精确按住时长）
/// 2. 平地路段：采用 3D 坐标闭环直追 + 滞回减速停靠，贴身不抖动
/// 3. 跑酷/跳墙/抓钩动作段：先用 3D 闭环精准走到领跑者的起跳入口点，到位后按领跑者示范的精确动作节拍
///    与世界方向（自动投影到跟随者自己的实时渲染镜头）复现，并叠加实时 3D 位置误差闭环纠偏；
///    若中途滑落自动走回入口重试
/// 4. 若没有可用示教轨迹（如刚读档/传送），自动回退到高台满长按二段跳 + 空中冲刺 + 顶头后撤助跑状态机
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

    private readonly record struct DemoSample(
        double Time,
        Vec3 Position,
        float WorldDirX,
        float WorldDirY,
        GamepadButtons Buttons,
        bool IsAirborne,
        bool IsParkourAction);

    private enum JumpPhase
    {
        Idle,
        Backstep,
        FirstJumpHold,
        ReleaseGap,
        SecondJumpHold,
        AirDashPulse,
        Cooldown
    }

    /// <summary>仅学习跑酷与位移相关按键，绝不误触主副技能/互动/暂停菜单</summary>
    private const GamepadButtons LearnedButtonMask =
        GamepadButtons.A
      | GamepadButtons.B
      | GamepadButtons.X
      | GamepadButtons.RightShoulder
      | GamepadButtons.LeftThumb;

    /// <summary>构成“动作示教段”的跑酷按键（不含平地 L3 快跑）</summary>
    private const GamepadButtons ParkourSegmentButtonMask =
        GamepadButtons.A
      | GamepadButtons.B
      | GamepadButtons.X
      | GamepadButtons.RightShoulder;

    private const float MaxValidFollowDistanceCm = 5500f;
    private const float LeaderTeleportResetCm = 480f;
    private const float DemoSampleSpacingCm = 32f;
    private const double DemoParkourSampleIntervalSec = 0.04;
    private const int MaxDemoSamples = 500;

    private const float EntryArriveRadiusXYCm = 62f;
    private const float EntryArriveRadiusZCm = 85f;
    private const float RunupLeadTimeSec = 0.20f;
    private const float RunupMaxDistCm = 85f;
    private const double SegmentIdleEndSec = 0.22;

    private const float HighClimbZThresholdCm = 55f;
    private const float HighClimbMaxXYCm = 460f;
    private const double BackstepDurationSec = 0.25;
    private const double FirstJumpHoldSec = 0.25;
    private const double ReleaseGapSec = 0.06;
    private const double SecondJumpHoldSec = 0.26;
    private const double AirDashPulseSec = 0.09;
    private const double MinCooldownSec = 0.32;
    private const double MaxCooldownSec = 0.75;

    // 领跑者 3D 示教轨迹缓冲
    private readonly List<DemoSample> _demoTrail = new(MaxDemoSamples + 8);
    private double _demoClock;
    private PlayerSlot? _recordedLeaderSlot;
    private bool _hasLastLeaderPos;
    private Vec3 _lastLeaderPos;
    private GamepadButtons _lastRecordedButtons;
    private bool _lastRecordedAirborne;
    private double _lastSampleTime;

    // 跟随播放游标与动作段复现状态
    private int _cursorIdx;
    private bool _isReplayingSegment;
    private int _replayEntryIdx;
    private int _replayExitIdx;
    private double _replayTime;
    private double _replayElapsedSec;

    // 通用跟随与兜底状态
    private bool _isMoving;
    private double _lastDirX = 1.0;
    private double _lastDirY;
    private bool _sprintLatched;
    private double _sprintCooldownSec;
    private double _sprintPulseSec;

    // 兜底高台二段跳状态机（无示教轨迹时自动接管）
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

    /// <summary>完全清空状态与示教历史（切人、暂停、同步模式或退出接管时调用）</summary>
    public void Reset()
    {
        _demoTrail.Clear();
        _demoClock = 0;
        _recordedLeaderSlot = null;
        _hasLastLeaderPos = false;
        _lastRecordedButtons = GamepadButtons.None;
        _lastRecordedAirborne = false;
        _lastSampleTime = 0;
        ResetPlaybackOnly();
    }

    /// <summary>开关 F2 跟随时调用：保留刚录制好的领跑示教轨迹，仅重置播放游标与运行态</summary>
    public void OnFollowToggled(bool enabled, WorldTrackingSnapshot? snapshot = null, PlayerSlot? followerSlot = null)
    {
        ResetPlaybackOnly();
        if (enabled && snapshot is { IsValid: true, IsPaused: false } && followerSlot.HasValue && _demoTrail.Count > 0)
        {
            _cursorIdx = FindBestStartCursorForFollower(snapshot.GetPose(followerSlot.Value).Position);
        }
    }

    private void ResetPlaybackOnly()
    {
        _cursorIdx = 0;
        _isReplayingSegment = false;
        _replayEntryIdx = 0;
        _replayExitIdx = 0;
        _replayTime = 0;
        _replayElapsedSec = 0;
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

    /// <summary>
    /// 被动持续录制领跑者的 3D 示范轨迹（即使 F2 尚未开启也会在后台记录最近几十秒的通关动作）。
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
            _demoTrail.Clear();
            _demoClock = 0;
            _cursorIdx = 0;
            _isReplayingSegment = false;
            _hasLastLeaderPos = false;
            _recordedLeaderSlot = leaderSlot;
        }

        _demoClock += dtSeconds;

        if (_hasLastLeaderPos && leader.Position.Distance3DTo(_lastLeaderPos) > LeaderTeleportResetCm)
        {
            _demoTrail.Clear();
            _cursorIdx = 0;
            _isReplayingSegment = false;
        }

        var maskedBtns = leaderButtons & LearnedButtonMask;
        bool isParkour = leader.IsAirborne || (maskedBtns & ParkourSegmentButtonMask) != GamepadButtons.None;

        // 将领跑者摇杆输入（基于领跑者自己的镜头朝向）换算为与视角无关的 3D 世界平面方向
        double yawRad = leader.CameraYawDegrees * (Math.PI / 180.0);
        double cosYaw = Math.Cos(yawRad);
        double sinYaw = Math.Sin(yawRad);
        // Forward = (cos, sin), Right = (-sin, cos)
        float worldDirX = (float)(leaderStickY * cosYaw - leaderStickX * sinYaw);
        float worldDirY = (float)(leaderStickY * sinYaw + leaderStickX * cosYaw);

        bool buttonEdge = maskedBtns != _lastRecordedButtons;
        bool airEdge = leader.IsAirborne != _lastRecordedAirborne;
        float movedFromLast = _demoTrail.Count > 0
            ? leader.Position.Distance3DTo(_demoTrail[^1].Position)
            : float.MaxValue;
        double sinceLast = _demoClock - _lastSampleTime;

        bool shouldRecord = _demoTrail.Count == 0
            || buttonEdge
            || airEdge
            || movedFromLast >= DemoSampleSpacingCm
            || (isParkour && sinceLast >= DemoParkourSampleIntervalSec);

        if (shouldRecord)
        {
            _demoTrail.Add(new DemoSample(
                _demoClock,
                leader.Position,
                worldDirX,
                worldDirY,
                maskedBtns,
                leader.IsAirborne,
                isParkour));

            _lastRecordedButtons = maskedBtns;
            _lastRecordedAirborne = leader.IsAirborne;
            _lastSampleTime = _demoClock;

            if (_demoTrail.Count > MaxDemoSamples)
            {
                int drop = _demoTrail.Count - MaxDemoSamples;
                _demoTrail.RemoveRange(0, drop);
                _cursorIdx = Math.Max(0, _cursorIdx - drop);
                _replayEntryIdx = Math.Max(0, _replayEntryIdx - drop);
                _replayExitIdx = Math.Max(0, _replayExitIdx - drop);
            }
        }

        _lastLeaderPos = leader.Position;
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
        if (dtSeconds <= 0)
            dtSeconds = 0.005;
        dtSeconds = Math.Min(dtSeconds, 0.1);

        if (!snapshot.IsValid || snapshot.IsPaused)
        {
            ResetPlaybackOnly();
            return FollowOutput.Neutral;
        }

        var leader = snapshot.GetPose(leaderSlot);
        var follower = snapshot.GetPose(followerSlot);

        if (leader.IsInCutscene || follower.IsInCutscene)
        {
            ResetPlaybackOnly();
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
            ResetPlaybackOnly();
            return FollowOutput.Neutral with { DistanceMeters = distMeters };
        }

        _sprintPulseSec = Math.Max(0, _sprintPulseSec - dtSeconds);
        _sprintCooldownSec = Math.Max(0, _sprintCooldownSec - dtSeconds);
        _weaveRemainingSec = Math.Max(0, _weaveRemainingSec - dtSeconds);

        double stopDistCm = Math.Clamp(targetDistanceMeters * 100.0, 80.0, 300.0);
        double startDistCm = stopDistCm + 35.0;
        bool hasHeightDiff = MathF.Abs(dzDirect) > HighClimbZThresholdCm;

        // 1. 若已在贴身范围内且同高度，且没有正在执行的动作复现，则平稳停步
        if (!_isReplayingSegment)
        {
            if (!_isMoving)
            {
                bool needMove = distXY > startDistCm || hasHeightDiff;
                if (!needMove)
                {
                    // 贴身静止时把游标同步到队尾，避免稍后回头重放旧动作
                    _cursorIdx = _demoTrail.Count;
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
                if (_cursorIdx >= _demoTrail.Count && _demoTrail.Count > 0)
                    _cursorIdx = FindBestStartCursorForFollower(follower.Position);
            }
            else if (distXY <= stopDistCm && MathF.Abs(dzDirect) <= 45f && _jumpPhase is JumpPhase.Idle or JumpPhase.Cooldown)
            {
                _cursorIdx = _demoTrail.Count;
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
        }

        // 2. 优先检查是否有「已录制领跑示教动作段」（跳墙 / 高箱二段跳 / 抓钩 / 蹲滑 / 冲刺跳）
        if (autoJump && _recordedLeaderSlot == leaderSlot && _demoTrail.Count >= 2)
        {
            if (_isReplayingSegment)
            {
                var replayOut = StepReplayActionSegment(dtSeconds, leader, follower, stopDistCm, distMeters, autoAlignCamera);
                if (replayOut.HasValue)
                    return replayOut.Value;
                // 动作段结束或需要重试，继续流转到下方导航
            }

            if (!_isReplayingSegment && TryFindNextParkourSegment(_cursorIdx, follower.Position, out int entryIdx, out int actStartIdx, out int exitIdx))
            {
                var exitNode = _demoTrail[exitIdx];
                bool exitIsCompleted = exitIdx < _demoTrail.Count - 1 || (!exitNode.IsParkourAction && !leader.IsAirborne);

                // 如果跟随者已经站在出口附近（已经跳过/爬上来了），直接推进游标跳过该动作段
                if (exitIsCompleted && follower.Position.Distance3DTo(exitNode.Position) < 95f)
                {
                    _cursorIdx = exitIdx + 1;
                }
                else if (TryMatchSegmentStartIndex(entryIdx, actStartIdx, follower.Position, out int matchedStartIdx))
                {
                    // 已到达助跑入口点或起跳点 → 立刻锁定并复现领跑者的完整示教动作段！
                    _isReplayingSegment = true;
                    _replayEntryIdx = matchedStartIdx;
                    _replayExitIdx = exitIdx;
                    _replayTime = _demoTrail[matchedStartIdx].Time;
                    _replayElapsedSec = 0;
                    _jumpPhase = JumpPhase.Idle;
                    _weaveRemainingSec = 0;

                    var replayOut = StepReplayActionSegment(dtSeconds, leader, follower, stopDistCm, distMeters, autoAlignCamera);
                    if (replayOut.HasValue)
                        return replayOut.Value;
                }
                else
                {
                    // 还没到起跳入口点 → 严格沿 3D 路径走到入口点（绝不提前乱跳或抄近道撞墙）
                    return StepApproachDemoPoint(
                        dtSeconds,
                        follower,
                        entryIdx,
                        distMeters,
                        autoJump,
                        autoAlignCamera);
                }
            }
        }

        // 3. 平地路径点跟随 或 无示教轨迹时的 3D 闭环直追（含高台二段跳兜底）
        return StepClosedLoopFallback(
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

    private FollowOutput? StepReplayActionSegment(
        double dtSeconds,
        CharacterPose leader,
        CharacterPose follower,
        double stopDistCm,
        double distMeters,
        bool autoAlignCamera)
    {
        if (_replayEntryIdx < 0 || _replayEntryIdx >= _demoTrail.Count)
        {
            _isReplayingSegment = false;
            return null;
        }

        // 动态延伸出口点（若领跑者正在实时爬墙/跳台，尾巴会实时增长）
        _replayExitIdx = Math.Clamp(ExtendSegmentExit(_replayEntryIdx, _replayExitIdx), _replayEntryIdx, _demoTrail.Count - 1);

        _replayTime += dtSeconds;
        _replayElapsedSec += dtSeconds;

        var exitNode = _demoTrail[_replayExitIdx];
        var cur = SampleTrailAtTime(_replayEntryIdx, _replayExitIdx, _replayTime);
        var lookAhead = SampleTrailAtTime(_replayEntryIdx, _replayExitIdx, _replayTime + 0.08);

        // 提前完成判定：已经跟到领跑者身边且落地
        if (follower.Position.Distance3DTo(leader.Position) <= stopDistCm && !follower.IsAirborne && _replayElapsedSec > 0.25)
        {
            _isReplayingSegment = false;
            _cursorIdx = _demoTrail.Count;
            return null;
        }

        // 正常播完该动作段（若领跑者仍在实时爬墙中，平滑贴紧实时尾部不反复进出）
        bool segmentFinalized = _replayExitIdx < _demoTrail.Count - 1
            || (!exitNode.IsParkourAction && !leader.IsAirborne);
        if (_replayTime >= exitNode.Time)
        {
            if (segmentFinalized || _replayTime >= exitNode.Time + 0.15)
            {
                _isReplayingSegment = false;
                _cursorIdx = Math.Min(_demoTrail.Count, _replayExitIdx + 1);
                return null;
            }
            _replayTime = exitNode.Time;
        }

        // 失误自救判定：若在攀爬/跳墙过程中滑落回底部（比示教高度低 > 135cm 且已落地），立刻中止并走回入口重试！
        if (_replayElapsedSec > 0.50
            && !follower.IsAirborne
            && cur.Position.Z - follower.Position.Z > 135f)
        {
            _isReplayingSegment = false;
            _cursorIdx = _replayEntryIdx;
            return null;
        }

        // 水平严重偏离（如被移动平台挤偏 > 320cm），中止并重新对齐入口
        if (_replayElapsedSec > 0.40 && follower.Position.Distance2DTo(cur.Position) > 320f)
        {
            _isReplayingSegment = false;
            _cursorIdx = _replayEntryIdx;
            return null;
        }

        // 混合「领跑者示范的世界推杆方向」+「实时 3D 位置误差闭环纠偏」
        float errX = lookAhead.Position.X - follower.Position.X;
        float errY = lookAhead.Position.Y - follower.Position.Y;
        float errDist = MathF.Sqrt(errX * errX + errY * errY);

        double corrWeight = Math.Clamp(errDist / 75.0, 0.0, 1.0);
        double corrX = errDist > 2f ? (errX / errDist) * corrWeight : 0.0;
        double corrY = errDist > 2f ? (errY / errDist) * corrWeight : 0.0;

        double wx = cur.WorldDirX * 0.78 + corrX * 0.62;
        double wy = cur.WorldDirY * 0.78 + corrY * 0.62;
        double wLen = Math.Sqrt(wx * wx + wy * wy);
        if (wLen > 1.0)
        {
            wx /= wLen;
            wy /= wLen;
        }
        else if (wLen > 0.08 && wLen < 0.55)
        {
            // 动作段内确保越过摇杆死区
            double boost = 0.55 / wLen;
            wx *= boost;
            wy *= boost;
        }

        var (lx, ly) = WorldVectorToFollowerStick(wx, wy, follower.CameraYawDegrees);

        short rx = 0;
        if (autoAlignCamera)
        {
            float aimX = lookAhead.Position.X - follower.Position.X;
            float aimY = lookAhead.Position.Y - follower.Position.Y;
            if (aimX * aimX + aimY * aimY > 900f)
                rx = ComputeCameraAlignStickX(aimX, aimY, follower.CameraYawDegrees);
        }

        return new FollowOutput(lx, ly, rx, 0, cur.Buttons, IsMoving: true, DistanceMeters: distMeters);
    }

    private FollowOutput StepApproachDemoPoint(
        double dtSeconds,
        CharacterPose follower,
        int entryIdx,
        double distMeters,
        bool autoJump,
        bool autoAlignCamera)
    {
        // 在到达入口点之前，沿 [_cursorIdx .. entryIdx] 之间的平地路点平滑走过去（防穿墙抄近道）
        while (_cursorIdx < entryIdx)
        {
            var pt = _demoTrail[_cursorIdx];
            if (follower.Position.Distance2DTo(pt.Position) <= 75f
                && MathF.Abs(follower.Position.Z - pt.Position.Z) <= 90f)
            {
                _cursorIdx++;
            }
            else
            {
                break;
            }
        }

        // 若跟随者已经很接近入口点或后面的平地点，跳过前面的绕远点
        int targetIdx = _cursorIdx < entryIdx ? _cursorIdx : entryIdx;
        for (int i = entryIdx; i > targetIdx; i--)
        {
            var pt = _demoTrail[i];
            if (follower.Position.Distance2DTo(pt.Position) < 140f
                && MathF.Abs(follower.Position.Z - pt.Position.Z) < 85f)
            {
                targetIdx = i;
                _cursorIdx = i;
                break;
            }
        }

        var targetPos = _demoTrail[targetIdx].Position;
        float tx = targetPos.X - follower.Position.X;
        float ty = targetPos.Y - follower.Position.Y;
        float tz = targetPos.Z - follower.Position.Z;
        float tDistXY = MathF.Sqrt(tx * tx + ty * ty);

        double dirX = tDistXY > 5f ? tx / tDistXY : _lastDirX;
        double dirY = tDistXY > 5f ? ty / tDistXY : _lastDirY;
        if (tDistXY > 5f) { _lastDirX = dirX; _lastDirY = dirY; }

        // 走向起跳入口的路上若遇小台阶卡住，仍允许单跳脱困
        bool flatStuck = UpdateFlatStuckDetector(dtSeconds, follower, enabled: autoJump && _jumpPhase == JumpPhase.Idle);
        var (jumpBtns, backstep) = autoJump
            ? StepFallbackJumpStateMachine(dtSeconds, follower, tDistXY, tz, isHighClimb: tz > HighClimbZThresholdCm && tDistXY < HighClimbMaxXYCm, flatStuck)
            : (GamepadButtons.None, false);

        double steerX = backstep ? -dirX : dirX;
        double steerY = backstep ? -dirY : dirY;
        if (!backstep && _weaveRemainingSec > 0 && tz <= HighClimbZThresholdCm)
            (steerX, steerY) = Rotate2D(steerX, steerY, _weaveSign * 48.0);

        double throttle = targetIdx == entryIdx
            ? Math.Clamp(0.55 + (tDistXY / 120.0) * 0.45, 0.55, 1.0)
            : 1.0;

        var (lx, ly) = WorldVectorToFollowerStick(steerX * throttle, steerY * throttle, follower.CameraYawDegrees);
        short rx = autoAlignCamera && tDistXY > 30f
            ? ComputeCameraAlignStickX(tx, ty, follower.CameraYawDegrees)
            : (short)0;

        GamepadButtons btns = jumpBtns;
        if (tDistXY > 340f && !follower.IsAirborne && _jumpPhase == JumpPhase.Idle && _sprintCooldownSec <= 0 && !_sprintLatched)
        {
            _sprintPulseSec = 0.085;
            _sprintCooldownSec = 2.6;
            _sprintLatched = true;
        }
        if (_sprintPulseSec > 0) btns |= GamepadButtons.LeftThumb;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters);
    }

    private FollowOutput StepClosedLoopFallback(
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

        // 远距平地沿已录制的平地路点拐弯（带近距直追与抄近道裁剪）
        Vec3 targetPos = leader.Position;
        bool usingFlatTrail = false;
        if (!isHighClimb && distXY >= 220f && _cursorIdx < _demoTrail.Count)
        {
            while (_cursorIdx < _demoTrail.Count)
            {
                var pt = _demoTrail[_cursorIdx];
                float dPt = follower.Position.Distance2DTo(pt.Position);
                if (dPt <= 95f || (distXY <= dPt + 40f && MathF.Abs(dzDirect) <= 95f))
                    _cursorIdx++;
                else
                    break;
            }

            if (_cursorIdx < _demoTrail.Count)
            {
                targetPos = _demoTrail[_cursorIdx].Position;
                usingFlatTrail = true;
            }
        }
        else if (!isHighClimb && distXY < 220f)
        {
            _cursorIdx = _demoTrail.Count;
        }

        float tx = targetPos.X - follower.Position.X;
        float ty = targetPos.Y - follower.Position.Y;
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

        bool flatStuckTriggered = UpdateFlatStuckDetector(
            dtSeconds,
            follower,
            enabled: autoJump && !isHighClimb && _jumpPhase == JumpPhase.Idle);

        if (isHighClimb)
        {
            _weaveRemainingSec = 0;
            _flatStuckCount = 0;
        }

        GamepadButtons jumpBtns = GamepadButtons.None;
        bool backstepping = false;
        if (autoJump)
        {
            (jumpBtns, backstepping) = StepFallbackJumpStateMachine(
                dtSeconds,
                follower,
                distXY,
                dzDirect,
                isHighClimb,
                flatStuckTriggered);
        }
        else
        {
            _jumpPhase = JumpPhase.Idle;
            _climbFailCount = 0;
        }

        double throttle;
        if (isHighClimb || hasHeightDiff || usingFlatTrail || _jumpPhase is not (JumpPhase.Idle or JumpPhase.Cooldown))
        {
            throttle = 1.0;
        }
        else
        {
            double excess = Math.Max(0.0, distXY - stopDistCm);
            throttle = Math.Clamp(0.48 + (excess / 130.0) * 0.52, 0.48, 1.0);
        }

        double steerX = backstepping ? -dirX : dirX;
        double steerY = backstepping ? -dirY : dirY;
        if (!backstepping && _weaveRemainingSec > 0 && !isHighClimb)
            (steerX, steerY) = Rotate2D(steerX, steerY, _weaveSign * 48.0);

        short lx = 0;
        short ly = 0;
        if (tDistXY > 5f || backstepping || _jumpPhase is JumpPhase.FirstJumpHold or JumpPhase.ReleaseGap or JumpPhase.SecondJumpHold or JumpPhase.AirDashPulse)
        {
            (lx, ly) = WorldVectorToFollowerStick(steerX * throttle, steerY * throttle, follower.CameraYawDegrees);
        }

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

        short rx = 0;
        if (autoAlignCamera && (distXY > stopDistCm + 20.0 || isHighClimb) && tDistXY > 30f)
            rx = ComputeCameraAlignStickX(tx, ty, follower.CameraYawDegrees);

        GamepadButtons btns = jumpBtns;
        if (_sprintPulseSec > 0) btns |= GamepadButtons.LeftThumb;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters);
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

    private (GamepadButtons Buttons, bool IsBackstepping) StepFallbackJumpStateMachine(
        double dtSeconds,
        CharacterPose follower,
        float distXY,
        float dzDirect,
        bool isHighClimb,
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
                if (dzDirect <= 20f && !follower.IsAirborne && _jumpPhaseElapsedSec >= 0.08)
                {
                    _climbFailCount = 0;
                    _jumpPhase = JumpPhase.Cooldown;
                    _jumpPhaseElapsedSec = 0;
                    return (GamepadButtons.None, false);
                }

                if (_jumpPhaseElapsedSec >= SecondJumpHoldSec)
                {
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

    private bool TryMatchSegmentStartIndex(int entryIdx, int actStartIdx, Vec3 followerPos, out int matchedIdx)
    {
        matchedIdx = -1;
        float bestDist = float.MaxValue;
        for (int i = entryIdx; i <= actStartIdx; i++)
        {
            var pos = _demoTrail[i].Position;
            float dXY = followerPos.Distance2DTo(pos);
            float dZ = MathF.Abs(followerPos.Z - pos.Z);
            if (dXY <= EntryArriveRadiusXYCm && dZ <= EntryArriveRadiusZCm && dXY < bestDist)
            {
                bestDist = dXY;
                matchedIdx = i;
            }
        }
        return matchedIdx >= 0;
    }

    private bool TryFindNextParkourSegment(int startFrom, Vec3 followerPos, out int entryIdx, out int actStartIdx, out int exitIdx)
    {
        entryIdx = -1;
        actStartIdx = -1;
        exitIdx = -1;
        int start = Math.Clamp(startFrom, 0, _demoTrail.Count);

        int actStart = -1;
        for (int i = start; i < _demoTrail.Count; i++)
        {
            if (_demoTrail[i].IsParkourAction)
            {
                actStart = i;
                break;
            }
        }

        if (actStart < 0)
            return false;

        actStartIdx = actStart;

        // 向前留出短暂地面助跑段（最多 0.20s / 85cm），让起跳带自然初速度
        entryIdx = actStart;
        double actTime = _demoTrail[actStart].Time;
        var actPos = _demoTrail[actStart].Position;
        int minRunupIdx = Math.Max(0, start - 3);
        for (int i = actStart - 1; i >= minRunupIdx; i--)
        {
            var prev = _demoTrail[i];
            if (prev.IsParkourAction) break;
            if (actTime - prev.Time > RunupLeadTimeSec) break;
            if (prev.Position.Distance2DTo(actPos) > RunupMaxDistCm) break;
            entryIdx = i;
        }

        exitIdx = ExtendSegmentExit(actStart, actStart);

        // 若动作段入口比跟随者当前高出太多（如超过 260cm，说明录到的只是空中残段），放弃该段走兜底爬高
        if (_demoTrail[entryIdx].Position.Z - followerPos.Z > 260f)
            return false;

        return true;
    }

    private int ExtendSegmentExit(int actStart, int currentExit)
    {
        int i = Math.Max(actStart, currentExit);
        double calmStartTime = -1;

        for (; i < _demoTrail.Count; i++)
        {
            var s = _demoTrail[i];
            if (s.IsParkourAction)
            {
                calmStartTime = -1;
            }
            else
            {
                if (calmStartTime < 0)
                    calmStartTime = s.Time;
                if (s.Time - calmStartTime >= SegmentIdleEndSec)
                    return i;
            }
        }

        return _demoTrail.Count - 1;
    }

    private int FindBestStartCursorForFollower(Vec3 followerPos)
    {
        if (_demoTrail.Count == 0) return 0;

        int bestIdx = 0;
        float bestDist = float.MaxValue;
        for (int i = 0; i < _demoTrail.Count; i++)
        {
            var s = _demoTrail[i];
            // 优先匹配地面点，避免把游标直接落在半空中
            float d = followerPos.Distance3DTo(s.Position) + (s.IsAirborne ? 120f : 0f);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }

        // 若最近点刚好在某动作段中后段，回退到该动作段入口，完整复现动作
        if (_demoTrail[bestIdx].IsParkourAction)
        {
            while (bestIdx > 0 && _demoTrail[bestIdx - 1].IsParkourAction)
                bestIdx--;
            if (bestIdx > 0) bestIdx--;
        }

        return bestIdx;
    }

    private DemoSample SampleTrailAtTime(int startIdx, int endIdx, double time)
    {
        if (time <= _demoTrail[startIdx].Time) return _demoTrail[startIdx];
        if (time >= _demoTrail[endIdx].Time) return _demoTrail[endIdx];

        int idx = startIdx;
        while (idx < endIdx && _demoTrail[idx + 1].Time <= time)
            idx++;

        var a = _demoTrail[idx];
        if (idx >= endIdx) return a;

        var b = _demoTrail[idx + 1];
        double span = b.Time - a.Time;
        float alpha = span > 1e-5 ? (float)Math.Clamp((time - a.Time) / span, 0.0, 1.0) : 0f;

        var interpPos = new Vec3(
            a.Position.X + (b.Position.X - a.Position.X) * alpha,
            a.Position.Y + (b.Position.Y - a.Position.Y) * alpha,
            a.Position.Z + (b.Position.Z - a.Position.Z) * alpha);

        // 按键状态与世界推杆方向严格沿用区段起点的离散示教态，避免在按下/松手边沿被插值模糊
        return a with { Position = interpPos };
    }

    private static (short LX, short LY) WorldVectorToFollowerStick(double wx, double wy, float followerYawDeg)
    {
        double yawRad = followerYawDeg * (Math.PI / 180.0);
        double cosYaw = Math.Cos(yawRad);
        double sinYaw = Math.Sin(yawRad);

        // UE4 左手 Z-up：Forward = (cos, sin), Right = (-sin, cos)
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
