# AGENTS.md — 项目 UI 设计与开发规范

本文件约束《双人成行 · 单人双柄切控器》的所有界面改动与新功能接入。**每次新增功能或调整界面，必须严格遵守以下规则，禁止退回紧凑堆砌、文字过载或高 DPI 错位状态。**

---

## 1. 整体版式与信息架构

- **固定 4 层窗口骨架**（自上而下，留白充裕，逻辑尺寸建议 `920 × 660` 起步）：
  1. **顶栏状态卡（Header Card）**：左侧呼吸灯 + 当前模式标题 + 1 行简短副状态；右侧**只放 1 个主 CTA 按钮**（`开启/暂停接管 [F12]`）。
  2. **分段导航栏（Nav Strip）**：左侧 `SegmentedTabBar`（标签名统一 4 字简洁命名，不加花哨符号），右侧放 1~2 个紧凑 `StatusPill` 状态胶囊。
  3. **主内容区（Page Host）**：按功能分标签页展示，**所有页面零滚动条，一屏完整呈现**。
  4. **底部状态条（Footer）**：无外框，左侧单行最新诊断消息（自动省略），右侧 `Ctrl+Alt+F12 紧急退出`。
- **禁止顶栏膨胀与重复控件**：
  - 禁止在窗口内部再加一行重复的大标题（已有系统标题栏）。
  - 禁止在顶栏塞入一排多个次级模式按钮，也禁止把同一组功能按钮在顶栏、监控页、辅助页反复重复放置。
- **Tab 初始状态必须一致**：初始化默认页时必须保证 `_tabBar.SelectedIndex` 与实际可见页面 `ShowTabPage(index)` 同步（注意 `SelectedIndex` 初始已为 `0` 时再次赋值 `0` 不会触发事件）。

---

## 2. 高 DPI 适配与防截断红线

项目启用了 `HighDpiMode.PerMonitorV2`（用户常用 150%+ DPI 缩放），必须遵守：

- **禁止混用自动缩放与手写像素**：手写布局的 `Form`（如 `MainForm`、`HudOverlayForm`）一律设置 `AutoScaleMode = AutoScaleMode.None`。
- **一切像素值必须经过 DPI 缩放**：窗口宽高、行高/列宽、边距、圆角半径、自绘坐标与图形尺寸全部调用 `UiTheme.Scale(control, px)` / `UiTheme.ScaleF(control, px)`；字体使用 `pt`（系统自动缩放），禁止对字号重复乘缩放系数。
- **强制启用原生深色标题栏**：在 `MainForm.OnHandleCreated` 中调用 `NativeMethods.TryEnableDarkTitleBar(Handle, UiTheme.CanvasBg)`，禁止退回系统白色标题栏。
- **严禁文字出现省略号截断或按钮重叠**：
  - 优先使用 `TableLayoutPanel` 百分比/定高网格布局，禁止靠硬编码绝对坐标拼接相邻文字与按钮。
  - 一行放 3 个及以上紧凑按钮时，文字控制在 2~4 个字，设置 `ShowLeadingDot = false`、`UseElevatedSurface = true`，避免圆点与键帽挤压文字。

---

## 3. 反文字墙与视觉克制

- **拒绝大段说明书墙**：卡片内禁止堆放 2 行以上密密麻麻的操作说明。
  - 每张功能卡片底部最多保留 **1 行**极简浅灰提示；
  - 详细用法、触发条件与注意事项一律放进对应按钮的 `ToolTip` 悬停提示，或归入「键位攻略」页的 `KeyMapCard`。
- **开关文案要短**：设置页每个 `ModernToggleRow` 的主标题 ≤ 8 字、副说明 ≤ 15 字，一眼扫清。
- **左右栏视觉平衡**：两列卡片的控件数量与高度应尽量对称（例如将 `反转鼠标 Y 轴` 归回左栏滑块卡底部，使右栏保持 8 行清爽均分）。

---

## 4. 暗色 Fluent 视觉与控件规范

