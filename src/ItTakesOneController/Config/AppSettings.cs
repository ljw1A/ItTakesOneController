using System.Text.Json;

namespace ItTakesOneController.Config;

public enum OperatingMode
{
    /// <summary>默认：单人双柄切控模式（保持原版全部功能与行为）</summary>
    SinglePlayerSwitch = 0,

    /// <summary>双人同乐·本机双键鼠模式（同一游戏实例原生分屏，两套物理键鼠同时驱动双虚拟手柄）</summary>
    DualKbm = 1,

    /// <summary>双人同乐·远程串流模式（本地物理键鼠拦截映射为手柄 #1，远端 SendInput 注入键鼠直通游戏原生键鼠）</summary>
    RemoteCoop = 2
}

/// <summary>
/// 单台物理设备的持久化绑定记录。
/// 恢复时仅按稳定 DeviceId 精确匹配；VidPid 仅用于展示与换口歧义诊断，绝不按 VidPid 或枚举顺序静默换绑。
/// </summary>
public sealed class DeviceBindingRecord
{
    public string DeviceId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string VidPid { get; set; } = string.Empty;
    public bool FromSerial { get; set; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(DeviceId);

    public DeviceBindingRecord Clone() => new()
    {
        DeviceId = DeviceId,
        DisplayName = DisplayName,
        VidPid = VidPid,
        FromSerial = FromSerial
    };

    public void Clear()
    {
        DeviceId = string.Empty;
        DisplayName = string.Empty;
        VidPid = string.Empty;
        FromSerial = false;
    }
}

public sealed class AppSettings
{
    /// <summary>当前工作模式（默认单人双柄切控，旧配置加载后自动保持单人模式）</summary>
    public OperatingMode OperatingMode { get; set; } = OperatingMode.SinglePlayerSwitch;

    /// <summary>双人双键鼠模式：P1 绑定键盘（映射到虚拟手柄 #1）</summary>
    public DeviceBindingRecord DualP1Keyboard { get; set; } = new();

    /// <summary>双人双键鼠模式：P1 绑定鼠标（映射到虚拟手柄 #1）</summary>
    public DeviceBindingRecord DualP1Mouse { get; set; } = new();

    /// <summary>双人双键鼠模式：P2 绑定键盘（映射到虚拟手柄 #2）</summary>
    public DeviceBindingRecord DualP2Keyboard { get; set; } = new();

    /// <summary>双人双键鼠模式：P2 绑定鼠标（映射到虚拟手柄 #2）</summary>
    public DeviceBindingRecord DualP2Mouse { get; set; } = new();

    /// <summary>双人模式：P1 鼠标转右摇杆灵敏度（范围 0.2 ~ 3.5）</summary>
    public double DualP1MouseSensitivity { get; set; } = 1.15;

    /// <summary>双人模式：P2 鼠标转右摇杆灵敏度（范围 0.2 ~ 3.5）</summary>
    public double DualP2MouseSensitivity { get; set; } = 1.15;

    /// <summary>远程同乐模式：本地房主鼠标转右摇杆灵敏度（范围 0.2 ~ 3.5）</summary>
    public double RemoteLocalMouseSensitivity { get; set; } = 1.15;

    /// <summary>远程同乐模式：仅启用 1 只虚拟手柄（断开 #2，使选角界面干净显示 1 手柄 + 1 键鼠）</summary>
    public bool RemoteCoopSingleGamepad { get; set; } = true;

    /// <summary>鼠标转右摇杆基础灵敏度（默认 1.0，范围 0.2 ~ 3.5）</summary>
    public double MouseSensitivity { get; set; } = 1.15;

    /// <summary>按住瞄准键（右键 LT）时的灵敏度倍率（默认 0.65）</summary>
    public double AimSensitivityMultiplier { get; set; } = 0.65;

    /// <summary>游戏内右摇杆反死区补偿（0.0 ~ 0.35，默认 0.18）</summary>
    public double AntiDeadzone { get; set; } = 0.18;

    /// <summary>响应曲线指数（1.0 为线性，越小微操越敏捷，越大中心越稳，默认 0.85）</summary>
    public double ResponseExponent { get; set; } = 0.85;

    /// <summary>鼠标速度平滑系数（0.15 ~ 0.85，越高跟手越快，越低越平滑，默认 0.55）</summary>
    public double MouseSmoothing { get; set; } = 0.55;

    /// <summary>Y 轴视角反转</summary>
    public bool InvertY { get; set; } = false;

    /// <summary>接管且切到游戏窗口时锚定光标，防止误点任务栏/副屏及撞边</summary>
    public bool LockCursorInGame { get; set; } = true;

    /// <summary>启动时默认先暂停接管（推荐：方便进游戏后先用鼠标选章节和关卡，到位后按 F12 开玩）</summary>
    public bool StartInMenuFreeMode { get; set; } = true;

    /// <summary>在游戏中按 Esc 打开暂停菜单时，自动切回自由鼠标模式</summary>
    public bool AutoReleaseMouseOnEsc { get; set; } = true;

    /// <summary>HUD 浮窗中显示 Xbox 手柄↔键盘 极简按键对照提示</summary>
    public bool ShowHudKeyHints { get; set; } = true;

