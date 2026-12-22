# 更新日志 / Changelog

本文件记录 **径览 (FolderTrail)** 的主要版本变更。

## [2.1.0] - 2026-12-22

### 面板唤醒与浏览

- 在空闲时准备一个隐藏的主面板。关闭已完成加载的普通浏览会话后，复用前清除目录内容、选择状态和文件监听。
- 桌面拖动或在子目录上停留时，分批准备首屏内容。快速扫过条目时跳过预读，取消手势或移开鼠标后释放准备中的内容。
- 首次遇到未缓存的普通文件类型时，先显示通用图标，待面板展开后再补齐对应图标。

### 动画、滚动与筛选

- 统一调度面板、手势提示和速览动画，减少滚动和切换层级时重复计算路径高亮的开销。
- 优化网格排版和列表虚拟化。连续输入英文字母或数字时，在上一次结果中继续筛选，退格或更换查询时重新检索完整列表。
- 新增 `--speed-check` 和配合 `--interaction-check` 使用的 `--idle-check`，用于在独立测试目录中检查面板打开及闲置唤醒表现。

## [2.0.2] - 2026-12-08

### 全新「书签 · Folio」独立文件夹界面（2.0.2 增量更新）
- 新增 [FolioGeometry.cs](src/FolderTrail.App/FolioGeometry.cs)，采用单一连续贝塞尔 S 曲线绘制「左上自适应耳标 + 右上凹槽」一体化文件夹面板轮廓，彻底脱离传统平头矩形卡片形态。
- 重构面板顶部控制区为右上凹槽独立同心胶囊（`PanelStyles.PillButton`），采用无描边同心圆角按钮消除双圆环线条冲突；最前层置顶时图钉以实心主题色高亮，并在耳标顶缘同步点亮流光弧线。
- 引入方向性顶光渐变描边、1px 顶部光学内高光与多层级联动态景深梯度（当前焦点层清亮突出，上游母层自动收敛投影、柔化非路径项并静默隐退右上药丸，鼠标靠近瞬间唤醒）。
- 列表视图默认开启极克制的扩展名微标（如 `PDF` / `MD` / `PNG` / `TXT`）与文件夹纤细折角 `›`，活动分支行采用行尾方向微箭 + 柔光圆点引导；底部 26px 静默尾栏沿用现行 UI 字体清晰呈现父级脉络与项数 / 多选计数；空目录与无匹配筛选新增极细虚线文件夹空态图标。
- 全面重写中英文 `README`，在全部主要功能下新增基于真实 WPF 渲染图的静态精排图与演示动图（`assets/showcase/`）。

### 架构与代码重构
- 将原单体服务模块 `AppServices.cs` 按职责拆分为独立模块：`Paths.cs`、`Preferences.cs`、`FileEntry.cs`、`FolderReader.cs`、`ShellIcons.cs`、`PanelTheme.cs`、`SessionDiagnostics.cs` 与 `Demo.cs`。
- 将 `BrowserController` 拆分为 `DesktopInput`、`Gestures`、`FileActions`、`Preview`、`BrowsingChecks` 等局部类，将 `PanelWindow` 拆分为 `Directory`、`Keyboard`、`Presentation`、`Rename`、`Transfer` 等局部类，显著提升可维护性。

### 性能与交互优化
- 新增 `FolderReader` 与 `FolderSort` 快照结构，优化目录读取、自然排序、类型扩展名比较（`ReadOnlySpan<char>`）与手动排序读取开销。
- 重构 `EntryFilter` 为可复用预编译查询 `EntryFilter.Query`，支持目录条目的拼音首字母缓存，减少高频键入过滤时的重复分配。
- `FileOperations` 改为按需延迟初始化 `ShellWorker`，减少空闲状态下的后台线程开销。

### 验证、构建与发布流程
- 新增 `check-source.ps1 -Mode Browse`（`--browse-check`）与 `-Mode Folder`（`--folder-check`），支持独立验证浏览交互及目录/过滤/排序工作负载，并同步更新中英文 `README`。
- 改进 `build.ps1`：发布阶段先输出到隔离暂存目录，再以原子替换更新 `app\FolderTrail.exe`，完成后自动清理 `win-x64` 中间产物；恢复脚本 UTF-8 BOM 以兼容 Windows PowerShell 5.1 与 PowerShell 7。
- 改进 `package.ps1`：精简单文件打包流程，并在 `-Verify` 模式下严格校验 `ApplicationSha256` 与全部检查项通过。
- 清理仓库中早期 `0.2.x` 原型阶段的过时文档、旧版验证 JSON 与参考截图。

## [1.7.2] - 2026-12-01

- 优化低层输入监听、面板交互状态机与本地构建脚本稳定性。
- 扩充窗口与交互自动化检查用例。

## [1.7.0] - 2026-11-29

- 增强低层鼠标/键盘钩子鲁棒性：增加前台窗口快速拒绝、睡眠/锁屏恢复机制以及 UIPI 感知看门狗。
- 版本号升级至 `1.7.0`。

## [1.5.5] - 2026-11-25

- 新增 10 种界面语言包支持（简体中文、繁体中文、English、日本語、한국어、Deutsch、Français、Español、Português、Русский）。
- 支持独立与框架依赖两种单文件发布模式，完善 GitHub CI 与自动 Release 工作流。
- 减少指针更新与阴影绘制开销，将方向提示锚定至面板侧边。
