namespace ItTakesOneController.Core;

/// <summary>
/// 1. 延迟镜像跟跑缓冲队列（外置版“AI 自动跟随队友”）：
///    记录主角色的移动与平台动作，经过指定延迟（默认 0.55s）后精准回放给副角色。
/// </summary>
public sealed class DelayedFollowBuffer
{
    private readonly record struct Sample(double Time, MoveDirections Move, GamepadButtons Buttons);

    private readonly Queue<Sample> _queue = new();
    private double _clock;
    private MoveDirections _currentMove;
    private GamepadButtons _currentButtons;

    /// <summary>仅跟跑平台移动高频动作，不把主技能/暂停等容易误伤的按键同步过去</summary>
    private const GamepadButtons FollowableButtonMask =
        GamepadButtons.A | GamepadButtons.B | GamepadButtons.X | GamepadButtons.RightShoulder | GamepadButtons.LeftThumb;

    public void Reset()
    {
        _queue.Clear();
        _clock = 0;
        _currentMove = MoveDirections.None;
        _currentButtons = GamepadButtons.None;
    }

    public (MoveDirections Move, GamepadButtons Buttons) Step(
        double dtSeconds,
        double delaySeconds,
        MoveDirections leaderMove,
        GamepadButtons leaderButtons)
    {
        _clock += dtSeconds;
        delaySeconds = Math.Clamp(delaySeconds, 0.15, 2.0);

        _queue.Enqueue(new Sample(_clock, leaderMove, leaderButtons & FollowableButtonMask));

        double playbackTime = _clock - delaySeconds;
        while (_queue.Count > 0 && _queue.Peek().Time <= playbackTime)
        {
            var s = _queue.Dequeue();
            _currentMove = s.Move;
            _currentButtons = s.Buttons;
        }

        // 防御性限流（极端暂停情况下队列不会无限增长）
        while (_queue.Count > 1500)
        {
            _queue.Dequeue();
        }

        return (_currentMove, _currentButtons);
    }
}

/// <summary>
/// 2. 动作录制与回放器（外置版“Puzzle Assist 解谜助手”）：
///    高精度记录当前角色的一段走位与按键操作（最多 30 秒），切人后可单次或循环回放给副角色执行。
/// </summary>
public sealed class ActionMacroRecorder
{
    private readonly record struct MacroFrame(double ElapsedSeconds, MoveDirections Move, GamepadButtons Buttons);

    private const double MaxRecordSeconds = 30.0;
    private readonly List<MacroFrame> _frames = [];

    private bool _isRecording;
    private bool _isPlaying;
    private bool _isLooping;
    private PlayerSlot _targetSlot = PlayerSlot.Player1;
    private double _recordClock;
    private double _playClock;
    private int _playIndex;

    public bool IsRecording => _isRecording;
    public bool IsPlaying => _isPlaying;
    public bool IsLooping => _isLooping;
    public PlayerSlot TargetSlot => _targetSlot;
    public int FrameCount => _frames.Count;
    public double RecordedDurationSeconds => _frames.Count > 0 ? _frames[^1].ElapsedSeconds : 0;

    public void StartRecording(PlayerSlot sourceSlot)
    {
        _frames.Clear();
        _isPlaying = false;
        _isLooping = false;
        _isRecording = true;
        _targetSlot = sourceSlot;
        _recordClock = 0;
    }

    public void StopRecording()
    {
        _isRecording = false;
    }

    public bool StartPlayback(PlayerSlot targetSlot, bool loop)
    {
        if (_frames.Count == 0)
            return false;

        _isRecording = false;
        _targetSlot = targetSlot;
        _isPlaying = true;
        _isLooping = loop;
        _playClock = 0;
        _playIndex = 0;
        return true;
    }

    public void StopPlayback()
    {
        _isPlaying = false;
        _isLooping = false;
        _playClock = 0;
        _playIndex = 0;
    }

    public void Clear()
    {
        _isRecording = false;
        StopPlayback();
        _frames.Clear();
    }

    public void RecordFrame(double dtSeconds, MoveDirections move, GamepadButtons buttons)
    {
        if (!_isRecording) return;

        _recordClock += dtSeconds;
        _frames.Add(new MacroFrame(_recordClock, move, buttons));

        if (_recordClock >= MaxRecordSeconds)
        {
            _isRecording = false;
        }
    }

    public (bool Active, PlayerSlot Slot, MoveDirections Move, GamepadButtons Buttons) StepPlayback(double dtSeconds)
    {
        if (!_isPlaying || _frames.Count == 0)
            return (false, _targetSlot, MoveDirections.None, GamepadButtons.None);

        _playClock += dtSeconds;
        double total = _frames[^1].ElapsedSeconds;

        if (total <= 0.001)
        {
            StopPlayback();
            return (false, _targetSlot, MoveDirections.None, GamepadButtons.None);
        }

        if (_playClock > total)
        {
            if (_isLooping)
            {
                _playClock %= total;
                _playIndex = 0;
            }
            else
            {
                StopPlayback();
                return (false, _targetSlot, MoveDirections.None, GamepadButtons.None);
            }
        }

        while (_playIndex + 1 < _frames.Count && _frames[_playIndex + 1].ElapsedSeconds <= _playClock)
        {
            _playIndex++;
        }

        var f = _frames[_playIndex];
        return (true, _targetSlot, f.Move, f.Buttons);
    }

    public MacroTelemetrySnapshot GetSnapshot() => new(
        _isRecording,
        _isPlaying,
        _isLooping,
        _targetSlot,
        RecordedDurationSeconds,
        _frames.Count);
}

/// <summary>
/// 3. 一键双人 0ms 精准同步小连招（专治窗口期极短的双人同步开关/臀压/互找队友）。
/// </summary>
public sealed class SyncComboRunner
{
    private SyncComboKind? _activeKind;
    private double _elapsed;

    public string? ActiveComboName => _activeKind switch
    {
        SyncComboKind.SyncInteract => "同步互动 (Y)",
        SyncComboKind.SyncGroundPound => "同步跳砸 (A→B)",
        SyncComboKind.SyncFindPartner => "双方互找 (R3)",
        _ => null
    };

    public void Trigger(SyncComboKind kind)
    {
        _activeKind = kind;
        _elapsed = 0;
    }

    public void Cancel()
    {
        _activeKind = null;
        _elapsed = 0;
    }

    public GamepadButtons Step(double dtSeconds)
    {
        if (_activeKind is null)
            return GamepadButtons.None;

        _elapsed += dtSeconds;

        switch (_activeKind.Value)
        {
            case SyncComboKind.SyncInteract:
                // 双柄同时按住 Y 键 240ms，足够稳定触发任何双人拉闸/双按钮判定
                if (_elapsed <= 0.24) return GamepadButtons.Y;
                _activeKind = null;
                return GamepadButtons.None;

            case SyncComboKind.SyncGroundPound:
                // 0~110ms: 双柄同时起跳 (A)；150~330ms: 双柄同时空中下砸 (B)
                if (_elapsed <= 0.11) return GamepadButtons.A;
                if (_elapsed < 0.15) return GamepadButtons.None;
                if (_elapsed <= 0.33) return GamepadButtons.B;
                _activeKind = null;
                return GamepadButtons.None;

            case SyncComboKind.SyncFindPartner:
                // 双柄同时按下 R3 200ms，双方视角同时转向对方位置
                if (_elapsed <= 0.20) return GamepadButtons.RightThumb;
                _activeKind = null;
                return GamepadButtons.None;

            default:
                _activeKind = null;
                return GamepadButtons.None;
        }
    }
}