    /// <summary>3D 闭环贴身跟随目标停靠距离（米，范围 0.80 ~ 3.00，默认 1.20）</summary>
    public double FollowDistanceMeters { get; set; } = 1.20;

    /// <summary>跟随时遇台阶高差、领跑跳点或卡墙自动跳跃脱困（默认开启）</summary>
    public bool FollowAutoJump { get; set; } = true;

    /// <summary>角色跟随时是否平滑旋转副视角朝向领跑者（默认开启）</summary>
    public bool FollowCameraRotation { get; set; } = true;

    /// <summary>允许按 F3 一键将另一名角色拉回身边（默认关闭以保持绝对纯只读；仅在按下 F3 瞬间临时写入坐标，绝不修改游戏文件）</summary>
    public bool EnableSummonTeammate { get; set; } = false;

    /// <summary>切换角色/模式/锁键时播放轻提示音</summary>
    public bool EnableSoundFeedback { get; set; } = true;

    /// <summary>显示游戏内置顶透明 HUD 浮窗</summary>
    public bool ShowHudOverlay { get; set; } = true;

    /// <summary>启用方向键/小键盘副控微操（始终控制另一名角色）</summary>
    public bool EnableSecondaryMicroControl { get; set; } = true;

    /// <summary>仅在前台窗口为目标游戏进程时接管键鼠（强烈推荐，切出游戏自动恢复正常键鼠不误锁）</summary>
    public bool OnlyTargetGameWindow { get; set; } = true;

    /// <summary>目标游戏进程名关键词（默认 ItTakesTwo，不区分大小写，逗号分隔多个）</summary>
    public string TargetProcessFilter { get; set; } = "ItTakesTwo";

    /// <summary>HUD 浮窗位置 X（-1 表示自动顶部居中）</summary>
    public int HudX { get; set; } = -1;

    /// <summary>HUD 浮窗位置 Y（-1 表示自动顶部居中）</summary>
    public int HudY { get; set; } = 18;

    /// <summary>鼠标侧键 1 (XButton1) 是否作为瞬切角色键</summary>
    public bool SideButton1SwitchesPlayer { get; set; } = true;

    /// <summary>鼠标侧键 2 (XButton2) 是否作为锁键并切人键</summary>
    public bool SideButton2LocksAndSwitches { get; set; } = true;

    /// <summary>自定义键位映射配置（默认与原版 100% 一致，支持一键恢复默认）</summary>
    public KeyBindingsConfig KeyBindings { get; set; } = KeyBindingsConfig.CreateDefault();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string GetDefaultConfigPath()
    {
        var baseDir = AppContext.BaseDirectory;
        return Path.Combine(baseDir, "config.json");
    }

    public static AppSettings Load(string? path = null)
    {
        path ??= GetDefaultConfigPath();
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Clamp();
                    return loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时回退默认设置，保证可正常启动
        }

        return new AppSettings();
    }

    public void Save(string? path = null)
    {
        path ??= GetDefaultConfigPath();
        Clamp();
        try
        {
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // 忽略只读目录写失败
        }
    }

    public void Clamp()
    {
        if (!Enum.IsDefined(OperatingMode))
            OperatingMode = OperatingMode.SinglePlayerSwitch;

        DualP1Keyboard ??= new DeviceBindingRecord();
        DualP1Mouse ??= new DeviceBindingRecord();
        DualP2Keyboard ??= new DeviceBindingRecord();
        DualP2Mouse ??= new DeviceBindingRecord();
        KeyBindings ??= KeyBindingsConfig.CreateDefault();
        KeyBindings.Normalize();

        DualP1MouseSensitivity = Math.Clamp(DualP1MouseSensitivity, 0.2, 3.5);
        DualP2MouseSensitivity = Math.Clamp(DualP2MouseSensitivity, 0.2, 3.5);
        RemoteLocalMouseSensitivity = Math.Clamp(RemoteLocalMouseSensitivity, 0.2, 3.5);
        MouseSensitivity = Math.Clamp(MouseSensitivity, 0.2, 3.5);
        AimSensitivityMultiplier = Math.Clamp(AimSensitivityMultiplier, 0.2, 1.5);
        AntiDeadzone = Math.Clamp(AntiDeadzone, 0.0, 0.35);
        ResponseExponent = Math.Clamp(ResponseExponent, 0.4, 2.0);
        MouseSmoothing = Math.Clamp(MouseSmoothing, 0.15, 0.90);
        FollowDistanceMeters = Math.Clamp(FollowDistanceMeters, 0.80, 3.00);
    }

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.DualP1Keyboard = DualP1Keyboard?.Clone() ?? new DeviceBindingRecord();
        copy.DualP1Mouse = DualP1Mouse?.Clone() ?? new DeviceBindingRecord();
        copy.DualP2Keyboard = DualP2Keyboard?.Clone() ?? new DeviceBindingRecord();
        copy.DualP2Mouse = DualP2Mouse?.Clone() ?? new DeviceBindingRecord();
        copy.KeyBindings = KeyBindings?.Clone() ?? KeyBindingsConfig.CreateDefault();
        return copy;
    }
}