- **统一使用 `UiTheme` 色板与 `ModernControls.cs` 自绘控件**：
  - 严禁在暗色主界面中使用原生 WinForms `TrackBar`、`CheckBox`、`RichTextBox` 或带白色系统滚动条的 `AutoScroll` 容器。
  - 严禁使用高饱和度纯色块并排成“彩虹按钮”：只有唯一主按钮使用 `IsPrimary = true` 实色填充；次级按钮采用暗底细描边，仅在 `IsActive = true` 激活态时以对应主题色柔和染色 + 高亮边框反馈。
- **卡片标题规范**：需要标题栏的分组卡片必须使用 `RoundedCard` 内置的 `HeaderTitle`、`HeaderAccent`、`ShowHeaderDivider` 属性并留足顶部 `Padding`，不要在外部挂 `Paint` 事件强行手画。
- **开关列严格对齐**：同一卡片内所有 `ModernToggleRow` 的右侧拨动开关必须 **100% 垂直右对齐**；需要附加输入框的行（如游戏进程过滤），将 `ModernTextBox` 内嵌在拨动开关左侧并通过 `ExtraRightReservedLogical` 预留宽度。
- **WinForms 序列化特性**：在 `.NET 9/10` 下，所有自定义 `Control` 的 `public` 属性必须标注 `[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]` 以通过 `WFO1000` 编译检查。

---

## 5. 游戏内 HUD 浮窗规范

- `HudOverlayForm` 使用 `ChromaKey = Color.FromArgb(1, 2, 3)` 作为透明键，禁止使用 `Color.Magenta`（会造成抗锯齿紫边）。
- 必须保持 `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW`，全 DPI 自适应尺寸，顶部单行显示模式胶囊 + 当前关键状态（录制/回放/跟跑/连招/锁键），底部可选 1 行极简键位速查。

---

## 6. UI 改动后的验收清单

每次修改 UI 后，交付前必须依次确认：

1. 运行 `dotnet test ItTakesOneController.sln -c Release`，确保全部单元与驱动测试通过。
2. 重新打包单文件发布版：`dotnet publish src\ItTakesOneController\ItTakesOneController.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist`。
3. 在当前高 DPI 环境下实机启动并检查**所有标签页与 HUD 浮窗**：
   - 标题栏为深色；
   - 默认激活的 Tab 标签与页面内容一致；
   - 无任何按钮/文字重叠、无省略号截断、无白色滚动条；
   - 同一列拨动开关笔直右对齐、卡片标题与分割线清晰可见。

---

## 7. 版本发布与文档同步规范

每次功能更新准备同步远端并发布新版本时，必须按以下三步统一收尾（禁止只推代码而遗漏文档或 Release）：

1. **同步文档与截图**：
   - 更新 `README.md`（功能简介、快速上手步骤、注意事项与第三方许可说明）；
   - 如界面或新增标签页有变动，使用当前高 DPI 实机截图更新 `docs/images/` 下对应预览图；
   - 在 `CHANGELOG.md` 顶部补充对应版本号 `## [vX.Y.Z] - YYYY-MM-DD` 的变更条目（供 `release.yml` 自动提取生成 Release Notes）。
2. **升级版本号与打包配置**：
   - 同步递增 `src/ItTakesOneController/ItTakesOneController.csproj` 中的 `<Version>`；
   - 核对 `.github/workflows/release.yml` 的发布包拷贝列表（确保 `README.md`、`LICENSE`、`THIRD-PARTY-NOTICES.md` 等必要声明文件齐全）及 Release 标题；
   - 运行全量测试并重新打包本地 `dist` 单文件版验证。
3. **提交推送并打 Tag 触发 Release**：
   - 提交全部改动并推送 `main`；
   - 创建并推送对应语义版本标签（如 `git tag -a vX.Y.Z -m "Release vX.Y.Z"`、`git push origin vX.Y.Z`），触发 GitHub Actions 自动构建便携版 / 轻量版压缩包、生成校验和并发布 GitHub Release。
