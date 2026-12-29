using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace ItTakesOneController.Core;

public interface IVirtualGamepadSink : IDisposable
{
    bool IsConnected { get; }
    int ActiveGamepadCount { get; }
    string StatusText { get; }
    int GetXInputUserIndex(PlayerSlot slot);
    void Connect();
    void Disconnect();
    void SetActiveGamepadCount(int count);
    void SubmitState(PlayerSlot slot, GamepadState state);
    void ResetAllToNeutral();
}

public sealed class ViGEmGamepadManager : IVirtualGamepadSink
{
    private readonly object _sync = new();
    private ViGEmClient? _client;
    private IXbox360Controller? _pad1;
    private IXbox360Controller? _pad2;
    private GamepadState _lastP1 = GamepadState.Neutral;
    private GamepadState _lastP2 = GamepadState.Neutral;
    private int _desiredGamepadCount = 2;
    private bool _disposed;

    public bool IsConnected { get; private set; }
    public int ActiveGamepadCount { get; private set; }
    public string StatusText { get; private set; } = "未连接 ViGEmBus";

    public int GetXInputUserIndex(PlayerSlot slot)
    {
        lock (_sync)
        {
            var pad = slot == PlayerSlot.Player1 ? _pad1 : _pad2;
            if (pad is not null && IsConnected)
            {
                try { return pad.UserIndex; } catch { }
            }
        }
        return slot == PlayerSlot.Player1 ? 0 : 1;
    }

    public void Connect()
    {
        lock (_sync)
        {
            if (IsConnected)
                return;

            try
            {
                _client = new ViGEmClient();
                _pad1 = _client.CreateXbox360Controller();
                _pad1.AutoSubmitReport = false;
                _pad1.Connect();
                ApplyState(_pad1, GamepadState.Neutral);
                _lastP1 = GamepadState.Neutral;

                if (_desiredGamepadCount >= 2)
                {
                    _pad2 = _client.CreateXbox360Controller();
                    _pad2.AutoSubmitReport = false;
                    _pad2.Connect();
                    ApplyState(_pad2, GamepadState.Neutral);
                    _lastP2 = GamepadState.Neutral;
                    ActiveGamepadCount = 2;
                    StatusText = "已连接：虚拟 Xbox 360 手柄 #1 (P1 科迪) & #2 (P2 小梅)";
                }
                else
                {
                    _pad2 = null;
                    _lastP2 = GamepadState.Neutral;
                    ActiveGamepadCount = 1;
                    StatusText = "已连接：单虚拟 Xbox 360 手柄 #1（远程串流同乐模式）";
                }

                IsConnected = true;
            }
            catch (Exception ex)
            {
                DisconnectInternal();
                StatusText = $"ViGEmBus 连接失败：{ex.Message}";
                throw;
            }
        }
    }

    public void SetActiveGamepadCount(int count)
    {
        int clamped = Math.Clamp(count, 1, 2);
        lock (_sync)
        {
            _desiredGamepadCount = clamped;
            if (!IsConnected || _client is null)
                return;

            if (clamped == 1)
            {
                if (_pad2 is not null)
                {
                    try
                    {
                        ApplyState(_pad2, GamepadState.Neutral);
                        _pad2.Disconnect();
                    }
                    catch { }
                    _pad2 = null;
                }

                _lastP2 = GamepadState.Neutral;
                ActiveGamepadCount = 1;
                StatusText = "已连接：单虚拟 Xbox 360 手柄 #1（远程串流同乐模式）";
            }
            else
            {
                if (_pad2 is null)
                {
                    try
                    {
                        _pad2 = _client.CreateXbox360Controller();
                        _pad2.AutoSubmitReport = false;
                        _pad2.Connect();
                        ApplyState(_pad2, GamepadState.Neutral);
                    }
                    catch
                    {
                        _pad2 = null;
                        ActiveGamepadCount = 1;
                        return;
                    }
                }

                _lastP2 = GamepadState.Neutral;
                ActiveGamepadCount = 2;
                StatusText = "已连接：虚拟 Xbox 360 手柄 #1 (P1 科迪) & #2 (P2 小梅)";
            }
        }
    }

