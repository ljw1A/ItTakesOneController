namespace ItTakesOneController.Core;

/// <summary>
/// 高精度动作轨迹延迟跟随队列（200Hz 时间戳缓冲）：
/// 记录领跑角色的移动方向、平台动作（跳/冲/蹲砸/抓钩/快跑）与 3D 视角转向轨迹，
/// 按可调延迟时间平滑复刻给另一名角色，实现自然的角色跟随。
/// </summary>
public sealed class CharacterFollowBuffer
{
    public readonly record struct FollowOutput(
        MoveDirections Move,
        GamepadButtons Buttons,
        short RightThumbX,
        short RightThumbY)
    {
        public static FollowOutput Neutral => new(MoveDirections.None, GamepadButtons.None, 0, 0);
    }

    private readonly record struct TimestampedSample(double Time, FollowOutput Output);

    /// <summary>仅复刻移动与平台跑酷动作，避免跟随者误放主副技能或触发菜单</summary>
    private const GamepadButtons FollowableButtonMask =
        GamepadButtons.A
      | GamepadButtons.B
      | GamepadButtons.X
      | GamepadButtons.RightShoulder
      | GamepadButtons.LeftThumb;

    private readonly Queue<TimestampedSample> _queue = new();
    private double _clock;
    private FollowOutput _current = FollowOutput.Neutral;

    public void Reset()
    {
        _queue.Clear();
        _clock = 0;
        _current = FollowOutput.Neutral;
    }

    public FollowOutput Step(
        double dtSeconds,
        double delaySeconds,
        bool followCamera,
        MoveDirections leaderMove,
        GamepadButtons leaderButtons,
        short leaderRightX,
        short leaderRightY)
    {
        if (dtSeconds <= 0)
            return ApplyCameraOption(_current, followCamera);

        _clock += dtSeconds;
        double clampedDelay = Math.Clamp(delaySeconds, 0.15, 1.50);

        var sample = new FollowOutput(
            leaderMove,
            leaderButtons & FollowableButtonMask,
            leaderRightX,
            leaderRightY);

        _queue.Enqueue(new TimestampedSample(_clock, sample));

        double playbackTime = _clock - clampedDelay;
        while (_queue.Count > 0 && _queue.Peek().Time <= playbackTime)
        {
            _current = _queue.Dequeue().Output;
        }

        // 防御性限流，避免极端卡顿下队列无限增长
        while (_queue.Count > 2000)
        {
            _queue.Dequeue();
        }

        return ApplyCameraOption(_current, followCamera);
    }

    private static FollowOutput ApplyCameraOption(FollowOutput output, bool followCamera)
        => followCamera ? output : output with { RightThumbX = 0, RightThumbY = 0 };
}
