namespace ItTakesOneController.Core;

/// <summary>
/// 200Hz 3D 坐标闭环贴身跟随控制器：
/// - 实时计算领跑者与跟随者的 3D 坐标差，并投影到跟随者当前渲染相机坐标系（支持 3D/固定/俯视/横版所有镜头）
/// - 滞回区间 + 比例减速停靠，贴身不抖动、不来回画圈
/// - 空间面包屑路径点拐弯绕柱 + 抄近道自动裁剪
/// - 自动疾跑（L3）、高差/跳点/卡墙自动跳跃（A）及二段跳、连续卡阻微偏航绕障、平滑视角对准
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

    private const float MaxValidFollowDistanceCm = 5500f;  // >55m 视为切场景/分离区域，安全停步
    private const float LeaderTeleportResetCm = 450f;
    private const float BreadcrumbSpacingCm = 65f;
    private const float BreadcrumbReachRadiusCm = 95f;
    private const float DirectPursuitRadiusCm = 220f;
    private const int MaxBreadcrumbs = 30;

    private readonly List<Breadcrumb> _breadcrumbs = new(MaxBreadcrumbs + 2);
    private bool _hasLastLeaderPos;
    private Vec3 _lastLeaderPos;
    private bool _lastLeaderAirborne;

    private bool _isMoving;
    private bool _sprintLatched;
    private double _sprintCooldownSec;
    private double _sprintPulseSec;

    private double _jumpPulseSec;
    private double _jumpCooldownSec;
    private bool _doubleJumpUsed;

    private bool _hasStuckAnchor;
    private Vec3 _stuckAnchorPos;
    private double _stuckWatchSec;
    private int _stuckCount;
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
        _jumpPulseSec = 0;
        _jumpCooldownSec = 0;
        _doubleJumpUsed = false;
        _hasStuckAnchor = false;
        _stuckWatchSec = 0;
        _stuckCount = 0;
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

        // 检测领跑者大位移瞬移/复活，清空旧路径点
        if (_hasLastLeaderPos && leader.Position.Distance3DTo(_lastLeaderPos) > LeaderTeleportResetCm)
        {
            _breadcrumbs.Clear();
        }

        UpdateBreadcrumbs(leader, follower, distXY, dzDirect);
        _lastLeaderPos = leader.Position;
        _lastLeaderAirborne = leader.IsAirborne;
        _hasLastLeaderPos = true;

        // 计时器递减
        _jumpPulseSec = Math.Max(0, _jumpPulseSec - dtSeconds);
        _jumpCooldownSec = Math.Max(0, _jumpCooldownSec - dtSeconds);
        _sprintPulseSec = Math.Max(0, _sprintPulseSec - dtSeconds);
        _sprintCooldownSec = Math.Max(0, _sprintCooldownSec - dtSeconds);
        _weaveRemainingSec = Math.Max(0, _weaveRemainingSec - dtSeconds);

        if (!follower.IsAirborne)
            _doubleJumpUsed = false;

        // 滞回区间：进入目标距离内平稳停步，超出目标 + 35cm 重新跟进，彻底消除边缘抖动
        double stopDistCm = Math.Clamp(targetDistanceMeters * 100.0, 80.0, 300.0);
        double startDistCm = stopDistCm + 35.0;

        if (!_isMoving)
        {
            bool needMove = distXY > startDistCm
                || (MathF.Abs(dzDirect) > 75f && distXY > stopDistCm * 0.70);
            if (!needMove)
            {
                _sprintLatched = false;
                _hasStuckAnchor = false;
                _stuckWatchSec = 0;
                _stuckCount = 0;
                return FollowOutput.Neutral with { DistanceMeters = distMeters };
            }

            _isMoving = true;
            _hasStuckAnchor = true;
            _stuckAnchorPos = follower.Position;
            _stuckWatchSec = 0;
            _stuckCount = 0;
        }
        else if (distXY <= stopDistCm && MathF.Abs(dzDirect) <= 65f)
        {
            _isMoving = false;
            _sprintLatched = false;
            _hasStuckAnchor = false;
            _stuckWatchSec = 0;
            _stuckCount = 0;
            _weaveRemainingSec = 0;
            return FollowOutput.Neutral with { DistanceMeters = distMeters };
        }

        // 选择追击点：近距直追领跑者，远距沿领跑者路径点顺畅绕弯
        bool usingBreadcrumb = _breadcrumbs.Count > 0 && distXY >= DirectPursuitRadiusCm;
        var activeTarget = usingBreadcrumb ? _breadcrumbs[0] : new Breadcrumb(leader.Position, false);

        float tx = activeTarget.Position.X - follower.Position.X;
        float ty = activeTarget.Position.Y - follower.Position.Y;
        float tDistXY = MathF.Sqrt(tx * tx + ty * ty);

        double throttle;
        if (usingBreadcrumb)
        {
            throttle = 1.0;
        }
        else
        {
            double excess = Math.Max(0.0, distXY - stopDistCm);
            // 距停靠点 1.3m 内平滑降速，最低保持 0.48 以稳健越过游戏左摇杆死区
            throttle = Math.Clamp(0.48 + (excess / 130.0) * 0.52, 0.48, 1.0);
        }

        short lx = 0;
        short ly = 0;
        if (tDistXY > 5f)
        {
            double dirX = tx / tDistXY;
            double dirY = ty / tDistXY;

            // 连续卡墙时叠加 48° 侧向绕障角
            if (_weaveRemainingSec > 0)
            {
                double weaveRad = _weaveSign * (48.0 * Math.PI / 180.0);
                double cw = Math.Cos(weaveRad);
                double sw = Math.Sin(weaveRad);
                double rxDir = dirX * cw - dirY * sw;
                double ryDir = dirX * sw + dirY * cw;
                dirX = rxDir;
                dirY = ryDir;
            }

            // UE4 左手 Z-up 相机水平基向量：
            // Forward = (cos yaw, sin yaw), Right = (-sin yaw, cos yaw)
            double yawRad = follower.CameraYawDegrees * (Math.PI / 180.0);
            double cosYaw = Math.Cos(yawRad);
            double sinYaw = Math.Sin(yawRad);

            double forward = dirX * cosYaw + dirY * sinYaw;
            double right = -dirX * sinYaw + dirY * cosYaw;

            lx = MouseToStickConverter.ToShortAxis(right * throttle);
            ly = MouseToStickConverter.ToShortAxis(forward * throttle);
        }

        // 远距追赶自动触发 L3 疾跑（短脉冲防重复切换回慢走）
        if (distXY > Math.Max(320.0, stopDistCm + 180.0)
            && !follower.IsAirborne
            && _stuckCount == 0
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

        // 自动跳跃：领跑跳点 / 台阶高差（含二段跳） / 卡墙脱困
        if (autoJump)
        {
            bool wantJump = false;

            // 1. 到达领跑者起跳面包屑点
            if (usingBreadcrumb && activeTarget.IsJumpPoint && tDistXY < 95f && !follower.IsAirborne)
            {
                wantJump = true;
            }

            // 2. 领跑者在明显高处（爬台阶/上台子）
            if (!wantJump && dzDirect > 55f && distXY < 420f)
            {
                if (!follower.IsAirborne)
                {
                    wantJump = true;
                }
                else if (follower.AirTimeSeconds is >= 0.16f and <= 0.55f
                         && dzDirect > 90f
                         && !_doubleJumpUsed)
                {
                    wantJump = true;
                    _doubleJumpUsed = true;
                }
            }

            // 3. 卡墙 / 卡台阶监测（全速推杆 0.38s 水平位移 < 18cm）
            if (throttle >= 0.55 && !follower.IsAirborne)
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
                            _stuckCount++;
                            wantJump = true;
                            if (_stuckCount >= 2)
                            {
                                _weaveRemainingSec = 0.45;
                                _weaveSign = -_weaveSign;
                            }
                        }
                        else
                        {
                            _stuckCount = 0;
                        }
                    }
                }
            }
            else
            {
                _stuckWatchSec = 0;
                if (follower.IsAirborne)
                    _hasStuckAnchor = false;
            }

            if (wantJump && _jumpCooldownSec <= 0)
            {
                _jumpPulseSec = 0.11;
                _jumpCooldownSec = follower.IsAirborne ? 0.30 : 0.52;
            }
        }

        // 平滑旋转跟随者副视角朝向目标（仅在行进中且偏角 > 20° 时轻推右摇杆 X）
        short rx = 0;
        if (autoAlignCamera && distXY > stopDistCm + 20.0 && tDistXY > 30f)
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

        GamepadButtons btns = GamepadButtons.None;
        if (_jumpPulseSec > 0) btns |= GamepadButtons.A;
        if (_sprintPulseSec > 0) btns |= GamepadButtons.LeftThumb;

        return new FollowOutput(lx, ly, rx, 0, btns, IsMoving: true, DistanceMeters: distMeters);
    }

    private void UpdateBreadcrumbs(CharacterPose leader, CharacterPose follower, float distXY, float dzDirect)
    {
        // 近距离同高度直接贴身直追，不绕历史点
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

        // 裁剪已到达的路径点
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

        // 抄近道裁剪 1：若领跑者本身已经比队头旧路径点更近（如领跑者绕弧、折返），丢弃旧路径点直接追领跑者
        while (_breadcrumbs.Count > 0)
        {
            float distToHead = follower.Position.Distance2DTo(_breadcrumbs[0].Position);
            if (distXY <= distToHead + 40f && MathF.Abs(dzDirect) <= 95f)
                _breadcrumbs.RemoveAt(0);
            else
                break;
        }

        // 抄近道裁剪 2：若跟随者离后面的某个路径点已经足够近（<150cm），跳过前面绕远的点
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
