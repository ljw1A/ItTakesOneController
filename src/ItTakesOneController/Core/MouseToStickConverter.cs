using ItTakesOneController.Config;

namespace ItTakesOneController.Core;

/// <summary>
/// 将鼠标相对位移 (dx, dy) 转换为丝滑、跟手的 Xbox 360 右摇杆坐标 (-32768 ~ 32767)。
/// 特性：高精时间步速度归一化 + EMA 平滑 + 反死区补偿 + 响应曲线 + 瞄准自动降敏 + 快速止停归零。
/// </summary>
public sealed class MouseToStickConverter
{
    private double _smoothedVx;
    private double _smoothedVy;
    private double _idleSeconds;

    /// <summary>将单位秒内多少像素/计数映射为满偏摇杆 (1.0) 的基准速度</summary>
    private const double BaseFullDeflectionCountsPerSecond = 2100.0;

    /// <summary>低于该速度阈值视为鼠标静止</summary>
    private const double StopSpeedThreshold = 12.0;

    public void Reset()
    {
        _smoothedVx = 0;
        _smoothedVy = 0;
        _idleSeconds = 0;
    }

    public (short X, short Y) Update(
        int deltaX,
        int deltaY,
        double dtSeconds,
        AppSettings settings,
        bool isAiming,
        double? sensitivityOverride = null)
    {
        if (dtSeconds <= 0.0001)
            dtSeconds = 0.005;
        if (dtSeconds > 0.05)
            dtSeconds = 0.05;

        double rawVx = deltaX / dtSeconds;
        double rawVy = deltaY / dtSeconds;

        if (deltaX == 0 && deltaY == 0)
        {
            _idleSeconds += dtSeconds;
            // 鼠标停止后迅速衰减归零，避免镜头拖尾漂移
            double decay = Math.Exp(-dtSeconds * 42.0);
            _smoothedVx *= decay;
            _smoothedVy *= decay;

            if (_idleSeconds > 0.045 || Math.Sqrt(_smoothedVx * _smoothedVx + _smoothedVy * _smoothedVy) < StopSpeedThreshold)
            {
                _smoothedVx = 0;
                _smoothedVy = 0;
                return (0, 0);
            }
        }
        else
        {
            _idleSeconds = 0;
            // 与帧率无关的指数滑动平均，消除单帧回报率抖动
            double alpha = 1.0 - Math.Pow(1.0 - Math.Clamp(settings.MouseSmoothing, 0.15, 0.90), dtSeconds / 0.005);
            _smoothedVx += (rawVx - _smoothedVx) * alpha;
            _smoothedVy += (rawVy - _smoothedVy) * alpha;
        }

        double speed = Math.Sqrt(_smoothedVx * _smoothedVx + _smoothedVy * _smoothedVy);
        if (speed < StopSpeedThreshold)
            return (0, 0);

        double baseSens = sensitivityOverride ?? settings.MouseSensitivity;
        double sens = baseSens * (isAiming ? settings.AimSensitivityMultiplier : 1.0);
        double normalized = Math.Clamp((speed * sens) / BaseFullDeflectionCountsPerSecond, 0.0, 1.0);

        // 非线性响应曲线 + 反死区补偿（越过 UE4 手柄内置死区，保证轻动鼠标立刻转头）
        double curved = Math.Pow(normalized, settings.ResponseExponent);
        double antiDeadzone = Math.Clamp(settings.AntiDeadzone, 0.0, 0.35);
        double magnitude = antiDeadzone + curved * (1.0 - antiDeadzone);
        magnitude = Math.Clamp(magnitude, 0.0, 1.0);

        double dirX = _smoothedVx / speed;
        // Windows 屏幕 Y 向下为正，Xbox 摇杆 Y 向上为正
        double dirY = (settings.InvertY ? 1.0 : -1.0) * (_smoothedVy / speed);

        short stickX = ToShortAxis(dirX * magnitude);
        short stickY = ToShortAxis(dirY * magnitude);
        return (stickX, stickY);
    }

    public static short ToShortAxis(double value)
    {
        double clamped = Math.Clamp(value, -1.0, 1.0);
        int scaled = (int)Math.Round(clamped * 32767.0);
        return (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
    }
}
