# It Takes One Controller

**《双人成行》单人键鼠工具**

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-22C55E?style=flat-square)

一个人，一套键鼠，切换控制科迪和小梅。按 `Tab` 切换角色，按 `C` 让当前角色保持按键并切到另一人，按 `R` 释放全部锁键。

Play It Takes Two solo with one keyboard and mouse. Switch between Cody and May, keep an action held while you switch, or control both characters at once.

[下载最新版](https://github.com/ljw1A/ItTakesOneController/releases/latest) · [安装 ViGEmBus 驱动](https://github.com/nefarius/ViGEmBus/releases)

适用于 Windows 10/11 x64。需要已安装 PC 版《双人成行》。无需实体手柄，工具通过 ViGEmBus 模拟两只 Xbox 360 手柄，首次使用需安装驱动。

**试试双人机关**：让科迪按住机关，按 `C` 切到小梅。等小梅通过后，按 `R` 让科迪松手。

---

## 下载与前置条件

### 1. 安装虚拟手柄驱动（必装，一次性）
前往官方仓库下载并安装 [**ViGEmBus**](https://github.com/nefarius/ViGEmBus/releases)（在最新版本的 Assets 中下载安装程序），安装完成后建议重启电脑一次。

### 2. 下载本工具
前往本仓库右侧 [**Releases**](../../releases) 页面下载最新压缩包：
- **普通玩家推荐 `*-win-x64-portable.zip`（免装 .NET 环境便携版）**：解压后直接双击 `ItTakesOneController.exe` 即可运行。
- 已安装 `.NET 10 Desktop Runtime` 的用户可下载轻量版 `*-win-x64-lite.zip`。

---

## 快速上手（防踩坑 3 步）

1. 运行 `ItTakesOneController.exe`，确认右上角显示绿色 **`双柄在线`**（此时默认处于「菜单自由鼠标态」）。
2. 启动《双人成行》，用正常鼠标点击 **本地游玩（Local Play）→ 选择章节/关卡 → 进入「选择角色」界面**。
3. **到达「选择角色」界面后，按 `F12` 开启双柄接管**：
   - 此时处于 `P1 科迪`：按 `A`/`D` 把 **手柄图标 #1** 移到左侧角色，按 **`空格`** 确认；
   - 按 **`Tab`** 切换到 `P2 小梅`：按 `A`/`D` 把 **手柄图标 #2** 移到右侧角色，按 **`空格`** 确认；
   - **关键检查**：确保左右两个角色脚下显示的**都是【手柄图标】**（不要让其中一人选成【键盘图标】）。

> **Steam 用户排错**：若两边都已选择手柄图标，切 `Tab` 后仍感觉按键串扰，请在 Steam 库右键《双人成行》→ **属性 → 控制器** → 改为 **「禁用 Steam 输入」**，让游戏直连标准 XInput 虚拟手柄。
>
> **3D 贴身跟随与 `F3` 拉队友用法**：进入双人关卡后，界面底部会显示 `3D 坐标已锁定`，按 **`F2`** 即可开启贴身跟随（支持在「手感设置」调节跟随距离、自动跳障碍与自动转视角）；若想在遇到极难曲面或移动机关时快速召回队友，可在「手感设置」右下角手动打开 **`允许 F3 一键拉队友`**（默认关闭保持绝对纯只读，开启后顶部 HUD 会同步显示 `F3 拉队友`）。

---
## 界面预览

### 主控面板（暗色 Fluent · 高 DPI 自适应）
![主控面板预览](docs/images/main-window.png)

### 游戏内置顶透明 HUD（鼠标穿透 · Xbox 彩色成对按键速查）
![透明 HUD 预览](docs/images/hud-overlay.png)

---

## 核心特性

- **零修改游戏本体，关闭即彻底还原**：纯外置绿色工具，不改游戏文件、不写注册表、无开机自启；关闭窗口立即拔出虚拟手柄、卸载钩子，完全不影响之后按官方键鼠/手柄正常游玩。
- **双人双键鼠独立模式（新增，可选）**：同一游戏实例原生分屏，两套键鼠各自独立映射至虚拟 Xbox 360 手柄 #1 / #2，双方使用相同键位同时移动、转镜头与操作机关，无需切人；支持四设备依次配对、整组互换、独立视角灵敏度、重复/合并接收器检测与失焦/断线即时归零保护。在「双人键鼠」页关闭开关（或在「双柄监控」页点「切回单人」）即可随时切回单人模式。
- **单人无缝切控双角色**：
  - **瞬切角色（`Tab` / `鼠标侧键 1`）**：0ms 在 P1 科迪 ↔ P2 小梅之间切换，切换瞬间自动抑制未松开按键防止误射/跳崖；
  - **3D 状态触发闭环跟随（`F2`）+ 可选一键拉队友（`F3`）**：日常跑图采用**纯只读内存 3D 坐标闭环**（绝不修改游戏文件与内存），自动提炼领跑者的离散「起跳点 → 落脚点」步骤，依据游戏实时跳高顶点（`NegativeVerticalAirTime`/`Vz`）、挂墙区域（`ActiveWallJumpVolumes`）与真实落脚确认抓时机（不靠固定时间轴盲播按键），卡复杂地形时自动停手提示；同时在设置页提供默认关闭的 **`F3` 一键拉队友** 开关，开启后卡极限平台按一下即可安全拉回你同平台身旁；遇到 `C` 锁键角色自动驻守机关不乱跑，副手方向键随时纠偏；
  - **锁键并切人（`C` / `鼠标侧键 2`）**：按住喷树液、拉机关、磁铁吸附或方向键时按 `C`，前一个角色保持按住不松手，立刻切去控另一人；切回重按原键松手即自动解锁，或按 `R` 一键全清；
  - **双人同步模式（`~`）**：一套键鼠同时驱动 P1 + P2，轻松过同步拉闸、同步臀压与同步跳过剧情（同步态长按 `Q`）；
  - **副手独立微操**：方向键与小键盘永远直接控制另一名未激活角色（硬件扫描码识别，免疫 `NumLock` 和中文输入法）。
- **游戏级 200Hz 鼠标转右摇杆引擎**：内置反死区补偿、响应曲线、平滑滤波与右键瞄准自动降敏，手感跟手且支持实时滑块微调。
- **菜单友好 & 防误锁桌面**：
  - 默认仅对 `ItTakesTwo` 游戏窗口生效，切出到微信/浏览器自动恢复正常键鼠；
  - 启动默认处于「菜单自由鼠标态」，按 `Esc` 进游戏暂停菜单时自动释放自由鼠标，随时按住 `左 Alt` 也可临时点鼠标。

---


## 快捷键与键位映射

### 核心切控热键

| 快捷键 | 功能 | 说明 |
| :--- | :--- | :--- |
| **`Tab` / `鼠标侧键 1`** | **瞬切角色（P1 ↔ P2）** | 日常轮流跑图解谜，切人瞬间自动防误射（跟随时同步互换领跑者） |
| **`F2`** | **3D 贴身跟随（状态闭环）** | 只读双人实时 3D 坐标与物理状态，平地贴身直追、顶点二段跳、贴墙即蹬与落脚确认 |
| **`F3`** | **一键拉队友（可选开关）** | 默认关闭保持纯只读；设置页开启后，卡极限地形时按 `F3` 将队友安全拉回同平台身旁 |
| **`C` / `鼠标侧键 2`** | **锁键并切人（Hold Lock）** | 冻结当前按住的技能/移动，并立即切控另一角色 |
| **`~`**（Esc 下方） | **双人同步模式（Sync）** | 一套键鼠同时操控 P1 + P2（同步态长按 `Q` 可跳过剧情） |
| **`R`** | **一键清空全部锁键** | 释放 P1/P2 全部已锁按键（切回原角重按原键也会自动解锁） |
| **`F12`** | **自由鼠标 ↔ 双柄接管** | 选完章节进入选人界面后按 `F12` 开启；`Esc` 进菜单自动松鼠 |
| **按住 `左 Alt`** | **临时自由鼠标** | 游戏中按住即可临时移动点击鼠标，松开自动恢复 |
| **`F10`** | **显示 / 隐藏 HUD 浮窗** | 切换顶部透明按键速查状态条 |
| **`Ctrl + Alt + F12`** | **紧急退出程序** | 立即释放钩子并安全断开虚拟手柄 |

### 主手键位（当前激活角色）
- **移动**：`W` `A` `S` `D` | **视角 / 瞄准**：移动鼠标
- **跳跃 / 二段跳 / 确认 (`A`)**：`Space` / `Enter`
- **冲刺 / 闪避 (`X`)**：`左 Shift`
- **下蹲 / 空中下砸 / 取消 / 跳过剧情 / 返回 (`B`)**：`左 Ctrl` / `Q` / `Backspace`
- **互动 (`Y`)**：`E` | **绳索抓钩 (`RB`)**：`F` | **辅助技能 (`LB`)**：`G`
- **章节主能力 (`RT`)**：`鼠标左键` | **瞄准 / 副能力 (`LT`)**：`鼠标右键` | **查找队友 (`R3`)**：`鼠标中键`
- **快跑 (`L3`)**：`CapsLock` | **暂停 (`Start`)**：`P`（`Esc` 原生透传并自动释放鼠标）

### 副手微操（始终独立控制“另一名未激活角色”）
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
- 本项目基于 [MIT License](LICENSE) 开源；双人模式多设备 Raw Input 识别逻辑改编自 UCR-Next（MIT 许可），完整第三方声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
