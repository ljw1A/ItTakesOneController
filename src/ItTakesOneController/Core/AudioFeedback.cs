namespace ItTakesOneController.Core;

/// <summary>
/// 轻量非阻塞提示音，用于盲操区分 P1 / P2 / 同步 / 锁键 / 暂停状态。
/// </summary>
public static class AudioFeedback
{
    public enum Cue
    {
        SwitchToP1,
        SwitchToP2,
        ToggleSyncOn,
        ToggleSyncOff,
        LockAndSwitch,
        TurboLockAndSwitch,
        UnlockAll,
        AssistModeOn,
        AssistModeOff,
        MacroRecordStart,
        MacroRecordStop,
        MacroPlay,
        SyncCombo,
        CaptureEnabled,
        CapturePaused
    }

    public static void Play(Cue cue, bool enabled)
    {
        if (!enabled) return;

        Task.Run(() =>
        {
            try
            {
                switch (cue)
                {
                    case Cue.SwitchToP1:
                        Console.Beep(880, 55); // 清脆高音：科迪 P1
                        break;
                    case Cue.SwitchToP2:
                        Console.Beep(520, 60); // 沉稳低音：小梅 P2
                        break;
                    case Cue.ToggleSyncOn:
                        Console.Beep(660, 45);
                        Console.Beep(990, 65);
                        break;
                    case Cue.ToggleSyncOff:
                        Console.Beep(740, 45);
                        Console.Beep(520, 55);
                        break;
                    case Cue.LockAndSwitch:
                        Console.Beep(1046, 40);
                        Console.Beep(784, 55);
                        break;
                    case Cue.TurboLockAndSwitch:
                        Console.Beep(1175, 35);
                        Console.Beep(1396, 35);
                        Console.Beep(1046, 45);
                        break;
                    case Cue.UnlockAll:
                        Console.Beep(440, 50);
                        break;
                    case Cue.AssistModeOn:
                        Console.Beep(659, 45);
                        Console.Beep(1046, 65);
                        break;
                    case Cue.AssistModeOff:
                        Console.Beep(659, 45);
                        Console.Beep(440, 55);
                        break;
                    case Cue.MacroRecordStart:
                        Console.Beep(988, 70);
                        break;
                    case Cue.MacroRecordStop:
                        Console.Beep(988, 40);
                        Console.Beep(659, 55);
                        break;
                    case Cue.MacroPlay:
                        Console.Beep(784, 45);
                        Console.Beep(988, 55);
                        break;
                    case Cue.SyncCombo:
                        Console.Beep(1318, 45);
                        break;
                    case Cue.CaptureEnabled:
                        Console.Beep(784, 50);
                        Console.Beep(1175, 65);
                        break;
                    case Cue.CapturePaused:
                        Console.Beep(587, 55);
                        Console.Beep(392, 70);
                        break;
                }
            }
            catch
            {
                // 无扬声器/远程桌面环境下忽略
            }
        });
    }
}
