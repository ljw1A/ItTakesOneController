# It Takes One Controller

**《双人成行》单人双柄切控 & 双人双键鼠独立控制工具**

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-22C55E?style=flat-square)

支持两种模式自由切换（默认保持单人模式，旧配置零影响）：
- **单人双柄切控（默认）**：一个人、一套键鼠，按 `Tab` 瞬切科迪/小梅，按 `F2` 开启 3D 贴身跟随，按 `C` 锁键切人，按 `~` 双人同步。
- **双人双键鼠独立模式（新增，可选）**：同一台电脑、一个《双人成行》本地双人原生分屏实例，接入两套键盘鼠标，双方使用相同键位同时独立移动、转镜头与操作机关，全程无需切人。

Play *It Takes Two* solo with one keyboard & mouse, or play local split-screen co-op with two independent keyboards & mice on a single Windows PC via two virtual Xbox 360 controllers (ViGEmBus).

[下载最新版](https://github.com/ljw1A/ItTakesOneController/releases/latest) · [安装 ViGEmBus 驱动](https://github.com/nefarius/ViGEmBus/releases)

适用于 Windows 10/11 x64。需要已安装 PC 版《双人成行》。无需实体手柄，工具通过 ViGEmBus 模拟两只 Xbox 360 手柄，首次使用需安装驱动。

---

## 下载与前置条件

### 1. 安装虚拟手柄驱动（必装，一次性）
前往官方仓库下载并安装 [**ViGEmBus**](https://github.com/nefarius/ViGEmBus/releases)（在最新版本的 Assets 中下载安装程序），安装完成后建议重启电脑一次。

### 2. 下载本工具
前往本仓库右侧 [**Releases**](../../releases) 页面下载最新压缩包：
- **普通玩家推荐 `*-win-x64-portable.zip`（免装 .NET 环境便携版）**：解压后直接双击 `ItTakesOneController.exe` 即可运行。
- 已安装 `.NET 10 Desktop Runtime` 的用户可下载轻量版 `*-win-x64-lite.zip`。

---

## 快速上手

### 模式 A：单人双柄切控（默认，防踩坑 3 步）

1. 运行 `ItTakesOneController.exe`，确认右上角显示绿色 **`双柄在线`**（此时默认处于「菜单自由鼠标态」）。
2. 启动《双人成行》，用正常鼠标点击 **本地游玩（Local Play）→ 选择章节/关卡 → 进入「选择角色」界面**。
3. **到达「选择角色」界面后，按 `F12` 开启双柄接管**：
   - 此时处于 `P1 科迪`：按 `A`/`D` 把 **手柄图标 #1** 移到左侧角色，按 **`空格`** 确认；
   - 按 **`Tab`** 切换到 `P2 小梅`：按 `A`/`D` 把 **手柄图标 #2** 移到右侧角色，按 **`空格`** 确认；
   - **关键检查**：确保左右两个角色脚下显示的**都是【手柄图标】**（不要让其中一人选成【键盘图标】）。

### 模式 B：双人双键鼠独立模式（同屏两套键鼠）

1. 在主界面切到 **`双人键鼠`** 标签页，打开 **`双人双键鼠模式`** 开关。
2. 点击 **`开始配对`**，按底部提示依次操作四台设备（配对期间不向手柄发动作，重复设备或单接收器合并通道会自动拒绝并标明缺少的独立设备类型）：
   - P1 在自己键盘上按 **`W`** → P1 单击自己鼠标 **`左键`** → P2 在自己键盘上按 **`W`** → P2 单击自己鼠标 **`左键`**。
   - 配对完成后可在当前页实时查看双方 **输入预览**，并支持 **`互换键盘`**、**`互换鼠标`**、**`整组互换`**、单槽重绑及 **P1/P2 独立视角灵敏度** 调节。
3. 进入游戏 **本地游玩 → 选择角色** 界面后按 **`F12`** 开启双柄接管，两套键鼠分别选角并确认**两侧均显示手柄图标**（P1/P2 对应虚拟手柄 #1/#2，谁操控科迪或小梅由选角决定）。
4. **随时切回单人模式**：在「双人键鼠」页关闭开关，或在「双柄监控」页点 **`切回单人`**，程序会立即归零双柄并恢复全部单人切控功能。

> **Steam 用户排错**：若两边都已选择手柄图标仍感觉按键串扰，请在 Steam 库右键《双人成行》→ **属性 → 控制器** → 改为 **「禁用 Steam 输入」**，让游戏直连标准 XInput 虚拟手柄。
>
> **双人模式免驱动说明**：本模式基于 Windows Raw Input（按物理设备句柄与序列号/USB 口稳定识别），无需额外安装内核过滤驱动；鼠标传统移动与点击在接管期由底层钩子阻断并走 Raw Input 分流。受 Windows `WH_KEYBOARD_LL` 会早于 `WM_INPUT` 丢弃事件的系统机制限制，免驱动下键盘按键需透传以保留双键盘区分，若实机遇到原始键盘仍触及游戏菜单/图标闪烁，请确认已选双柄图标或留意后续可选过滤驱动方案。
>
> **单人 3D 贴身跟随与 `F3` 拉队友**：进入双人关卡后，界面底部会显示 `3D 坐标已锁定`，按 **`F2`** 开启贴身跟随；若卡极难地形，可在「手感设置」右下角手动打开默认关闭的 **`允许 F3 一键拉队友`**（双人模式下自动停用全部内存追踪与跟随功能）。

---

## 界面预览

### 主控面板（暗色 Fluent · 高 DPI 自适应）
![主控面板预览](docs/images/main-window.png)

### 双人双键鼠配对与独立互换页
![双人双键鼠预览](docs/images/dual-kbm.png)

### 游戏内置顶透明 HUD（鼠标穿透 · Xbox 彩色成对按键速查）
![透明 HUD 预览](docs/images/hud-overlay.png)

---

## 核心特性

- **零修改游戏本体，关闭即彻底还原**：纯外置绿色工具，不改游戏文件、不写注册表、无开机自启；关闭窗口立即拔出虚拟手柄、卸载钩子，完全不影响之后按官方键鼠/手柄正常游玩。
- **双人双键鼠独立模式（可选）**：
  - **多设备精准识别与持久化**：基于 Windows Raw Input（改编自 UCR-Next MIT 方案）按 USB 序列号、USB 端口 + 接口后缀及蓝牙 MAC 区分同型号键鼠，避免按枚举顺序错乱；无序列号设备换口出现歧义时明确提示重新识别，绝不静默换绑；
  - **灵活配对与独立互换**：支持四步顺序配对、单槽重绑、重复/合并接收器拒绝提示、实时槽位输入预览（不记录原始键入内容），以及 **`互换键盘`**、**`互换鼠标`**、**`整组互换`** 和 **P1/P2 独立鼠标灵敏度**；
  - **完全独立状态机与安全恢复**：双槽位各自持有按键集合、同帧短按锁存、独立鼠标位移转换器与瞄准降敏；自动停用单人切换/锁键/同步/跟随/侧键；失焦、暂停、设备拔出、切换模式或输出异常时带 epoch 保护立即双柄回中，并在恢复前等待按住键松开。
- **单人无缝切控双角色（默认）**：
  - **瞬切角色（`Tab` / `鼠标侧键 1`）**：0ms 在 P1 科迪 ↔ P2 小梅之间切换，切换瞬间自动抑制未松开按键防止误射/跳崖；
  - **3D 状态触发闭环跟随（`F2`）+ 可选一键拉队友（`F3`）**：纯只读内存 3D 坐标闭环追踪与领跑动作学习，平地贴身直追、顶点二段跳、贴墙即蹬与落脚确认，卡复杂地形自动停手提示；
  - **锁键并切人（`C` / `鼠标侧键 2`）**：冻结当前按住的技能/移动并立即切控另一角色，切回重按原键松手自动解锁或按 `R` 一键全清；
  - **双人同步模式（`~`）**：一套键鼠同时驱动 P1 + P2，轻松过同步拉闸、同步臀压与同步跳过剧情（同步态长按 `Q`）；
  - **副手独立微操**：方向键与小键盘永远直接控制另一名未激活角色（硬件扫描码识别，免疫 `NumLock` 和中文输入法）。
- **游戏级 200Hz 鼠标转右摇杆引擎**：内置反死区补偿、响应曲线、平滑滤波与右键瞄准自动降敏，手感跟手且支持实时滑块微调。
- **菜单友好 & 防误锁桌面**：默认仅对 `ItTakesTwo` 游戏窗口生效，切出到微信/浏览器自动恢复正常键鼠；按 `Esc` 进游戏暂停菜单时自动释放自由鼠标，随时按住 `左 Alt` 也可临时点鼠标。

---

## 快捷键与键位映射

### 核心热键

| 快捷键 | 功能 | 说明 |
| :--- | :--- | :--- |
| **`F12`** | **自由鼠标 ↔ 双柄接管** | 单/双人通用；选完章节进入选人界面后按 `F12` 开启；`Esc` 进菜单自动松鼠 |
| **按住 `左 Alt`** | **临时自由鼠标** | 单/双人通用；游戏中按住即可临时移动点击鼠标，松开自动恢复 |
| **`F10`** | **显示 / 隐藏 HUD 浮窗** | 单/双人通用；切换顶部透明按键速查状态条 |
| **`Ctrl + Alt + F12`** | **紧急退出程序** | 单/双人通用；立即释放钩子并安全断开虚拟手柄 |
| **`Tab` / `鼠标侧键 1`** | **瞬切角色（P1 ↔ P2）** | 仅单人模式（双人模式自动停用） |
| **`F2` / `F3`** | **3D 贴身跟随 / 一键拉队友** | 仅单人模式（双人模式自动停用） |
| **`C` / `鼠标侧键 2`** | **锁键并切人（Hold Lock）** | 仅单人模式（双人模式自动停用） |
| **`~` / `R`** | **双人同步 / 清空全部锁键** | 仅单人模式（双人模式自动停用） |

### 主控键位（单人当前角色 / 双人模式 P1 与 P2 通用键位）
- **移动**：`W` `A` `S` `D` | **视角 / 瞄准**：移动鼠标
- **跳跃 / 二段跳 / 确认 (`A`)**：`Space` / `Enter`
- **冲刺 / 闪避 (`X`)**：`左 Shift`
- **下蹲 / 空中下砸 / 取消 / 跳过剧情 / 返回 (`B`)**：`左 Ctrl` / `Q` / `Backspace`
- **互动 (`Y`)**：`E` | **绳索抓钩 (`RB`)**：`F` | **辅助技能 (`LB`)**：`G`
- **章节主能力 (`RT`)**：`鼠标左键` | **瞄准 / 副能力 (`LT`)**：`鼠标右键` | **查找队友 (`R3`)**：`鼠标中键`
- **快跑 (`L3`)**：`CapsLock` | **暂停 (`Start`)**：`P`（`Esc` 原生透传并自动释放鼠标）

### 副手微操（仅单人模式，始终独立控制“另一名未激活角色”）
- **移动**：`↑` `↓` `←` `→`
- **跳跃 (`A`)**：`Num 0` | **冲刺 (`X`)**：`右 Shift` | **蹲砸 (`B`)**：`右 Ctrl`
- **互动 (`Y`)**：`Delete` | **抓钩 (`RB`)**：`End` | **主/副能力 (`RT`/`LT`)**：`Num +` / `Num Enter`

---

## 从源码构建

环境要求：Windows 10/11 x64 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# 运行纯逻辑单元测试（无需 ViGEmBus 驱动）
dotnet test ItTakesOneController.sln -c Release --filter "Category!=Hardware"

# 运行全部测试（含本机 ViGEmBus 双虚拟手柄实机测试）
dotnet test ItTakesOneController.sln -c Release

# 打包免环境便携单文件版（Self-Contained）
dotnet publish src\ItTakesOneController\ItTakesOneController.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o dist-portable

# 打包轻量单文件版（需已装 .NET 10 Desktop Runtime）
dotnet publish src\ItTakesOneController\ItTakesOneController.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o dist
```

---

## 免责声明与开源协议

- 本项目为独立开源的通用输入映射辅助工具，不包含《双人成行》任何游戏文件或资源，与 Hazelight Studios 及 Electronic Arts 无关联。游玩请支持正版游戏。
- 本项目基于 [MIT License](LICENSE) 开源；双人模式多设备 Raw Input 识别与 HID 命名逻辑改编自 UCR-Next v0.24.0（MIT 许可），完整第三方版权与许可声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
