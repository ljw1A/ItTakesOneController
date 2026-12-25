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

    public static readonly ScanKey Q = new(0x10, false);            // B 取消/放下/跳过剧情
    public static readonly ScanKey E = new(0x12, false);            // Y 互动
    public static readonly ScanKey R = new(0x13, false);            // 一键清除全部锁键
    public static readonly ScanKey F = new(0x21, false);            // RB 抓钩
    public static readonly ScanKey G = new(0x22, false);            // LB 辅助技能
    public static readonly ScanKey C = new(0x2E, false);            // 锁键并切人
    public static readonly ScanKey P = new(0x19, false);            // Start 暂停菜单

    public static readonly ScanKey Space = new(0x39, false);        // A 跳跃
    public static readonly ScanKey Enter = new(0x1C, false);        // A 菜单确认
    public static readonly ScanKey Backspace = new(0x0E, false);    // B 菜单返回
    public static readonly ScanKey LeftShift = new(0x2A, false);    // X 冲刺
    public static readonly ScanKey LeftCtrl = new(0x1D, false);     // B 下蹲/空中下砸/取消
    public static readonly ScanKey LeftAlt = new(0x38, false);      // 按住临时释放自由鼠标

    public static readonly ScanKey F2 = new(0x3C, false);           // 开关 3D 贴身跟随
    public static readonly ScanKey F3 = new(0x3D, false);           // 可选：一键拉队友到身边（默认关闭纯只读）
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
