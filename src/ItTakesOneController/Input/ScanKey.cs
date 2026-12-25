namespace ItTakesOneController.Input;

/// <summary>
/// 基于硬件扫描码（Scan Code）+ Extended 标志的物理按键标识。
/// 彻底免疫中文输入法、大写锁定以及小键盘 NumLock 开关导致的虚拟键码变化。
/// </summary>
public readonly record struct ScanKey(uint ScanCode, bool IsExtended)
{
    // 常用物理键位常量（标准 IBM/AT Set 1 Scan Codes）
    public static readonly ScanKey Esc = new(0x01, false);
    public static readonly ScanKey Grave = new(0x29, false);        // ~ / `（双人同步切换）
    public static readonly ScanKey Tab = new(0x0F, false);          // 瞬切角色
    public static readonly ScanKey CapsLock = new(0x3A, false);     // L3 快跑

    public static readonly ScanKey W = new(0x11, false);
    public static readonly ScanKey A = new(0x1E, false);
    public static readonly ScanKey S = new(0x1F, false);
    public static readonly ScanKey D = new(0x20, false);

    public static readonly ScanKey Q = new(0x10, false);            // LB 辅助技能
    public static readonly ScanKey E = new(0x12, false);            // Y 互动
    public static readonly ScanKey R = new(0x13, false);            // 一键清除全部锁键
    public static readonly ScanKey F = new(0x21, false);            // RB 抓钩
    public static readonly ScanKey C = new(0x2E, false);            // 长按锁键并切人
    public static readonly ScanKey V = new(0x2F, false);            // 连发锁键并切人 (Turbo)
    public static readonly ScanKey G = new(0x22, false);            // 双人 0ms 同步互动 (Y)
    public static readonly ScanKey B = new(0x30, false);            // 双人 0ms 同步跳砸 (A->B)
    public static readonly ScanKey H = new(0x23, false);            // 双人 0ms 互找队友 (R3)
    public static readonly ScanKey P = new(0x19, false);            // Start 暂停菜单

    public static readonly ScanKey Space = new(0x39, false);        // A 跳跃
    public static readonly ScanKey Enter = new(0x1C, false);        // A 菜单确认
    public static readonly ScanKey Backspace = new(0x0E, false);    // B 菜单返回
    public static readonly ScanKey LeftShift = new(0x2A, false);    // X 冲刺
    public static readonly ScanKey LeftCtrl = new(0x1D, false);     // B 下蹲/空中下砸/取消
    public static readonly ScanKey LeftAlt = new(0x38, false);      // 按住临时释放自由鼠标

    public static readonly ScanKey Key1 = new(0x02, false);         // D-Pad / 直选 P1
    public static readonly ScanKey Key2 = new(0x03, false);         // D-Pad / 直选 P2

    public static readonly ScanKey F2 = new(0x3C, false);           // 开关延迟镜像跟跑
    public static readonly ScanKey F3 = new(0x3D, false);           // 开关合体模式（左手移A+右手射B）
    public static readonly ScanKey F4 = new(0x3E, false);           // 开关左右镜像同步
    public static readonly ScanKey F6 = new(0x40, false);           // 动作宏：录制 / 停止
    public static readonly ScanKey F7 = new(0x41, false);           // 动作宏：单次播放给另一角色
    public static readonly ScanKey F8 = new(0x42, false);           // 动作宏：循环播放给另一角色
    public static readonly ScanKey F10 = new(0x44, false);          // 显示/隐藏 HUD
    public static readonly ScanKey F12 = new(0x58, false);          // 总开关：接管/暂停

    // 副手独立微操区（方向键 + 右侧功能键 + 小键盘，完全无视 NumLock）
    public static readonly ScanKey ArrowUp = new(0x48, true);
    public static readonly ScanKey ArrowDown = new(0x50, true);
    public static readonly ScanKey ArrowLeft = new(0x4B, true);
    public static readonly ScanKey ArrowRight = new(0x4D, true);

    public static readonly ScanKey RightShift = new(0x36, false);   // 副控：X 冲刺
    public static readonly ScanKey RightCtrl = new(0x1D, true);     // 副控：B 下蹲/砸
    public static readonly ScanKey Delete = new(0x53, true);        // 副控：Y 互动
    public static readonly ScanKey End = new(0x4F, true);           // 副控：RB 抓钩

    public static readonly ScanKey Num0 = new(0x52, false);         // 副控：A 跳跃
    public static readonly ScanKey NumPlus = new(0x4E, false);      // 副控：RT 主能力
    public static readonly ScanKey NumEnter = new(0x1C, true);      // 副控：LT 副能力
}