    public void Disconnect()
    {
        lock (_sync)
        {
            DisconnectInternal();
        }
    }

    public void SubmitState(PlayerSlot slot, GamepadState state)
    {
        lock (_sync)
        {
            if (!IsConnected)
                return;

            if (slot == PlayerSlot.Player1)
            {
                if (state == _lastP1) return;
                _lastP1 = state;
                if (_pad1 is not null) ApplyState(_pad1, state);
            }
            else
            {
                if (_pad2 is null) return;
                if (state == _lastP2) return;
                _lastP2 = state;
                ApplyState(_pad2, state);
            }
        }
    }

    public void ResetAllToNeutral()
    {
        lock (_sync)
        {
            if (!IsConnected) return;
            _lastP1 = GamepadState.Neutral;
            _lastP2 = GamepadState.Neutral;
            if (_pad1 is not null) ApplyState(_pad1, GamepadState.Neutral);
            if (_pad2 is not null) ApplyState(_pad2, GamepadState.Neutral);
        }
    }

    private static void ApplyState(IXbox360Controller controller, GamepadState state)
    {
        controller.SetAxisValue(Xbox360Axis.LeftThumbX, state.LeftThumbX);
        controller.SetAxisValue(Xbox360Axis.LeftThumbY, state.LeftThumbY);
        controller.SetAxisValue(Xbox360Axis.RightThumbX, state.RightThumbX);
        controller.SetAxisValue(Xbox360Axis.RightThumbY, state.RightThumbY);
        controller.SetSliderValue(Xbox360Slider.LeftTrigger, state.LeftTrigger);
        controller.SetSliderValue(Xbox360Slider.RightTrigger, state.RightTrigger);

        var b = state.Buttons;
        controller.SetButtonState(Xbox360Button.A, b.HasFlag(GamepadButtons.A));
        controller.SetButtonState(Xbox360Button.B, b.HasFlag(GamepadButtons.B));
        controller.SetButtonState(Xbox360Button.X, b.HasFlag(GamepadButtons.X));
        controller.SetButtonState(Xbox360Button.Y, b.HasFlag(GamepadButtons.Y));
        controller.SetButtonState(Xbox360Button.LeftShoulder, b.HasFlag(GamepadButtons.LeftShoulder));
        controller.SetButtonState(Xbox360Button.RightShoulder, b.HasFlag(GamepadButtons.RightShoulder));
        controller.SetButtonState(Xbox360Button.LeftThumb, b.HasFlag(GamepadButtons.LeftThumb));
        controller.SetButtonState(Xbox360Button.RightThumb, b.HasFlag(GamepadButtons.RightThumb));
        controller.SetButtonState(Xbox360Button.Start, b.HasFlag(GamepadButtons.Start));
        controller.SetButtonState(Xbox360Button.Back, b.HasFlag(GamepadButtons.Back));
        controller.SetButtonState(Xbox360Button.Up, b.HasFlag(GamepadButtons.DPadUp));
        controller.SetButtonState(Xbox360Button.Down, b.HasFlag(GamepadButtons.DPadDown));
        controller.SetButtonState(Xbox360Button.Left, b.HasFlag(GamepadButtons.DPadLeft));
        controller.SetButtonState(Xbox360Button.Right, b.HasFlag(GamepadButtons.DPadRight));

        controller.SubmitReport();
    }

    private void DisconnectInternal()
    {
        try
        {
            if (_pad1 is not null)
            {
                ApplyState(_pad1, GamepadState.Neutral);
                _pad1.Disconnect();
            }
        }
        catch { }

        try
        {
            if (_pad2 is not null)
            {
                ApplyState(_pad2, GamepadState.Neutral);
                _pad2.Disconnect();
            }
        }
        catch { }

        _pad1 = null;
        _pad2 = null;

        try { _client?.Dispose(); } catch { }
        _client = null;

        IsConnected = false;
        ActiveGamepadCount = 0;
        StatusText = "已断开虚拟手柄";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disconnect();
    }
}
